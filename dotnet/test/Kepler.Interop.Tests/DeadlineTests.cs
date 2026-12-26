using System.Diagnostics;
using Kepler.Calls;
using Kepler.Hosting;
using Microsoft.Extensions.DependencyInjection;

namespace Kepler.Interop.Tests;

/// <summary>Time budgets over real connections, and through a Java node that passes on what it does not know.</summary>
public sealed class DeadlineTests(Oracle oracle)
{
    private readonly string _root = $"/deadline{Guid.NewGuid():N}";
    private readonly Watch _watch = new();

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    /// <summary>S5a-1: the operation two hops away is cancelled, although nobody passes a token on.</summary>
    [Fact, Parity("KP-RES-08")]
    public async Task The_time_of_the_first_caller_ends_the_last_operation()
    {
        await using var last = await NodeAsync(kepler => kepler.Serve<ILastHop, Slow>());
        await using var first = await NodeAsync(kepler => kepler.Serve<IFirstHop, Middle>().AddClient<ILastHop>());
        await using var client = await NodeAsync(kepler => kepler.AddClient<IFirstHop>());

        using var context = new CallContext { Timeout = TimeSpan.FromMilliseconds(1500) }.Use();
        var failure = await Assert.ThrowsAsync<KeplerException>(() => client.Get<IFirstHop>().PassAsync(""));

        Assert.Equal(FailureCode.DeadlineExceeded, failure.Code);
        Assert.InRange(await _watch.Cancelled.Task.WaitAsync(TimeSpan.FromSeconds(10), Cancel), TimeSpan.FromMilliseconds(500), TimeSpan.FromMilliseconds(2500));
    }

    /// <summary>S5a-2: Java gives its own call 60 s, so the budget that it received says nothing about that.</summary>
    /// <param name="sid">Of the last node. With the sid of the Java node it takes the budget for its own, which shows that it has arrived.</param>
    [Theory, Parity("KP-RES-08")]
    [InlineData("net", false)]
    [InlineData("java", true)]
    public async Task A_budget_that_Java_has_passed_on_is_for_another_node(string sid, bool isTaken)
    {
        await using var last = await NodeAsync(kepler => kepler.Serve<ILastHop, Slow>(), ("com.kepler.host.impl.serverhost.sid", sid));
        await using var first = await oracle.ServerAsync(_root, [("com.kepler.header.headers.enabled", "true"), ("com.kepler.host.impl.serverhost.sid", "java")], "hop", "first");
        await using var client = await NodeAsync(kepler => kepler.AddClient<IFirstHop>());
        // Java needs a moment to find the last node
        for (var started = Stopwatch.StartNew(); !_watch.Started.Task.IsCompleted;)
        {
            Assert.InRange(started.Elapsed.TotalSeconds, 0, 30);
            using var context = new CallContext { Timeout = TimeSpan.FromMilliseconds(500) }.Use();
            await Assert.ThrowsAsync<KeplerException>(() => client.Get<IFirstHop>().PassAsync(""));
        }

        await Task.WhenAny(_watch.Cancelled.Task, Task.Delay(1500, Cancel));
        Assert.Equal(isTaken, _watch.Cancelled.Task.IsCompleted);
    }

    private Task<Node> NodeAsync(Action<KeplerBuilder> register, params (string Key, string Value)[] settings) => Node.StartAsync(
        oracle,
        _root,
        kepler =>
        {
            kepler.Services.AddSingleton(_watch);
            register(kepler);
        },
        settings);

    private sealed class Watch
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>How long the last operation has worked until then.</summary>
        public TaskCompletionSource<TimeSpan> Cancelled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed class Middle(ILastHop next) : IFirstHop
    {
        // The deadline must reach the others without a token
        public Task<string> PassAsync(string seen) => next.PassAsync(seen, CancellationToken.None);
    }

    private sealed class Slow(Watch watch) : ILastHop
    {
        public async Task<string> PassAsync(string seen, CancellationToken cancellationToken)
        {
            var started = Stopwatch.StartNew();
            watch.Started.TrySetResult();
            await Task.Delay(Timeout.Infinite, cancellationToken).ContinueWith(_ => { }, TaskScheduler.Default);
            watch.Cancelled.TrySetResult(started.Elapsed);
            return seen;
        }
    }
}
