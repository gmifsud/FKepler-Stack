using System.Diagnostics;

namespace Kepler.Shop.Estate;

/// <summary>
/// A process that belongs to the shop. It ends when its standard input does, so it does not outlive the shop, however that ends.
/// </summary>
internal sealed class ChildProcess : IDisposable
{
    private const string Ready = "READY";
    private const int ShownLines = 15;

    private static readonly TimeSpan StartLimit = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan StopLimit = TimeSpan.FromSeconds(8);

    private readonly Process _process;
    private readonly string _name;
    private readonly Queue<string> _errors = new();
    private readonly TaskCompletionSource<string> _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _ended = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private ChildProcess(string name, ProcessStartInfo start)
    {
        _name = name;
        _process = new Process { StartInfo = start, EnableRaisingEvents = true };
        _process.Exited += (_, _) => _ended.TrySetResult();
        _process.OutputDataReceived += (_, line) =>
        {
            if (line.Data?.StartsWith(Ready, StringComparison.Ordinal) == true)
            {
                _ready.TrySetResult(line.Data[Ready.Length..].Trim());
            }
        };
        _process.ErrorDataReceived += (_, line) => Remember(line.Data);
        _process.Start();
        Id = _process.Id;
        _process.BeginOutputReadLine();
        _process.BeginErrorReadLine();
    }

    public int Id { get; }

    /// <summary>Completes when the process has ended, for whatever reason.</summary>
    public Task Ended => _ended.Task;

    /// <summary>What it has written last to standard error.</summary>
    public string Errors
    {
        get
        {
            lock (_errors)
            {
                return string.Join('\n', _errors);
            }
        }
    }

    /// <param name="directory">Java nodes write a file with their process ID to it.</param>
    public static ChildProcess Start(string name, string program, IEnumerable<string> arguments, string directory) => new(name, new ProcessStartInfo(program, arguments)
    {
        WorkingDirectory = directory,
        RedirectStandardInput = true,
        RedirectStandardOutput = true,
        RedirectStandardError = true,
    });

    /// <summary>Waits until it says that it is ready, and returns what it adds to that.</summary>
    public async Task<string> ReadyAsync(CancellationToken cancellationToken)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(StartLimit);
        try
        {
            await Task.WhenAny(_ready.Task, Ended).WaitAsync(limit.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // Told below
        }

        return _ready.Task.IsCompletedSuccessfully ? await _ready.Task : throw new ShopException($"{_name} did not start.\n{Errors}");
    }

    /// <summary>Lets it finish its work and leave the registry.</summary>
    public async Task StopAsync()
    {
        try
        {
            _process.StandardInput.Close();
            await Ended.WaitAsync(StopLimit);
        }
        catch (Exception failure) when (failure is TimeoutException or IOException)
        {
            await KillAsync();
        }
    }

    /// <summary>As if the machine had lost its power.</summary>
    public Task KillAsync()
    {
        _process.Kill();
        return Ended;
    }

    public void Dispose()
    {
        if (!Ended.IsCompleted)
        {
            _process.Kill();
            _process.WaitForExit();
        }

        _process.Dispose();
    }

    private void Remember(string? line)
    {
        if (line is null)
        {
            return;
        }

        lock (_errors)
        {
            _errors.Enqueue(line);
            if (_errors.Count > ShownLines)
            {
                _errors.Dequeue();
            }
        }
    }
}
