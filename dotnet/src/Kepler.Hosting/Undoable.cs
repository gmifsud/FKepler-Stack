using Kepler.Calls;
using Kepler.Compensation;

namespace Kepler.Hosting;

/// <summary>Runs steps that <typeparamref name="TCompensation"/> undoes if they do not succeed, also after a crash.</summary>
public sealed class Undoable<TArguments, TCompensation>
    where TArguments : notnull
    where TCompensation : class, ICompensation<TArguments>
{
    private readonly Compensator _compensator;
    private readonly string _name;

    internal Undoable(Compensator compensator, string name) => (_compensator, _name) = (compensator, name);

    /// <param name="arguments">What <typeparamref name="TCompensation"/> gets.</param>
    /// <param name="step">
    /// Gets an identifier that is new for each step. Any exception means that it did not succeed. It arrives here at once, and undoing
    /// begins a moment later, in the background.
    /// </param>
    /// <exception cref="CompensationRecordException">The arguments cannot be recorded. The step did not run.</exception>
    /// <exception cref="KeplerException">
    /// <see cref="FailureCode.Unavailable"/>: the step did not run, because it could not be recorded. <see cref="FailureCode.Internal"/>:
    /// it ran, but its success could not be recorded, so it will be undone.
    /// </exception>
    public Task<T> RunAsync<T>(TArguments arguments, Func<string, CancellationToken, Task<T>> step, CancellationToken cancellationToken = default) =>
        _compensator.RunAsync(_name, arguments, step, cancellationToken);

    /// <inheritdoc cref="RunAsync{T}"/>
    public Task RunAsync(TArguments arguments, Func<string, CancellationToken, Task> step, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(step);
        return _compensator.RunAsync(
            _name,
            arguments,
            async (id, token) =>
            {
                await step(id, token).ConfigureAwait(false);
                return true;
            },
            cancellationToken);
    }
}
