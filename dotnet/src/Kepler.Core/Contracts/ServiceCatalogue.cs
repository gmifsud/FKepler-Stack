using System.Collections.Frozen;
using System.Reflection;

namespace Kepler.Contracts;

/// <summary>One method of a service.</summary>
public sealed class Operation
{
    /// <summary>The request format has four bits for the number of arguments.</summary>
    public const int MaxParameters = 15;

    internal Operation(ServiceKey service, string name, MethodInfo? method, IReadOnlyList<TypeShape> parameters, TypeShape? result, IReadOnlyList<TypeShape> faults)
    {
        Service = service;
        Name = name;
        Method = method;
        Parameters = parameters;
        Result = result;
        Faults = faults;
        FullName = method is null ? null : $"{service.Name}/{name}";
    }

    public ServiceKey Service { get; }

    /// <summary>The Java method's name.</summary>
    public string Name { get; }

    /// <summary>Null for a generic call, which has no contract.</summary>
    public MethodInfo? Method { get; }

    /// <summary>The parameters that travel. A <see cref="CancellationToken"/> does not.</summary>
    public IReadOnlyList<TypeShape> Parameters { get; }

    /// <summary>Null for an operation without a result.</summary>
    public TypeShape? Result { get; }

    public IReadOnlyList<TypeShape> Faults { get; }

    /// <summary>For telemetry, with the service. Null for a generic call: its name can come from anywhere.</summary>
    internal string? FullName { get; }

    public bool IsIdempotent { get; internal init; }

    public bool IsOneWay { get; internal init; }

    /// <summary>Null for an operation that goes to one instance or to all.</summary>
    internal KeplerForkJoinAttribute? ForkJoin { get; init; }

    internal bool IsBroadcast { get; init; }

    /// <summary>How many instances compete. Null if the operation does not ask for it.</summary>
    internal int? CompeteSpan { get; init; }

    /// <summary>The Java names of <see cref="Parameters"/>. Only generic calls and messages use them. Empty without a contract.</summary>
    public IReadOnlyList<string> ParameterNames { get; internal init; } = [];

    /// <summary>What <see cref="KeplerGenericAttribute"/> says. Null without one.</summary>
    internal bool? AcceptsGenericCalls { get; init; }

    internal IReadOnlyList<Type> ExpectedFailures { get; init; } = [];

    /// <summary>Whether a failure is marked as an ordinary outcome, with <see cref="KeplerExpectedAttribute"/>.</summary>
    public bool Expects(Exception failure)
    {
        ArgumentNullException.ThrowIfNull(failure);
        return ExpectedFailures.Any(expected => expected.IsInstanceOfType(failure)) || failure.GetType().IsDefined(typeof(KeplerExpectedAttribute), inherit: true);
    }

    public override string ToString() => $"{Service}.{Name}({string.Join(", ", Parameters.Select(parameter => parameter.JavaName))})";
}

/// <summary>A service interface and its operations.</summary>
public sealed record ServiceContract(ServiceKey Key, Type Interface, IReadOnlyList<Operation> Operations);

/// <summary>The services a node calls or provides. Immutable: built once, when the node starts.</summary>
public sealed class ServiceCatalogue
{
    private readonly FrozenDictionary<ServiceKey, ServiceContract> _byKey;

    /// <param name="interfaces">Interfaces with <see cref="KeplerServiceAttribute"/>.</param>
    /// <param name="knownTypes">Types that contracts use only through <see cref="object"/> or a base class.</param>
    /// <exception cref="ContractException">A contract cannot be mapped to Java.</exception>
    public ServiceCatalogue(IEnumerable<Type> interfaces, IEnumerable<Type>? knownTypes = null)
    {
        ArgumentNullException.ThrowIfNull(interfaces);
        var problems = new List<string>();
        var types = new TypeCatalogue.Builder(problems);
        var contracts = interfaces.Distinct().Select(type => ReadContract(type, types, problems)).OfType<ServiceContract>().ToList();
        foreach (var type in knownTypes ?? [])
        {
            types.Add(type, "a known type");
        }

        foreach (var clash in contracts.GroupBy(contract => contract.Key).Where(group => group.Count() > 1))
        {
            problems.Add($"{string.Join(" and ", clash.Select(contract => contract.Interface))} are both {clash.Key}");
        }

        Types = types.Build();
        _byKey = contracts.ToFrozenDictionary(contract => contract.Key);
    }

    public TypeCatalogue Types { get; }

    public IReadOnlyCollection<ServiceContract> Contracts => _byKey.Values;

    public ServiceContract? Find(ServiceKey key) => _byKey.GetValueOrDefault(key);

    /// <summary>The key of a service interface. Null if it has no <see cref="KeplerServiceAttribute"/> with a name.</summary>
    public static ServiceKey? KeyOf(Type type) =>
        type.GetCustomAttribute<KeplerServiceAttribute>() is { Name.Length: > 0 } service ? new ServiceKey(service.Name, service.Version, service.Catalog) : null;

