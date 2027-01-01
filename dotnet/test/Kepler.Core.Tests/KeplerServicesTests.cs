using System.Collections.Concurrent;
using Kepler.Calls;
using Kepler.Configuration;
using Kepler.Contracts;
using Kepler.Hessian;
using Kepler.Hosting;
using Kepler.Messages;
using Kepler.Registry;
using Kepler.Routing;
using Kepler.Transport;
using Kepler.ZooKeeper;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Kepler.Core.Tests;

public class KeplerServicesTests
{
    [Theory, Parity("KP-EXT-01")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_application_can_replace_an_adapter(bool before)
    {
        await using var own = new InMemoryRegistry(new InMemoryRegistry.Store());
        var services = Services();
        if (before)
        {
            services.AddSingleton<IServiceRegistry>(own);
        }

        services.AddKepler(kepler => kepler.UseZooKeeper("127.0.0.1:1"));
        if (!before)
        {
            services.AddSingleton<IServiceRegistry>(own);
        }

        await using var provider = services.BuildServiceProvider();

        Assert.Same(own, provider.GetRequiredService<IServiceRegistry>());
        Assert.True(await provider.GetRequiredService<Membership>().ObserveAsync(new ServiceKey("a.B", "1"), _ => { }, cancellationToken: TestContext.Current.CancellationToken));
    }

    [Theory, Parity("KP-EXT-01")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_application_can_replace_a_payload_format(bool before)
    {
        var own = new HessianCodec(HessianVersion.Hessian2, new ServiceCatalogue([]).Types);
        var services = Services(("com.kepler.serial.serialid.serial", "hessian2"));
        if (before)
        {
            services.AddSingleton<IPayloadCodec>(own);
        }

        services.AddKepler(_ => { });
        if (!before)
        {
            services.AddSingleton<IPayloadCodec>(own);
        }

        await using var provider = services.BuildServiceProvider();
        var formats = provider.GetRequiredService<PayloadFormats>();

        Assert.Same(own, formats.ForRequests);
        Assert.Same(own, formats.Find(own.SerialId));
        Assert.Equal(0, formats.Find(0).SerialId);
    }

    [Fact]
    public async Task ZooKeeper_is_configured_by_Java_settings()
    {
        await using var provider = Services(("com.kepler.zookeeper.zkfactory.host", "zk1:2181")).AddKepler(kepler => kepler.UseZooKeeper()).BuildServiceProvider();
        await using var incomplete = Services().AddKepler(kepler => kepler.UseZooKeeper()).BuildServiceProvider();

        Assert.IsType<ZooKeeperRegistry>(provider.GetRequiredService<IServiceRegistry>());
        Assert.Equal("com.kepler.zookeeper.zkfactory.host", Assert.Throws<InvalidSettingException>(incomplete.GetRequiredService<IServiceRegistry>).Key);
    }

    [Theory, Parity("KP-EXT-01")]
    [InlineData("default", 0)]
    [InlineData("hessian2", 1)]
    public async Task A_client_works_from_the_container_with_the_configured_format(string serial, int expected)
    {
        await using var node = await NodeAsync(kepler => kepler.AddClient<IOracleService>(), ("com.kepler.serial.serialid.serial", serial));

        Assert.Equal("x", await node.Get<IOracleService>().TextAsync("x", Cancel));

        Assert.Equal(expected, Assert.Single(node.Serials));
    }

    [Fact]
    public async Task Two_parts_of_an_application_can_both_add_Kepler()
    {
        await using var node = await NodeAsync(kepler =>
        {
            kepler.AddClient<IOracleService>();
            kepler.Services.AddKepler(again => again.AddClient<IOracleService>());
        });

        Assert.Equal("x", await node.Get<IOracleService>().TextAsync("x", Cancel));
    }

    [Fact]
    public async Task Two_profiles_for_one_service_are_refused()
    {
        var services = Services().AddKepler(kepler => kepler.AddClient<IOracleService>("one").AddClient<IOracleService>("two"));
        await using var provider = services.BuildServiceProvider();

        Assert.Contains("oracle.OracleService", Assert.Throws<InvalidOperationException>(provider.GetRequiredService<IOracleService>).Message, StringComparison.Ordinal);
    }

    [Fact, Parity("KP-RES-07")]
    public async Task A_profile_sets_the_timeout_of_its_services()
    {
        await using var node = await NodeAsync(kepler => kepler.AddClient<IOracleService>("fast"), (KeplerKeys.ProfilesEnabled.Name, "true"), ("fast.com.kepler.ack.impl.ackfuture.timeout", "100"));

        // Fails here if the default of a minute applies
        var failure = await Assert.ThrowsAsync<KeplerException>(() => node.Get<IOracleService>().TextAsync(Node.NoReply, Cancel).WaitAsync(TimeSpan.FromSeconds(10), Cancel));

        Assert.Equal(FailureCode.DeadlineExceeded, failure.Code);
    }

    [Fact]
    public async Task A_service_whose_import_is_off_says_so()
    {
        await using var node = await NodeAsync(kepler => kepler.AddClient<IOracleService>(), (KeplerKeys.Import.Name, "false"));

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => node.Get<IOracleService>().TextAsync("x", Cancel));

        Assert.Contains(KeplerKeys.Import.Name, failure.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("com.kepler.serial.serialid.serial", "json")]
    [InlineData("com.kepler.connection.codec.codecheader.max_frame", "0")]
    [InlineData("com.kepler.connection.impl.defaultconnect.timeout", "-1")]
    [InlineData("com.kepler.connection.impl.defaultconnects.delay", "0")]
    [InlineData("com.kepler.ack.impl.ackfuture.timeout", "abc")]
    [InlineData("com.kepler.invoker.impl.actualinvoker.timeout", "abc")]
    [InlineData("com.kepler.invoker.impl.actualinvoker.interval", "0")]
    [InlineData("com.kepler.host.impl.defaulthostcontext.routing", "random")]
    [InlineData("com.kepler.ack.impl.acktimeoutimpl.demotion", "0")]
    [InlineData("com.kepler.invoker.impl.maininvoker.threshold", "0")]
    [InlineData("com.kepler.service.blocker.hostblocker.blocked_ip", "10.0.0.1")]
    [InlineData("com.kepler.service.blocker.hostblocker.blocked_ip", "[10.0.0.1],[10.0.0.2]")]
    [InlineData("com.kepler.service.blocker.hostblocker.blocked_ip", "[]")]
    public async Task A_setting_that_cannot_work_is_named_when_the_node_starts(string key, string value)
    {
        var failure = await Assert.ThrowsAsync<InvalidSettingException>(async () => await (await NodeAsync(kepler => kepler.AddClient<IOracleService>(), realNetwork: true, (key, value), (KeplerKeys.ClientLimitEnabled.Name, "true"))).DisposeAsync());

        Assert.Equal(key, failure.Key);
    }

    [Fact, Parity("KP-REG-14")]
    public async Task Hosts_are_blocked_by_Javas_setting()
    {
        await using var node = await NodeAsync(kepler => kepler.AddClient<IOracleService>(), (KeplerKeys.BlockedHosts.Name, "[10.0.0.1][h1]"));

        Assert.Equal(["10.0.0.1", "h1"], node.Get<ConnectionSettings>().Blocked.Order());
        Assert.Equal([(Oracle, 0, 0)], node.Get<InstanceTable>().Known);
    }

    /// <summary>A node that only calls others needs no address, so it starts without one.</summary>
    [Theory, Parity("KP-REG-15")]
    [InlineData("true", "V4", true)]
    [InlineData("false", "V4", false)]
    [InlineData("true", "V5", false)]
    public async Task A_client_knows_its_own_address(string isOn, string policy, bool isKnown)
    {
        await using var node = await NodeAsync(
            kepler => kepler.AddClient<IOracleService>(),
            (KeplerKeys.TryLocalhost.Name, isOn), (KeplerKeys.AddressPolicy.Name, policy), (KeplerKeys.AddressCheck.Name, "false"), (KeplerKeys.AddressPattern.Name, "lo.*"));

        Assert.Equal(isKnown, node.Get<ConnectionSettings>().OwnHost is not null);
    }

    /// <summary>It knows none if no address can be published.</summary>
    [Fact, Parity("KP-REG-15")]
    public async Task A_client_without_an_address_starts()
    {
        await using var node = await NodeAsync(kepler => kepler.AddClient<IOracleService>(), (KeplerKeys.AddressPattern.Name, "none"));

        Assert.Null(node.Get<ConnectionSettings>().OwnHost);
    }

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static Task<Node> NodeAsync(Action<KeplerBuilder> configure, params (string Key, string Value)[] settings) => NodeAsync(configure, realNetwork: false, settings);

    /// <summary>A node with one provider within the process, which echoes the first argument.</summary>
    private static async Task<Node> NodeAsync(Action<KeplerBuilder> configure, bool realNetwork, params (string Key, string Value)[] settings)
    {
        var network = new FakeNetwork();
        var registry = new InMemoryRegistry(new InMemoryRegistry.Store());
        var services = Services(settings).AddSingleton<IServiceRegistry>(registry);
        if (!realNetwork)
        {
            services.AddSingleton<IChannelFactory>(network);
        }

        var node = new Node(services.AddKepler(configure).BuildServiceProvider());
        await registry.PublishAsync(new Instance(Oracle, new InstanceId("h1", 9876, "1", "h1")) { Weight = 1 }, Cancel);
        network.Listen("h1", node.Provider());
        await node.StartAsync();
        return node;
    }

    private static readonly ServiceKey Oracle = new("oracle.OracleService", "1.2.3", "cat");

    private sealed class Node(ServiceProvider services) : IAsyncDisposable
    {
        public const string NoReply = "no reply";

        public ConcurrentQueue<int> Serials { get; } = new();

        public T Get<T>() where T : notnull => services.GetRequiredService<T>();

        public Task StartAsync() => Task.WhenAll(services.GetServices<IHostedService>().Select(service => service.StartAsync(Cancel)));

        public ValueTask DisposeAsync() => services.DisposeAsync();

        public FakeProvider Provider()
        {
            var types = Get<ServiceCatalogue>().Types;
            var text = types.Shape(typeof(string));
            return new FakeProvider(serial => new HessianCodec((HessianVersion)serial, types), (codec, _, payload) =>
            {
                Serials.Enqueue(codec.SerialId);
                var value = codec.ReadArguments(payload, [text])[0];
                return Task.FromResult(value is NoReply ? null : FakeReply.Result(text, value));
            });
        }
    }

    private static IServiceCollection Services(params (string Key, string Value)[] settings) => new ServiceCollection().AddLogging().AddSingleton<IConfiguration>(
        new ConfigurationBuilder().AddInMemoryCollection(settings.Select(entry => KeyValuePair.Create(entry.Key, (string?)entry.Value))).Build());
}
