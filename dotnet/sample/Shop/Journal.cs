using System.Collections.Immutable;
using System.Threading.Channels;
using Kepler.Calls;

namespace Kepler.Shop;

internal enum InstanceState
{
    Down,
    Starting,
    Up,
}

internal enum Outcome
{
    Answered,

    /// <summary>The instance was lost, and another one gets the call.</summary>
    Repeated,

    /// <summary>Another instance was asked as well, and was faster.</summary>
    Outrun,
    Failed,
}

/// <summary>A call, or an attempt at one, that has ended at an instance.</summary>
internal sealed record CallSeen(string Instance, string Service, double Ms, Outcome Outcome);

internal sealed record InstanceView(string Name, string Service, string Language, InstanceState State, int? Pid, long Calls, double? LastMs, int DelayMs, bool IsDirected);

internal sealed record MismatchView(string Type, string Field, DateTimeOffset At);

internal sealed record LogLine(DateTimeOffset At, string Text);

/// <summary>Everything that has happened, and that the page shows. Nothing in here is made up: each number counts something.</summary>
internal sealed class Journal(TimeProvider time)
{
    private const int KeptLines = 50;

    private static readonly TimeSpan Window = TimeSpan.FromSeconds(10);

    private readonly Lock _lock = new();
    private readonly Dictionary<string, InstanceView> _instances = [];
    private readonly Dictionary<int, InstanceSpec> _ports = [];
    private readonly Queue<long> _ends = new();
    private readonly Queue<CustomerCall> _customers = new();
    private readonly List<LogLine> _log = [];
    private readonly List<MismatchView> _mismatches = [];
    private readonly HashSet<int> _undone = [];
    private long? _firstEnd;
    private ImmutableList<Listener> _listeners = [];
    private long _calls;
    private long _failed;
    private long _repeated;
    private decimal _taken;

    public int Listeners => _listeners.Count;

    public IReadOnlyList<MismatchView> Mismatches
    {
        get
        {
            lock (_lock)
            {
                return [.. _mismatches];
            }
        }
    }

    public decimal Taken
    {
        get
        {
            lock (_lock)
            {
                return _taken;
            }
        }

        set
        {
            lock (_lock)
            {
                _taken = value;
            }
        }
    }

    public long Repeated => Interlocked.Read(ref _repeated);

    public long Failed => Interlocked.Read(ref _failed);

    public JournalView View()
    {
        lock (_lock)
        {
            Forget();
            // The first call may be less than ten seconds ago
            var seconds = _firstEnd is { } first ? Math.Clamp(time.GetElapsedTime(first).TotalSeconds, 1, Window.TotalSeconds) : 1;
            return new JournalView(
                _calls,
                _ends.Count / seconds,
                _failed,
                _repeated,
                _customers.Count == 0 ? 0 : (int)_customers.Max(call => call.Took.TotalMilliseconds),
                _taken,
                [.. InstanceSpec.Usual.Append(InstanceSpec.StockJavaNext).Select(spec => _instances.GetValueOrDefault(spec.Name)).OfType<InstanceView>()],
                [.. _mismatches],
                [.. _log]);
        }
    }

    public long CallsOf(InstanceSpec spec)
    {
        lock (_lock)
        {
            return _instances.GetValueOrDefault(spec.Name)?.Calls ?? 0;
        }
    }

    /// <summary>The name of the instance that listens on a port now, or did before.</summary>
    public string? InstanceAt(int port)
    {
        lock (_lock)
        {
            return _ports.GetValueOrDefault(port)?.Name;
        }
    }

    /// <summary>What customers have waited for prices, for calls since then. Only for the last ten seconds.</summary>
    public IReadOnlyList<TimeSpan> PricesSince(long timestamp)
    {
        lock (_lock)
        {
            return [.. _customers.Where(call => call.Service == Roles.Prices && call.Began >= timestamp).Select(call => call.Took)];
        }
    }

    public void Begun(InstanceSpec spec, int port, int process)
    {
        lock (_lock)
        {
            _ports[port] = spec;
            _instances[spec.Name] = Of(spec) with { Pid = process };
        }
    }

