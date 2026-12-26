using System.Collections.Concurrent;
using System.Diagnostics;
using Kepler.Calls;
using Kepler.Hosting;
using Kepler.Registry;
using Kepler.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Kepler.Interop.Tests;

/// <summary>S5b-1 with real processes: one of two Java providers stops working, but its connections stay.</summary>
public sealed class BreakerTests(Oracle oracle)
{
    private const int Limit = 3;
    private const string Sid = "com.kepler.host.impl.serverhost.sid";

    private readonly string _root = $"/breaker{Guid.NewGuid():N}";

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact, Parity("KP-RES-09")]
    public async Task A_provider_that_hangs_gets_only_trials_until_it_goes_on()
    {
        // Not at once: of two Java nodes that create the same path together, one can fail to start
        await using var first = await oracle.ProviderAsync(_root, (Sid, "one"));
        await using var second = await oracle.ProviderAsync(_root, (Sid, "two"));
        var watch = new Watch();
        await using var node = await Node.StartAsync(
            oracle,
            _root,
            kepler =>
            {
                kepler.Services.AddSingleton<IConnectionObserver>(watch);
                kepler.AddClient<IOracleService>();
            },
            ("com.kepler.host.impl.defaulthostcontext.routing", "roundrobin"),
            ("com.kepler.ack.impl.acktimeoutimpl.demotion", $"{Limit}"),
            ("com.kepler.ack.impl.ackfuture.timeout", "500"),
            ("com.kepler.connection.impl.defaultconnects.delay", "1000"));
        var service = node.Get<IOracleService>();
        foreach (var sid in (string[])["one", "two"])
        {
            // Waits until it is connected
            using var context = new CallContext { Instance = sid, Timeout = TimeSpan.FromSeconds(10) }.Use();
            Assert.Equal("x", await service.TextAsync("x", Cancel));
        }

        await second.SignalAsync("STOP");
        var failures = 0;
        await UntilAsync(() => !watch.Events.IsEmpty, CallAsync);
        Assert.Equal(Limit, failures);
        var successes = 0;
        for (var started = Stopwatch.StartNew(); started.Elapsed < TimeSpan.FromSeconds(2); successes++)
        {
            await CallAsync();
        }

        // Each trial takes 500 ms, after pauses of at least 500 and 1000
        Assert.InRange(failures - Limit, 1, 2);
        Assert.InRange(successes, 20, int.MaxValue);
        await second.SignalAsync("CONT");
        await UntilAsync(() => watch.Events.Count == 2, CallAsync);

        Assert.Equal(["suspended", "resumed"], watch.Events);
        failures = 0;
        for (var call = 0; call < 20; call++)
        {
            await CallAsync();
        }

        Assert.Equal(0, failures);

        async Task CallAsync()
        {
            try
            {
                Assert.Equal("x", await service.TextAsync("x", Cancel));
            }
            catch (KeplerException failure) when (failure.Code == FailureCode.DeadlineExceeded)
            {
                failures++;
            }
        }
    }

    private static async Task UntilAsync(Func<bool> condition, Func<Task> step)
    {
        for (var started = Stopwatch.StartNew(); !condition();)
        {
            Assert.InRange(started.Elapsed.TotalSeconds, 0, 30);
            await step();
        }
    }

    private sealed class Watch : IConnectionObserver
    {
        public ConcurrentQueue<string> Events { get; } = new();

        public void Connected(InstanceId instance)
        {
        }

        public void Lost(InstanceId instance, Exception failure)
        {
        }

        public void Suspended(ServiceKey service, InstanceId instance) => Events.Enqueue("suspended");

        public void Resumed(ServiceKey service, InstanceId instance) => Events.Enqueue("resumed");
    }
}
