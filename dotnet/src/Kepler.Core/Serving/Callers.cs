namespace Kepler.Serving;

/// <summary>
/// Shares out what a node has among its callers. Each may hold at most <see cref="Greed"/> times what is free at that moment. So a
/// caller that is alone gets nearly all of it, the shares shrink by themselves as more callers come, and something is always left
/// for the next one. With <c>k</c> callers that take all they can, each ends up with <c>4 / (1 + 4k)</c> of the whole.
/// </summary>
/// <remarks>Known from switches as the dynamic threshold of Choudhury and Hahne (1998).</remarks>
internal sealed class Callers(ServerLimits limits)
{
    private const int Greed = 4;

    // One for everything: a decision depends on the caller and on the whole at once. It is held for a few instructions only
    private readonly Lock _gate = new();
    private readonly Dictionary<string, Caller> _known = new(StringComparer.Ordinal);
    private readonly Pool _requests = new(limits.Requests);
    private readonly Pool _requestBytes = new(limits.RequestBytes);
    private readonly Pool _replyBytes = new(limits.ReplyBytes);

    public long RequestBytes => Volatile.Read(ref _requestBytes.Held);

    public long ReplyBytes => Volatile.Read(ref _replyBytes.Held);

    /// <summary>How many there are. For tests: it must not grow with those that have gone.</summary>
    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _known.Count;
            }
        }
    }

    /// <summary>A connection has begun. Call <see cref="Leave"/> when it has ended.</summary>
    /// <param name="peer">As <c>address:port</c>. All connections from the same address are one caller.</param>
    public Caller Join(string peer)
    {
        // The port is what comes last, also after an IPv6 address
        var address = peer.LastIndexOf(':') is >= 0 and var port ? peer[..port] : peer;
        lock (_gate)
        {
            if (!_known.TryGetValue(address, out var caller))
            {
                _known.Add(address, caller = new Caller(address));
            }

            caller.Uses++;
            return caller;
        }
    }

    public void Leave(Caller caller)
    {
        lock (_gate)
        {
            End(caller);
        }
    }

    /// <returns>False if the caller, or the node, has too much to do. Otherwise it must be given back.</returns>
    public bool TryTakeRequest(Caller caller, int bytes)
    {
        lock (_gate)
        {
            if (!_requests.Has(1, caller.Requests) || !_requestBytes.Has(bytes, caller.RequestBytes))
            {
                return false;
            }

            _requests.Held++;
            _requestBytes.Held += bytes;
            caller.Requests++;
            caller.RequestBytes += bytes;
            // A caller that hangs up and comes back must find what it still holds
            caller.Uses++;
            return true;
        }
    }

    public void GiveBackRequest(Caller caller, int bytes)
    {
        lock (_gate)
        {
            _requests.Held--;
            _requestBytes.Held -= bytes;
            caller.Requests--;
            caller.RequestBytes -= bytes;
            End(caller);
        }
    }

    /// <summary>Room for a result until it is sent. Take it only while the request is held.</summary>
    public bool TryTakeReply(Caller caller, int bytes)
    {
        lock (_gate)
        {
            if (!_replyBytes.Has(bytes, caller.ReplyBytes))
            {
                return false;
            }

            _replyBytes.Held += bytes;
            caller.ReplyBytes += bytes;
            return true;
        }
    }

    public void GiveBackReply(Caller caller, int bytes)
    {
        lock (_gate)
        {
            _replyBytes.Held -= bytes;
            caller.ReplyBytes -= bytes;
        }
    }

    private void End(Caller caller)
    {
        if (--caller.Uses == 0)
        {
            _known.Remove(caller.Address);
        }
    }

    /// <summary>What one address holds. Belongs to the lock of <see cref="Callers"/>.</summary>
    public sealed class Caller(string address)
    {
        public string Address => address;

        /// <summary>Its connections, and its requests that are worked on.</summary>
        public int Uses;

        public long Requests;

        public long RequestBytes;

        public long ReplyBytes;
    }

    private sealed class Pool(long limit)
    {
        public long Held;

        /// <summary>Whoever holds nothing can have anything that fits: otherwise large items would never get through.</summary>
        public bool Has(long amount, long own)
        {
            var free = limit - Held - amount;
            // The same as own + amount <= Greed * free, which could overflow
            return free >= 0 && (own == 0 || (own + amount - 1) / Greed < free);
        }
    }
}
