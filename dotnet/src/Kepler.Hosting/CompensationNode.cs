using Kepler.Calls;
using Kepler.Compensation;
using Kepler.Configuration;
using Kepler.Routing;
using Kepler.Telemetry;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Kepler.Hosting;

/// <summary>
/// Starts and stops the undoing of steps with the host. Registered after <see cref="KeplerNode"/>, so it starts later, when there are
/// services to call, and stops earlier.
/// </summary>
internal sealed class CompensationNode(Compensator compensator, Settings settings) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken) => CompensationRules.From(settings).IsOn ? compensator.StartAsync() : Task.CompletedTask;

    public Task StopAsync(CancellationToken cancellationToken) => compensator.StopAsync(cancellationToken);

    internal static CompensationHandler HandlerOf<TArguments, TCompensation>(string name, IServiceScopeFactory scopes)
        where TArguments : notnull
        where TCompensation : class, ICompensation<TArguments> => new(
        name,
        typeof(TArguments),
        async (arguments, context, cancellationToken) =>
        {
            var scope = scopes.CreateAsyncScope();
            await using (scope.ConfigureAwait(false))
            {
                await scope.ServiceProvider.GetRequiredService<TCompensation>().CompensateAsync((TArguments)arguments, context, cancellationToken).ConfigureAwait(false);
            }
        });

    internal static Compensator CreateCompensator(IServiceProvider provider)
    {
        var settings = provider.GetRequiredService<Settings>();
        // Of any profile, because nobody knows which service the application calls in a step
        var secrets = provider.GetRequiredService<References>().Profiles.Concat(provider.GetRequiredService<Exports>().Profiles)
            .Select(profile => settings.Get(KeplerKeys.AccessTokenHeader, profile))
            .Append(settings.Get(KeplerKeys.AccessTokenHeader))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        return new Compensator(
            provider.GetRequiredService<ICompensationStore>(),
            provider.GetServices<CompensationHandler>(),
            CompensationRules.From(settings),
            secrets.Contains,
            provider.GetRequiredService<ICompensationObserver>(),
            provider.GetRequiredService<NodeTelemetry>(),
            provider.GetRequiredService<TimeProvider>(),
            provider.GetRequiredService<ConnectionSettings>().Random);
    }
}

/// <summary>Never writes what a step worked on: it can hold secrets.</summary>
internal sealed partial class CompensationLog(ILogger<CompensationLog> logger) : ICompensationObserver
{
    public void Undone(string id, string name) => LogUndone(id, name);

    public void AttemptFailed(string id, string? name, int attempt, Exception failure, TimeSpan? pause)
    {
        if (pause is { } next)
        {
            LogAttemptFailed(id, name, attempt, (long)next.TotalMilliseconds, failure);
        }
        else
        {
            LogGivenUp(id, name, attempt, failure);
        }
    }

    public void CancellationFailed(Exception failure) => LogCancellationFailed(failure);

    public void NotRemoved(string id, bool hasSucceeded, Exception failure)
    {
        if (hasSucceeded)
        {
            LogNotRemoved(id, failure);
        }
        else
        {
            LogUndoneAgain(id, failure);
        }
    }

    [LoggerMessage(1, LogLevel.Information, "Step {Id} did not succeed, and is undone with '{Name}'")]
    private partial void LogUndone(string id, string name);

    [LoggerMessage(2, LogLevel.Warning, "Cannot undo step {Id} with '{Name}', attempt {Attempt}. The next one follows in {Pause} ms")]
    private partial void LogAttemptFailed(string id, string? name, int attempt, long pause, Exception failure);

    [LoggerMessage(3, LogLevel.Error, "Cannot undo step {Id} with '{Name}', attempt {Attempt}. Nobody tries again until the next start, which needs its record")]
    private partial void LogGivenUp(string id, string? name, int attempt, Exception failure);

    [LoggerMessage(4, LogLevel.Error, "The record of step {Id}, which succeeded, cannot be removed. It does no harm")]
    private partial void LogNotRemoved(string id, Exception failure);

    [LoggerMessage(5, LogLevel.Error, "The record of step {Id}, which is undone, cannot be removed. The next start undoes the step again")]
    private partial void LogUndoneAgain(string id, Exception failure);

    [LoggerMessage(6, LogLevel.Error, "A compensation has code for its cancellation that failed")]
    private partial void LogCancellationFailed(Exception failure);
}
