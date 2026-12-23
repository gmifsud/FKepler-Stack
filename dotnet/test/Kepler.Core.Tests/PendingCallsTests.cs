using Kepler.Calls;
using Kepler.Transport;

namespace Kepler.Core.Tests;

public class PendingCallsTests
{
    private static readonly Frame Reply = new(1, new byte[] { 42 });

    [Fact, Parity("KP-WIRE-14")]
    public async Task A_reply_reaches_its_own_waiter_once()
    {
        var calls = new PendingCalls();
        using var first = calls.Register();
        using var second = calls.Register();

        Assert.True(calls.Complete(second.Correlation.Span, Reply));
        Assert.False(calls.Complete(second.Correlation.Span, new Frame(2, default)));

        Assert.Equal(Reply, await second.Reply);
        Assert.False(first.Reply.IsCompleted);
        Assert.Equal(1, calls.Count);
    }

    [Theory, Parity("KP-WIRE-14")]
    [InlineData(new byte[0])]
    [InlineData(new byte[] { 0, 0, 1 })]
    [InlineData(new byte[] { 0, 0, 0, 1, 0 })]
    [InlineData(new byte[] { 0, 0, 0, 99 })]
    public void A_correlation_that_was_never_sent_changes_nothing(byte[] correlation)
    {
        var calls = new PendingCalls();
        using var waiter = calls.Register();

        Assert.False(calls.Complete(correlation, Reply));

        Assert.False(waiter.Reply.IsCompleted);
    }

    /// <summary>A call can choose a connection just before it ends. It would wait for its whole deadline.</summary>
    [Fact, Parity("KP-RES-12")]
    public async Task A_connection_that_has_ended_or_is_ending_takes_no_calls()
    {
        var (closed, draining) = (new PendingCalls(), new PendingCalls());
        closed.Close(new ConnectionClosedException("gone"));
        await draining.DrainAsync();

        Assert.Throws<ConnectionClosedException>(closed.Register);
        Assert.Throws<ConnectionClosedException>(draining.Register);
        Assert.Equal((0, 0), (closed.Count, draining.Count));
    }

    [Fact]
    public async Task Draining_ends_with_the_last_call_however_that_ends()
    {
        var calls = new PendingCalls();
        var (replied, abandoned) = (calls.Register(), calls.Register());
        var drained = calls.DrainAsync();

        calls.Complete(replied.Correlation.Span, Reply);
        Assert.False(drained.IsCompleted);
        abandoned.Dispose();

        await drained.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
    }

    /// <summary>No interleaving may leave a waiter that nothing will ever complete.</summary>
    [Fact, Parity("KP-RES-12")]
    public async Task Closing_during_registration_loses_no_call()
    {
        for (var round = 0; round < 2000; round++)
        {
            var calls = new PendingCalls();
            using var start = new Barrier(2);
            var registering = Task.Run(() =>
            {
                start.SignalAndWait();
                try
                {
                    return calls.Register();
                }
                catch (ConnectionClosedException)
                {
                    return null;
                }
            });
            start.SignalAndWait(TestContext.Current.CancellationToken);
            calls.Close(new ConnectionClosedException("gone"));

            if (await registering is { } waiter)
            {
                await Assert.ThrowsAsync<KeplerException>(() => waiter.Reply.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
            }
        }
    }
}
