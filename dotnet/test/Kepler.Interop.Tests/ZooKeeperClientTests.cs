namespace Kepler.Interop.Tests;

/// <summary>What the registry needs from the ZooKeeper package, and cannot show itself because it tries again.</summary>
public sealed class ZooKeeperClientTests(Oracle oracle)
{
    /// <summary>
    /// ZooKeeperNetEx 3.4.12.4 took a healthy connection for a broken one about once in 80 such calls, but only on Linux.
    /// See docs/dotnet-port/spec.md § Risks.
    /// </summary>
    [Fact]
    public async Task Replies_that_arrive_together_do_not_break_the_connection()
    {
        await using var client = await RawClient.StartAsync(oracle.ZooKeeper);

        for (var pair = 0; pair < 1000; pair++)
        {
            await Task.WhenAll(client.Client.existsAsync("/"), client.Client.existsAsync("/"));
        }
    }
}
