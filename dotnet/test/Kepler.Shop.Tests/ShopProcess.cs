using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;

namespace Kepler.Shop.Tests;

/// <summary>The shop as a process of its own, used through HTTP as its page does.</summary>
public sealed class ShopProcess : IAsyncLifetime
{
    /// <summary>The first start on a machine downloads what Maven needs.</summary>
    private static readonly TimeSpan StartLimit = TimeSpan.FromMinutes(4);

    private static readonly TimeSpan EndLimit = TimeSpan.FromSeconds(10);

    private readonly DirectoryInfo _temporary = Directory.CreateTempSubdirectory("kepler-shop-test");
    private readonly List<string> _output = [];
    private Process? _process;

    public HttpClient Http { get; } = new() { Timeout = TimeSpan.FromMinutes(1) };

    public Process Process => _process!;

    public ValueTask InitializeAsync() => StartAsync("The shop is open:");

    /// <param name="until">What the shop writes when it has come so far.</param>
    public async ValueTask StartAsync(string until, int port = 0)
    {
        var start = new ProcessStartInfo(Environment.ProcessPath is { } path && Path.GetFileNameWithoutExtension(path) == "dotnet" ? path : "dotnet", [Path.Combine(AppContext.BaseDirectory, "Shop.dll"), "--port", $"{port}"])
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        // A shop that is killed cannot clear up
        start.Environment["TMPDIR"] = _temporary.FullName;
        if (Environment.GetEnvironmentVariable("KEPLER_ORACLE_JAVA_HOME") is { Length: > 0 } home)
        {
            // As for the other tests that need Java
            start.Environment["JAVA_HOME"] = home;
        }

        _process = Process.Start(start)!;
        var line = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        _process.OutputDataReceived += (_, line) => Read(line.Data);
        _process.ErrorDataReceived += (_, line) => Read(line.Data);
        _process.BeginOutputReadLine();
        _process.BeginErrorReadLine();
        _ = _process.WaitForExitAsync().ContinueWith(_ => line.TrySetException(new InvalidOperationException("The shop has ended: " + Output)), TaskScheduler.Default);
        if (await line.Task.WaitAsync(StartLimit) is var found && found.IndexOf("http://", StringComparison.Ordinal) is var at and >= 0)
        {
            Http.BaseAddress = new Uri(found[at..].Trim());
        }

        void Read(string? text)
        {
            lock (_output)
            {
                _output.Add(text ?? "");
            }

            if (text?.Contains(until, StringComparison.Ordinal) == true)
            {
                line.TrySetResult(text);
            }
        }
    }