    public void Changed(InstanceSpec spec, InstanceState state)
    {
        lock (_lock)
        {
            var view = Of(spec) with { State = state };
            _instances[spec.Name] = state == InstanceState.Down ? view with { Pid = null, DelayMs = 0, LastMs = null } : view;
            if (spec.IsNext && state == InstanceState.Down)
            {
                _instances.Remove(spec.Name);
            }
        }
    }

    public void Slowed(InstanceSpec spec, TimeSpan delay)
    {
        lock (_lock)
        {
            _instances[spec.Name] = Of(spec) with { DelayMs = (int)delay.TotalMilliseconds };
        }
    }

    /// <summary>A call has ended at an instance.</summary>
    public void Ended(CallSeen call)
    {
        lock (_lock)
        {
            _calls++;
            _firstEnd ??= time.GetTimestamp();
            _ends.Enqueue(time.GetTimestamp());
            Forget();
            if (call.Outcome == Outcome.Repeated)
            {
                _repeated++;
            }

            if (call.Outcome == Outcome.Answered && _instances.TryGetValue(call.Instance, out var view))
            {
                _instances[call.Instance] = view with { Calls = view.Calls + 1, LastMs = call.Ms };
            }
        }

        foreach (var listener in _listeners)
        {
            listener.Hear(call);
        }
    }

    /// <summary>A customer has got an answer, or has waited for nothing. However many instances were asked, that is one call.</summary>
    public void Served(string service, long began, bool isAnswered)
    {
        lock (_lock)
        {
            _customers.Enqueue(new CustomerCall(service, began, time.GetElapsedTime(began)));
            _failed += isAnswered ? 0 : 1;
            Forget();
        }
    }

    /// <summary>Whether the payment of an order has been given back.</summary>
    public bool IsUndone(int order)
    {
        lock (_lock)
        {
            return _undone.Contains(order);
        }
    }

    public void Undone(int order)
    {
        lock (_lock)
        {
            _undone.Add(order);
        }
    }

    public void Mismatched(string type, string field)
    {
        lock (_lock)
        {
            _mismatches.Add(new MismatchView(type, field, time.GetLocalNow()));
        }
    }

    public void Say(string text)
    {
        lock (_lock)
        {
            _log.Insert(0, new LogLine(time.GetLocalNow(), text));
            if (_log.Count > KeptLines)
            {
                _log.RemoveAt(KeptLines);
            }
        }
    }

    public Listener Listen()
    {
        var listener = new Listener(gone => ImmutableInterlocked.Update(ref _listeners, all => all.Remove(gone)));
        ImmutableInterlocked.Update(ref _listeners, all => all.Add(listener));
        return listener;
    }

    private InstanceView Of(InstanceSpec spec) =>
        _instances.GetValueOrDefault(spec.Name) ?? new InstanceView(spec.Name, spec.Service, spec.IsJava ? "Java" : ".NET", InstanceState.Down, null, 0, null, 0, spec.IsDirected);

    private void Forget()
    {
        while (_ends.TryPeek(out var end) && time.GetElapsedTime(end) > Window)
        {
            _ends.Dequeue();
        }

        // They are in the order in which they ended
        while (_customers.TryPeek(out var call) && time.GetElapsedTime(call.Began) - call.Took > Window)
        {
            _customers.Dequeue();
        }
    }

    private sealed record CustomerCall(string Service, long Began, TimeSpan Took);
}

internal sealed record JournalView(
    long Calls, double PerSecond, long Failed, long Repeated, int SlowestMs, decimal Taken, IReadOnlyList<InstanceView> Instances, IReadOnlyList<MismatchView> Mismatches, IReadOnlyList<LogLine> Log);

/// <summary>A page that is open. If it reads too slowly, it misses calls, and nobody waits for it.</summary>
internal sealed class Listener(Action<Listener> leave) : IDisposable
{
    public const int MaxWaiting = 200;

    private readonly Channel<CallSeen> _calls = Channel.CreateBounded<CallSeen>(new BoundedChannelOptions(MaxWaiting) { FullMode = BoundedChannelFullMode.DropOldest });

    public ChannelReader<CallSeen> Calls => _calls.Reader;

    public void Hear(CallSeen call) => _calls.Writer.TryWrite(call);

    public void Dispose()
    {
        leave(this);
        _calls.Writer.TryComplete();
    }
}
