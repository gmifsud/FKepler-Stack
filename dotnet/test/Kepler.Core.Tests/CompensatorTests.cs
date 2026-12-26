using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using System.Globalization;
using Kepler.Calls;
using Kepler.Compensation;
using Kepler.Configuration;
using Kepler.Contracts;
using Kepler.Telemetry;

namespace Kepler.Core.Tests;

/// <summary>The states of a step, on a clock and a disk that the test controls.</summary>
public sealed class CompensatorTests : IAsyncDisposable
{
    private const string Cancel = "cancel";

    private static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(500);

    private readonly ManualTime _time = new();
    private readonly MemoryStore _store = new();
    private readonly Journal _journal = new();
    private readonly Meter _meter = new("compensator-tests");
    private readonly ConcurrentQueue<(object Arguments, CompensationContext Context, CallContext Call)> _undone = new();
    private readonly List<Compensator> _all = [];
    private Func<object, CancellationToken, Task> _undo = (_, _) => Task.CompletedTask;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask DisposeAsync()
    {
        foreach (var each in _all)
        {
            using var enough = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await each.StopAsync(enough.Token);
        }

        _meter.Dispose();
    }

    [Fact, Parity("KP-TXN-01")]
    public async Task A_step_that_succeeds_is_recorded_before_and_noted_after()
    {
        var node = await StartAsync();

        var result = await node.RunAsync(Cancel, "order", (id, _) =>
        {
            _store.Log.Enqueue($"step {_store.Records[id].Arguments}");
            return Task.FromResult(id);
        }, Token);

        Assert.Equal(["open", "add", "step order", "complete", "remove"], _store.Log);
        Assert.Equal(32, result.Length);
        Assert.Equal(0, node.Open);
        await PassAsync(TimeSpan.FromMinutes(10));
        Assert.Empty(_undone);
    }

    [Theory, Parity("KP-TXN-01")]
    [InlineData("throws")]
    [InlineData("fails")]
    [InlineData("cancelled")]
    [InlineData("deadline")]
    public async Task A_step_that_does_not_succeed_is_undone_in_the_background(string how)
    {
        var node = await StartAsync();
        using var caller = new CancellationTokenSource();
        Exception expected = how == "deadline" ? new KeplerException(FailureCode.DeadlineExceeded, "late") : new InvalidOperationException("declined");
        string? given = null;

        var thrown = await Assert.ThrowsAnyAsync<Exception>(() => node.RunAsync<int>(Cancel, "order", async (id, token) =>
        {
            given = id;
            if (how == "throws")
            {
                throw expected;
            }

            if (how == "cancelled")
            {
                await caller.CancelAsync();
                await Task.Delay(Timeout.Infinite, token);
            }

            await Task.Yield();
            throw expected;
        }, caller.Token));

        // It has its answer now, and undoing has not begun
        Assert.True(how == "cancelled" ? thrown is OperationCanceledException : ReferenceEquals(expected, thrown));
        Assert.Empty(_undone);
        Assert.Equal(1, node.Open);
        await UntilAsync(() => _time.Waiting == 1);
        await PassAsync(Interval - TimeSpan.FromMilliseconds(1));
        Assert.Empty(_undone);
        await PassAsync(Interval);
        await UntilAsync(() => node.Open == 0);

        var (arguments, context, _) = Assert.Single(_undone);
        Assert.Equal(("order", new CompensationContext(given!, CompensationReason.StepFailed)), (arguments, context));
        Assert.Empty(_store.Records);
        Assert.Equal([$"undone {Cancel}"], _journal.Entries);
    }

    [Fact, Parity("KP-TXN-02")]
    public async Task What_an_earlier_process_has_left_is_undone_unless_it_succeeded()
    {
        _store.Records["a"] = Record("a");
        _store.Records["b"] = Record("b");
        _store.Noted["b"] = true;
        var node = await StartAsync();

        await PassAsync(2 * Interval);
        await UntilAsync(() => _store.Records.IsEmpty);

        Assert.Equal(new CompensationContext("a", CompensationReason.ProcessEnded), Assert.Single(_undone).Context);
        Assert.Equal(0, node.Open);
    }

