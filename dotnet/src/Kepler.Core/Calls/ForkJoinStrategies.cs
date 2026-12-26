using Kepler.Contracts;

namespace Kepler.Calls;

/// <summary>Makes the arguments of one branch.</summary>
/// <param name="Name">What <see cref="KeplerForkJoinAttribute.Fork"/> calls it.</param>
/// <param name="Split">Gets the arguments of the call, the tags of the branch, and its number from zero. Must return as many arguments.</param>
public sealed record ForkStrategy(string Name, Func<IReadOnlyList<object?>, string, int, IReadOnlyList<object?>> Split);

/// <summary>Makes one result out of two.</summary>
/// <param name="Name">What <see cref="KeplerForkJoinAttribute.Join"/> calls it.</param>
/// <param name="Combine">Gets what the tags so far have given, and the result for the next one. Never null: a branch without a result is left out.</param>
public sealed record JoinStrategy(string Name, Func<object, object, object?> Combine);

/// <summary>The ways to split a call and to join its results.</summary>
public sealed class ForkJoinStrategies
{
    private readonly Dictionary<string, ForkStrategy> _forks;
    private readonly Dictionary<string, JoinStrategy> _joins;

    /// <exception cref="ContractException">A name has two meanings.</exception>
    public ForkJoinStrategies(IEnumerable<ForkStrategy> forks, IEnumerable<JoinStrategy> joins)
    {
        ArgumentNullException.ThrowIfNull(forks);
        ArgumentNullException.ThrowIfNull(joins);
        var problems = new List<string>();
        _forks = ByName(forks, fork => fork.Name, "fork", KeplerForkJoinAttribute.EqualArguments);
        _joins = ByName(joins, join => join.Name, "join", KeplerForkJoinAttribute.Collections);
        if (problems.Count > 0)
        {
            throw new ContractException(problems);
        }

        Dictionary<string, T> ByName<T>(IEnumerable<T> all, Func<T, string> nameOf, string what, string builtIn)
        {
            var groups = all.GroupBy(nameOf).ToList();
            problems.AddRange(groups.Where(same => same.Key == builtIn || same.Count() > 1).Select(same => $"There is more than one {what} '{same.Key}'"));
            return groups.ToDictionary(same => same.Key, same => same.First());
        }
    }

    public static ForkJoinStrategies BuiltIn { get; } = new([], []);

    /// <summary>For the operations that a node calls. One that it only provides needs none.</summary>
    /// <exception cref="ContractException">An operation names a strategy that is not there.</exception>
    public void Check(IEnumerable<Operation> operations)
    {
        ArgumentNullException.ThrowIfNull(operations);
        var problems = new List<string>();
        foreach (var operation in operations)
        {
            if (operation.ForkJoin is { } used)
            {
                if (used.Fork != KeplerForkJoinAttribute.EqualArguments && !_forks.ContainsKey(used.Fork))
                {
                    problems.Add($"{operation} needs the fork '{used.Fork}', which is not registered");
                }

                if (used.Join != KeplerForkJoinAttribute.Collections && !_joins.ContainsKey(used.Join))
                {
                    problems.Add($"{operation} needs the join '{used.Join}', which is not registered");
                }
            }
        }

        if (problems.Count > 0)
        {
            throw new ContractException(problems);
        }
    }

    internal IReadOnlyList<object?> Split(Operation operation, IReadOnlyList<object?> arguments, string tag, int index)
    {
        if (operation.ForkJoin!.Fork is KeplerForkJoinAttribute.EqualArguments)
        {
            return arguments;
        }

        var split = _forks[operation.ForkJoin.Fork].Split(arguments, tag, index);
        return split.Count == operation.Parameters.Count
            ? split
            : throw new InvalidOperationException($"The fork '{operation.ForkJoin.Fork}' has made {split.Count} arguments for {operation}");
    }

    /// <param name="results">In the order of the tags.</param>
    internal object? Join(Operation operation, IEnumerable<object?> results)
    {
        var there = results.OfType<object>().ToList();
        return there.Count <= 1 ? there.FirstOrDefault()
            : operation.ForkJoin!.Join is KeplerForkJoinAttribute.Collections ? Collect(operation.Result!, there)
            : there.Skip(1).Aggregate((object?)there[0], (left, right) => left is null ? right : _joins[operation.ForkJoin.Join].Combine(left, right));
    }

    private static object Collect(TypeShape shape, List<object> results)
    {
        var collection = shape.Collection!;
        var items = results.ConvertAll(collection.Items);
        var joined = collection.Create(items.Sum(some => some.Count));
        var index = 0;
        foreach (var (key, value) in items.SelectMany(some => some))
        {
            collection.Add(joined, shape.Kind == TypeKind.Array ? index++ : key, value);
        }

        return joined;
    }
}