    public string Output
    {
        get
        {
            lock (_output)
            {
                return string.Join('\n', _output);
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        Http.Dispose();
        if (_process is { HasExited: false })
        {
            // Asked first, so that it clears up
            await SignalAsync("TERM");
            try
            {
                await _process.WaitForExitAsync().WaitAsync(EndLimit);
            }
            catch (TimeoutException)
            {
                _process.Kill(entireProcessTree: true);
                await _process.WaitForExitAsync();
            }
        }

        _process?.Dispose();
        _temporary.Delete(recursive: true);
    }

    public Task SignalAsync(string signal) => Processes.SignalAsync(Process.Id, signal);

    public async Task<ShopState> StateAsync() => new((await Http.GetFromJsonAsync<JsonObject>("/api/state", TestContext.Current.CancellationToken))!);

    /// <summary>Waits for the answer, which comes when the command has ended.</summary>
    public async Task<JsonObject> PostAsync(string path)
    {
        using var response = await Http.PostAsync(path, null, TestContext.Current.CancellationToken);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{path}: {(int)response.StatusCode} {body}\n{Output}");
        return (JsonObject)JsonNode.Parse(body)!;
    }

    public async Task<ShopState> UntilAsync(Func<ShopState, bool> condition, string what, int seconds = 20)
    {
        var limit = Stopwatch.StartNew();
        while (true)
        {
            var state = await StateAsync();
            if (condition(state))
            {
                return state;
            }

            Assert.True(limit.Elapsed < TimeSpan.FromSeconds(seconds), $"Not within {seconds} s: {what}\n{state}\n{Output}");
            await Task.Delay(50, TestContext.Current.CancellationToken);
        }
    }
}

/// <summary>What <c>/api/state</c> says.</summary>
public sealed class ShopState(JsonObject json)
{
    public int Failed => (int)json["failed"]!;

    public int Repeated => (int)json["repeated"]!;

    public decimal Taken => (decimal)json["taken"]!;

    public bool IsBusy => (bool)json["busy"]!;

    public int SlowestMs => (int)json["slowestMs"]!;

    public int? ZooKeeper => (int?)json["zooKeeper"]!["pid"];

    public bool AsksTwo => (bool)json["askTwo"]!;

    public int Calls => (int)json["calls"]!;

    public IReadOnlyList<string> Instances => [.. json["instances"]!.AsArray().Select(each => (string)each!["name"]!)];

    public IReadOnlyList<(string Type, string Field)> Mismatches => [.. json["mismatches"]!.AsArray().Select(each => ((string)each!["type"]!, (string)each["field"]!))];

    public IReadOnlyList<int> Processes => [.. json["instances"]!.AsArray().Select(each => (int?)each!["pid"]).Append(ZooKeeper).OfType<int>()];

    public string StateOf(string instance) => (string)Instance(instance)["state"]!;

    public int DelayOf(string instance) => (int)Instance(instance)["delayMs"]!;

    public int CallsOf(string instance) => (int)Instance(instance)["calls"]!;

    public int? ProcessOf(string instance) => (int?)Instance(instance)["pid"];

    public override string ToString() => json.ToJsonString();

    private JsonNode Instance(string name) => json["instances"]!.AsArray().Single(each => (string)each!["name"]! == name)!;
}

internal static class Processes
{
    public static async Task SignalAsync(int id, string signal)
    {
        using var kill = Process.Start("kill", [$"-{signal}", $"{id}"]);
        await kill.WaitForExitAsync();
    }

    /// <summary>Those that a process has started and that still run.</summary>
    public static IReadOnlyList<int> ChildrenOf(int parent) => [.. Directory.EnumerateDirectories("/proc")
        .Select(path => int.TryParse(Path.GetFileName(path), out var id) ? id : 0)
        .Where(id => id > 0 && FieldsOf(id) is [_, var itsParent, ..] && itsParent == $"{parent}")];

    /// <summary>The addresses on which a process listens, without their ports.</summary>
    public static IReadOnlyList<IPAddress> ListensOn(int id)
    {
        const string listening = "0A";
        var sockets = Directory.EnumerateFiles($"/proc/{id}/fd").Select(file => new FileInfo(file).LinkTarget).OfType<string>().ToHashSet();
        return [.. new[] { $"/proc/{id}/net/tcp", $"/proc/{id}/net/tcp6" }
            // A kernel without IPv6 has only one
            .Where(File.Exists)
            .SelectMany(table => File.ReadLines(table).Skip(1))
            .Select(line => line.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .Where(fields => fields[3] == listening && sockets.Contains($"socket:[{fields[9]}]"))
            .Select(fields => AddressOf(fields[1].Split(':')[0]))];
    }

    /// <summary>As the kernel writes it: groups of four bytes, each in the order of this machine. An IPv4 address on a socket for both, as Java opens it, becomes one again.</summary>
    internal static IPAddress AddressOf(string text)
    {
        var bytes = Convert.FromHexString(text).Chunk(4).SelectMany(group => BitConverter.IsLittleEndian ? group.Reverse() : group).ToArray();
        var address = new IPAddress(bytes);
        return address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
    }

    /// <summary>State, parent and so on. They come after the name, which can contain anything.</summary>
    private static string[] FieldsOf(int id)
    {
        try
        {
            var text = File.ReadAllText($"/proc/{id}/stat");
            return text[(text.LastIndexOf(')') + 2)..].Split(' ');
        }
        catch (IOException)
        {
            // It has just ended
            return [];
        }
    }

    public static bool Run(int id)
    {
        try
        {
            using var process = Process.GetProcessById(id);
            return !process.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }
}
