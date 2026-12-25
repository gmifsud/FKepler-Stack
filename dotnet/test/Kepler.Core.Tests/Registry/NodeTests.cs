using System.Net;
using Kepler.Configuration;
using Kepler.Hosting;
using Kepler.Registry;

namespace Kepler.Core.Tests.Registry;

public class NodeTests
{
    private static readonly ServiceKey Orders = new("a.Orders", "1");

    [Fact, Parity("KP-REG-09")]
    public void Every_process_start_is_a_new_identity_even_with_a_fixed_sid()
    {
        var settings = Of(("com.kepler.host.impl.serverhost.sid", "node1"));

        var (before, after) = (new LocalNode(new CurrentSettings(settings), "10.0.0.1", 9876).Id, new LocalNode(new CurrentSettings(settings), "10.0.0.1", 9876).Id);

        Assert.Equal(("node1", "node1"), (before.Sid, after.Sid));
        // Java clients compare host, port and process id only
        Assert.NotEqual(before.ProcessId, after.ProcessId);
        Assert.NotEqual(before with { Sid = "a" }, before with { Sid = "b" });
    }

    [Fact, Parity("KP-REG-01")]
    public void A_node_describes_itself_by_Java_settings_and_the_service_profile()
    {
        var settings = Of(
            ("com.kepler.config.profile.enabled", "true"), ("com.kepler.host.host.location", "Rack1"), ("com.kepler.host.host.name", "shop"),
            ("com.kepler.host.host.group", "team"), ("com.kepler.host.host.token", "t"), ("com.kepler.host.host.token_publish", "true"), ("com.kepler.host.host.tag", "blue"),
            ("orders.com.kepler.host.host.tag", "canary"), ("orders.com.kepler.host.host.priority", "9"));
        var node = new LocalNode(new CurrentSettings(settings), "10.0.0.1", 9876);

        Assert.Equal(
            new Instance(Orders, node.Id) { Tag = "canary", Weight = 9, Location = "rack1", Token = "t", Application = "shop", Group = "team" },
            node.Provide(Orders, "orders"));
        Assert.Equal(("blue", 5), (node.Provide(Orders).Tag, node.Provide(Orders).Weight));
    }

    [Fact]
    public void A_node_without_a_port_provides_nothing() =>
        Assert.Throws<InvalidOperationException>(() => new LocalNode(new CurrentSettings(Of()), "h", 0).Provide(Orders));

    [Fact]
    public void Sid_and_token_are_random_by_default()
    {
        var settings = Of(("com.kepler.host.host.token_publish", "true"));
        var (one, two) = (new LocalNode(new CurrentSettings(settings), "h", 1), new LocalNode(new CurrentSettings(settings), "h", 1));

        Assert.NotEqual(one.Id.Sid, two.Id.Sid);
        Assert.NotEqual(one.Provide(Orders).Token, two.Provide(Orders).Token);
        Assert.DoesNotContain(one.Provide(Orders).Token, $"{one.Provide(Orders)}", StringComparison.Ordinal);
    }

    /// <summary>Everyone who reaches the registry can read it there.</summary>
    [Fact]
    public void The_token_is_published_only_if_asked() =>
        Assert.Empty(new LocalNode(new CurrentSettings(Of(("com.kepler.host.host.token", "t"))), "h", 1).Provide(Orders).Token);

    [Fact, Parity("KP-REG-11")]
    public async Task A_profile_can_switch_publishing_and_observing_off()
    {
        var settings = Of(
            ("com.kepler.config.profile.enabled", "true"),
            ("quiet.com.kepler.zookeeper.zkcontext.export", "false"), ("quiet.com.kepler.zookeeper.zkcontext.import", "false"));
        await using var registry = new InMemoryRegistry(new InMemoryRegistry.Store());
        var membership = new Membership(settings, registry);
        var node = new LocalNode(new CurrentSettings(settings), "10.0.0.1", 9876);
        var (quiet, orders) = (new Reports(), new Reports());

        Assert.False(await membership.PublishAsync(node, Orders, "quiet", TestContext.Current.CancellationToken));
        Assert.False(await membership.ObserveAsync(Orders, quiet.Add, "quiet", TestContext.Current.CancellationToken));
        Assert.True(await membership.ObserveAsync(Orders, orders.Add, "orders", TestContext.Current.CancellationToken));

        Assert.Empty(quiet.All);
        Assert.Empty(orders.Last);
        Assert.True(await membership.PublishAsync(node, Orders, "orders", TestContext.Current.CancellationToken));
        Assert.Equal(node.Id, Assert.Single(orders.Last).Id);
        await membership.WithdrawAsync(Orders, TestContext.Current.CancellationToken);
        Assert.Empty(orders.Last);
    }

    [Theory, Parity("KP-REG-08")]
    [InlineData("", "192.168.1.5")]
    [InlineData("pattern=eth1", "10.1.1.1")]
    [InlineData("pattern=eth", null)]
    [InlineData("policy=V6", "fd00::7")]
    [InlineData("pattern=lo", null)]
    [InlineData("pattern=lo check=false", "127.0.0.1")]
    [InlineData("pattern=ppp0", null)]
    [InlineData("pattern=ppp0 check=false", "203.0.113.9")]
    [InlineData("check=false", "203.0.113.9")]
    [InlineData("use_hostname=true", "machine")]
    public void A_node_publishes_an_address_that_others_can_reach_or_none(string configured, string? expected)
    {
        var settings = Of([.. configured.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(entry => entry.Split('='))
            .Select(entry => ($"com.kepler.host.impl.serverhost.{entry[0]}", entry[1]))]);
        (string, IPAddress)[] addresses =
        [
            ("lo", IPAddress.Loopback), ("lo", IPAddress.IPv6Loopback), ("ppp0", IPAddress.Parse("203.0.113.9")), ("eth0", IPAddress.Parse("169.254.1.1")),
            ("eth0", IPAddress.Parse("fe80::1%2")), ("eth0", IPAddress.Parse("fd00::7")), ("eth0", IPAddress.Parse("192.168.1.5")), ("eth1", IPAddress.Parse("10.1.1.1")),
        ];

        if (expected is not null)
        {
            Assert.Equal(expected, AdvertisedAddress.Choose(settings, "machine", addresses));
        }
        else
        {
            Assert.Contains("serverhost.check", Assert.Throws<InvalidOperationException>(() => AdvertisedAddress.Choose(settings, "machine", addresses)).Message, StringComparison.Ordinal);
        }
    }

    [Fact, Parity("KP-REG-08")]
    public void A_machine_named_localhost_is_not_published() =>
        Assert.Throws<InvalidOperationException>(() => AdvertisedAddress.Choose(Of(("com.kepler.host.impl.serverhost.use_hostname", "true")), "localhost", []));

    [Theory]
    [InlineData("policy", "v5")]
    [InlineData("pattern", "[")]
    public void An_unusable_address_setting_is_named(string key, string value) =>
        Assert.EndsWith(key, Assert.Throws<InvalidSettingException>(() => AdvertisedAddress.Choose(Of(($"com.kepler.host.impl.serverhost.{key}", value)), "m", [])).Key, StringComparison.Ordinal);

    private static Settings Of(params (string Key, string Value)[] entries) => new(entries.Select(entry => KeyValuePair.Create(entry.Key, entry.Value)));
}
