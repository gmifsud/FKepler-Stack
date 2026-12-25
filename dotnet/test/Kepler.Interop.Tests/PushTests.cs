using System.Diagnostics;
using Kepler.Configuration;

namespace Kepler.Interop.Tests;

/// <summary>Settings that somebody changes while complete nodes run: the exit tests of slice S6b.</summary>
public sealed class PushTests(Oracle oracle)
{
    private const string Credential = "dotnet:secret";
    private const string Priority = "com.kepler.host.host.priority";

    private readonly string _root = $"/push{Guid.NewGuid():N}";

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    /// <summary>Counts what each provider gets.</summary>
    /// <typeparam name="T">Which provider it is.</typeparam>
    private sealed class Counted<T> : OracleService
    {
#pragma warning disable CA1000 // One for each provider, which is the purpose
        public static int Calls;
#pragma warning restore CA1000

        public override Task<string?> TextAsync(string? value, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref Calls);
            return base.TextAsync(value, cancellationToken);
        }
    }

    [Fact, Parity("KP-CFG-04")]
    public async Task A_Java_tool_that_writes_everything_back_changes_the_line_that_it_has_changed()
    {
        await using var node = await Node.StartAsync(oracle, _root, kepler => kepler.AddClient<IOracleService>(),
            ("com.kepler.zookeeper.zkfactory.auth", Credential), ("com.kepler.host.impl.serverhost.sid", "one"), ("com.kepler.host.host.name", "shop é"), ("com.kepler.host.host.token", "s3cret"));
        var settings = node.Get<CurrentSettings>();
        var before = settings.Now.Shown().ToDictionary();

        await oracle.PushAsync(_root, "one", Credential, "com.kepler.ack.impl.ackfuture.timeout", "1234");

        await UntilAsync(() => settings.Now.Get(KeplerKeys.CallTimeout) == 1234);
        before["com.kepler.ack.impl.ackfuture.timeout"] = "1234";
        Assert.Equal(before.OrderBy(entry => entry.Key, StringComparer.Ordinal), settings.Now.Shown().OrderBy(entry => entry.Key, StringComparer.Ordinal));
        Assert.Equal("s3cret", settings.Now.Get(KeplerKeys.HostToken));
        Assert.Contains("CONFIG com.kepler.ack.impl.ackfuture.timeout=1234", await oracle.EntriesAsync(_root, "one"));
    }

    [Fact, Parity("KP-CFG-04")]
    public async Task A_Java_client_leaves_a_provider_whose_priority_becomes_zero()
    {
        await using var one = await ProviderAsync<Counted<int>>("one");
        await using var two = await ProviderAsync<Counted<long>>("two");
        await using var client = oracle.StartClient(_root, [], "load", "2", "20");
        await client.LineAsync("READY", TimeSpan.FromSeconds(60));
        await UntilAsync(() => Counted<int>.Calls > 100 && Counted<long>.Calls > 100);

        await oracle.PushAsync(_root, "one", Credential, Priority, "0");

        await UntilAsync(() => one.Get<CurrentSettings>().Now.Get(KeplerKeys.HostPriority) == 0);
        for (var (attempt, stopped) = (0, false); !stopped; attempt++)
        {
            Assert.InRange(attempt, 0, 10);
            var (first, second) = (Counted<int>.Calls, Counted<long>.Calls);
            await Task.Delay(1000, Cancel);
            stopped = first == Counted<int>.Calls && Counted<long>.Calls - second > 100;
        }
    }

    private Task<Node> ProviderAsync<T>(string sid) where T : OracleService => Node.StartAsync(oracle, _root, kepler => kepler.Serve<IOracleService, T>(),
        ("com.kepler.zookeeper.zkfactory.auth", Credential), ("com.kepler.host.impl.serverhost.sid", sid));

    private static async Task UntilAsync(Func<bool> condition)
    {
        for (var started = Stopwatch.StartNew(); !condition();)
        {
            Assert.InRange(started.Elapsed.TotalSeconds, 0, 20);
            await Task.Delay(20, Cancel);
        }
    }
}
