using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Threading.Channels;

namespace Kepler.Interop.Tests;

/// <summary>Builds and runs the Java side, <c>dotnet/oracle/oracle.sh</c>. Shared by every test of the assembly.</summary>
public sealed class Oracle : IAsyncLifetime
{
    /// <summary>Short, because several cases are expected to time out in Java.</summary>
    private const int AckTimeoutMilliseconds = 2000;

    private static readonly string Script = Repository.PathOf("dotnet", "oracle", "oracle.sh");
    private static readonly TimeSpan StartLimit = TimeSpan.FromSeconds(60);

    private readonly OracleZooKeeper _zooKeeper = new(port: 0);

    public string ZooKeeper => _zooKeeper.Address;

    public async ValueTask InitializeAsync()
    {
        await using (var build = OracleProcess.Start(Script, ["build"]))
        {
            await build.CompletedAsync(TimeSpan.FromMinutes(5));
        }

        await _zooKeeper.StartAsync();
    }

    public ValueTask DisposeAsync() => _zooKeeper.DisposeAsync();

    internal static OracleProcess StartZooKeeper(string data, int port) => OracleProcess.Start(Script, ["run", "zk", data, $"{port}"]);

    /// <param name="root">Where to register. A test that stops its provider needs its own, or else the clients of other tests call it.</param>
    public Task<OracleProcess> ProviderAsync(string root = "/kepler", params (string Key, string Value)[] settings) => ServerAsync(root, settings, "provider");

    /// <summary>Starts a command that serves until it is disposed, and waits until it does.</summary>
    public async Task<OracleProcess> ServerAsync(string root, (string Key, string Value)[] settings, params string[] command) => (await ReadyAsync(StartClient(root, settings, command))).Process;

    /// <summary>Runs a Java client to completion and returns the lines it printed.</summary>
    public Task<IReadOnlyList<string>> ClientAsync(string serial, params string[] command) => ClientAsync("/kepler", [("com.kepler.serial.serialid.serial", serial)], command);

    public async Task<IReadOnlyList<string>> ClientAsync(string root, (string Key, string Value)[] settings, params string[] command)
    {
        await using var client = StartClient(root, settings, command);
        return await client.CompletedAsync(TimeSpan.FromMinutes(2));
    }

    public OracleProcess StartClient(string root, (string Key, string Value)[] settings, params string[] command) =>
        Kepler([$"-Dcom.kepler.zookeeper.zkcontext.root={root}", .. settings.Select(setting => $"-D{setting.Key}={setting.Value}")], command);

    public static async Task<IReadOnlyList<string>> PropertiesAsync(params string[] files)
    {
        await using var reader = OracleProcess.Start(Script, ["run", "props", .. files]);
        return await reader.CompletedAsync(StartLimit);
    }

    /// <summary>Writes down what Java classes send, as an application would do it with its own.</summary>
    public static async Task ContractAsync(string file, params string[] classes)
    {
        await using var writer = OracleProcess.Start(Script, ["run", "contract", file, .. classes]);
        await writer.CompletedAsync(StartLimit);
    }

    /// <summary>Waits until the process is ready. Kills it if it does not get there, because the caller never sees it.</summary>
    internal static async Task<(OracleProcess Process, string Detail)> ReadyAsync(OracleProcess process)
    {
        try
        {
            return (process, (await process.LineAsync("READY", StartLimit)).Trim());
        }
        catch
        {
            await process.DisposeAsync();
            throw;
        }
    }

    /// <summary>Decodes requests with Kepler's own codec and encodes them again. See Codec.java for the format.</summary>
    public static async Task<IReadOnlyList<string>> CodecAsync(int serial, string file)
    {
        await using var codec = OracleProcess.Start(Script, ["run", "codec", $"{serial}", file]);
        return await codec.CompletedAsync(StartLimit);
    }

    /// <summary>Reads the instances below a path with Kepler's own classes.</summary>
    public async Task<IReadOnlyList<string>> NodesAsync(string path)
    {
        await using var reader = OracleProcess.Start(Script, ["run", "nodes", ZooKeeper, path]);
        return await reader.CompletedAsync(StartLimit);
    }

    /// <summary>Reads what a node shows of itself, with Kepler's own classes.</summary>
    public async Task<IReadOnlyList<string>> EntriesAsync(string root, string sid)
    {
        await using var reader = OracleProcess.Start(Script, ["run", "entries", ZooKeeper, root, sid]);
        return await reader.CompletedAsync(StartLimit);
    }

    /// <summary>Changes one setting of a node, with Kepler's own classes, and writes all others back as they were.</summary>
    public async Task PushAsync(string root, string sid, string credential, string name, string value)
    {
        await using var pusher = OracleProcess.Start(Script, ["run", "push", ZooKeeper, root, sid, credential, name, value]);
        await pusher.CompletedAsync(StartLimit);
    }

