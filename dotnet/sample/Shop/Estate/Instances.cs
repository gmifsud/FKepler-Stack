using System.Net;
using System.Net.Sockets;
using Kepler.Calls;

namespace Kepler.Shop.Estate;

/// <summary>Starts, stops and kills the instances, and directs each of them through Kepler.</summary>
internal sealed class Instances(Jdk jdk, JavaBuild build, ZooKeeperProcess zooKeeper, IStage stage, IDelivery delivery, Journal journal) : IDisposable
{
    public const string Root = "/shop";

    private static readonly TimeSpan JoinLimit = TimeSpan.FromSeconds(30);

    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("kepler-shop");
    private readonly Dictionary<string, Running> _running = [];
    private readonly Lock _lock = new();
    private int _started;
    private bool _isEnding;

    /// <summary>A small heap, and a quick start instead of the highest speed.</summary>
    public static IReadOnlyList<string> JavaFlags(Jdk jdk) => ["-Xmx64m", "-XX:+UseSerialGC", "-XX:TieredStopAtLevel=1", .. jdk.Flags];

    /// <summary>What every node of the shop has in its settings. They are for one machine, and not for use elsewhere.</summary>
    public static IReadOnlyDictionary<string, string> Settings(string zooKeeper) => new Dictionary<string, string>
    {
        ["com.kepler.zookeeper.zkfactory.host"] = zooKeeper,
        ["com.kepler.zookeeper.zkfactory.open_acl"] = "true",
        // An instance that was killed leaves the registry after so long. Calls avoid it from the first moment
        ["com.kepler.zookeeper.zkfactory.timeout_session"] = "5000",
        ["com.kepler.zookeeper.zkcontext.root"] = Root,
        // Loopback only: a Java node decodes any class that it is sent
        ["com.kepler.connection.impl.defaultserver.binding"] = "127.0.0.1",
        ["com.kepler.host.impl.serverhost.pattern"] = "lo.*",
        ["com.kepler.host.impl.serverhost.check"] = "false",
    };

    public bool IsRunning(InstanceSpec spec) => Find(spec) is not null;

    /// <summary>Starts it unless it runs, and waits until it answers.</summary>
    public async Task StartAsync(InstanceSpec spec, CancellationToken cancellationToken)
    {
        if (IsRunning(spec))
        {
            return;
        }

        journal.Changed(spec, InstanceState.Starting);
        var port = FreePort();
        // A new name for each process, so that no call for it can reach what is left of the one before
        var sid = $"{spec.Name}.{Interlocked.Increment(ref _started)}";
        var settings = new Dictionary<string, string>(Settings(zooKeeper.Address))
        {
            ["com.kepler.host.impl.serverhost.sid"] = sid,
            ["com.kepler.host.impl.serverhost.port"] = $"{port}",
            ["com.kepler.host.impl.serverhost.stable"] = "true",
        };
        var process = spec.IsJava
            ? ChildProcess.Start(spec.Name, jdk.Java, [.. JavaFlags(jdk), .. settings.Select(each => $"-D{each.Key}={each.Value}"), "-cp", build.ClassPath(spec.IsNext), "shop.Main", spec.Service], _directory.FullName)
            : ChildProcess.Start(spec.Name, Environment.ProcessPath!, [typeof(Instances).Assembly.Location, spec.Service, .. settings.Select(each => $"--{each.Key}={each.Value}")], _directory.FullName);
        try
        {
            lock (_lock)
            {
                ObjectDisposedException.ThrowIf(_isEnding, this);
                _running.Add(spec.Name, new Running(process, sid));
            }

            journal.Begun(spec, port, process.Id);
            await process.ReadyAsync(cancellationToken);
            await JoinedAsync(spec, sid, cancellationToken);
        }
        catch
        {
            Forget(spec, process);
            process.Dispose();
            journal.Changed(spec, InstanceState.Down);
            throw;
        }

        journal.Changed(spec, InstanceState.Up);
        _ = WatchAsync(spec, process);
    }

    /// <summary>Lets it finish its work and leave the registry.</summary>
    public Task StopAsync(InstanceSpec spec) => EndAsync(spec, process => process.StopAsync());

    public Task KillAsync(InstanceSpec spec) => EndAsync(spec, process => process.KillAsync());

    /// <summary>From now on, each call of the shop takes at least so long there.</summary>
    public async Task SlowAsync(InstanceSpec spec, TimeSpan delay)
    {
        await AtAsync(spec, () => stage.SlowAsync((int)delay.TotalMilliseconds));
        journal.Slowed(spec, delay);
    }

    /// <summary>How many calls of the shop run there now.</summary>
    public async Task<int> BusyAsync(InstanceSpec spec)
    {
        var busy = 0;
        await AtAsync(spec, async () => busy = await stage.BusyAsync());
        return busy;
    }

    public Task HaveCouriersAsync(bool areThere) => delivery.HaveCouriersAsync(areThere);

    public void Dispose()
    {
        Running[] all;
        lock (_lock)
        {
            if (_isEnding)
            {
                // The container ends it, too
                return;
            }

            _isEnding = true;
            all = [.. _running.Values];
            _running.Clear();
        }

        foreach (var each in all)
        {
            each.Process.Dispose();
        }

        _directory.Delete(recursive: true);
    }

    private async Task EndAsync(InstanceSpec spec, Func<ChildProcess, Task> end)
    {
        Running? running;
        lock (_lock)
        {
            // First, so that nobody takes it for an accident
            _running.Remove(spec.Name, out running);
        }

        if (running is not null)
        {
            await end(running.Process);
            running.Process.Dispose();
            journal.Changed(spec, InstanceState.Down);
        }
    }

    private async Task WatchAsync(InstanceSpec spec, ChildProcess process)
    {
        await process.Ended;
        if (Forget(spec, process))
        {
            process.Dispose();
            journal.Changed(spec, InstanceState.Down);
            journal.Say($"{spec.Name} has ended by itself.");
        }
    }

    /// <returns>False if somebody has ended it on purpose.</returns>
    private bool Forget(InstanceSpec spec, ChildProcess process)
    {
        lock (_lock)
        {
            return _running.TryGetValue(spec.Name, out var running) && running.Process == process && _running.Remove(spec.Name);
        }
    }

    private Running? Find(InstanceSpec spec)
    {
        lock (_lock)
        {
            return _running.GetValueOrDefault(spec.Name);
        }
    }

    /// <summary>It is in the registry, and the shop is connected to it.</summary>
    private async Task JoinedAsync(InstanceSpec spec, string sid, CancellationToken cancellationToken)
    {
        var started = TimeProvider.System.GetTimestamp();
        while (true)
        {
            try
            {
                using var context = new CallContext { Instance = sid }.Use();
                await stage.BusyAsync().WaitAsync(cancellationToken);
                return;
            }
            catch (KeplerException) when (TimeProvider.System.GetElapsedTime(started) < JoinLimit)
            {
                // It has not been found yet
            }
            catch (KeplerException failure)
            {
                throw new ShopException($"{spec.Name} runs, but does not answer: {failure.Message}", failure);
            }
        }
    }

    private async Task AtAsync(InstanceSpec spec, Func<Task> call)
    {
        var running = Find(spec) ?? throw new CommandException($"{spec.Name} does not run.");
        using var context = new CallContext { Instance = running.Sid }.Use();
        await call();
    }

    /// <summary>Kepler looks for a free port by itself, but two nodes that start together can find the same.</summary>
    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private sealed record Running(ChildProcess Process, string Sid);
}
