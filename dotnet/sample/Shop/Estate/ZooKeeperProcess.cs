namespace Kepler.Shop.Estate;

/// <summary>ZooKeeper, which every process needs first.</summary>
internal sealed class ZooKeeperProcess : IDisposable
{
    private readonly DirectoryInfo _directory;
    private readonly ChildProcess _process;

    private ZooKeeperProcess(DirectoryInfo directory, ChildProcess process, string address) => (_directory, _process, Address) = (directory, process, address);

    public string Address { get; }

    /// <summary>Null if it has ended.</summary>
    public int? ProcessId => _process.Ended.IsCompleted ? null : _process.Id;

    /// <summary>Completes when it has ended, for whatever reason.</summary>
    public Task Ended => _process.Ended;

    public static async Task<ZooKeeperProcess> StartAsync(Jdk jdk, JavaBuild build, CancellationToken cancellationToken)
    {
        var directory = Directory.CreateTempSubdirectory("kepler-shop-zookeeper");
        var process = ChildProcess.Start("ZooKeeper", jdk.Java, [.. Instances.JavaFlags(jdk), "-cp", build.ClassPath(isNext: false), "shop.Main", "zookeeper", directory.FullName], directory.FullName);
        try
        {
            return new ZooKeeperProcess(directory, process, $"127.0.0.1:{await process.ReadyAsync(cancellationToken)}");
        }
        catch
        {
            process.Dispose();
            directory.Delete(recursive: true);
            throw;
        }
    }

    public void Dispose()
    {
        _process.Dispose();
        _directory.Delete(recursive: true);
    }
}
