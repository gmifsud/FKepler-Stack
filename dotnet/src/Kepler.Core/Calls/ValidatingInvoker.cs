using System.Diagnostics;
using Kepler.Telemetry;
using Kepler.Validation;

namespace Kepler.Calls;

/// <summary>Checks the arguments of a call before anything else happens to it, so that an invalid one uses up nothing and is never repeated.</summary>
public sealed class ValidatingInvoker(ICallInvoker next, RequestValidation validation, TimeProvider time, NodeTelemetry telemetry) : ICallInvoker
{
    public Task<object?> InvokeAsync(Invocation invocation, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(invocation);
        Task<object?>? refused = null;
        try
        {
            if (validation.Check(invocation.Operation, invocation.Arguments, cancellationToken) is { } violations)
            {
                refused = Task.FromException<object?>(new KeplerException(FailureCode.InvalidArgument, violations));
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            refused = Task.FromCanceled<object?>(cancellationToken);
        }
#pragma warning disable CA1031 // Validators can throw anything. The caller is the application itself, so it may know what
        catch (Exception failure)
#pragma warning restore CA1031
        {
            refused = Task.FromException<object?>(new KeplerException(FailureCode.Internal, "A validator failed", failure));
        }

        if (refused is null)
        {
            return next.InvokeAsync(invocation, cancellationToken);
        }

        // Measured like any other call, or nobody would see why the application fails
        return telemetry.ObservesCalls ? telemetry.CallAsync(invocation, ActivityKind.Client, time, _ => refused) : refused;
    }
}
