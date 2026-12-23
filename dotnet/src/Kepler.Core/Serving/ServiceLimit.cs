namespace Kepler.Serving;

/// <summary>Limits how many calls one service runs at once, and how many more wait for their turn. So a slow service cannot use up the node.</summary>
/// <param name="running">The most calls that run.</param>
/// <param name="waiting">The most calls that wait.</param>
#pragma warning disable CA1001 // A semaphore that is only waited for asynchronously holds nothing that must be released
public sealed class ServiceLimit(int running, int waiting)
#pragma warning restore CA1001
{
    private readonly SemaphoreSlim _turns = new(running, running);
    private long _inside;
    private int _waiting;

    /// <summary>The calls that wait now.</summary>
    public int Waiting => Volatile.Read(ref _waiting);

    /// <returns>Null if too many wait already. Otherwise it must be disposed when the call has ended.</returns>
    internal Place? TryJoin() => Admission.TryAdd(ref _inside, 1, (long)running + waiting) ? new Place(this) : null;

    internal sealed class Place(ServiceLimit limit) : IDisposable
    {
        private bool _hasTurn;

        /// <summary>Completes when the call may run: first come, first served.</summary>
        /// <exception cref="OperationCanceledException">The call has ended before its turn.</exception>
        public async Task TurnAsync(CancellationToken cancellationToken)
        {
            var turn = limit._turns.WaitAsync(cancellationToken);
            if (!turn.IsCompleted)
            {
                Interlocked.Increment(ref limit._waiting);
                try
                {
                    await turn.ConfigureAwait(false);
                }
                finally
                {
                    Interlocked.Decrement(ref limit._waiting);
                }
            }

            await turn.ConfigureAwait(false);
            _hasTurn = true;
            // The turn can come from a call that was cancelled a moment before this one
            cancellationToken.ThrowIfCancellationRequested();
        }

        public void Dispose()
        {
            // The place first: whoever gets the turn has one already, and the next one can join at once
            Interlocked.Decrement(ref limit._inside);
            if (_hasTurn)
            {
                limit._turns.Release();
            }
        }
    }
}
