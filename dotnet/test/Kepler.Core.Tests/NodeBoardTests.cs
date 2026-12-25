using System.Runtime.InteropServices;
using Kepler.Configuration;
using Kepler.Contracts;
using Kepler.Hosting;
using Kepler.Registry;
using Kepler.Transport;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Kepler.Core.Tests;

/// <summary>What a node shows of itself, on a registry within the process.</summary>
public sealed class NodeBoardTests
{
    private readonly InMemoryRegistry.Store _store = new();
    private readonly MemoryTransport _transport = new();

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [KeplerService("a.Clock", Version = "1")]
    public interface IClock
    {
        Task<string> ReadAsync();
    }

    private sealed class Clock : IClock
    {
        public Task<string> ReadAsync() => Task.FromResult("noon");
    }

    [Fact, Parity("KP-OBS-05")]
    public async Task A_provider_shows_the_instance_that_it_has_published()
    {
        IReadOnlyList<Instance> instances = [];
        await new InMemoryRegistry(_store).ObserveAsync(new ServiceKey("a.Clock", "1"), found => instances = found, Cancel);
        await using var node = await StartAsync(kepler => kepler.Serve<IClock, Clock>(), null, ("com.kepler.host.host.name", "shop"), ("com.kepler.host.host.group", "team"), ("com.kepler.host.host.token", "s3cret"));

        var (_, status, settings) = Assert.Single(_store.Entries).Value;

        var id = Assert.Single(instances).Id;
        Assert.Equal((id.Sid, id.ProcessId, id.Host, id.Port, "shop", "team"), (status.Sid, status.ProcessId, status.Host, status.Port, status.Application, status.Group));
        Assert.Equal("shop", settings["com.kepler.host.host.name"]);
        Assert.DoesNotContain("s3cret", settings.Values);
    }

    /// <summary>Java shows the command line as well, and with it every secret that it contains.</summary>
    [Fact, Parity("KP-OBS-05", "KP-SEC-04")]
    public async Task The_status_tells_what_the_node_runs_on_and_nothing_else()
    {
        await using var node = await StartAsync(kepler => kepler.Serve<IClock, Clock>());

        var facts = Assert.Single(_store.Entries).Value.Status.Facts;

        Assert.Equal(
            ["app_uptime", "env_name", "env_vm_name", "env_vm_version", "system_arch", "system_name", "system_processors", "system_version"],
            facts.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(Environment.ProcessorCount, facts["system_processors"]);
        Assert.Equal(".NET", facts["env_vm_name"]);
        Assert.Equal(RuntimeInformation.OSArchitecture.ToString(), $"{facts["system_arch"]}", ignoreCase: true);
        Assert.InRange((long)facts["app_uptime"], 1, 3_600_000);
    }

    /// <summary>Nothing else says that a consumer exists.</summary>
    [Fact, Parity("KP-OBS-05")]
    public async Task A_node_that_only_calls_others_shows_itself_too()
    {
        await using var node = await StartAsync(kepler => kepler.AddClient<IClock>(), null, ("com.kepler.host.impl.serverhost.sid", "caller"));

        var (sid, (_, status, _)) = Assert.Single(_store.Entries);

        Assert.Equal(("caller", "caller", 0), (sid, status.Sid, status.Port));
        Assert.All([status.Host, status.ProcessId, status.Group, status.Application], Assert.NotEmpty);
    }

    /// <summary>It needs no address that others can reach, so it starts without one.</summary>
    [Fact, Parity("KP-OBS-05")]
    public async Task A_node_that_only_calls_others_needs_no_address()
    {
        await using var node = await StartAsync(kepler => kepler.AddClient<IClock>(), null, ("com.kepler.host.impl.serverhost.pattern", "none"));

        Assert.Equal(Environment.MachineName, Assert.Single(_store.Entries).Value.Status.Host);
    }

    [Fact, Parity("KP-OBS-05")]
    public async Task A_node_without_services_shows_nothing()
    {
        await using var node = await StartAsync(_ => { });

        Assert.Empty(_store.Entries);
    }

    /// <summary>Nobody needs the board to call a service.</summary>
    [Fact, Parity("KP-OBS-05")]
    public async Task A_board_that_fails_keeps_no_node_from_working()
    {
        await using var provider = await StartAsync(kepler => kepler.Serve<IClock, Clock>(), new Broken());
        await using var consumer = await StartAsync(kepler => kepler.AddClient<IClock>(), new Broken());

        Assert.Equal("noon", await consumer.GetRequiredService<IClock>().ReadAsync().WaitAsync(TimeSpan.FromSeconds(10), Cancel));
    }

    [Fact, Parity("KP-OBS-05")]
    public async Task A_node_that_ends_takes_its_entry_with_it()
    {
        await using (await StartAsync(kepler => kepler.Serve<IClock, Clock>()))
        {
            Assert.Single(_store.Entries);
        }

        Assert.Empty(_store.Entries);
    }

    [Fact]
    public async Task A_registry_that_the_application_has_lent_outlives_the_node()
    {
        await using var registry = new InMemoryRegistry(_store);
        await using (var node = new ServiceCollection().AddLogging().AddSingleton<IServiceRegistry>(registry).AddSingleton<IConfiguration>(new ConfigurationBuilder().Build()).AddKepler(_ => { }).BuildServiceProvider())
        {
            node.GetRequiredService<INodeBoard>().Show(new NodeStatus("s", "1", "h", 0, "g", "a", new Dictionary<string, object>()), new Dictionary<string, string>(), pushed => pushed);
        }

        Assert.Single(_store.Entries);
    }

    private async Task<ServiceProvider> StartAsync(Action<KeplerBuilder> configure, INodeBoard? board = null, params (string Key, string Value)[] settings)
    {
        var services = new ServiceCollection().AddLogging().AddSingleton<IServiceRegistry>(new InMemoryRegistry(_store)).AddSingleton<IChannelFactory>(_transport).AddSingleton<IChannelListenerFactory>(_transport)
            .AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection(
                settings.Prepend((KeplerKeys.AddressCheck.Name, "false")).Select(entry => KeyValuePair.Create(entry.Item1, (string?)entry.Item2))).Build());
        if (board is not null)
        {
            services.AddSingleton(board);
        }

        // A registry that the container has not created is not disposed by it
        var node = services.AddSingleton<Leaving>().AddKepler(configure).BuildServiceProvider();
        node.GetRequiredService<Leaving>();
        var host = Assert.IsAssignableFrom<IHostedLifecycleService>(Assert.Single(node.GetServices<IHostedService>()));
        await host.StartingAsync(Cancel);
        await host.StartAsync(Cancel);
        await host.StartedAsync(Cancel);
        return node;
    }

    private sealed class Leaving(IServiceRegistry registry) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => registry.DisposeAsync();
    }

    private sealed class Broken : INodeBoard
    {
        public void Show(NodeStatus status, IReadOnlyDictionary<string, string> settings, Func<IReadOnlyDictionary<string, string>, IReadOnlyDictionary<string, string>> onPush) => throw new InvalidOperationException("no board");
    }
}
