using Kepler.Registry;
using Kepler.ZooKeeper;

namespace Kepler.Contract.Tests;

public class PublicationTests
{
    private static readonly Instance Light = new(new ServiceKey("a.Orders", "1"), new InstanceId("10.0.0.1", 9876, "1", "s")) { Weight = 1 };
    private static readonly Instance Heavy = Light with { Weight = 9 };

    [Fact]
    public void A_request_that_failed_gives_way_to_the_one_before()
    {
        var publication = new Publication("/a");
        publication.Settle(publication.Ask(Light));
        var failed = publication.Ask(Heavy);

        publication.Drop(failed);

        Assert.Equal(Light, publication.Current?.Instance);
    }

    [Fact]
    public void A_later_request_settles_the_earlier_ones()
    {
        var publication = new Publication("/a");
        var (first, second, third) = (publication.Ask(Light), publication.Ask(Heavy), publication.Ask(null));

        publication.Settle(second);

        Assert.True(first.Applied.Task.IsCompletedSuccessfully && second.Applied.Task.IsCompletedSuccessfully);
        Assert.False(third.Applied.Task.IsCompleted);
        Assert.Same(third, publication.Current);
    }

    [Fact]
    public void A_service_without_a_version_ignores_the_nodes_of_its_versions()
    {
        var observation = new Observation(new ServiceKey("a.Orders", ""), "/kepler/a.Orders", _ => { });
        observation.TakeStale(everything: false);

        observation.MarkStale("/kepler/a.Orders/1.0.0/0000000001");
        Assert.True(observation.TakeStale(everything: false).IsNone);

        observation.MarkStale("/kepler/a.Orders/0000000001");
        Assert.Equal(["0000000001"], observation.TakeStale(everything: false).Nodes);
    }
}
