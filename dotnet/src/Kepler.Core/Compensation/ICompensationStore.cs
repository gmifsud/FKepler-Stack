using System.Collections.Immutable;
using Kepler.Serving;

namespace Kepler.Compensation;

/// <summary>What is needed to undo a step after a crash.</summary>
/// <param name="Name">The <see cref="CompensationHandler.Name"/>.</param>
/// <param name="Headers">Of the call context, without secrets.</param>
public sealed record CompensationRecord(string Id, string Name, object Arguments, string? Tag, ImmutableDictionary<string, string?> Headers);

/// <summary>
/// Port: keeps records so that they outlast the process. Every change is safe from a crash when its task completes.
/// </summary>
public interface ICompensationStore
{
    /// <summary>Takes possession of the store, until it is disposed or the process ends.</summary>
    /// <returns>The identifiers of all records.</returns>
    /// <exception cref="IOException">Another process has it.</exception>
    Task<IReadOnlyList<string>> OpenAsync();

    /// <exception cref="CompensationRecordException">It could not be read again. Any exception means that there is no record, as far as possible.</exception>
    Task AddAsync(CompensationRecord record);

    /// <summary>Notes that the step has succeeded, so that nobody undoes it, even if the record cannot be removed.</summary>
    /// <exception cref="Exception">Any one means that there is no such note, as far as possible.</exception>
    Task CompleteAsync(string id);

    Task RemoveAsync(string id);

    /// <summary>Whether <see cref="CompleteAsync"/> has noted it. Says so even if the record cannot be used any more.</summary>
    Task<bool> HasSucceededAsync(string id);

    /// <returns>Null if somebody has taken it away.</returns>
    /// <exception cref="CompensationRecordException">The record cannot be used, and never can be by this process.</exception>
    Task<CompensationRecord?> ReadAsync(string id);
}

/// <summary>A record cannot be written so that it can be read, or not be read.</summary>
public sealed class CompensationRecordException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Port: learns what becomes of steps that have to be undone. An exception of its own changes nothing.</summary>
public interface ICompensationObserver : ICancellationObserver
{
    void Undone(string id, string name);

    /// <param name="name">Null if there was no record that could be read.</param>
    /// <param name="pause">How long until the next attempt. Null if this node makes no more.</param>
    void AttemptFailed(string id, string? name, int attempt, Exception failure, TimeSpan? pause);

    /// <summary>A record is of no more use, but stays.</summary>
    /// <param name="hasSucceeded">Whether its step has. If not, the next node to start undoes it again.</param>
    void NotRemoved(string id, bool hasSucceeded, Exception failure);
}