    /// <summary>S9b-3, first half.</summary>
    [Fact]
    public async Task A_step_that_cannot_be_recorded_does_not_run_and_is_not_undone()
    {
        var node = await StartAsync();
        _store.FailAdd = new IOException("full");
        var hasRun = false;

        var failure = await Assert.ThrowsAsync<KeplerException>(() => node.RunAsync(Cancel, "order", (_, _) => Task.FromResult(hasRun = true), Token));

        Assert.Equal(FailureCode.Unavailable, failure.Code);
        Assert.IsType<IOException>(failure.InnerException);
        await PassAsync(TimeSpan.FromMinutes(10));
        Assert.False(hasRun);
        Assert.Empty(_undone);
        Assert.Equal(0, node.Open);
    }

    [Fact]
    public async Task What_cannot_be_recorded_at_all_is_a_mistake_and_no_outage()
    {
        var node = await StartAsync();
        _store.FailAdd = new CompensationRecordException("no setter");

        Assert.Same(_store.FailAdd, await Assert.ThrowsAsync<CompensationRecordException>(() => node.RunAsync(Cancel, "order", (_, _) => Task.FromResult(1), Token)));
    }

    /// <summary>S9b-3, second half. The application must not hear of a success that a restart takes back.</summary>
    [Fact]
    public async Task A_success_that_cannot_be_noted_is_a_failure_and_undone()
    {
        var node = await StartAsync();
        _store.FailComplete = new IOException("full");
        // The note is there all the same, because nobody could take it back
        _store.KeepsFailedNote = true;

        var failure = await Assert.ThrowsAsync<KeplerException>(() => node.RunAsync(Cancel, "order", (_, _) => Task.FromResult(1), Token));

        Assert.Equal(FailureCode.Internal, failure.Code);
        await UntilAsync(() => _time.Waiting == 1);
        await PassAsync(2 * Interval);
        await UntilAsync(() => node.Open == 0);
        Assert.Single(_undone);
    }

    [Fact]
    public async Task A_record_that_stays_does_not_turn_a_success_into_a_failure()
    {
        var node = await StartAsync();
        _store.FailRemove = new IOException("gone");

        Assert.Equal(1, await node.RunAsync(Cancel, "order", (_, _) => Task.FromResult(1), Token));

        Assert.Equal(["not removed, succeeded: True"], _journal.Entries);
        await StartAsync();
        await PassAsync(TimeSpan.FromMinutes(1));
        Assert.Empty(_undone);
    }

    /// <summary>S9b-5: in the end at most one attempt a minute.</summary>
    [Fact]
    public async Task The_pauses_grow_to_between_one_and_two_minutes()
    {
        _undo = (_, _) => throw new InvalidOperationException("down");
        var node = await StartAsync();
        await FailAsync(node);
        for (var attempt = 1; attempt <= 14; attempt++)
        {
            await UntilAsync(() => _time.Waiting > 0);
            var pause = _time.Next!.Value;
            var least = Math.Min(0.5 * Math.Pow(2, attempt - 1), 60);
            Assert.InRange(pause.TotalSeconds, least, 2 * least);

            _time.Advance(pause - TimeSpan.FromTicks(1));
            Assert.Equal(attempt - 1, _undone.Count);
            _time.Advance(TimeSpan.FromTicks(1));
            await UntilAsync(() => _undone.Count == attempt);
        }

        Assert.StartsWith("failed cancel, attempt 1, again: True", _journal.Entries.First(), StringComparison.Ordinal);
    }

    /// <summary>Somebody whose providers work for minutes sets it so that a step has ended before it is undone.</summary>
    [Fact]
    public async Task An_interval_of_more_than_a_minute_is_kept()
    {
        var node = await StartAsync(interval: TimeSpan.FromMinutes(5));
        await FailAsync(node);

        await PassAsync(TimeSpan.FromMinutes(4.9));
        Assert.Empty(_undone);
        await PassAsync(TimeSpan.FromMinutes(5.2));
        await UntilAsync(() => node.Open == 0);
    }

