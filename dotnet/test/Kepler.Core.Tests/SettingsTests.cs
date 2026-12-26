using System.Text.RegularExpressions;
using Kepler.Configuration;

namespace Kepler.Core.Tests;

public partial class SettingsTests
{
    private static readonly SettingKey<int> Timeout = SettingKey.Whole("com.kepler.test.timeout", 60_000);
    private static readonly SettingKey<bool> Enabled = SettingKey.Flag("com.kepler.test.enabled", true);
    private static readonly SettingKey<string> Name = SettingKey.Text("com.kepler.test.name", "default");

    [Fact]
    public void A_missing_key_gives_the_default() =>
        Assert.Equal((60_000, true, "default"), Read(new Settings([])));

    [Fact, Parity("KP-CFG-01")]
    public void Keys_are_case_insensitive_and_values_are_trimmed()
    {
        var settings = Of(("Com.Kepler.Test.Timeout", " 5 "), ("com.kepler.test.enabled", "False"), (" com.kepler.test.name ", " x "));

        Assert.Equal((5, false, "x"), Read(settings));
    }

    [Fact, Parity("KP-CFG-01")]
    public void Only_what_Java_trims_is_trimmed() =>
        Assert.Equal("x\u00a0", Of((Name.Name, "\t\u0001x\u00a0 ")).Get(Name));

    [Fact, Parity("KP-CFG-06")]
    public void An_empty_number_or_boolean_is_unset_but_an_empty_string_is_a_value() =>
        Assert.Equal((60_000, true, ""), Read(Of((Timeout.Name, ""), (Enabled.Name, " "), (Name.Name, ""))));