    private static ServiceContract? ReadContract(Type type, TypeCatalogue.Builder types, List<string> problems)
    {
        if (KeyOf(type) is not { } key)
        {
            problems.Add($"{type} has no [KeplerService(\"its Java name\")]");
            return null;
        }

        var operations = type.GetInterfaces().Append(type).SelectMany(each => each.GetMethods()).Select(method => ReadOperation(key, method, types, problems)).OfType<Operation>().ToList();
        // Java accepts a boxed argument for a primitive parameter, so int and Integer do not tell two overloads apart
        foreach (var clash in operations.GroupBy(operation => $"{operation.Name}({string.Join(", ", operation.Parameters.Select(parameter => parameter.BoxedJavaName))})").Where(group => group.Count() > 1))
        {
            problems.Add($"{type} has more than one operation {clash.Key}");
        }

        return new ServiceContract(key, type, operations);
    }

    private static Operation? ReadOperation(ServiceKey service, MethodInfo method, TypeCatalogue.Builder types, List<string> problems)
    {
        var place = $"{method.DeclaringType}.{method.Name}";
        var parameters = method.GetParameters();
        if (parameters is [.., { ParameterType: var last }] && last == typeof(CancellationToken))
        {
            parameters = parameters[..^1];
        }

        if (method.IsGenericMethod)
        {
            problems.Add($"{place} is generic");
            return null;
        }

        if (parameters.Length > Operation.MaxParameters)
        {
            problems.Add($"{place} has {parameters.Length} parameters. The request format allows {Operation.MaxParameters}");
        }

        Type? resultType = null;
        if (method.ReturnType.IsGenericType && method.ReturnType.GetGenericTypeDefinition() == typeof(Task<>))
        {
            resultType = method.ReturnType.GetGenericArguments()[0];
        }
        else if (method.ReturnType != typeof(Task))
        {
            problems.Add($"{place} must return Task or Task<T>");
            return null;
        }

        var shapes = parameters.Select(parameter => types.Add(parameter.ParameterType, $"parameter {parameter.Name} of {place}")).ToList();
        var names = parameters.Select(parameter => parameter.GetCustomAttribute<KeplerNameAttribute>()?.Name ?? parameter.Name!).ToList();
        if (names.Distinct().Count() != names.Count)
        {
            problems.Add($"{place} has two parameters with the same Java name");
        }

        var result = resultType is null ? null : types.Add(resultType, $"the result of {place}");
        var faults = new List<TypeShape?>();
        foreach (var fault in method.GetCustomAttributes<KeplerFaultAttribute>().Select(attribute => attribute.Fault))
        {
            if (typeof(Exception).IsAssignableFrom(fault))
            {
                faults.Add(types.Add(fault, $"a fault of {place}"));
            }
            else
            {
                problems.Add($"{fault}, a fault of {place}, is not an exception");
            }
        }

        var isOneWay = method.IsDefined(typeof(KeplerOneWayAttribute));
        if (isOneWay && (resultType is not null || faults.Count > 0))
        {
            problems.Add($"{place} is one-way, so it can have neither a result nor a fault");
        }

        var forkJoin = method.GetCustomAttribute<KeplerForkJoinAttribute>();
        var isBroadcast = method.IsDefined(typeof(KeplerBroadcastAttribute));
        if (forkJoin is not null && isBroadcast)
        {
            problems.Add($"{place} cannot be both a fork/join and a broadcast");
        }
        else if (forkJoin is not null && resultType is null)
        {
            problems.Add($"{place} is a fork/join, so it must return something to join");
        }
        else if (forkJoin is { Join: KeplerForkJoinAttribute.Collections } && result is { Collection: null })
        {
            problems.Add($"{place} returns {resultType}, but '{KeplerForkJoinAttribute.Collections}' joins only arrays, lists, sets and maps");
        }
        else if (isBroadcast && resultType is not null)
        {
            problems.Add($"{place} is a broadcast, so it must not return anything");
        }

        var competeSpan = method.GetCustomAttribute<KeplerCompeteAttribute>()?.Span;
        if (competeSpan is not null && (forkJoin is not null || isBroadcast))
        {
            problems.Add($"{place} cannot compete and be a fork/join or a broadcast");
        }
        else if (competeSpan is not null && (isOneWay || !method.IsDefined(typeof(KeplerIdempotentAttribute))))
        {
            problems.Add($"{place} runs on several instances, so it must be idempotent, and it cannot be one-way");
        }
        else if (competeSpan < 1)
        {
            problems.Add($"{place} must compete on one instance at least");
        }

        var expected = method.GetCustomAttribute<KeplerExpectedAttribute>()?.Failures;
        if (expected is { Count: 0 } || expected?.Any(failure => !typeof(Exception).IsAssignableFrom(failure)) == true)
        {
            problems.Add($"{place} must name the exceptions that it expects");
        }

        // A null shape has already been recorded as a problem, so the catalogue will not be built
        return shapes.Contains(null) || faults.Contains(null) ? null : new Operation(service, OperationName(method), method, shapes!, result, faults!)
            {
                IsIdempotent = method.IsDefined(typeof(KeplerIdempotentAttribute)),
                IsOneWay = isOneWay,
                ForkJoin = forkJoin,
                IsBroadcast = isBroadcast,
                CompeteSpan = competeSpan,
                ParameterNames = names,
                AcceptsGenericCalls = method.GetCustomAttribute<KeplerGenericAttribute>()?.IsOpen,
                ExpectedFailures = expected ?? [],
            };
    }

    private static string OperationName(MethodInfo method) =>
        method.GetCustomAttribute<KeplerNameAttribute>()?.Name
        ?? TypeCatalogue.LowerFirst(method.Name.Length > "Async".Length && method.Name.EndsWith("Async", StringComparison.Ordinal) ? method.Name[..^"Async".Length] : method.Name);
}