    [Fact]
    public async Task One_that_keeps_failing_does_not_hold_up_others()
    {
        // A broken log changes nothing about it
        _journal.Fails = true;
        _undo = (arguments, _) => arguments is "bad" ? throw new InvalidOperationException("down") : Task.CompletedTask;
        var node = await StartAsync();
        await FailAsync(node, "bad");
        await PassAsync(2 * Interval);
        await UntilAsync(() => _undone.Count == 1 && _time.Waiting == 1);

        await FailAsync(node, "good");
        await PassAsync(2 * Interval);
        await UntilAsync(() => _undone.Any(each => each.Arguments is "good"));

        await UntilAsync(() => node.Open == 1);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public async Task No_more_attempts_at_once_than_there_are_slots(int slots)
    {
        var (running, most) = (0, 0);
        var gate = new TaskCompletionSource();
        _undo = async (_, _) =>
        {
            var now = Interlocked.Increment(ref running);
            InterlockedMax(ref most, now);
            await gate.Task;
            Interlocked.Decrement(ref running);
        };
        var node = await StartAsync(slots: slots);
        for (var i = 0; i < 6; i++)
        {
            await FailAsync(node);
        }

        await PassAsync(2 * Interval);
        await UntilAsync(() => Volatile.Read(ref running) == slots);
        await Task.Delay(50, Token);
        gate.SetResult();
        await UntilAsync(() => node.Open == 0);

        Assert.Equal(slots, most);
        Assert.Equal(6, _undone.Count);
    }

    /// <summary>It has the records of its own steps, if it runs any.</summary>
    [Fact]
    public async Task Only_the_record_of_the_step_itself_ends_the_attempts()
    {
        _undo = (_, _) => throw new CompensationRecordException("of another step");
        var node = await StartAsync();
        await FailAsync(node);
        await PassAsync(2 * Interval);
        await UntilAsync(() => !_journal.Entries.IsEmpty);

        Assert.StartsWith("failed cancel, attempt 1, again: True", Assert.Single(_journal.Entries), StringComparison.Ordinal);
    }

    [Fact, Parity("KP-TXN-02")]
    public async Task After_the_last_attempt_the_record_stays_for_the_next_start()
    {
        _undo = (_, _) => throw new InvalidOperationException("down");
        var node = await StartAsync(attempts: 2);
        await FailAsync(node);
        await PassAsync(2 * Interval);
        await UntilAsync(() => _undone.Count == 1 && _time.Waiting == 1);
        await PassAsync(4 * Interval);
        await UntilAsync(() => _journal.Entries.Count == 2);
        await PassAsync(TimeSpan.FromHours(1));

        Assert.Equal(["failed cancel, attempt 1, again: True", "failed cancel, attempt 2, again: False"], _journal.Entries);
        Assert.Single(_store.Records);
        Assert.Equal(1, node.Open);
        await node.StopAsync(Token);
        _undo = (_, _) => Task.CompletedTask;
        await StartAsync();
        await PassAsync(2 * Interval);
        await UntilAsync(() => _store.Records.IsEmpty);
    }

    [Fact]
    public async Task A_record_that_nobody_can_read_is_reported_once_and_kept()
    {
        _store.Records["a"] = Record("a");
        _store.FailRead = new CompensationRecordException("damaged");
        await StartAsync();

        await PassAsync(2 * Interval);
        await UntilAsync(() => !_journal.Entries.IsEmpty);
        await PassAsync(TimeSpan.FromHours(1));

        Assert.Equal(["failed , attempt 1, again: False"], _journal.Entries);
        Assert.Single(_store.Records);
    }

    [Fact]
    public async Task A_disk_that_fails_for_a_while_only_delays_it()
    {
        _store.Records["a"] = Record("a");
        _store.FailRead = new IOException("away");
        await StartAsync();
        await PassAsync(2 * Interval);
        await UntilAsync(() => !_journal.Entries.IsEmpty && _time.Waiting == 1);

        _store.FailRead = null;
        await PassAsync(4 * Interval);

        await UntilAsync(() => _store.Records.IsEmpty);
        Assert.Single(_undone);
    }

    [Fact]
    public async Task Stopping_cancels_an_attempt_and_leaves_the_record()
    {
        var hasBegun = new TaskCompletionSource();
        _undo = async (_, stopping) =>
        {
            hasBegun.SetResult();
            await Task.Delay(Timeout.Infinite, stopping);
        };
        var node = await StartAsync();
        await FailAsync(node);
        await FailAsync(node, "waiting");
        await PassAsync(2 * Interval);
        await hasBegun.Task.WaitAsync(TimeSpan.FromSeconds(10), Token);

        await node.StopAsync(Token).WaitAsync(TimeSpan.FromSeconds(10), Token);

        Assert.Equal(2, _store.Records.Count);
        // Nobody has to do anything about it
        Assert.Empty(_journal.Entries);
        Assert.Equal(FailureCode.Unavailable, (await Assert.ThrowsAsync<KeplerException>(() => node.RunAsync(Cancel, "x", (_, _) => Task.FromResult(1), Token))).Code);
    }

    [Fact]
    public async Task Stopping_waits_no_longer_than_it_may_for_a_handler_that_does_not_follow()
    {
        var gate = new TaskCompletionSource();
        _undo = (_, _) => gate.Task;
        var node = await StartAsync();
        await FailAsync(node);
        await PassAsync(2 * Interval);
        await UntilAsync(() => !_undone.IsEmpty);
        using var enough = new CancellationTokenSource(100);

        await node.StopAsync(enough.Token).WaitAsync(TimeSpan.FromSeconds(10), Token);

        Assert.Single(_store.Records);
        gate.SetResult();
        await UntilAsync(() => _store.Records.IsEmpty);
    }

    /// <summary>What a handler does when it is cancelled is its own business.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_handler_cannot_hold_up_or_break_the_end(bool blocks)
    {
        using var gate = new ManualResetEventSlim();
        var isRunning = false;
        _undo = async (_, stopping) =>
        {
            using var registration = stopping.Register(() =>
            {
                if (blocks)
                {
                    gate.Wait(TimeSpan.FromSeconds(20));
                }
                else
                {
                    throw new InvalidOperationException("broken callback");
                }
            });
            Volatile.Write(ref isRunning, true);
            await Task.Run(() => gate.Wait(TimeSpan.FromSeconds(20)), CancellationToken.None);
        };
        var node = await StartAsync();
        await FailAsync(node);
        await PassAsync(2 * Interval);
        await UntilAsync(() => Volatile.Read(ref isRunning));
        using var enough = new CancellationTokenSource(100);

        await node.StopAsync(enough.Token).WaitAsync(TimeSpan.FromSeconds(5), Token);

        if (!blocks)
        {
            await UntilAsync(() => _journal.Entries.Contains("callback failed"));
        }

        gate.Set();
        // Its last attempt has ended as well, so nothing is left to wait for
        await node.StopAsync(Token).WaitAsync(TimeSpan.FromSeconds(5), Token);
    }

    [Fact]
    public async Task A_record_that_somebody_has_taken_away_is_reported_and_no_longer_counted()
    {
        _store.Records["a"] = Record("a");
        var node = await StartAsync();
        _store.Records.Clear();

        await PassAsync(2 * Interval);
        await UntilAsync(() => node.Open == 0);

        Assert.Equal(["failed , attempt 1, again: False"], _journal.Entries);
    }

    [Fact, Parity("KP-TXN-01")]
    public async Task Undoing_gets_the_headers_and_the_tag_but_no_secret_and_no_deadline()
    {
        var node = await StartAsync();
        using (new CallContext { Tag = "blue", Deadline = new Deadline(TimeSpan.FromMinutes(1), _time) }
            .With("tenant", "7").With("secret", "s3cret").With(KeplerKeys.HostToken.Name, "t0ken").Use())
        {
            await FailAsync(node);
        }

        await PassAsync(2 * Interval);
        await UntilAsync(() => node.Open == 0);

        var call = Assert.Single(_undone).Call;
        Assert.Equal(("7", "blue", null), (call.Headers["tenant"], call.Tag, call.Deadline));
        Assert.Equal(["tenant"], call.Headers.Keys);
        Assert.Null(CallContext.Current.Tag);
    }

    [Fact]
    public async Task What_is_switched_off_fails_and_names_the_setting()
    {
        await using var node = Create(isOn: false);

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => node.RunAsync(Cancel, "order", (_, _) => Task.FromResult(1), Token));

        Assert.Contains("com.kepler.transaction.impl.defaulttransaction.actived", failure.Message, StringComparison.Ordinal);
        Assert.Empty(_store.Log);
    }

