namespace Kepler.Contracts;

/// <summary>Contracts cannot be mapped to Java. Lists every problem, so that they can be fixed together.</summary>
public sealed class ContractException(IReadOnlyList<string> problems)
    : Exception($"Invalid Kepler contracts:{string.Concat(problems.Select(problem => $"\n- {problem}"))}")
{
    public IReadOnlyList<string> Problems { get; } = problems;
}
