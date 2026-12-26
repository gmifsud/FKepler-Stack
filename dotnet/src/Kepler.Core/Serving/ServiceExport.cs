using System.Collections.Frozen;
using System.Reflection;
using Kepler.Configuration;
using Kepler.Contracts;
using Kepler.Validation;

namespace Kepler.Serving;

/// <summary>Runs a call with an instance of the service, and releases the instance afterwards.</summary>
public delegate Task<object?> ServiceActivation(Func<object, Task<object?>> call);

/// <summary>What the settings say about calls to one service that this node provides.</summary>
/// <param name="FollowsBudgets">Whether a call ends when its caller has no time left.</param>
/// <param name="Tag">What this node is preferred for.</param>
public sealed record ExportRules(AccessPolicy Access, bool FollowsBudgets = true, string Tag = "")
{
    public static ExportRules Open { get; } = new(AccessPolicy.Open);
}

/// <summary>A service that this node provides under one key.</summary>
public sealed class ServiceExport
{
    private readonly FrozenDictionary<Operation, Body> _bodies;

    private readonly FrozenDictionary<string, string> _names;

    private readonly Derived<ExportRules>? _rules;

    private delegate Task<object?> Body(object service, IReadOnlyList<object?> arguments, CancellationToken cancellationToken);

    /// <param name="key">Need not be the contract's own key: a service can have aliases and several versions.</param>
    /// <param name="rules">Null if everyone may call the service, whatever the settings say.</param>
    public ServiceExport(ServiceKey key, ServiceContract contract, ServiceActivation activation, Derived<ExportRules>? rules = null)
    {
        ArgumentNullException.ThrowIfNull(contract);
        Key = key;
        Contract = contract;
        Activation = activation;
        _rules = rules;
        _names = contract.Operations.Select(operation => operation.Name).Distinct().ToFrozenDictionary(name => name, name => $"{key.Name}/{name}");
        _bodies = contract.Operations.ToFrozenDictionary(operation => operation, CreateBody);
    }

    public ServiceKey Key { get; }

    public ServiceContract Contract { get; }

    /// <summary>To be read once for each call, because a push can change them.</summary>
    public ExportRules Rules => _rules?.Now ?? ExportRules.Open;

    /// <summary>The configuration profile of the service.</summary>
    public string? Profile { get; init; }

    /// <summary>How many calls may run and wait. Null for as many as the node allows.</summary>
    public ServiceLimit? Limit { get; init; }

    /// <summary>Checks the arguments before the service sees them. Null if nobody does.</summary>
    public RequestValidation? Validation { get; init; }

    private ServiceActivation Activation { get; }

    /// <param name="read">What the caller has read already.</param>
    internal ExportRules RulesFor(Settings read) => _rules?.For(read) ?? ExportRules.Open;

    /// <summary>False for a call without a contract, and for one with a contract that only resembles this one.</summary>
    internal bool Has(Operation operation) => _bodies.ContainsKey(operation);

    /// <summary>The name of an operation for telemetry, with the service. Null if there is none.</summary>
    internal string? FullNameOf(string operation) => _names.GetValueOrDefault(operation);

    /// <summary>Throws whatever the service throws.</summary>
    internal Task<object?> RunAsync(Operation operation, IReadOnlyList<object?> arguments, CancellationToken cancellationToken)
    {
        var body = _bodies[operation];
        return Activation(service => body(service, arguments, cancellationToken));
    }

    private static Body CreateBody(Operation operation)
    {
        var invoker = MethodInvoker.Create(operation.Method!);
        var takesToken = operation.Method!.GetParameters().Length > operation.Parameters.Count;
        Func<Task, Task<object?>> result = operation.Result is { } shape
            ? typeof(ServiceExport).GetMethod(nameof(ResultAsync), BindingFlags.NonPublic | BindingFlags.Static)!.MakeGenericMethod(shape.Type).CreateDelegate<Func<Task, Task<object?>>>()
            : NothingAsync;
        return (service, arguments, cancellationToken) =>
        {
            object?[] all = takesToken ? [.. arguments, cancellationToken] : [.. arguments];
            return result((Task)invoker.Invoke(service, all.AsSpan())!);
        };
    }

    private static async Task<object?> ResultAsync<T>(Task task) => await ((Task<T>)task).ConfigureAwait(false);

    private static async Task<object?> NothingAsync(Task task)
    {
        await task.ConfigureAwait(false);
        return null;
    }
}

/// <summary>Everything that this node provides.</summary>
public sealed class ServiceExports
{
    private readonly FrozenDictionary<ServiceKey, ServiceExport> _exports;

    /// <exception cref="ContractException">Two exports have the same key.</exception>
    public ServiceExports(IEnumerable<ServiceExport> exports)
    {
        var groups = exports.GroupBy(export => export.Key).ToList();
        var twice = groups.Where(same => same.Count() > 1).Select(same => $"{same.Key} is provided more than once").ToList();
        _exports = twice.Count == 0 ? groups.ToFrozenDictionary(same => same.Key, same => same.Single()) : throw new ContractException(twice);
    }

    public IEnumerable<ServiceExport> All => _exports.Values;

    public ServiceExport? Find(ServiceKey key) => _exports.GetValueOrDefault(key);
}
