namespace Kepler.Calls;

/// <summary>When a call must have ended. Uses the clock that nobody can set, so it means nothing to other processes.</summary>
internal readonly record struct Deadline
{
    /// <summary>As long as a timer can take. Nobody notices the difference to more.</summary>
    private static readonly TimeSpan Longest = TimeSpan.FromMilliseconds(int.MaxValue);

    /// <summary>Timers fire some milliseconds early or late.</summary>
    private static readonly TimeSpan Slack = TimeSpan.FromMilliseconds(50);

    private readonly long _ends;

    public Deadline(TimeSpan left, TimeProvider time)
    {
        Time = time;
        _ends = time.GetTimestamp() + (long)((left < Longest ? left : Longest).Ticks * (double)time.TimestampFrequency / TimeSpan.TicksPerSecond);
    }

    public TimeProvider Time { get; }

    /// <summary>Never negative.</summary>
    public TimeSpan Left => Time.GetElapsedTime(Time.GetTimestamp(), _ends) is { Ticks: > 0 } left ? left : TimeSpan.Zero;

    /// <summary>Whether a call that has just run out of time can have done so because of this.</summary>
    public bool IsDue => Left <= Slack;

    public static Deadline? Earlier(Deadline? one, Deadline? other) =>
        one is { } a && other is { } b ? (a._ends <= b._ends ? a : b) : one ?? other;
}