    [Theory, Parity("KP-CFG-06")]
    [InlineData("com.kepler.test.timeout", "12x")]
    [InlineData("com.kepler.test.timeout", "3000000000")]
    [InlineData("com.kepler.test.enabled", "yes")]
    public void An_invalid_value_names_its_key_and_not_its_value(string key, string value)
    {
        var failure = Assert.Throws<InvalidSettingException>(() => Read(Of((key, value))));

        Assert.Equal(key, failure.Key);
        Assert.Contains(key, failure.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(value, failure.Message, StringComparison.Ordinal);
    }

    /// <summary>Everyone who reaches the registry can read it, so only what is known to be harmless may be there.</summary>
    [Fact, Parity("KP-SEC-04")]
    public void What_a_node_shows_contains_no_secret()
    {
        const string Secret = "s3cret";
        string[] secrets = ["com.kepler.host.host.token", "com.kepler.token.impl.accesstokencontext.token_profile", "com.kepler.zookeeper.zkfactory.auth"];
        var settings = Of([
            .. KeplerKeys.All.SelectMany(key => (string[])[key.Name, $"orders.{key.Name}"]).Select(name => (name, secrets.Any(secret => name.EndsWith(secret, StringComparison.Ordinal)) ? Secret : "true")),
            ("com.kepler.unknown", Secret), ("ConnectionStrings:Orders", Secret), ("PATH", Secret), ("x.com.kepler.y.com.kepler.host.host.name", Secret),
        ]);

        var shown = settings.Shown();

        Assert.Equal(
            KeplerKeys.All.Select(key => key.Name).Except(secrets).SelectMany(name => (string[])[name, $"orders.{name}"]).Order(StringComparer.Ordinal),
            shown.Keys.Order(StringComparer.Ordinal));
        Assert.DoesNotContain(Secret, shown.Values);
    }

    [Fact, Parity("KP-OBS-05")]
    public void A_node_shows_what_is_set_and_no_defaults()
    {
        var shown = Of(("Orders.Com.Kepler.Ack.Impl.AckFuture.Timeout", " 5 "), ($"{KeplerKeys.LocationWeight.Name}.Rack1", "3"), ($"{KeplerKeys.CallTimeout.Name}.rack1", "3")).Shown();

        // In lower case, as Java writes them
        Assert.Equal([("com.kepler.router.routing.loadbalance.location_priority.rack1", "3"), ("orders.com.kepler.ack.impl.ackfuture.timeout", "5")], shown.Select(entry => (entry.Key, entry.Value)));
    }

    /// <summary>For whoever adds a key that takes any text: if everyone may read its value, add it here. Otherwise, make it a secret.</summary>
    [Fact, Parity("KP-SEC-04")]
    public void Every_text_is_either_known_to_be_harmless_or_a_secret()
    {
        SettingKey[] harmless =
        [
            KeplerKeys.HostGroup, KeplerKeys.HostLocation, KeplerKeys.HostName, KeplerKeys.HostTag, KeplerKeys.ForkTags, KeplerKeys.HostSid, KeplerKeys.AddressPattern, KeplerKeys.AddressPolicy,
            KeplerKeys.RegistryRoot, KeplerKeys.CompensationDirectory, KeplerKeys.StatusPath, KeplerKeys.ConfigPath, KeplerKeys.ZooKeeperHosts, KeplerKeys.ZooKeeperScheme, KeplerKeys.Routing, KeplerKeys.BlockedHosts,
            KeplerKeys.Serial, KeplerKeys.Binding, KeplerKeys.RejectRule, KeplerKeys.RejectAddress, KeplerKeys.AliasVersion, KeplerKeys.AliasCatalog, KeplerKeys.GenericDateFormat,
            // The name of the header, not what is in it
            KeplerKeys.AccessTokenHeader,
        ];

        Assert.Equal(
            KeplerKeys.All.OfType<SettingKey<string>>().Where(key => !key.IsSecret).Select(key => key.Name).Order(StringComparer.Ordinal),
            harmless.Select(key => key.Name).Order(StringComparer.Ordinal));
    }

    [Fact, Parity("KP-CFG-03")]
    public void A_profile_overrides_the_plain_key_and_falls_back_to_it()
    {
        var settings = Of((KeplerKeys.ProfilesEnabled.Name, "true"), (Timeout.Name, "1"), ("Orders." + Timeout.Name, "2"));

        Assert.Equal(2, settings.Get(Timeout, "orders"));
        Assert.Equal(1, settings.Get(Timeout, "stock"));
        Assert.Equal(1, settings.Get(Timeout));
    }

    [Fact, Parity("KP-CFG-03")]
    public void An_empty_profile_number_falls_back_to_the_plain_key() =>
        Assert.Equal(1, Of((KeplerKeys.ProfilesEnabled.Name, "true"), (Timeout.Name, "1"), ("orders." + Timeout.Name, "")).Get(Timeout, "orders"));

    [Fact, Parity("KP-CFG-03")]
    public void Profiles_are_off_by_default() =>
        Assert.Equal(1, Of((Timeout.Name, "1"), ("orders." + Timeout.Name, "2")).Get(Timeout, "orders"));

    [Fact, Parity("KP-CFG-01")]
    public void Kepler_keys_that_the_port_does_not_use_are_listed()
    {
        var settings = Of(
            (KeplerKeys.ProfilesEnabled.Name, "true"),
            ("orders." + KeplerKeys.ProfilesEnabled.Name, "true"),
            ("com.kepler.unknown", "1"),
            ("orders.com.kepler.unknown", "1"),
            // One of a family
            ("orders." + KeplerKeys.LocationWeight.Name + ".berlin", "1"),
            ("PATH", "/bin"));

        Assert.Equal(["com.kepler.unknown", "orders.com.kepler.unknown"], settings.UnusedKeplerKeys(KeplerKeys.All));
    }

    [Fact, Parity("KP-CFG-01")]
    public void Every_key_has_the_name_and_default_that_Java_uses()
    {
        var java = JavaKey().Matches(File.ReadAllText(Repository.PathOf("docs", "configuration-keys.md")))
            .ToDictionary(row => row.Groups["key"].Value, row => row.Groups["default"].Value.Trim());
        // Java computes these when it starts. The port does too, where the setting is empty
        SettingKey[] computed = [KeplerKeys.HostGroup, KeplerKeys.HostSid, KeplerKeys.HostToken];

        var different = new Dictionary<SettingKey, (string Java, string Port)>
        {
            // NET-001: every limit is finite
            [KeplerKeys.MaxConnections] = ("2147483647", "10000"),
            // The same meaning: a setting here is never null
            [KeplerKeys.AccessToken] = ("null", ""),
            // The same meaning: empty is the tag of any other call
            [KeplerKeys.ForkTags] = ("value", ""),
            [KeplerKeys.CompensationDirectory] = ("null", ""),
            // The same meaning: zero is what the operation says
            [KeplerKeys.CompeteSpan] = ("@Compete.span()", "0"),
            // The same formula: it depends on the processors
            [KeplerKeys.QueueRunning] = ("core", $"{2 * Math.Max(2 * Environment.ProcessorCount, 16)}"),
        };

        Assert.NotEmpty(KeplerKeys.All);
        Assert.All(different, entry => Assert.Equal(entry.Value, (DefaultOf(java[entry.Key.Name]), entry.Key.DefaultText)));
        Assert.All(KeplerKeys.All.Except(KeplerKeys.NotInJava).Except(computed).Except(different.Keys), key => Assert.Equal(DefaultOf(java[key.Name]), key.DefaultText));
        Assert.All(computed, key => Assert.True(java[key.Name].StartsWith("random", StringComparison.Ordinal) || java[key.Name].StartsWith("env", StringComparison.Ordinal), key.Name));
        Assert.All(computed, key => Assert.Empty(key.DefaultText));
        Assert.All(KeplerKeys.NotInJava, key => Assert.DoesNotContain(key.Name, java.Keys));
    }

    /// <summary>The value without the explanation that can follow it.</summary>
    private static string DefaultOf(string documented) => documented.StartsWith("(empty)", StringComparison.Ordinal) ? ""
        : documented.StartsWith('`') ? documented.Split('`')[1]
        : documented.Split(' ', ',')[0];

    [Fact]
    public void A_key_name_must_be_lower_case() =>
        Assert.Throws<ArgumentException>(() => SettingKey.Whole("com.kepler.Test", 1));

    private static (int, bool, string) Read(Settings settings) => (settings.Get(Timeout), settings.Get(Enabled), settings.Get(Name));

    private static Settings Of(params (string Key, string Value)[] entries) =>
        new(entries.Select(entry => KeyValuePair.Create(entry.Key, entry.Value)));

    [GeneratedRegex(@"^\| [\w-]+ \| `(?<key>[^`]+)` \| [^|]+ \| (?<default>[^|]*) \|", RegexOptions.Multiline)]
    private static partial Regex JavaKey();
}
