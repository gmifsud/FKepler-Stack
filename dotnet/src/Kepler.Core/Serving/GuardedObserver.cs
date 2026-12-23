using Kepler.Calls;
using Kepler.Contracts;
using Kepler.Messages;

namespace Kepler.Serving;

/// <summary>Drops what an observer throws. A log that fails must not cost a caller its reply, or the node its connections.</summary>
internal sealed class GuardedObserver(IServerObserver observer) : IServerObserver
{
    public void OperationFailed(Operation operation, Exception failure) => Tell(() => observer.OperationFailed(operation, failure));

    public void RequestRefused(string peer, RequestHead request, FailureCode code, string reason, Exception? cause) =>
        Tell(() => observer.RequestRefused(peer, request, code, reason, cause));

    public void RequestLost(string peer, PayloadException failure) => Tell(() => observer.RequestLost(peer, failure));

    public void ConnectionRefused(string peer, string reason) => Tell(() => observer.ConnectionRefused(peer, reason));

    public void ConnectionFailed(string peer, Exception failure) => Tell(() => observer.ConnectionFailed(peer, failure));

    public void AcceptFailed(Exception failure) => Tell(() => observer.AcceptFailed(failure));

    public void CancellationFailed(Exception failure) => Tell(() => observer.CancellationFailed(failure));

    public void CallsAbandoned(int count) => Tell(() => observer.CallsAbandoned(count));

    private static void Tell(Action what)
    {
        try
        {
            what();
        }
#pragma warning disable CA1031 // The observer is where failures are reported, so there is nobody left to tell
        catch (Exception)
#pragma warning restore CA1031
        {
        }
    }
}
