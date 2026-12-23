using Kepler.Configuration;
using Kepler.Hosting;
using Kepler.Registry;
using Kepler.ZooKeeper;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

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

    [Fact]
    public async Task ZooKeeper_is_configured_by_Java_settings()
    {
        await using var provider = Services(("com.kepler.zookeeper.zkfactory.host", "zk1:2181")).AddKepler(kepler => kepler.UseZooKeeper()).BuildServiceProvider();
        await using var incomplete = Services().AddKepler(kepler => kepler.UseZooKeeper()).BuildServiceProvider();

        Assert.IsType<ZooKeeperRegistry>(provider.GetRequiredService<IServiceRegistry>());
        Assert.Equal("com.kepler.zookeeper.zkfactory.host", Assert.Throws<InvalidSettingException>(incomplete.GetRequiredService<IServiceRegistry>).Key);
    }

    private static IServiceCollection Services(params (string Key, string Value)[] settings) => new ServiceCollection().AddLogging().AddSingleton<IConfiguration>(
        new ConfigurationBuilder().AddInMemoryCollection(settings.Select(entry => KeyValuePair.Create(entry.Key, (string?)entry.Value))).Build());
}
