using Kepler.Configuration;
using Kepler.Messages;
using Kepler.Registry;
using Kepler.ZooKeeper;

namespace Kepler.Contract.Tests;

public sealed class InMemoryRegistryTests : ServiceRegistryContract
{
    private readonly InMemoryRegistry.Store _store = new();

    protected override IServiceRegistry Join() => new InMemoryRegistry(_store);

    protected override Task<(object Owner, byte[] Status)?> EntriesAsync(string sid) =>
        Task.FromResult<(object, byte[])?>(_store.Entries.TryGetValue(sid, out var entry) ? (entry.Owner, BoardEntry.Write(entry.Status)) : null);
}

public class InstanceNodeTests
{
    private static readonly ServiceKey Service = new("a.B", "1", "c");
    private static readonly Instance Example = new(Service, new InstanceId("10.0.0.1", 9876, "42", "s"))
    {
        Tag = "t", Weight = 3, Location = "l", Token = "k", Application = "n", Group = "g",
    };

    [Fact, Parity("KP-REG-02")]
    public void Reads_the_node_of_a_live_Java_provider()
    {
        var line = File.ReadLines(Repository.PathOf("docs", "dotnet-port", "golden-vectors.txt")).Single(line => line.StartsWith("ZK-INSTANCE\t", StringComparison.Ordinal));

        var instance = InstanceNode.Read(Convert.FromHexString(line.Split('\t')[2]), new ServiceKey("oracle.EchoService", "1.2.3", "cat"));

        Assert.Equal((5, "", "unknow"), (instance.Weight, instance.Tag, instance.Application));
        Assert.InRange(instance.Id.Port, 1, 65535);
        Assert.All([instance.Id.Host, instance.Id.ProcessId, instance.Id.Sid, instance.Token], Assert.NotEmpty);
    }

    [Fact, Parity("KP-REG-01")]
    public void An_instance_survives() => Assert.Equal(Example, InstanceNode.Read(InstanceNode.Write(Example), Service));

    /// <summary>A wrong node could otherwise receive the calls of another service, or stop its reader.</summary>
    [Fact, Parity("KP-REG-03")]
    public void A_node_that_is_not_a_usable_instance_is_refused()
    {
        byte[][] wrong =
        [
            [], [0], "not hessian"u8.ToArray(), "S\0\u0002hi"u8.ToArray(), "Mt\0\0z"u8.ToArray(),
            InstanceNode.Write(Example)[..^1],
            InstanceNode.Write(Example with { Service = new("a.C", "1", "c") }),
            InstanceNode.Write(Example with { Service = new("a.B", "1") }),
            InstanceNode.Write(Example with { Id = Example.Id with { Host = "" } }),
            InstanceNode.Write(Example with { Id = Example.Id with { Port = 0 } }),
            InstanceNode.Write(Example with { Id = Example.Id with { Port = 65536 } }),
            InstanceNode.Write(Example with { Id = Example.Id with { ProcessId = null! } }),
            InstanceNode.Write(Example with { Id = Example.Id with { Sid = null! } }),
        ];

        Assert.All(wrong, node => Assert.Throws<PayloadException>(() => InstanceNode.Read(node, Service)));
    }

    [Theory, Parity("KP-REG-10")]
    [InlineData("zkcontext.status", "")]
    [InlineData("zkcontext.status", "/s/")]
    [InlineData("zkcontext.config", "")]
    [InlineData("zkcontext.config", "_status")]
    [InlineData("zkfactory.host", "")]
    [InlineData("zkfactory.host", "zk:21x1")]
    [InlineData("zkfactory.host", "zk:0")]
    [InlineData("zkfactory.host", "zk:2181,,other")]
    [InlineData("zkfactory.host", "zk:2181/chroot/")]
    [InlineData("zkfactory.auth", "password-only")]
    [InlineData("zkfactory.restrict_parents", "true", "zkfactory.auth")]
    [InlineData("zkfactory.timeout_session", "0")]
    [InlineData("zkcontext.refresh", "-1")]
    [InlineData("zkcontext.root", "kepler")]
    [InlineData("zkcontext.root", "/kepler/")]
    public void An_unusable_setting_is_named_without_its_value(string key, string value, string? named = null)
    {
        var settings = new Settings([new("com.kepler.zookeeper.zkfactory.host", "zk:2181"), new($"com.kepler.zookeeper.{key}", value)]);

        var refused = Assert.Throws<InvalidSettingException>(() => ZooKeeperOptions.From(settings));

        Assert.Equal($"com.kepler.zookeeper.{named ?? key}", refused.Key);
        Assert.DoesNotContain("password-only", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_credential_is_not_printed() => Assert.DoesNotContain(
        "hunter2",
        $"{ZooKeeperOptions.From(new Settings([new("com.kepler.zookeeper.zkfactory.host", "zk:2181"), new("com.kepler.zookeeper.zkfactory.auth", "me:hunter2")]))}",
        StringComparison.Ordinal);
}
