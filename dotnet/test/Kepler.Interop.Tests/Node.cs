using Kepler.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Kepler.Interop.Tests;

/// <summary>A .NET node, as an application would build it.</summary>
internal sealed class Node : IAsyncDisposable
{
    private readonly ServiceProvider _services;

    private Node(ServiceProvider services) => _services = services;

    private IHostedLifecycleService Service => (IHostedLifecycleService)_services.GetRequiredService<IHostedService>();

    public static async Task<Node> StartAsync(Oracle oracle, string root, Action<KeplerBuilder> register, params (string Key, string Value)[] settings)
    {
        (string, string)[] all =
        [
            ("com.kepler.zookeeper.zkcontext.root", root),
            ("com.kepler.zookeeper.zkfactory.open_acl", "true"),
            // The tests must also run where loopback is the only network
            ("com.kepler.host.impl.serverhost.check", "false"),
            ("com.kepler.host.impl.serverhost.pattern", "lo.*"),
            ("com.kepler.connection.impl.defaultserver.binding", "127.0.0.1"),
            ("com.kepler.host.impl.serverhost.port", "0"),
            .. settings,
        ];
        var node = new Node(new ServiceCollection().AddLogging()
            .AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection(all.Reverse().DistinctBy(entry => entry.Item1).Select(entry => KeyValuePair.Create(entry.Item1, (string?)entry.Item2))).Build())
            .AddKepler(kepler => register(kepler.UseZooKeeper(oracle.ZooKeeper)))
            .BuildServiceProvider());
        await node.Service.StartingAsync(TestContext.Current.CancellationToken);
        await node.Service.StartAsync(TestContext.Current.CancellationToken);
        await node.Service.StartedAsync(TestContext.Current.CancellationToken);
        return node;
    }

    public T Get<T>() where T : notnull => _services.GetRequiredService<T>();

    /// <summary>In the order of the .NET host.</summary>
    public async Task StopAsync()
    {
        await Service.StoppingAsync(CancellationToken.None);
        await Service.StopAsync(CancellationToken.None);
        await DisposeAsync();
    }

    public ValueTask DisposeAsync() => _services.DisposeAsync();
}