    [Fact]
    public async Task A_step_before_the_start_fails()
    {
        await using var node = Create();

        await Assert.ThrowsAsync<InvalidOperationException>(() => node.RunAsync(Cancel, "order", (_, _) => Task.FromResult(1), Token));

        Assert.Empty(_store.Log);
    }

    [Fact]
    public void Two_compensations_cannot_have_the_same_name() =>
        Assert.Contains("'cancel'", Assert.Throws<ContractException>(() => new Compensator(_store, [Handler(), Handler()], Rules(), _ => false, _journal, new NodeTelemetry(_meter), _time, Random.Shared)).Message, StringComparison.Ordinal);

    [Theory]
    [InlineData("com.kepler.transaction.impl.defaulttransaction.delay_interval")]
    [InlineData("com.kepler.transaction.impl.defaulttransaction.delay_times")]
    [InlineData("com.kepler.transaction.impl.defaulttransaction.thread")]
    public void A_setting_that_cannot_work_is_refused(string key) =>
        Assert.Equal(key, Assert.Throws<InvalidSettingException>(() => CompensationRules.From(new Settings([KeyValuePair.Create(key, "0")]))).Key);

    [Fact]
    public async Task The_metrics_show_what_is_open_and_for_how_long()
    {
        var seen = new ConcurrentDictionary<string, double>();
        using var listener = new MeterListener { InstrumentPublished = (instrument, self) => { if (instrument.Meter == _meter) { self.EnableMeasurementEvents(instrument); } } };
        listener.SetMeasurementEventCallback<long>((instrument, value, tags, _) => seen.AddOrUpdate(NameOf(instrument, tags), value, (_, sum) => instrument is Counter<long> ? sum + value : value));
        listener.SetMeasurementEventCallback<double>((instrument, value, tags, _) => seen[NameOf(instrument, tags)] = value);
        listener.Start();
        var isDown = true;
        _undo = (_, _) => isDown ? throw new InvalidOperationException("down") : Task.CompletedTask;
        // Later than 1970, or the age could not tell the identifier from one without a time
        _time.Advance(TimeSpan.FromDays(20000));
        var node = await StartAsync();
        listener.RecordObservableInstruments();
        Assert.Equal((0, 0), (seen["kepler.compensation.open"], seen["kepler.compensation.oldest_age"]));

        await FailAsync(node);
        await PassAsync(2 * Interval);
        await UntilAsync(() => _time.Waiting == 1 && !_undone.IsEmpty);
        await FailAsync(node);
        listener.RecordObservableInstruments();

        Assert.Equal(2, seen["kepler.compensation.open"]);
        Assert.InRange(seen["kepler.compensation.oldest_age"], 0.99, 1.01);
        Assert.Equal(1, seen["kepler.compensation.attempts cancel failed"]);
        isDown = false;
        await PassAsync(4 * Interval);
        await UntilAsync(() => node.Open == 0);
        listener.RecordObservableInstruments();
        Assert.Equal((0, 0, 2), (seen["kepler.compensation.open"], seen["kepler.compensation.oldest_age"], seen["kepler.compensation.attempts cancel undone"]));

        static string NameOf(Instrument instrument, ReadOnlySpan<KeyValuePair<string, object?>> tags) => string.Join(' ', [instrument.Name, .. tags.ToArray().Select(tag => tag.Value)]);
    }

