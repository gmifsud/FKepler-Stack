using System.Net;
using System.Reflection;
using Kepler.Calls;
using Kepler.Configuration;
using Kepler.Contracts;
using Kepler.Registry;
using Kepler.Serving;
using Microsoft.Extensions.DependencyInjection;

namespace Kepler.Hosting;

/// <summary>A service that this node provides, as the application has registered it.</summary>
/// <param name="Versions">Null for the version of the contract.</param>
/// <param name="Aliases">Other Java names for the same service.</param>
internal sealed record Export(Type Interface, Type Implementation, string? Profile, IReadOnlyList<string>? Versions, IReadOnlyList<string> Aliases);

/// <summary>Turns what the application has registered, and the settings, into what the core serves.</summary>
internal sealed class Exports(IEnumerable<Export> exports, ServiceCatalogue catalogue, Settings settings, CurrentSettings current, IServiceScopeFactory scopes, Validations validations)
{
    private const string NoRule = "default";
    private const string ByService = "service";
    private const string ByAddress = "address";
    private const string ByBoth = "complex";

    /// <summary>What clients need for the connect token. Fixed here, because the registry and the check must agree.</summary>
    public string ConnectToken { get; } = LocalNode.TokenFrom(settings);

    /// <summary>The name of this node in the registry. Fixed here, because callers address what they send to it.</summary>
    public string Sid { get; } = LocalNode.SidFrom(settings);

    /// <summary>The profiles of the services.</summary>
    public IEnumerable<string> Profiles => exports.Select(export => export.Profile).OfType<string>();

    /// <summary>
    /// Whether a connection can be refused by its address alone. That takes a rule for every service: otherwise the peer may
    /// call the others.
    /// </summary>
    public Func<string, bool> RefusesConnection()
    {
        var refuses = new Derived<Func<string, bool>>(current, now =>
        {
            var rules = exports.Select(export => AddressRule(now, export.Profile)).ToList();
            return rules.Count == 0 || rules.Contains(null) ? _ => false : peer => rules.TrueForAll(refuses => refuses!(peer));
        });
        return peer => refuses.Now(peer);
    }

    /// <exception cref="InvalidSettingException">This node cannot serve with these settings.</exception>
    public void Check(Settings candidate)
    {
        foreach (var export in exports)
        {
            _ = RulesFrom(candidate, export.Profile);
            if (candidate.Get(KeplerKeys.Export, export.Profile))
            {
                _ = LocalNode.WeightFrom(candidate, export.Profile);
            }
        }
    }

    public ServiceExports Create() => new(exports.SelectMany(export =>
    {
        var contract = catalogue.Find(ServiceCatalogue.KeyOf(export.Interface)!)!;
        var rules = new Derived<ExportRules>(current, now => RulesFrom(now, export.Profile));
        return KeysOf(export, contract.Key).Select(key => new ServiceExport(key, contract, ActivationOf(export.Implementation, scopes), rules) { Profile = export.Profile, Limit = LimitOf(export), Validation = validations.For(ValidatedCalls.Served) });
    }));

    /// <summary>One for each name and version, as in Java.</summary>
    private ServiceLimit? LimitOf(Export export)
    {
        if (!settings.Get(KeplerKeys.QueueEnabled) || export.Implementation.GetCustomAttribute<KeplerQueueAttribute>() is not { } queue)
        {
            return null;
        }

        var running = queue.Max != 0 ? queue.Max : settings.Get(KeplerKeys.QueueRunning, export.Profile);
        var waiting = queue.Queue != 0 ? queue.Queue : settings.Get(KeplerKeys.QueueWaiting, export.Profile);
        return running <= 0 ? throw new InvalidSettingException(KeplerKeys.QueueRunning.Name, $"more than zero, also in the attribute of {export.Implementation}")
            : waiting < 0 ? throw new InvalidSettingException(KeplerKeys.QueueWaiting.Name, $"zero or more, also in the attribute of {export.Implementation}")
            : new ServiceLimit(running, waiting);
    }

    /// <summary>In Java, several versions together with an alias fail, because the alias is then registered twice.</summary>
    private IEnumerable<ServiceKey> KeysOf(Export export, ServiceKey own) =>
        (export.Versions ?? [own.Version]).Select(version => new ServiceKey(own.Name, version, own.Catalog))
            .Concat(export.Aliases.Select(alias => new ServiceKey(alias, settings.Get(KeplerKeys.AliasVersion), settings.Get(KeplerKeys.AliasCatalog))));

    /// <summary>Each call has its own scope, as a web request has.</summary>
    internal static ServiceActivation ActivationOf(Type implementation, IServiceScopeFactory scopes) => async call =>
    {
        var scope = scopes.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            return await call(scope.ServiceProvider.GetRequiredService(implementation)).ConfigureAwait(false);
        }
    };

    private ExportRules RulesFrom(Settings now, string? profile) => new(Access(now, profile), now.Get(KeplerKeys.Budget, profile), now.Get(KeplerKeys.HostTag, profile));

    private AccessPolicy Access(Settings settings, string? profile)
    {
        var credentials = new Dictionary<string, string>();
        if (AccessToken.From(settings, profile) is { } access)
        {
            credentials.Add(access.Key, access.Value);
        }

        if (settings.Get(KeplerKeys.ConnectTokenEnabled) && ConnectToken.Length > 0)
        {
            credentials[KeplerKeys.HostToken.Name] = ConnectToken;
        }

        return new AccessPolicy
        {
            Credentials = credentials,
            // Callers may be ahead of this node, and send it already
            Secrets = [settings.Get(KeplerKeys.AccessTokenHeader)],
            Refuses = Rule(settings, profile),
        };
    }

    private static Func<string, bool>? Rule(Settings settings, string? profile) => RuleName(settings, profile) switch
    {
        NoRule => null,
        ByService => settings.Get(KeplerKeys.RejectService, profile) ? _ => true : null,
        _ => AddressRule(settings, profile),
    };

    /// <summary>Null if the address alone does not decide.</summary>
    private static Func<string, bool>? AddressRule(Settings settings, string? profile) => RuleName(settings, profile) switch
    {
        ByAddress => AddressRules.Parse(KeplerKeys.RejectAddress, settings.Get(KeplerKeys.RejectAddress, profile)),
        ByBoth when settings.Get(KeplerKeys.RejectService, profile) => AddressRules.Parse(KeplerKeys.RejectAddress, settings.Get(KeplerKeys.RejectAddress, profile)),
        _ => null,
    };

    private static string RuleName(Settings settings, string? profile)
    {
        var rule = settings.Get(KeplerKeys.RejectEnabled) ? settings.Get(KeplerKeys.RejectRule, profile) : NoRule;
        return rule is NoRule or ByService or ByAddress or ByBoth
            ? rule
            : throw new InvalidSettingException(KeplerKeys.RejectRule.Name, $"{NoRule}, {ByService}, {ByAddress} or {ByBoth}");
    }

    public static IPAddress Binding(Settings settings) => IPAddress.TryParse(settings.Get(KeplerKeys.Binding), out var address)
        ? address
        : throw new InvalidSettingException(KeplerKeys.Binding.Name, "an IP address");
}
