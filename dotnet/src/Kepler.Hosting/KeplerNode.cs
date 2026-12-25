using Kepler.Calls;
using Kepler.Configuration;
using Kepler.Registry;
using Kepler.Routing;
using Kepler.Serving;
using Kepler.Telemetry;
using Kepler.Transport;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Kepler.Hosting;

/// <summary>The services that this node calls.</summary>
internal sealed class References(IEnumerable<Reference> references)
{
    private readonly Dictionary<ServiceKey, string?> _profiles = references.GroupBy(reference => reference.Key).ToDictionary(same => same.Key, OnlyProfile);

    public IEnumerable<ServiceKey> Keys => _profiles.Keys;

    public IEnumerable<Type> Interfaces => references.Select(reference => reference.Interface).OfType<Type>().Distinct();

    public string? ProfileOf(ServiceKey service) => _profiles.GetValueOrDefault(service);

    private static string? OnlyProfile(IGrouping<ServiceKey, Reference> same) => same.Select(reference => reference.Profile).Distinct().ToList() is [var profile]
        ? profile
        : throw new InvalidOperationException($"{same.Key} has clients with different profiles");
}

/// <summary>
/// Follows the services that this node calls, and provides its own. Starts and stops with the host. The order is what keeps
/// a rolling restart from failing calls:
/// <list type="number">
/// <item>Take a port, and publish it only once the whole application has started.</item>
/// <item>Before anything else stops, leave the registry, and keep serving until clients have noticed.</item>
/// <item>Then refuse new requests, let the others finish, and close.</item>
/// </list>
/// The container ends the connections to other nodes.
/// </summary>
internal sealed partial class KeplerNode(
    References references,
    Membership membership,
    INodeBoard board,
    InstanceTable table,
    ConnectionSettings connections,
    Settings settings,
    Exports exports,
    ServiceExports services,
    Fallbacks fallbacks,
    IChannelListenerFactory listeners,
    RequestDispatcher dispatcher,
    GenericCalls generic,
    Admission admission,
    IServerObserver observer,
    NodeTelemetry telemetry,
    TimeProvider time,
    ILogger<KeplerNode> logger) : IHostedLifecycleService, IAsyncDisposable
{
    /// <summary>For the registry to answer. A node that waits longer for it has no time left for its calls.</summary>
    private static readonly TimeSpan WithdrawalTimeout = TimeSpan.FromSeconds(3);

    /// <summary>For the calls of a node that has to end without having been stopped.</summary>
    private static readonly TimeSpan LastChance = TimeSpan.FromSeconds(5);

    private RequestServer? _server;
    private LocalNode? _node;

    public Task StartingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        foreach (var service in references.Keys)
        {
            // Otherwise the first call would find out what is wrong with them
            _ = CallPolicy.From(settings, references.ProfileOf(service));
            _ = Balancer.From(settings, references.ProfileOf(service), Random.Shared);
            if (Protection.From(settings, references.ProfileOf(service)).IsSwitchedOff)
            {
                LogSwitchedOff(service, KeplerKeys.Demote.Name, fallbacks.Services.Find(service) is null ? "fail" : "get the fallback");
            }
        }

        if (references.Keys.Any())
        {
            if (connections.Blocked.Count > 0)
            {
                LogBlocked(string.Join(", ", connections.Blocked), KeplerKeys.BlockedHosts.Name);
            }

            telemetry.Watch(table);
        }

        if (services.All.Any())
        {
            Listen();
        }

        return Task.WhenAll(references.Keys.Select(service =>
            membership.ObserveAsync(service, instances => table.Update(service, instances), references.ProfileOf(service), cancellationToken)));
    }

    public async Task StartedAsync(CancellationToken cancellationToken)
    {
        if (_node is { } node)
        {
            var published = await Task.WhenAll(services.All.Select(export => membership.PublishAsync(node, export.Key, export.Profile, cancellationToken))).ConfigureAwait(false);
            LogServing(published.Count(isPublished => isPublished), node.Id.Host, node.Id.Port);
        }

        Show();
    }

    public async Task StoppingAsync(CancellationToken cancellationToken)
    {
        if (Interlocked.Exchange(ref _server, null) is not { } server)
        {
            return;
        }

        await using (server.ConfigureAwait(false))
        {
            await WithdrawAsync(cancellationToken).ConfigureAwait(false);
            if (services.All.Any(export => settings.Get(KeplerKeys.Export, export.Profile)))
            {
                await Task.Delay(TimeSpan.FromMilliseconds(settings.Get(KeplerKeys.WithdrawalGrace)), time, cancellationToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }

            await admission.DrainAsync(TimeSpan.FromMilliseconds(settings.Get(KeplerKeys.DrainTimeout)), cancellationToken).ConfigureAwait(false);
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StoppedAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>For a host that failed to start, and so is never stopped. Clients may have found this node all the same.</summary>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _server, null) is not { } server)
        {
            return;
        }

        await using (server.ConfigureAwait(false))
        {
            // Both at once: the container that ends creates no more services, so new requests can only be refused
            await Task.WhenAll(admission.DrainAsync(LastChance), WithdrawAsync(CancellationToken.None)).ConfigureAwait(false);
        }
    }

    /// <summary>Last, because it says that this node is there. Nobody needs it to call a service, so it stops nothing.</summary>
    private void Show()
    {
        if (_node is null && !references.Keys.Any())
        {
            return;
        }

        try
        {
            board.Show((_node ?? new LocalNode(settings, OwnAddress(), port: 0, token: "", exports.Sid)).Describe(), settings.Shown());
        }
        catch (Exception failure)
        {
            LogNotShown(failure);
        }
    }

    /// <summary>Nobody connects to a node that only calls others, so any name will do.</summary>
    private string OwnAddress()
    {
        try
        {
            return AdvertisedAddress.Find(settings);
        }
        catch (InvalidOperationException)
        {
            return Environment.MachineName;
        }
    }

    private void Listen()
    {
        // Checked before a port is taken
        _ = NotNegative(KeplerKeys.WithdrawalGrace);
        _ = NotNegative(KeplerKeys.DrainTimeout);
        var host = AdvertisedAddress.Find(settings);
        if (settings.Get(KeplerKeys.ConnectTokenEnabled) && exports.ConnectToken.Length == 0)
        {
            LogTokenNotChecked(KeplerKeys.ConnectTokenEnabled.Name, KeplerKeys.PublishToken.Name);
        }

        if (generic.OpensAll)
        {
            LogAllOpen(KeplerKeys.GenericAutomatic.Name);
        }

        var listener = listeners.Listen();
        _node = new LocalNode(settings, host, listener.Port, exports.ConnectToken, exports.Sid);
        _server = new RequestServer(listener, dispatcher, admission, observer, exports.RefusesConnection());
        telemetry.Watch(_server, services);
        _server.Start();
    }

    private int NotNegative(SettingKey<int> key) => settings.Get(key) is >= 0 and var value ? value : throw new InvalidSettingException(key.Name, "zero or more");

    private async Task WithdrawAsync(CancellationToken cancellationToken)
    {
        using var enough = new CancellationTokenSource(WithdrawalTimeout, time);
        using var either = CancellationTokenSource.CreateLinkedTokenSource(enough.Token, cancellationToken);
        try
        {
            await Task.WhenAll(services.All.Select(export => membership.WithdrawAsync(export.Key, either.Token))).WaitAsync(either.Token).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // Without the registry, the calls that run still deserve their replies
        catch (Exception failure)
#pragma warning restore CA1031
        {
            LogNotWithdrawn(failure);
        }
    }

    [LoggerMessage(1, LogLevel.Information, "Providing {Count} services at {Host}:{Port}")]
    private partial void LogServing(int count, string host, int port);

    [LoggerMessage(2, LogLevel.Warning, "The connect token is not checked. '{Enabled}' is on, but callers can only know the token if '{Publish}' is on, too")]
    private partial void LogTokenNotChecked(string enabled, string publish);

    [LoggerMessage(3, LogLevel.Warning, "Stopping without having left the registry. Clients call this node until its session ends")]
    private partial void LogNotWithdrawn(Exception failure);

    [LoggerMessage(4, LogLevel.Information, "Never connecting to {Hosts}, because '{Setting}' names them")]
    private partial void LogBlocked(string hosts, string setting);

    [LoggerMessage(5, LogLevel.Warning, "Calls to {Service} are switched off by '{Setting}', and {Outcome}")]
    private partial void LogSwitchedOff(ServiceKey service, string setting, string outcome);

    [LoggerMessage(6, LogLevel.Warning, "Every operation accepts generic calls, because '{Setting}' is on")]
    private partial void LogAllOpen(string setting);

    [LoggerMessage(7, LogLevel.Warning, "Others cannot see what this node is and how it is configured")]
    private partial void LogNotShown(Exception failure);
}