    private static CompensationRecord Record(string id) => new(id, Cancel, "order", null, CallContext.Empty.Headers);

    private static CompensationRules Rules(bool isOn = true, int attempts = int.MaxValue, int slots = 1, TimeSpan? interval = null) => new(isOn, interval ?? Interval, attempts, slots);

    private static void InterlockedMax(ref int most, int value)
    {
        int seen;
        while ((seen = Volatile.Read(ref most)) < value && Interlocked.CompareExchange(ref most, value, seen) != seen)
        {
        }
    }

    private static async Task UntilAsync(Func<bool> condition)
    {
        using var enough = CancellationTokenSource.CreateLinkedTokenSource(Token);
        enough.CancelAfter(TimeSpan.FromSeconds(10));
        while (!condition())
        {
            await Task.Delay(2, enough.Token);
        }
    }

    private CompensationHandler Handler() => new(Cancel, typeof(string), (arguments, context, stopping) =>
    {
        _undone.Enqueue((arguments, context, CallContext.Current));
        return _undo(arguments, stopping);
    });

    private Compensator Create(bool isOn = true, int attempts = int.MaxValue, int slots = 1, TimeSpan? interval = null)
    {
        var node = new Compensator(_store, [Handler()], Rules(isOn, attempts, slots, interval), header => header is "secret", _journal, new NodeTelemetry(_meter), _time, new Random(7));
        _all.Add(node);
        return node;
    }

