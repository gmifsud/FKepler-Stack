using System.Collections.Concurrent;
using Kepler.Configuration;

namespace Kepler.Testing;

/// <summary>For calls that go to several nodes at once, as in Cluster.java.</summary>
[KeplerService("oracle.Cluster", Version = "1")]
public interface ICluster
{
    /// <summary>One line with the sid of the node and the text, and one for each text that it has been told.</summary>
    [KeplerForkJoin]
    Task<IReadOnlyList<string>> SeenAsync(string text);

    /// <summary>Fails on the node whose sid is the text.</summary>
    [KeplerBroadcast]
    Task TellAsync(string text);

    /// <summary>The sid of the node. Late, if it is the text.</summary>
    [KeplerCompete(Span = 2), KeplerIdempotent]
    Task<string> AskAsync(string text);
}

public sealed class ClusterService(Settings settings, ClusterService.Memory memory) : ICluster
{
    /// <summary>What a node has been told.</summary>
    public sealed class Memory
    {
        public ConcurrentQueue<string> Texts { get; } = new();
    }

    private readonly string _sid = settings.Get(KeplerKeys.HostSid);

    public Task<IReadOnlyList<string>> SeenAsync(string text) =>
        Task.FromResult<IReadOnlyList<string>>([$"{_sid} saw {text}", .. memory.Texts.Select(told => $"{_sid} was told {told}")]);

    public Task TellAsync(string text)
    {
        memory.Texts.Enqueue(text);
        return text == _sid ? throw new InvalidOperationException("not me") : Task.CompletedTask;
    }

    public async Task<string> AskAsync(string text)
    {
        await Task.Delay(text == _sid ? TimeSpan.FromSeconds(4) : TimeSpan.Zero);
        return _sid;
    }
}
