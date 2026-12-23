using Kepler.Calls;
using Kepler.Contracts;
using Kepler.Messages;

namespace Kepler.Serving;

/// <summary>
/// Port: hears of what goes wrong while serving. The caller of a service learns only a code, so this is where the details go.
/// Exceptions that an observer throws are dropped.
/// </summary>
public interface IServerObserver
{
    /// <summary>A service threw an exception that its operation does not declare, or returned what cannot be sent.</summary>
    void OperationFailed(Operation operation, Exception failure);

    /// <summary>A request was answered with a code, without running anything.</summary>
    /// <param name="cause">What was wrong with the request, if that was an exception.</param>
    void RequestRefused(string peer, RequestHead request, FailureCode code, string reason, Exception? cause);

    /// <summary>A request cannot be answered, because it is not readable enough to know which call it belongs to.</summary>
    void RequestLost(string peer, PayloadException failure);

    void ConnectionRefused(string peer, string reason);

    /// <summary>The connection broke, or the peer broke its rules.</summary>
    void ConnectionFailed(string peer, Exception failure);

    /// <summary>No connection can be accepted. Told once, until it works again.</summary>
    void AcceptFailed(Exception failure);

    /// <summary>Code that a service had registered for the end of a call threw an exception.</summary>
    void CancellationFailed(Exception failure);

    /// <summary>The time for running calls was over when the node stopped.</summary>
    void CallsAbandoned(int count);
}
