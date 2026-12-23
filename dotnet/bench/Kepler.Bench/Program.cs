using System.Diagnostics;
using System.Globalization;
using System.Runtime;
using System.Runtime.InteropServices;
using Kepler.Hosting;
using Kepler.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

// The .NET side of ../../oracle/baseline.sh. Does what Bench.java does.
//   provider <zookeeper> <port>
//   bench <zookeeper> <callers> <warm-up seconds> <measured seconds>
var isProvider = args[0] == "provider";
var settings = new Dictionary<string, string?>
{
    ["com.kepler.zookeeper.zkcontext.root"] = "/net",
    ["com.kepler.zookeeper.zkfactory.open_acl"] = "true",
    ["com.kepler.connection.impl.defaultserver.binding"] = "127.0.0.1",
    ["com.kepler.host.impl.serverhost.check"] = "false",
    ["com.kepler.host.impl.serverhost.pattern"] = "lo",
    ["com.kepler.host.impl.serverhost.port"] = isProvider ? args[2] : "0",
};
await using var services = new ServiceCollection().AddLogging()
    .AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection(settings).Build())
    .AddKepler(kepler => _ = isProvider
        ? kepler.UseZooKeeper(args[1]).Serve<IOracleService, OracleService>()
        : kepler.UseZooKeeper(args[1]).AddClient<IOracleService>())
    .BuildServiceProvider();
var node = (IHostedLifecycleService)services.GetRequiredService<IHostedService>();
await node.StartAsync(default);
await node.StartedAsync(default);
if (isProvider)
{
    Console.WriteLine("READY");
    // The script ends it
    await Task.Delay(Timeout.Infinite);
}

Console.WriteLine($"CLR {RuntimeInformation.FrameworkDescription} server_gc={GCSettings.IsServerGC}");
var service = services.GetRequiredService<IOracleService>();
var callers = Number(args[2]);
await PhaseAsync(Number(args[3]));
var all = await PhaseAsync(Number(args[4]));
Console.WriteLine($"BENCH callers={callers} calls={all.Length} per_second={all.Length / Number(args[4])} p50_us={Microseconds(all[all.Length / 2])} p99_us={Microseconds(all[(int)(all.Length * 0.99)])}");

// Sorted
async Task<long[]> PhaseAsync(int seconds)
{
    var end = Stopwatch.GetTimestamp() + (seconds * Stopwatch.Frequency);
    var samples = await Task.WhenAll(Enumerable.Range(0, callers).Select(_ => Task.Run(async () =>
    {
        var mine = new List<long>(1 << 16);
        var order = Order.Sample();
        string[] tags = ["x", "y"];
        for (var start = Stopwatch.GetTimestamp(); start < end; start = Stopwatch.GetTimestamp())
        {
            await service.OrderAsync(order, tags);
            mine.Add(Stopwatch.GetTimestamp() - start);
        }

        return mine;
    })));
    long[] sorted = [.. samples.SelectMany(each => each)];
    Array.Sort(sorted);
    return sorted;
}

static int Number(string text) => int.Parse(text, CultureInfo.InvariantCulture);

static long Microseconds(long ticks) => ticks * 1_000_000 / Stopwatch.Frequency;
