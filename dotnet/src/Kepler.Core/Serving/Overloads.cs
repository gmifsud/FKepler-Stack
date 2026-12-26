using Kepler.Contracts;

namespace Kepler.Serving;

/// <summary>Finds the operation that a request means, from its name and the Java types of its arguments.</summary>
internal static class Overloads
{
    private const string JavaCollections = "java.util.";

    /// <returns>
    /// Every operation that fits best: none if nothing fits, more than one if the request is ambiguous. An operation without
    /// overloads always fits. Whether its arguments do is for the codec to say.
    /// </returns>
    public static IReadOnlyList<Operation> Find(ServiceContract contract, TypeCatalogue types, string name, IReadOnlyList<string?> argumentTypes)
    {
        var candidates = contract.Operations.Where(operation => operation.Name == name && operation.Parameters.Count == argumentTypes.Count).ToList();
        if (candidates.Count <= 1)
        {
            return candidates;
        }

        // Like Java: an exact match first, then any that the arguments could be assigned to
        return candidates
            .Select(operation => (Operation: operation, Distances: operation.Parameters.Zip(argumentTypes, (parameter, type) => Distance(parameter, type, types)).ToList()))
            .Where(candidate => !candidate.Distances.Contains(null))
            .GroupBy(candidate => candidate.Distances.Sum())
            .MinBy(same => same.Key)?
            .Select(candidate => candidate.Operation).ToList() ?? [];
    }

    /// <summary>0 for the same type, 1 for one that may fit, null for one that cannot.</summary>
    private static int? Distance(TypeShape parameter, string? type, TypeCatalogue types)
    {
        // A back-reference has no type of its own
        if (type is null)
        {
            return 1;
        }

        if (type == parameter.JavaName || type == parameter.BoxedJavaName)
        {
            return 0;
        }

        return parameter.Kind switch
        {
            TypeKind.Any => 1,
            TypeKind.List or TypeKind.Set or TypeKind.Map when type.StartsWith(JavaCollections, StringComparison.Ordinal) => 1,
            TypeKind.Bean or TypeKind.Fault when types.FindJavaType(type) is { } actual && parameter.Type.IsAssignableFrom(actual.Type) => 1,
            _ => null,
        };
    }
}
