using System.Collections.Frozen;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using Kepler.Contracts;

namespace Kepler.Calls;

/// <summary>Implements a service interface by calling its provider.</summary>
[SuppressMessage("Performance", "CA1852", Justification = "DispatchProxy derives from this class")]
public class ServiceProxy : DispatchProxy
{
    private static readonly MethodInfo ConvertMethod = typeof(ServiceProxy).GetMethod(nameof(ConvertAsync), BindingFlags.NonPublic | BindingFlags.Static)!;

    private ICallInvoker _invoker = null!;
    private FrozenDictionary<MethodInfo, Call> _calls = null!;

    private sealed record Call(Operation Operation, Func<Task<object?>, Task> Convert);

    public static object Create(ServiceContract contract, ICallInvoker invoker)
    {
        ArgumentNullException.ThrowIfNull(contract);
        ArgumentNullException.ThrowIfNull(invoker);
        var proxy = Create(contract.Interface, typeof(ServiceProxy));
        var implementation = (ServiceProxy)proxy;
        implementation._invoker = invoker;
        implementation._calls = contract.Operations.ToFrozenDictionary(operation => operation.Method!, operation => new Call(operation, Conversion(operation)));
        return proxy;
    }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        var (operation, convert) = _calls[targetMethod!];
        var arguments = args ?? [];
        var cancellation = arguments.Length > operation.Parameters.Count ? (CancellationToken)arguments[^1]! : CancellationToken.None;
        return convert(_invoker.InvokeAsync(new Invocation(operation, [.. arguments.Take(operation.Parameters.Count)], CallContext.Current), cancellation));
    }

    private static Func<Task<object?>, Task> Conversion(Operation operation) => operation.Result is { } result
        ? ConvertMethod.MakeGenericMethod(result.Type).CreateDelegate<Func<Task<object?>, Task>>()
        : call => call;

    private static async Task<T> ConvertAsync<T>(Task<object?> call) => (T)(await call.ConfigureAwait(false))!;
}
