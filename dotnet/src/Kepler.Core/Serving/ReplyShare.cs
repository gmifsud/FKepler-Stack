namespace Kepler.Serving;

/// <summary>What the results of one connection take up while they wait. One that does not read must not use up the room of all.</summary>
internal sealed class ReplyShare(Admission admission)
{
    private const int Part = 8;
    private const int Small = 4 * 1024;

    private long _held;

    /// <param name="held">What to <see cref="Release"/> afterwards.</param>
    public bool TryHold(int bytes, out int held)
    {
        held = 0;
        if (bytes <= Small)
        {
            return true;
        }

        // A single result may be larger than the share
        if (Interlocked.CompareExchange(ref _held, bytes, 0) != 0 && !Admission.TryAdd(ref _held, bytes, admission.Limits.ReplyBytes / Part))
        {
            return false;
        }

        if (!admission.TryHoldReply(bytes))
        {
            Interlocked.Add(ref _held, -bytes);
            return false;
        }

        held = bytes;
        return true;
    }

    public void Release(int held)
    {
        Interlocked.Add(ref _held, -held);
        admission.ReleaseReply(held);
    }
}
