using Kepler.Contracts;

namespace Kepler.Validation;

/// <summary>One rule that the arguments of a call break.</summary>
/// <param name="Path">The place, from the name of the parameter on, such as <c>order.lines[0].amount</c>.</param>
/// <param name="Message">Reaches the caller. It must not hold the value, which can be a secret.</param>
public sealed record Violation(string Path, string Message);

/// <summary>
/// Port: checks the arguments of a call before the service sees them. It must not change them, so that the order of several
/// validators does not matter. It is used by many calls at once.
/// </summary>
public interface IRequestValidator
{
    /// <param name="cancellationToken">Ends when nobody waits for the call any more. A check that can take long should look at it.</param>
    /// <returns>What is wrong, or nothing.</returns>
    /// <remarks>An exception fails the call with <c>INTERNAL</c>. Only the log of a provider holds it.</remarks>
    IReadOnlyList<Violation> Validate(Operation operation, IReadOnlyList<object?> arguments, CancellationToken cancellationToken);
}
