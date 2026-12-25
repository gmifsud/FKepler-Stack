namespace Kepler.Compensation;

/// <summary>
/// Undoes a step of the application. It must cope with being run twice, with a step that never ran, and with one that is still
/// running: nobody can rule these out from here.
/// </summary>
/// <typeparam name="TArguments">What the step worked on. It is written to a file in plain text.</typeparam>
public interface ICompensation<in TArguments>
{
    /// <param name="cancellationToken">Ends when the node stops. The next one to start tries again.</param>
    /// <exception cref="Exception">Any one means that the step is not undone. There will be another attempt.</exception>
    Task CompensateAsync(TArguments arguments, CompensationContext context, CancellationToken cancellationToken);
}

/// <summary>What is known about the step.</summary>
/// <param name="Id">What the step got as well, so that whoever carried it out can recognise it.</param>
public sealed record CompensationContext(string Id, CompensationReason Reason);

/// <summary>Why a step has to be undone.</summary>
public enum CompensationReason
{
    /// <summary>The application has seen it fail.</summary>
    StepFailed,

    /// <summary>The process ended before the step did, or before it was undone.</summary>
    ProcessEnded,
}

/// <summary>A way to undo steps, as the application has registered it.</summary>
/// <param name="Name">Stands in the records, instead of the name of any type.</param>
/// <param name="Arguments">The type of what the step works on.</param>
/// <param name="Undo">Runs it.</param>
public sealed record CompensationHandler(string Name, Type Arguments, Func<object, CompensationContext, CancellationToken, Task> Undo);
