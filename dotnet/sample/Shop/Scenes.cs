using System.Globalization;
using Kepler.Shop.Estate;

namespace Kepler.Shop;

/// <summary>The command cannot be carried out now. Nothing has changed.</summary>
internal sealed class CommandException(string message) : Exception(message);

/// <param name="Step">The step that comes next.</param>
/// <param name="Next">What the button for it says.</param>
/// <param name="About">What the viewer has to know, with the limits of it.</param>
/// <param name="Text">What came of the last step. Null if the scene has not been played since everything was put back.</param>
/// <param name="IsKept">Whether Kepler did what the scene promises. Null if it has not been played.</param>
internal sealed record SceneView(int Number, string Title, string About, int Step, string Next, string? Text, bool? IsKept);

/// <summary>Plays the five scenes, and carries out what the viewer wants besides. One thing at a time.</summary>
internal sealed class Scenes
{
    private static readonly TimeSpan Slow = TimeSpan.FromMilliseconds(800);
    private static readonly TimeSpan Settling = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);
    private static readonly InstanceSpec[] OfJava = [InstanceSpec.StockJava, InstanceSpec.PricesJava];
    private static readonly InstanceSpec[] OfNet = [InstanceSpec.StockNet, InstanceSpec.PricesNet];

    /// <summary>Enough to see a tendency. With chance alone, all of them go to the same of two instances once in 128 times, so a scene waits on for the other.</summary>
    private const int Enough = 8;

    private readonly Instances _instances;
    private readonly Traffic _traffic;
    private readonly Journal _journal;
    private readonly TimeProvider _time;
    private readonly CancellationToken _ending;
    private readonly Scene[] _scenes;
    private int _isBusy;
    private volatile bool _hasCouriers = true;

    public Scenes(Instances instances, Traffic traffic, Journal journal, TimeProvider time, IHostApplicationLifetime lifetime)
    {
        (_instances, _traffic, _journal, _time, _ending) = (instances, traffic, journal, time, lifetime.ApplicationStopping);
        Step back = new("Put it back", () => Task.FromResult(new Result("Everything is as it was.", null)), PutsBack: true);
        _scenes =
        [
            new("Two languages, one service", "Java and .NET instances answer the same calls, and the shop does not know which is which. Take one language away.",
                [new("Stop Java", () => OnlyAsync(OfNet, OfJava)), new("Now .NET instead", () => OnlyAsync(OfJava, OfNet)), back]),
            new("Kill an instance", "End a process in the middle of a call, and see what becomes of that call.",
                [new("Kill stock-java", KillAsync), back with { Label = "Start it again" }]),
            new("One slow supplier", "One of two price services takes 800 ms. Ask both, and take the first answer. The price of that: twice as many calls.",
                [new("Slow prices-java down", SlowAsync), new("Ask two at once", AskTwoAsync), back]),
            new("Undo a payment", "An order is paid, and then there is no courier. Kepler undoes a step that fails, and never one that has succeeded. So payment and delivery are one step here.",
                [new("Order without a courier", UndoAsync), back with { Label = "Bring the couriers back" }]),
            new("Contracts drift apart", "A newer Java instance sends a field that the shop does not know. Kepler warns of each difference once, for as long as the shop runs.",
                [new("Start the new version", DriftAsync), back with { Label = "Stop it again" }]),
        ];
    }

    public bool IsBusy => Volatile.Read(ref _isBusy) != 0;

    public bool AsksTwo => _traffic.AsksTwo;

    public IReadOnlyList<SceneView> View => [.. _scenes.Select((_, index) => ViewOf(index + 1))];

    /// <summary>Starts what is missing, and undoes what scenes and viewers have changed.</summary>
    public Task ResetAsync() => AloneAsync(PutBackAsync);

    /// <summary>Not during a scene, which counts what was taken.</summary>
    public async Task<OrderResult> OrderAsync()
    {
        OrderResult? result = null;
        await AloneAsync(async () => result = await _traffic.OrderAsync());
        return result!;
    }

    /// <returns>Null if there is no such scene.</returns>
    public async Task<SceneView?> PlayAsync(int number, int step)
    {
        if (number < 1 || number > _scenes.Length)
        {
            return null;
        }

        var scene = _scenes[number - 1];
        await AloneAsync(async () =>
        {
            // The first step always fits: it begins with everything in its place
            if (step != 0 && step != scene.Now.Next)
            {
                throw new CommandException("It is not the turn of this step.");
            }

            if (step == 0 || scene.Steps[step].PutsBack)
            {
                await PutBackAsync();
            }

            var result = await scene.Steps[step].RunAsync();
            scene.Now = new Status((step + 1) % scene.Steps.Length, result.Text, result.IsKept);
            _journal.Say($"Scene {number}: {result.Text}");
        });
        return ViewOf(number);
    }

    /// <returns>False if there is no such instance or command.</returns>
    public async Task<bool> DirectAsync(string name, string command)
    {
        if (InstanceSpec.Usual.FirstOrDefault(each => each.IsDirected && each.Name == name) is not { } spec)
        {
            return false;
        }

        Func<Task>? run = command switch
        {
            "kill" => () => KillAsync(spec),
            "start" => () => StartAsync(spec),
            "slow" => () => _instances.SlowAsync(spec, Slow),
            "normal" => () => _instances.SlowAsync(spec, TimeSpan.Zero),
            _ => null,
        };
        if (run is not null)
        {
            await AloneAsync(run);
        }

        return run is not null;
    }

    private SceneView ViewOf(int number)
    {
        var scene = _scenes[number - 1];
        var now = scene.Now;
        return new SceneView(number, scene.Title, scene.About, now.Next, scene.Steps[now.Next].Label, now.Text, now.IsKept);
    }

    private async Task AloneAsync(Func<Task> command)
    {
        if (Interlocked.Exchange(ref _isBusy, 1) != 0)
        {
            throw new CommandException("Something else is going on. Try again in a moment.");
        }

        try
        {
            await command();
        }
        finally
        {
            Volatile.Write(ref _isBusy, 0);
        }
    }

    private async Task PutBackAsync()
    {
        if (_traffic.AsksTwo)
        {
            _traffic.AsksTwo = false;
            _journal.Say("The shop asks one instance for a price again.");
        }

        var missing = InstanceSpec.Usual.Where(spec => !_instances.IsRunning(spec)).ToList();
        if (missing.Count > 0)
        {
            _journal.Say($"Starting {string.Join(", ", missing.Select(spec => spec.Name))}.");
        }

        await Task.WhenAll(missing.Select(spec => _instances.StartAsync(spec, _ending)));
        if (missing.Contains(InstanceSpec.PaymentsJava))
        {
            // It has kept them in memory only
            _journal.Taken = 0;
        }

        foreach (var view in _journal.View().Instances.Where(view => view.DelayMs > 0))
        {
            await _instances.SlowAsync(InstanceSpec.Usual.Single(spec => spec.Name == view.Name), TimeSpan.Zero);
            _journal.Say($"{view.Name} is at full speed again.");
        }

        if (!_hasCouriers)
        {
            await _instances.HaveCouriersAsync(true);
            _hasCouriers = true;
            _journal.Say("The couriers are back.");
        }

        // Last, so that there is always somebody to answer
        if (_instances.IsRunning(InstanceSpec.StockJavaNext))
        {
            await _instances.StopAsync(InstanceSpec.StockJavaNext);
            _journal.Say($"{InstanceSpec.StockJavaNext.Name} was stopped.");
        }

        foreach (var scene in _scenes)
        {
            scene.Now = Status.Unplayed;
        }
    }

    private async Task StartAsync(InstanceSpec spec)
    {
        if (_instances.IsRunning(spec))
        {
            throw new CommandException($"{spec.Name} runs already.");
        }

        await _instances.StartAsync(spec, _ending);
        _journal.Say($"{spec.Name} is back.");
    }

    private async Task KillAsync(InstanceSpec spec)
    {
        if (!_instances.IsRunning(spec))
        {
            throw new CommandException($"{spec.Name} does not run.");
        }

        await _instances.KillAsync(spec);
        _journal.Say($"{spec.Name} was killed.");
    }

    private async Task<Result> OnlyAsync(InstanceSpec[] running, InstanceSpec[] stopping)
    {
        await Task.WhenAll(running.Select(spec => _instances.StartAsync(spec, _ending)));
        var failed = _journal.Failed;
        await Task.WhenAll(stopping.Select(_instances.StopAsync));
        var before = running.Select(_journal.CallsOf).ToArray();
        var goesOn = await UntilAsync(() => running.Zip(before).All(each => _journal.CallsOf(each.First) >= each.Second + Enough));
        failed = _journal.Failed - failed;
        var answered = running.Select(_journal.CallsOf).Sum() - before.Sum();
        var (here, gone) = running == OfNet ? (".NET", "Java") : ("Java", ".NET");
        return new Result(
            goesOn && failed == 0 ? $"{gone} was stopped. {here} answered the next {answered} calls, and none failed." : $"{gone} was stopped. {here} answered {answered} calls after that, and {failed} failed.",
            goesOn && failed == 0);
    }

    private async Task<Result> KillAsync()
    {
        var spec = InstanceSpec.StockJava;
        var (failed, repeated) = (_journal.Failed, _journal.Repeated);
        // So slow that a call is there when it dies. A call takes a millisecond otherwise, and the viewer would see nothing
        await _instances.SlowAsync(spec, Slow);
        var began = _time.GetTimestamp();
        while (await _instances.BusyAsync(spec) == 0 && _time.GetElapsedTime(began) < Limit)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(20), _time, _ending);
        }

        await KillAsync(spec);
        var isRepeated = await UntilAsync(() => _journal.Repeated > repeated);
        // There may have been several
        await Task.Delay(Settling, _time, _ending);
        (failed, repeated) = (_journal.Failed - failed, _journal.Repeated - repeated);
        return new Result(
            repeated switch
            {
                0 => $"{spec.Name} was killed, but no call was repeated.",
                1 => $"{spec.Name} was killed while it worked on a call. That call was repeated at {InstanceSpec.StockNet.Name}.",
                _ => $"{spec.Name} was killed while it worked on {repeated} calls. They were repeated at {InstanceSpec.StockNet.Name}.",
            } + (failed == 0 ? " No customer has noticed." : $" Calls that have failed: {failed}."),
            isRepeated && failed == 0);
    }

    private async Task<Result> SlowAsync()
    {
        await _instances.SlowAsync(InstanceSpec.PricesJava, Slow);
        var (slow, all) = await PricesAsync(wait: took => took.Any(IsSlow) && !took.All(IsSlow));
        return new Result($"{slow} of {all} prices took {Slow.TotalMilliseconds:0} ms or more.", slow > 0);
    }

    private async Task<Result> AskTwoAsync()
    {
        // The viewer may have changed something since the last step
        var delays = _journal.View().Instances.ToDictionary(view => view.Name, view => view.DelayMs);
        if (delays[InstanceSpec.PricesJava.Name] == 0 || delays[InstanceSpec.PricesNet.Name] != 0 || !_instances.IsRunning(InstanceSpec.PricesNet))
        {
            _journal.Say("Making prices-java slow again, and prices-net quick.");
        }

        await Task.WhenAll(new[] { InstanceSpec.PricesJava, InstanceSpec.PricesNet }.Select(spec => _instances.StartAsync(spec, _ending)));
        await _instances.SlowAsync(InstanceSpec.PricesJava, Slow);
        await _instances.SlowAsync(InstanceSpec.PricesNet, TimeSpan.Zero);
        _traffic.AsksTwo = true;
        var (slow, all) = await PricesAsync(wait: _ => true);
        return new Result($"{slow} of {all} prices took {Slow.TotalMilliseconds:0} ms or more, although prices-java was still slow.", slow == 0);
    }

    private static bool IsSlow(TimeSpan took) => took >= Slow;

    /// <summary>Counts the prices that customers ask for from now on.</summary>
    private async Task<(int Slow, int All)> PricesAsync(Func<IReadOnlyList<TimeSpan>, bool> wait)
    {
        var began = _time.GetTimestamp();
        IReadOnlyList<TimeSpan> took = [];
        await UntilAsync(() => (took = _journal.PricesSince(began)).Count >= Enough && wait(took));
        return (took.Count(IsSlow), took.Count);
    }

    private async Task<Result> UndoAsync()
    {
        _hasCouriers = false;
        await _instances.HaveCouriersAsync(false);
        var order = await _traffic.OrderAsync();
        var failed = _time.GetTimestamp();
        if (order.Succeeded || order.Taken == 0)
        {
            return new Result($"There was nothing to undo. {order.Text}", false);
        }

        var isBack = await UntilAsync(() => _journal.IsUndone(order.Number));
        var after = _time.GetElapsedTime(failed).TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture);
        var amount = order.Taken.ToString("0.00", CultureInfo.InvariantCulture);
        return new Result(
            isBack ? $"{amount} was taken, then there was no courier. The customer was told at once, and had the money back after {after} s." : $"{amount} was taken and is not back after {after} s. Kepler goes on trying.",
            isBack);
    }

    private async Task<Result> DriftAsync()
    {
        var known = _journal.Mismatches.Count;
        await _instances.StartAsync(InstanceSpec.StockJavaNext, _ending);
        var isUsed = await UntilAsync(() => _journal.CallsOf(InstanceSpec.StockJavaNext) > 0);
        // Kepler reports a difference once. So there is none to wait for if the scene is played again
        await UntilAsync(() => _journal.Mismatches.Count > 0);
        if (!isUsed)
        {
            return new Result("The new version runs, but no call has reached it.", false);
        }

        if (_journal.Mismatches is not [.., var last])
        {
            return new Result("The new version answers, but nobody has noticed the new field.", false);
        }

        var text = $"The shop uses the answers of the new version, and warns that {last.Type} has a field “{last.Field}” that it does not know.";
        return new Result(known > 0 ? $"{text} Kepler says so once, and did at {last.At.ToString("HH:mm:ss", CultureInfo.InvariantCulture)}." : text, true);
    }

    private async Task<bool> UntilAsync(Func<bool> condition)
    {
        var began = _time.GetTimestamp();
        while (!condition())
        {
            if (_time.GetElapsedTime(began) > Limit)
            {
                return false;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(50), _time, _ending);
        }

        return true;
    }

    private sealed record Result(string Text, bool? IsKept);

    private sealed record Step(string Label, Func<Task<Result>> RunAsync, bool PutsBack = false);

    private sealed class Scene(string title, string about, Step[] steps)
    {
        public string Title { get; } = title;

        public string About { get; } = about;

        public Step[] Steps { get; } = steps;

        /// <summary>Replaced as a whole, because the page can ask at any time.</summary>
        public volatile Status Now = Status.Unplayed;
    }

    private sealed record Status(int Next, string? Text, bool? IsKept)
    {
        public static readonly Status Unplayed = new(0, null, null);
    }
}
