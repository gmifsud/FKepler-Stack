using Kepler.Contracts;

namespace Kepler.Calls;

/// <summary>
/// Calls operations without their contract. The provider must allow it, in Java with <c>@Generic</c>. Results of types that
/// are not registered arrive as maps of their fields. See docs/dotnet-port/wire-contract.md § Generic calls.
/// </summary>
/// <param name="types">Must hold <see cref="WireTypes"/>.</param>
public sealed class GenericClient(ICallInvoker invoker, TypeCatalogue types)
{
    internal const string Marker = "com.kepler.generic.reflect.impl.defaultdelegate.delegate";
    private const string MarkerValue = "generic_reflect";

    /// <summary>What carries the arguments.</summary>
    public static IReadOnlyList<Type> WireTypes { get; } = [typeof(PositionalArguments), typeof(NamedArguments)];

    /// <param name="parameterTypes">The Java types of the operation's parameters, such as <c>java.lang.String</c>.</param>
    public Task<object?> InvokeAsync(ServiceKey service, string operation, IReadOnlyList<string> parameterTypes, IReadOnlyList<object?> arguments, CancellationToken cancellationToken = default) =>
        InvokeAsync(service, operation, new PositionalArguments { Types = [.. parameterTypes], Values = [.. arguments] }, cancellationToken);

    /// <param name="arguments">By parameter name. A Java provider knows the names only if it was compiled with debug information.</param>
    public Task<object?> InvokeAsync(ServiceKey service, string operation, IReadOnlyDictionary<string, object?> arguments, CancellationToken cancellationToken = default) =>
        InvokeAsync(service, operation, new NamedArguments { Values = new Dictionary<string, object?>(arguments) }, cancellationToken);

    private Task<object?> InvokeAsync<T>(ServiceKey service, string operation, T arguments, CancellationToken cancellationToken) where T : class => invoker.InvokeAsync(
        new Invocation(new Operation(service, operation, null, [types.Shape(typeof(T))], types.GenericResult, []), [arguments], CallContext.Current.With(Marker, MarkerValue)),
        cancellationToken);

    [KeplerType("com.kepler.generic.reflect.impl.DelegateArgs")]
    internal sealed class PositionalArguments
    {
        [KeplerName("classes")]
        public string[]? Types { get; set; }

        [KeplerName("args")]
        public object?[]? Values { get; set; }
    }

    [KeplerType("com.kepler.generic.reflect.impl.DelegateBean")]
    internal sealed class NamedArguments
    {
        [KeplerName("args")]
        public Dictionary<string, object?>? Values { get; set; }
    }
}
