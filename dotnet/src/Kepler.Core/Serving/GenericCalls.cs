using System.Text;
using Kepler.Calls;
using Kepler.Configuration;
using Kepler.Contracts;
using Kepler.Messages;

namespace Kepler.Serving;

/// <summary>A generic call that is not run. The message is for its caller, too.</summary>
internal sealed class RefusedCallException(FailureCode code, string message, Exception? inner = null) : Exception(message, inner)
{
    public FailureCode Code { get; } = code;
}

/// <summary>
/// Finds out what a caller without a contract wants. Its arguments come in an envelope of their own, and with fewer types
/// than the operation declares. See docs/dotnet-port/wire-contract.md § Generic calls.
/// </summary>
/// <param name="types">Must hold <see cref="GenericClient.WireTypes"/>.</param>
/// <param name="isEnabled">Whether any operation accepts generic calls.</param>
/// <param name="isAutomatic">Whether an operation without a <see cref="KeplerGenericAttribute"/> does.</param>
/// <param name="dateFormat">The .NET format of a date that comes as text.</param>
public sealed class GenericCalls(TypeCatalogue types, bool isEnabled, bool isAutomatic, string dateFormat, TimeProvider time)
{
    /// <summary>What means the same in Java and in .NET, apart from the letter for milliseconds.</summary>
    private static readonly string[] DateParts = ["yyyy", "MM", "M", "dd", "d", "HH", "H", "mm", "m", "ss", "s", "SSS"];

    /// <exception cref="InvalidSettingException">The date format is not one that .NET has, too.</exception>
    public static GenericCalls From(Settings settings, TypeCatalogue types, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return new(types, settings.Get(KeplerKeys.GenericEnabled), settings.Get(KeplerKeys.GenericAutomatic), FormatFrom(settings.Get(KeplerKeys.GenericDateFormat)), time);
    }

    internal string DateFormat => dateFormat;

    /// <summary>Whether operations accept generic calls without having been marked.</summary>
    public bool OpensAll => isEnabled && isAutomatic;

    internal static bool Is(RequestHead head) => head.Headers.GetValueOrDefault(GenericClient.Marker) == GenericClient.MarkerValue;

    /// <summary>Why no argument of the call needs to be read. Null if they do.</summary>
    internal RefusedCallException? Refuse(ServiceContract contract, RequestHead head)
    {
        var known = contract.Operations.Where(operation => operation.Name == head.Operation).ToList();
        return known.Count == 0 ? NotFound(head)
            : known.Exists(Accepts) ? null
            : Closed(head);
    }

    /// <summary>Reads the arguments, and finds the operation that they are for.</summary>
    /// <exception cref="PayloadException">They cannot be read.</exception>
    /// <exception cref="RefusedCallException">No operation fits, or more than one does, or it does not accept them.</exception>
    internal (Operation Operation, object?[] Arguments) Read(IPayloadCodec format, ReadOnlyMemory<byte> payload, ServiceContract contract, RequestHead head)
    {
        var (operation, values, names) = format.ReadArguments(payload, [types.Untyped]) switch
        {
            [GenericClient.PositionalArguments positional] => Find(positional, contract, head),
            [GenericClient.NamedArguments named] => Find(named, contract, head),
            _ => throw new RefusedCallException(FailureCode.InvalidArgument, "The argument of a generic call must be a DelegateArgs or a DelegateBean"),
        };
        if (!Accepts(operation))
        {
            throw Closed(head);
        }

        var converted = new UntypedValues(time.LocalTimeZone, dateFormat);
        return (operation, [.. values.Select((value, index) => converted.Convert(value, operation.Parameters[index], names?[index] ?? $"Argument {index + 1}"))]);
    }

    private bool Accepts(Operation operation) => isEnabled && (operation.AcceptsGenericCalls ?? isAutomatic);

    /// <returns>Names what messages call the arguments. Null for their numbers.</returns>
    private (Operation Operation, IReadOnlyList<object?> Values, IReadOnlyList<string>? Names) Find(GenericClient.PositionalArguments sent, ServiceContract contract, RequestHead head)
    {
        var values = sent.Values ?? [];
        if (sent.Types is { } names && names.Length != values.Length)
        {
            throw new RefusedCallException(FailureCode.InvalidArgument, $"{names.Length} types for {values.Length} arguments");
        }

        // Without types, Java takes whichever overload its JVM lists first
        var found = sent.Types is null
            ? [.. contract.Operations.Where(operation => operation.Name == head.Operation && operation.Parameters.Count == values.Length)]
            : Overloads.Find(contract, types, head.Operation, sent.Types);
        return (Only(found, head) ?? throw NotFound(head), values, null);
    }

    private static (Operation Operation, IReadOnlyList<object?> Values, IReadOnlyList<string>? Names) Find(GenericClient.NamedArguments sent, ServiceContract contract, RequestHead head)
    {
        var values = sent.Values ?? [];
        var candidates = contract.Operations.Where(operation => operation.Name == head.Operation).ToList();
        if (Only(candidates.FindAll(operation => operation.ParameterNames.Count == values.Count && operation.ParameterNames.All(values.ContainsKey)), head) is { } exact)
        {
            return (exact, [.. exact.ParameterNames.Select(name => values[name])], [.. exact.ParameterNames.Select(name => $"Argument '{name}'")]);
        }

        // Then they are the fields of the only parameter
        var single = Only(candidates.FindAll(operation => operation.Parameters is [var parameter] && (parameter.Kind == TypeKind.Map || (parameter.Kind == TypeKind.Bean && parameter.MemberNames.Any(values.ContainsKey)))), head);
        return (single ?? throw NotFound(head), [values], ["The arguments"]);
    }

    private static Operation? Only(IReadOnlyList<Operation> found, RequestHead head) => found.Count > 1
        ? throw new RefusedCallException(FailureCode.InvalidArgument, $"The arguments fit more than one operation {NameOf(head)}. Send their types")
        : found.SingleOrDefault();

    private static RefusedCallException NotFound(RequestHead head) => new(FailureCode.NotFound, $"There is no operation {NameOf(head)} with these arguments");

    private static RefusedCallException Closed(RequestHead head) => new(FailureCode.PermissionDenied, $"{NameOf(head)} does not accept generic calls");

    private static string NameOf(RequestHead head) => PeerText.Shown($"{head.Service}.{head.Operation}");

    /// <summary>The same format in .NET's notation, which differs in the fraction of a second and in what stands for itself.</summary>
    private static string FormatFrom(string java)
    {
        const char Quote = '\'';
        var format = new StringBuilder();
        var isQuoted = false;
        for (var at = 0; at < java.Length;)
        {
            var next = java[at];
            var length = 1;
            if (next == Quote && at + 1 < java.Length && java[at + 1] == Quote)
            {
                format.Append('\\').Append(Quote);
                length = 2;
            }
            else if (next == Quote)
            {
                isQuoted = !isQuoted;
            }
            else if (isQuoted || !char.IsAsciiLetter(next))
            {
                format.Append('\\').Append(next);
            }
            else
            {
                length = java.AsSpan(at).IndexOfAnyExcept(next) is >= 0 and var end ? end : java.Length - at;
                var part = java.Substring(at, length);
                format.Append(DateParts.Contains(part) ? part.Replace('S', 'f') : throw Unusable());
            }

            at += length;
        }

        return isQuoted ? throw Unusable() : $"{format}";

        static InvalidSettingException Unusable() => new(KeplerKeys.GenericDateFormat.Name, $"a date format of {string.Join(", ", DateParts)} and text in quotes");
    }
}