    private async Task<Compensator> StartAsync(int attempts = int.MaxValue, int slots = 1, TimeSpan? interval = null)
    {
        var node = Create(attempts: attempts, slots: slots, interval: interval);
        var waiting = _time.Waiting;
        await node.StartAsync();
        // The background has got to its pauses
        await UntilAsync(() => _time.Waiting >= waiting + node.Open);
        return node;
    }

    private async Task FailAsync(Compensator node, string arguments = "order")
    {
        var waiting = _time.Waiting;
        await Assert.ThrowsAsync<TimeoutException>(() => node.RunAsync<int>(Cancel, arguments, (_, _) => throw new TimeoutException(), Token));
        // The background has got to its pause
        await UntilAsync(() => _time.Waiting > waiting);
    }

    /// <summary>Lets time pass, once the background waits for it.</summary>
    private async Task PassAsync(TimeSpan time)
    {
        await Task.Delay(20, Token);
        _time.Advance(time);
        await Task.Delay(20, Token);
    }

    private sealed class MemoryStore : ICompensationStore
    {
        public ConcurrentDictionary<string, CompensationRecord> Records { get; } = new();

        public ConcurrentDictionary<string, bool> Noted { get; } = new();

        public ConcurrentQueue<string> Log { get; } = new();

        public Exception? FailAdd { get; set; }

        public Exception? FailComplete { get; set; }

        public bool KeepsFailedNote { get; set; }

        public Exception? FailRead { get; set; }

        public Exception? FailRemove { get; set; }

        public Task<IReadOnlyList<string>> OpenAsync() => Do<IReadOnlyList<string>>("open", null, () => [.. Records.Keys]);

        public Task AddAsync(CompensationRecord record) => Do("add", FailAdd, () => Records[record.Id] = record);

        public Task CompleteAsync(string id)
        {
            if (FailComplete is null || KeepsFailedNote)
            {
                Noted[id] = true;
            }

            return Do("complete", FailComplete, () => true);
        }

        public Task RemoveAsync(string id) => Do("remove", FailRemove, () => Records.TryRemove(id, out _));

        public Task<bool> HasSucceededAsync(string id) => Do("look", FailRead, () => Noted.ContainsKey(id));

        public Task<CompensationRecord?> ReadAsync(string id) => Do("read", FailRead, () => Records.GetValueOrDefault(id));

        private async Task<T> Do<T>(string name, Exception? failure, Func<T> work)
        {
            Log.Enqueue(name);
            await Task.Yield();
            return failure is null ? work() : throw failure;
        }
    }

    private sealed class Journal : ICompensationObserver
    {
        public ConcurrentQueue<string> Entries { get; } = new();

        /// <summary>It must not, but a log can.</summary>
        public bool Fails { get; set; }

        public void Undone(string id, string name) => Tell($"undone {name}");

        public void CancellationFailed(Exception failure) => Tell("callback failed");

        public void AttemptFailed(string id, string? name, int attempt, Exception failure, TimeSpan? pause) =>
            Tell(string.Create(CultureInfo.InvariantCulture, $"failed {name}, attempt {attempt}, again: {pause is not null}"));

        public void NotRemoved(string id, bool hasSucceeded, Exception failure) => Tell($"not removed, succeeded: {hasSucceeded}");

        private void Tell(string entry)
        {
            Entries.Enqueue(entry);
            if (Fails)
            {
                throw new InvalidOperationException("the log is broken");
            }
        }
    }
}
