namespace Kepler.Serving;

/// <summary>
/// A token for a service. Whoever cancels it does not wait for the code that the service has registered for that, and does not
/// get its exceptions. With an ordinary linked token, one service could hold up or break the end of all the others.
/// </summary>
internal sealed class IsolatedCancellation : IDisposable
{
    // Not disposed: it has no timer, and its callbacks may still run
    private readonly CancellationTokenSource _source = new();
    private readonly CancellationTokenRegistration _parent;
    private readonly IServerObserver _observer;

    /// <param name="observer">Hears of the exceptions instead.</param>
    /// <param name="parent">Cancels this one as well.</param>
    public IsolatedCancellation(IServerObserver observer, CancellationToken parent)
    {
        _observer = observer;
        _parent = parent.UnsafeRegister(static self => ((IsolatedCancellation)self!).Cancel(), this);
    }

    public CancellationToken Token => _source.Token;

    public void Cancel() => _ = CancelAsync();

    /// <summary>Lets go of the parent.</summary>
    public void Dispose() => _parent.Unregister();

    private async Task CancelAsync()
    {
        try
        {
            await _source.CancelAsync().ConfigureAwait(false);
        }
#pragma warning disable CA1031 // It comes from the service, and nobody waits for it
        catch (Exception failure)
#pragma warning restore CA1031
        {
            _observer.CancellationFailed(failure);
        }
    }
}