    // Each node needs its own port. Java probes for a free one, but two nodes that start together can pick the same (KP-SRV-06)
    private OracleProcess Kepler(string[] properties, string[] command) => OracleProcess.Start(Script,
        [
            "run",
            $"-Dcom.kepler.zookeeper.zkfactory.host={ZooKeeper}",
            $"-Dcom.kepler.ack.impl.ackfuture.timeout={AckTimeoutMilliseconds}",
            $"-Dcom.kepler.host.impl.serverhost.port={FreePort()}",
            .. properties,
            .. command,
        ]);

    internal static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }
}

/// <summary>A ZooKeeper server that can be stopped and started again with its data.</summary>
/// <param name="port">Zero for a free one, chosen when it starts.</param>
public sealed class OracleZooKeeper(int port) : IAsyncDisposable
{
    private readonly DirectoryInfo _data = Directory.CreateTempSubdirectory("kepler-zk");
    private OracleProcess? _process;

    public string Address => $"127.0.0.1:{port}";

    public async Task StartAsync()
    {
        (_process, var detail) = await Oracle.ReadyAsync(Oracle.StartZooKeeper(_data.FullName, port));
        port = int.Parse(detail, System.Globalization.CultureInfo.InvariantCulture);
    }

    public async Task StopAsync()
    {
        if (_process is not null)
        {
            await _process.DisposeAsync();
            _process = null;
        }
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync();
        _data.Delete(recursive: true);
    }
}

/// <summary>A running oracle command. Disposing it kills the process.</summary>
public sealed class OracleProcess : IAsyncDisposable
{
    private readonly Process _process;
    private readonly Channel<string> _lines = Channel.CreateUnbounded<string>();
    private readonly Queue<string> _errors = new();

    private OracleProcess(Process process)
    {
        _process = process;
        process.OutputDataReceived += (_, output) =>
        {
            if (output.Data is null)
            {
                _lines.Writer.TryComplete();
            }
            else
            {
                _lines.Writer.TryWrite(output.Data);
            }
        };
        process.ErrorDataReceived += (_, error) =>
        {
            lock (_errors)
            {
                _errors.Enqueue(error.Data ?? "");
                if (_errors.Count > 40)
                {
                    _errors.Dequeue();
                }
            }
        };
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
    }

    public static OracleProcess Start(string script, IEnumerable<string> arguments)
    {
        var start = new ProcessStartInfo("bash", [script, .. arguments]) { RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = System.Text.Encoding.UTF8 };
        // Lets a developer keep a newer JAVA_HOME for other work
        if (Environment.GetEnvironmentVariable("KEPLER_ORACLE_JAVA_HOME") is { Length: > 0 } home)
        {
            start.Environment["JAVA_HOME"] = home;
        }

        return new OracleProcess(Process.Start(start)!);
    }

    /// <summary>Waits for a line that starts with <paramref name="keyword"/> and returns the rest of it.</summary>
    public async Task<string> LineAsync(string keyword, TimeSpan limit)
    {
        using var timeout = new CancellationTokenSource(limit);
        try
        {
            await foreach (var line in _lines.Reader.ReadAllAsync(timeout.Token))
            {
                if (line.StartsWith(keyword, StringComparison.Ordinal))
                {
                    return line[keyword.Length..];
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw Failure($"printed no {keyword} within {limit}");
        }

        throw Failure($"ended without {keyword}");
    }

    public async Task<IReadOnlyList<string>> CompletedAsync(TimeSpan limit)
    {
        using var timeout = new CancellationTokenSource(limit);
        try
        {
            var lines = await _lines.Reader.ReadAllAsync(timeout.Token).ToListAsync(timeout.Token);
            await _process.WaitForExitAsync(timeout.Token);
            return _process.ExitCode == 0 ? lines : throw Failure($"exited with {_process.ExitCode}");
        }
        catch (OperationCanceledException)
        {
            throw Failure($"did not finish within {limit}");
        }
    }

    /// <summary>Sends a signal to the Java process: <c>STOP</c> makes it hang with its connections open, and <c>CONT</c> lets it go on.</summary>
    public async Task SignalAsync(string signal)
    {
        // The script has replaced itself with Java
        using var kill = Process.Start("kill", [$"-{signal}", $"{_process.Id}"]);
        await kill.WaitForExitAsync();
        if (kill.ExitCode != 0)
        {
            throw Failure($"SIG{signal} did not reach it");
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (!_process.HasExited)
        {
            _process.Kill(entireProcessTree: true);
            await _process.WaitForExitAsync();
        }

        _process.Dispose();
    }

    private InvalidOperationException Failure(string what)
    {
        lock (_errors)
        {
            return new($"The oracle {what}. Last lines of its log:\n{string.Join('\n', _errors)}");
        }
    }
}
