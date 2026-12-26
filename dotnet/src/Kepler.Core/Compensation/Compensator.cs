using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Globalization;
using Kepler.Calls;
using Kepler.Configuration;
using Kepler.Contracts;
using Kepler.Serving;
using Kepler.Telemetry;

namespace Kepler.Compensation;

/// <summary>What the settings say about undoing.</summary>
/// <param name="Interval">Before the first attempt, at least. Doubles for each further one, up to a minute, unless it is longer itself.</param>
/// <param name="Attempts">The most that one process makes for a step.</param>
/// <param name="Slots">The most attempts at once.</param>
public sealed record CompensationRules(bool IsOn, TimeSpan Interval, int Attempts, int Slots)
{
    /// <exception cref="InvalidSettingException">A setting cannot work.</exception>
    public static CompensationRules From(Settings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return new(settings.Get(KeplerKeys.CompensationEnabled), TimeSpan.FromMilliseconds(Positive(KeplerKeys.CompensationInterval)), Positive(KeplerKeys.CompensationAttempts), Positive(KeplerKeys.CompensationSlots));

        int Positive(SettingKey<int> key) => settings.Get(key) is > 0 and var value ? value : throw new InvalidSettingException(key.Name, "more than zero");
    }
}

/// <summary>
/// Runs steps of the application, and undoes those that did not succeed, also after a crash:
/// <list type="bullet">
/// <item>A step whose success the application has seen is never undone.</item>
/// <item>Any step whose success is not in the store is undone at least once, as long as its record is there and its handler can succeed.</item>
/// </list>
/// A write-ahead log for one step: the intent is safe before the step runs, and its success before anybody hears of it.
/// </summary>
/// <param name="isSecret">Whether a header must not be recorded.</param>
public sealed class Compensator(
    ICompensationStore store,
    IEnumerable<CompensationHandler> handlers,
    CompensationRules rules,
    Func<string, bool> isSecret,
    ICompensationObserver observer,
    NodeTelemetry telemetry,
    TimeProvider time,
    Random random) : IAsyncDisposable
{
    private static readonly TimeSpan LongestPause = TimeSpan.FromMinutes(1);

    private readonly FrozenDictionary<string, CompensationHandler> _handlers = ByName(handlers);
    // Half of it is the least that comes out
    private readonly Backoff _pauses = new(2 * rules.Interval, 2 * (rules.Interval > LongestPause ? rules.Interval : LongestPause));
    private readonly Guarded _observer = new(observer);
    private readonly SemaphoreSlim _slots = new(rules.Slots);
    private readonly CancellationTokenSource _stopping = new();
    /// <summary>Every step that has begun and is neither done nor undone. Only the identifiers: the rest is in the store.</summary>
    private readonly ConcurrentDictionary<string, bool> _open = new();
    private readonly TaskCompletionSource _idle = new(TaskCreationOptions.RunContinuationsAsynchronously);
    /// <summary>The steps being undone, and one for the time until this stops.</summary>
    private int _undoing = 1;
    private int _isStopped;
    private volatile bool _hasStarted;

    /// <summary>How many steps are neither done nor undone.</summary>
    internal int Open => _open.Count;

    /// <summary>How long the oldest of them has been so.</summary>
    internal TimeSpan OldestAge => _open.Keys.Min(StringComparer.Ordinal) is { } oldest && time.GetUtcNow() - Begun(oldest) is { Ticks: > 0 } age ? age : TimeSpan.Zero;

    /// <summary>Takes possession of the store, and undoes what an earlier process has left.</summary>
    /// <exception cref="IOException">Another process has the store.</exception>
    public async Task StartAsync()
    {
        foreach (var id in await store.OpenAsync().ConfigureAwait(false))
        {
            _open.TryAdd(id, true);
            Undo(id, CompensationReason.ProcessEnded);
        }

        _hasStarted = true;
        telemetry.Watch(this);
    }

    /// <summary>Runs a step. If it does not succeed, it is undone in the background.</summary>
    /// <param name="name">The handler that undoes it.</param>
    /// <param name="step">Gets an identifier that is new for each step.</param>
    /// <exception cref="CompensationRecordException">The arguments cannot be recorded. The step did not run.</exception>
    /// <exception cref="KeplerException">
    /// <see cref="FailureCode.Unavailable"/>: the step did not run, because it could not be recorded. <see cref="FailureCode.Internal"/>:
    /// it ran, but its success could not be, so it will be undone.
    /// </exception>
    public async Task<T> RunAsync<T>(string name, object arguments, Func<string, CancellationToken, Task<T>> step, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        ArgumentNullException.ThrowIfNull(step);
        if (!rules.IsOn)
        {
            throw new InvalidOperationException($"A step that '{name}' would undo cannot run, because '{KeplerKeys.CompensationEnabled.Name}' is off");
        }

        if (!_hasStarted)
        {
            throw new InvalidOperationException($"A step that '{name}' would undo cannot run before the node has started");
        }

        cancellationToken.ThrowIfCancellationRequested();
        // Has the time in it, and sorts by it
        var id = Guid.CreateVersion7(time.GetUtcNow()).ToString("N");
        var context = CallContext.Current;
        var kept = CallContext.Received(context.Headers, isSecret);
        try
        {
            ObjectDisposedException.ThrowIf(_stopping.IsCancellationRequested, this);
            await store.AddAsync(new CompensationRecord(id, _handlers[name].Name, arguments, context.Tag ?? kept.Tag, kept.Headers)).ConfigureAwait(false);
        }
        catch (Exception failure) when (failure is not CompensationRecordException)
        {
            throw new KeplerException(FailureCode.Unavailable, $"A step that '{name}' would undo did not run, because it could not be recorded", failure);
        }

        _open.TryAdd(id, true);
        T result;
        try
        {
            result = await step(id, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            Undo(id, CompensationReason.StepFailed);
            throw;
        }

        try
        {
            await store.CompleteAsync(id).ConfigureAwait(false);
        }
        catch (Exception failure)
        {
            // Otherwise the application would hear of a success that the next process takes back
            Undo(id, CompensationReason.StepFailed);
            throw new KeplerException(FailureCode.Internal, $"A step succeeded, but '{name}' will undo it, because that could not be recorded", failure);
        }

        await RemoveAsync(id, hasSucceeded: true).ConfigureAwait(false);
        return result;
    }

    /// <summary>Ends the attempts. What is not undone by then is left to the next process.</summary>
    /// <param name="cancellationToken">Ends the wait for handlers that do not follow their cancellation.</param>
    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        if (Interlocked.Exchange(ref _isStopped, 1) == 0)
        {
            await _stopping.CancelAsync().ConfigureAwait(false);
            Leave();
        }

        await _idle.Task.WaitAsync(cancellationToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }

    public async ValueTask DisposeAsync()
    {
        using var enough = new CancellationTokenSource(TimeSpan.FromSeconds(5), time);
        await StopAsync(enough.Token).ConfigureAwait(false);
    }

    private static FrozenDictionary<string, CompensationHandler> ByName(IEnumerable<CompensationHandler> handlers)
    {
        var groups = handlers.GroupBy(handler => handler.Name).ToList();
        List<string> problems = [.. groups.Where(same => same.Count() > 1).Select(same => $"There is more than one compensation '{same.Key}'")];
        return problems.Count == 0 ? groups.ToFrozenDictionary(same => same.Key, same => same.Single()) : throw new ContractException(problems);
    }

    private static DateTimeOffset Begun(string id) =>
        long.TryParse(id.AsSpan(0, Math.Min(id.Length, 12)), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var milliseconds) ? DateTimeOffset.FromUnixTimeMilliseconds(milliseconds) : DateTimeOffset.MaxValue;

    private void Undo(string id, CompensationReason reason)
    {
        Interlocked.Increment(ref _undoing);
        // Whatever the application was doing when it failed is over by then: its trace, its context, its web request
        using var none = ExecutionContext.IsFlowSuppressed() ? default(AsyncFlowControl?) : ExecutionContext.SuppressFlow();
        _ = Task.Run(async () =>
        {
            try
            {
                await UndoAsync(id, reason, _stopping.Token).ConfigureAwait(false);
            }
#pragma warning disable CA1031 // However the handler reacts to the end
            catch (Exception) when (_stopping.IsCancellationRequested)
#pragma warning restore CA1031
            {
                // The next process does it
            }
            finally
            {
                Leave();
            }
        });
    }

    private void Leave()
    {
        if (Interlocked.Decrement(ref _undoing) == 0)
        {
            _idle.TrySetResult();
        }
    }

    private async Task UndoAsync(string id, CompensationReason reason, CancellationToken stopping)
    {
        var pause = _pauses.After(1, random);
        for (var attempt = 1; ; attempt++)
        {
            await Task.Delay(pause, time, stopping).ConfigureAwait(false);
            // Not taken during a pause, so a step that keeps failing does not hold up others
            await _slots.WaitAsync(stopping).ConfigureAwait(false);
            string? name = null;
            try
            {
                // If the application has seen the step fail, a note of its success is one that could not be taken back
                var hasSucceeded = reason == CompensationReason.ProcessEnded && await store.HasSucceededAsync(id).ConfigureAwait(false);
                if (!hasSucceeded)
                {
                    if (await store.ReadAsync(id).ConfigureAwait(false) is not { } record)
                    {
                        _open.TryRemove(id, out _);
                        throw new CompensationRecordException("Somebody has taken the record away");
                    }

                    name = record.Name;
                    // What the handler has registered for its end must neither hold up nor break that of the node
                    using var ended = new IsolatedCancellation(_observer, stopping);
                    using var context = new CallContext { Headers = record.Headers, Tag = record.Tag }.Replace();
                    await _handlers[record.Name].Undo(record.Arguments, new CompensationContext(id, reason), ended.Token).ConfigureAwait(false);
                    telemetry.Compensated(record.Name, hasSucceeded: true);
                    _observer.Undone(id, record.Name);
                }

                await RemoveAsync(id, hasSucceeded).ConfigureAwait(false);
                return;
            }
#pragma warning disable CA1031 // Of the application, or of the disk. Nobody else would hear of it
            catch (Exception failure) when (!stopping.IsCancellationRequested)
#pragma warning restore CA1031
            {
                telemetry.Compensated(name, hasSucceeded: false);
                // Without a name, it is the record of this step. A handler can have trouble with others
                var isLast = attempt >= rules.Attempts || (name is null && failure is CompensationRecordException);
                pause = _pauses.After(attempt < int.MaxValue ? attempt + 1 : attempt, random);
                _observer.AttemptFailed(id, name, attempt, failure, isLast ? null : pause);
                if (isLast)
                {
                    return;
                }
            }
            finally
            {
                _slots.Release();
            }
        }
    }

    private async Task RemoveAsync(string id, bool hasSucceeded)
    {
        _open.TryRemove(id, out _);
        try
        {
            await store.RemoveAsync(id).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // The step has ended either way
        catch (Exception failure)
#pragma warning restore CA1031
        {
            _observer.NotRemoved(id, hasSucceeded, failure);
        }
    }

    /// <summary>A log that fails must cost no step.</summary>
    private sealed class Guarded(ICompensationObserver observer) : ICompensationObserver
    {
        public void Undone(string id, string name) => Tell(() => observer.Undone(id, name));

        public void AttemptFailed(string id, string? name, int attempt, Exception failure, TimeSpan? pause) => Tell(() => observer.AttemptFailed(id, name, attempt, failure, pause));

        public void NotRemoved(string id, bool hasSucceeded, Exception failure) => Tell(() => observer.NotRemoved(id, hasSucceeded, failure));

        public void CancellationFailed(Exception failure) => Tell(() => observer.CancellationFailed(failure));

        private static void Tell(Action tell)
        {
            try
            {
                tell();
            }
#pragma warning disable CA1031 // There is nobody left to tell
            catch (Exception)
#pragma warning restore CA1031
            {
            }
        }
    }
}
