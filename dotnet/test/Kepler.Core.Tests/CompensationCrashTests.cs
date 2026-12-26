using System.Diagnostics;

namespace Kepler.Core.Tests;

/// <summary>Both halves of the promise, for a process that is killed and started again.</summary>
public sealed class CompensationCrashTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("kepler-").FullName;
    private readonly List<Process> _all = [];

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string Records => Path.Combine(_root, "records");

    private string Events => Path.Combine(_root, "events");

    public void Dispose()
    {
        foreach (var each in _all)
        {
            if (!each.HasExited)
            {
                each.Kill();
                each.WaitForExit();
            }

            each.Dispose();
        }

        Directory.Delete(_root, recursive: true);
    }

    /// <summary>S9b-1, at each point between the steps.</summary>
    /// <param name="undone">How often it must have been undone after the restart.</param>
    [Theory, Parity("KP-TXN-02")]
    [InlineData("succeed", "Written", 0)]
    [InlineData("succeed", "Renamed", 1)]
    [InlineData("succeed", "Added", 1)]
    [InlineData("succeed", "Begun", 1)]
    [InlineData("succeed", "Run", 1)]
    [InlineData("succeed", "Noted", 0)]
    [InlineData("succeed", "Completed", 0)]
    [InlineData("succeed", "Removed", 0)]
    [InlineData("succeed", "Seen", 0)]
    [InlineData("fail", "Run", 1)]
    [InlineData("fail", "Undoing", 2)]
    [InlineData("fail", "Removed", 1)]
    public async Task A_process_that_is_killed_anywhere_keeps_the_promise(string step, string moment, int undone)
    {
        var first = Start(step, moment);
        await first.WaitForExitAsync(Token).WaitAsync(TimeSpan.FromSeconds(20), Token);
        Assert.NotEqual(0, first.ExitCode);
        Assert.DoesNotContain("DONE", await first.StandardOutput.ReadToEndAsync(Token), StringComparison.Ordinal);

        await FinishAsync();

        Assert.Equal(undone, EventsOf("undone").Count);
        Check();
    }

    /// <summary>S9b-1, at any moment, with many steps at once.</summary>
    [Fact, Parity("KP-TXN-02")]
    public async Task A_process_that_is_killed_under_load_keeps_the_promise()
    {
        for (var round = 0; round < 8; round++)
        {
            var node = Start("load");
            Assert.Equal("READY", await node.StandardOutput.ReadLineAsync(Token));
            await Task.Delay(Random.Shared.Next(20, 400), Token);
            Assert.False(node.HasExited);
            node.Kill();
            await node.WaitForExitAsync(Token);
        }

        await FinishAsync();

        Assert.True(EventsOf("seen").Count > 50, "The rounds were too short to say anything");
        Check();
    }

    /// <summary>S9b-4.</summary>
    [Fact, Parity("KP-TXN-02")]
    public async Task A_second_process_gets_the_directory_only_after_the_first_has_died()
    {
        var first = Start("load");
        Assert.Equal("READY", await first.StandardOutput.ReadLineAsync(Token));

        var second = Start("finish");
        Assert.Equal("TAKEN", await second.StandardOutput.ReadLineAsync(Token).AsTask().WaitAsync(TimeSpan.FromSeconds(20), Token));
        Assert.False(first.HasExited);
        first.Kill();
        await first.WaitForExitAsync(Token);

        await FinishAsync();
        Check();
    }

    /// <summary>Safety: what the application has seen succeed is not undone. Liveness: every other step that ran is.</summary>
    private void Check()
    {
        var (ran, seen, undone) = (EventsOf("ran"), EventsOf("seen").ToHashSet(), EventsOf("undone").ToHashSet());
        Assert.Empty(seen.Intersect(undone));
        // If the process died between the note and the answer, the step stands, although nobody has heard of it
        var unheard = ran.Where(id => !seen.Contains(id) && !undone.Contains(id)).ToList();
        Assert.Empty(unheard.Except(EventsOf("noting")));
        Assert.True(unheard.Count <= _all.Count * 8, $"{unheard.Count} steps are neither, but each process had 8 at once");
        Assert.Empty(EventsOf("failed"));
        Assert.Empty(EventsOf("kept"));
        Assert.Equal([".lock"], Directory.GetFiles(Records).Select(Path.GetFileName));
    }

    private List<string> EventsOf(string name) =>
        !File.Exists(Events) ? [] : [.. File.ReadAllLines(Events).Where(line => line.StartsWith(name + " ", StringComparison.Ordinal)).Select(line => line[(name.Length + 1)..])];

    private async Task FinishAsync()
    {
        var last = Start("finish");
        await last.WaitForExitAsync(Token).WaitAsync(TimeSpan.FromSeconds(30), Token);
        Assert.Equal("READY\nDONE\n", (await last.StandardOutput.ReadToEndAsync(Token)).ReplaceLineEndings("\n"));
    }

    private Process Start(params string[] command)
    {
        var start = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true };
        foreach (var argument in (string[])[Path.Combine(AppContext.BaseDirectory, "Kepler.CrashingNode.dll"), Records, Events, .. command])
        {
            start.ArgumentList.Add(argument);
        }

        var process = Process.Start(start)!;
        _all.Add(process);
        return process;
    }
}
