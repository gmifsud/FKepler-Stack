using Kepler.Contracts;

namespace Kepler.Calls;

/// <summary>One call.</summary>
public sealed record Invocation(Operation Operation, IReadOnlyList<object?> Arguments, CallContext Context);

/// <summary>Port: calls an operation, wherever it is provided.</summary>
public interface ICallInvoker
{
    /// <returns>The result, or null for an operation without one.</returns>
    /// <exception cref="KeplerException">The call failed. An exception that the operation declares is thrown as itself.</exception>
    /// <exception cref="OperationCanceledException">The caller cancelled it. It may have run.</exception>
    Task<object?> InvokeAsync(Invocation invocation, CancellationToken cancellationToken = default);
}
