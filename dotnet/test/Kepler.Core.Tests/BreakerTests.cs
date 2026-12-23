using Kepler.Routing;

namespace Kepler.Core.Tests;

/// <summary>S5b-2: for any order of results, the breaker does what a simple model of it says.</summary>
public class BreakerTests
{
    private static readonly TimeSpan First = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan Longest = TimeSpan.FromSeconds(8);

    private readonly ManualTime _time = new();

    /// <summary>Makes every pause as long as it can be.</summary>
    private sealed class Largest : Random
    {
        public override double NextDouble() => 1;
    }

    private Breaker New(int limit) => new(limit, new Backoff(First, Longest), _time, new Largest());

    [Theory, Parity("KP-RES-09")]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void Any_calls_in_any_order_find_it_in_the_state_of_the_model(int seed)
    {
        var random = new Random(seed);
        for (var round = 0; round < 200; round++)
        {
            var limit = random.Next(1, 5);
            var breaker = New(limit);
            var running = new List<(Breaker.Pass Pass, int Phase)>();
            // The model: a phase lasts from one change to the next, and only what began in it counts in it
            var (phase, isOpen, inARow, pause) = (0, false, 0, TimeSpan.Zero);
            var opened = _time.GetTimestamp();
            for (var step = 0; step < 200; step++)
            {
                var isTrying = isOpen && running.Exists(call => call.Phase == phase);
                var admits = !isOpen || (!isTrying && _time.GetElapsedTime(opened) >= pause);
                Assert.Equal(!admits, breaker.IsOpen);
                switch (random.Next(5))
                {
                    case 0 or 1:
                        var pass = breaker.TryEnter();
                        Assert.Equal(admits, pass is not null);
                        if (pass is { } entered)
                        {
                            running.Add((entered, phase));
                        }

                        break;
                    case 2:
                        _time.Advance(TimeSpan.FromMilliseconds(random.Next(3000)));
                        break;
                    case var _ when running.Count > 0:
                        var ended = running[random.Next(running.Count)];
                        running.Remove(ended);
                        var verdict = (Verdict)random.Next(3);
                        var change = breaker.Leave(ended.Pass, verdict);
                        var expected = Change.None;
                        if (ended.Phase == phase && verdict == Verdict.Good)
                        {
                            inARow = 0;
                            if (isOpen)
                            {
                                (phase, isOpen, pause, expected) = (phase + 1, false, TimeSpan.Zero, Change.Closed);
                            }
                        }
                        else if (ended.Phase == phase && verdict == Verdict.Bad && (isOpen || ++inARow == limit))
                        {
                            expected = isOpen ? Change.None : Change.Opened;
                            pause = pause == TimeSpan.Zero ? First : pause * 2 < Longest ? pause * 2 : Longest;
                            (phase, isOpen, inARow, opened) = (phase + 1, true, 0, _time.GetTimestamp());
                        }

                        Assert.Equal(expected, change);
                        break;
                }
            }
        }
    }

    [Fact, Parity("KP-RES-09")]
    public async Task Of_many_calls_at_the_same_moment_one_tries()
    {
        var breaker = New(limit: 1);
        for (var round = 0; round < 200; round++)
        {
            Assert.Equal(round == 0 ? Change.Opened : Change.None, breaker.Leave(breaker.TryEnter()!.Value, Verdict.Bad));
            _time.Advance(Longest);
            using var together = new Barrier(4);

            var passes = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Factory.StartNew(
                () =>
                {
                    together.SignalAndWait();
                    return breaker.TryEnter();
                },
                CancellationToken.None,
                TaskCreationOptions.LongRunning,
                TaskScheduler.Default)));

            breaker.Leave(Assert.Single(passes.OfType<Breaker.Pass>()), Verdict.None);
        }
    }
}
