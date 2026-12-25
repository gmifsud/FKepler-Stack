namespace Kepler.Routing;

/// <summary>What a call says about the instance that it went to.</summary>
internal enum Verdict
{
    /// <summary>Nothing. For example because the caller gave up early, or the instance refused the call as one too many.</summary>
    None,

    /// <summary>It answers.</summary>
    Good,

    /// <summary>It did not answer in time, or the connection was lost.</summary>
    Bad,
}

/// <summary>What the end of a call has changed.</summary>
internal enum Change
{
    None,

    /// <summary>No more calls. Not reported when a trial fails and it only stays so.</summary>
    Opened,

    Closed,
}

/// <summary>
/// Keeps the calls to one service away from an instance that does not answer them. After some failures in a row it opens. After a
/// pause one call at a time may try the instance, and decides: it closes, or stays open for a longer pause.
/// </summary>
internal sealed class Breaker(Backoff pauses, TimeProvider time, Random random)
{
    private readonly Lock _gate = new();
    // Closed if zero
    private int _openings;
    private int _failures;
    private long _opened;
    private TimeSpan _pause;
    private bool _isTrying;
    // Results from before the last change say nothing about the time after it
    private int _epoch;

    /// <summary>Whether a call may go to the instance now. Another call can be faster, so <see cref="TryEnter"/> decides.</summary>
    public bool IsOpen
    {
        get
        {
            lock (_gate)
            {
                return IsClosedToAll;
            }
        }
    }

    private bool IsClosedToAll => _openings > 0 && (_isTrying || time.GetElapsedTime(_opened) < _pause);

    /// <returns>What <see cref="Leave"/> needs. Null if the call may not go to the instance.</returns>
    public Pass? TryEnter()
    {
        lock (_gate)
        {
            if (IsClosedToAll)
            {
                return null;
            }

            _isTrying = _openings > 0;
            return new Pass(_epoch);
        }
    }

    /// <summary>Must be called once for every pass, or the instance may get no calls ever again.</summary>
    /// <param name="limit">So many failures in a row open it. The caller says so, because a push can change it.</param>
    public Change Leave(Pass pass, Verdict verdict, int limit)
    {
        lock (_gate)
        {
            if (pass.Epoch != _epoch)
            {
                return Change.None;
            }

            var wasTrying = _isTrying;
            _isTrying = false;
            switch (verdict)
            {
                case Verdict.Good when wasTrying:
                    _openings = 0;
                    _epoch++;
                    return Change.Closed;
                case Verdict.Good:
                    _failures = 0;
                    return Change.None;
                case Verdict.Bad when wasTrying || ++_failures >= limit:
                    _failures = 0;
                    _openings++;
                    _epoch++;
                    _opened = time.GetTimestamp();
                    _pause = pauses.After(_openings, random);
                    return wasTrying ? Change.None : Change.Opened;
                default:
                    return Change.None;
            }
        }
    }

    public readonly record struct Pass(int Epoch);
}
