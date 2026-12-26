namespace Kepler;

/// <summary>Marks an interface as a service that Java knows as <paramref name="name"/>.</summary>
[AttributeUsage(AttributeTargets.Interface)]
public sealed class KeplerServiceAttribute(string name) : Attribute
{
    /// <summary>The Java interface's binary name.</summary>
    public string Name { get; } = name;

    public string Version { get; init; } = "";

    public string Catalog { get; init; } = "";
}

/// <summary>Gives a class, enum or exception the Java binary name that identifies it on the wire.</summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Enum)]
public sealed class KeplerTypeAttribute(string name) : Attribute
{
    public string Name { get; } = name;
}

/// <summary>
/// Overrides the Java name of a method, parameter, property or enum member. By default a method loses its <c>Async</c> suffix,
/// and methods and properties start in lower case. Parameters and enum members keep their name.
/// </summary>
[AttributeUsage(AttributeTargets.Method | AttributeTargets.Parameter | AttributeTargets.Property | AttributeTargets.Field)]
public sealed class KeplerNameAttribute(string name) : Attribute
{
    public string Name { get; } = name;
}

/// <summary>Leaves a property out of the Java type.</summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field)]
public sealed class KeplerIgnoreAttribute : Attribute;

/// <summary>
/// Limits the calls that a service runs at once, if <c>com.kepler.queue.impl.queueexecutorimpl.actived</c> is on. A call beyond both
/// numbers is refused with <c>RESOURCE_EXHAUSTED</c>.
/// </summary>
[AttributeUsage(AttributeTargets.Class)]
public sealed class KeplerQueueAttribute : Attribute
{
    /// <summary>The most calls that run. Zero for the setting.</summary>
    public int Max { get; init; }

    /// <summary>The most calls that wait. Zero for the setting.</summary>
    public int Queue { get; init; }
}

/// <summary>
/// Repeating the operation does no harm, so a call may be repeated even if the first attempt may have run.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class KeplerIdempotentAttribute : Attribute;

/// <summary>
/// The caller does not wait for the operation. Its task completes when the request is on its way, so the caller never learns of a failure.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class KeplerOneWayAttribute : Attribute;

/// <summary>
/// Sends a call to one instance for each entry of <c>com.kepler.invoker.forkjoin.impl.forkjoininvoker.tags</c>, and makes one result
/// of theirs. If one of them fails, so does the call. Needs <c>com.kepler.invoker.forkjoin.impl.forkjoininvoker.actived</c>.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class KeplerForkJoinAttribute : Attribute
{
    /// <summary>The same arguments for all.</summary>
    public const string EqualArguments = "equals";

    /// <summary>Appends arrays, lists and sets, and merges maps, in the order of the tags. The last one wins in a map.</summary>
    public const string Collections = "complex";

    /// <summary>What makes the arguments of each instance: <see cref="EqualArguments"/>, or a name that the application registers.</summary>
    public string Fork { get; init; } = EqualArguments;

    /// <summary>What makes one result out of all: <see cref="Collections"/>, or a name that the application registers.</summary>
    public string Join { get; init; } = Collections;
}

/// <summary>
/// Sends a call to every instance that the registry lists when it begins. If one of them fails, the others still get it, and then the
/// call fails. Needs <c>com.kepler.invoker.impl.broadcastinvoker.actived</c>.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class KeplerBroadcastAttribute : Attribute;

/// <summary>
/// Sends a call to several instances at once, and takes the first answer: a result, or an exception that the operation declares. It
/// multiplies the load by <see cref="Span"/>, also when nothing is slow. Needs <c>com.kepler.invoker.impl.competeinvoker.actived</c>,
/// and is an ordinary call otherwise. Several instances run it, so it needs a <see cref="KeplerIdempotentAttribute"/>, too.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class KeplerCompeteAttribute : Attribute
{
    /// <summary>How many different instances, if there are so many. <c>com.kepler.invoker.impl.competeinvoker.span</c> goes first.</summary>
    public required int Span { get; init; }
}

/// <summary>
/// Lets callers without the contract call the operation. They can find it by the names of its parameters, so to rename one
/// breaks them.
/// </summary>
/// <param name="isOpen">False to refuse them, even if <c>com.kepler.generic.reflect.analyse.impl.defaultanalyser.automatic</c> opens all operations.</param>
[AttributeUsage(AttributeTargets.Method)]
public sealed class KeplerGenericAttribute(bool isOpen = true) : Attribute
{
    public bool IsOpen { get; } = isOpen;
}

/// <summary>
/// Marks a failure as an ordinary outcome: it does not count as an error, and is logged for debugging only. Its caller sees no
/// difference. On an exception, it holds for every operation. On an operation, name the exceptions.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class KeplerExpectedAttribute(params Type[] failures) : Attribute
{
    /// <summary>For an operation only. Includes derived exceptions.</summary>
    public IReadOnlyList<Type> Failures { get; } = failures;
}

/// <summary>Declares an exception that the operation sends to its caller, like a Java <c>throws</c> clause.</summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = true)]
public sealed class KeplerFaultAttribute(Type fault) : Attribute
{
    public Type Fault { get; } = fault;
}
