using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Globalization;
using Kepler.Compensation;
using Kepler.Configuration;
using Kepler.Hosting;
using Kepler.Telemetry;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kepler.CrashingNode;

/// <summary>
/// Runs steps in a process that kills itself at a certain moment, and writes to a file what really happened:
/// <c>ran</c> (the step had its effect), <c>noting</c> (its success is about to be noted), <c>seen</c> (the application heard of it) and <c>undone</c>.
/// </summary>
internal static class Program
{
    /// <param name="args">The directory of the records, the file for the events, what to do, and when to die.</param>
    private static async Task<int> Main(string[] args)
    {
        var (directory, events, command, moment) = (args[0], args[1], args[2], args.ElementAtOrDefault(3));
        using var log = new Events(events, moment);
        using var meter = new Meter("crashing-node");
        var settings = new Settings([
            KeyValuePair.Create(KeplerKeys.CompensationDirectory.Name, directory),
            KeyValuePair.Create(KeplerKeys.CompensationEnabled.Name, "true"),
            KeyValuePair.Create(KeplerKeys.CompensationInterval.Name, "20"),
            KeyValuePair.Create(KeplerKeys.CompensationSlots.Name, "4"),
        ]);
        CompensationHandler[] handlers = [new("undo", typeof(string), (_, context, _) =>
        {
            log.Write("undone", context.Id);
            log.At("Undoing");
            return Task.CompletedTask;
        })];
        using var store = new DyingStore(settings, handlers, log);
        await using var compensator = new Compensator(new Watched(store, log), handlers, CompensationRules.From(settings), _ => false, log, new NodeTelemetry(meter), TimeProvider.System, Random.Shared);
        try
        {
            await compensator.StartAsync();
        }
        catch (IOException)
        {
            Console.WriteLine("TAKEN");
            return 3;
        }

        Console.WriteLine("READY");
        switch (command)
        {
            case "succeed":
                await StepAsync(compensator, log, fails: false);
                break;
            case "fail":
                await StepAsync(compensator, log, fails: true);
                break;
            case "load":
                await Task.WhenAll(Enumerable.Range(0, 8).Select(worker => Task.Run(async () =>
                {
                    for (var i = 0; ; i++)
                    {
                        await StepAsync(compensator, log, fails: (i + worker) % 3 == 0);
                    }
                })));
                break;
        }

        while (Directory.EnumerateFiles(directory, "*.json").Any())
        {
            await Task.Delay(5);
        }

        if (moment is not null)
        {
            // It is about to die on another thread, which has only just removed the file
            await Task.Delay(Timeout.Infinite);
        }

        Console.WriteLine("DONE");
        return 0;
    }

    private static async Task StepAsync(Compensator compensator, Events log, bool fails)
    {
        try
        {
            var id = await compensator.RunAsync("undo", "order", async (id, _) =>
            {
                log.At("Begun");
                log.Write("ran", id);
                log.At("Run");
                await Task.Yield();
                return fails ? throw new TimeoutException() : id;
            });
            log.Write("seen", id);
            log.At("Seen");
        }
        catch (TimeoutException)
        {
            // It is undone in the background
        }
    }

    private sealed class DyingStore(Settings settings, IEnumerable<CompensationHandler> handlers, Events log) : FileCompensationStore(settings, handlers, NullLogger<FileCompensationStore>.Instance)
    {
        private protected override void At(Moment moment) => log.At(moment.ToString());
    }

    private sealed class Watched(DyingStore store, Events log) : ICompensationStore
    {
        public Task<IReadOnlyList<string>> OpenAsync() => store.OpenAsync();

        public Task AddAsync(CompensationRecord record) => store.AddAsync(record);

        public Task CompleteAsync(string id)
        {
            log.Write("noting", id);
            return store.CompleteAsync(id);
        }

        public Task RemoveAsync(string id) => store.RemoveAsync(id);

        public Task<bool> HasSucceededAsync(string id) => store.HasSucceededAsync(id);

        public Task<CompensationRecord?> ReadAsync(string id) => store.ReadAsync(id);
    }

    private sealed class Events(string path, string? moment) : ICompensationObserver, IDisposable
    {
        // What has been written stays, however the process ends
        private readonly FileStream _file = new(path, new FileStreamOptions { Mode = FileMode.Append, Access = FileAccess.Write, Share = FileShare.ReadWrite, BufferSize = 0 });

        public void Write(string name, string id)
        {
            lock (_file)
            {
                _file.Write(System.Text.Encoding.ASCII.GetBytes(string.Create(CultureInfo.InvariantCulture, $"{name} {id}\n")));
            }
        }

        public void At(string now)
        {
            if (now == moment)
            {
                // SIGKILL: no handler of this process runs any more
                Process.GetCurrentProcess().Kill();
                Thread.Sleep(Timeout.Infinite);
            }
        }

        public void Undone(string id, string name)
        {
        }

        public void CancellationFailed(Exception failure) => Write("failed", "callback");

        public void AttemptFailed(string id, string? name, int attempt, Exception failure, TimeSpan? pause) => Write("failed", id);

        public void NotRemoved(string id, bool hasSucceeded, Exception failure) => Write("kept", id);

        public void Dispose() => _file.Dispose();
    }
}
