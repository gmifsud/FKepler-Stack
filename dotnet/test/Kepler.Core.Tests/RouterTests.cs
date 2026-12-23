using Kepler.Registry;
using Kepler.Routing;

namespace Kepler.Core.Tests;

public class RouterTests
{
    private const int Draws = 100_000;

    [Fact, Parity("KP-RES-01")]
    public void Instances_get_calls_in_proportion_to_their_weight()
    {
        var shares = Shares("", ("a", "", 1), ("b", "", 3), ("c", "", 0), ("d", "", 6));

        Assert.False(shares.ContainsKey("c"));
        // Five standard deviations of a binomial share are below 0.008
        Assert.Equal(0.1, shares["a"], 0.01);
        Assert.Equal(0.3, shares["b"], 0.01);
        Assert.Equal(0.6, shares["d"], 0.01);
    }

    [Fact, Parity("KP-RES-01")]
    public void Without_any_weight_all_get_the_same()
    {
        var shares = Shares("", ("a", "", 0), ("b", "", 0));

        Assert.Equal(0.5, shares["a"], 0.01);
        Assert.Equal(0.5, shares["b"], 0.01);
    }

    [Fact]
    public void The_largest_weights_do_not_overflow() =>
        Assert.Equal(2, Shares("", ("a", "", int.MaxValue), ("b", "", int.MaxValue)).Count);

    [Theory, Parity("KP-RES-03")]
    [InlineData("", "plain")]
    [InlineData("canary", "canary")]
    [InlineData("beta", "both")]
    [InlineData("none, canary", "canary")]
    [InlineData("canary,beta", "canary")]
    [InlineData("none", "plain")]
    public void A_call_goes_to_the_first_tag_that_exists_or_to_untagged_instances(string tag, string expected) =>
        Assert.Equal([expected], Shares(tag, ("plain", "", 5), ("canary", "canary", 5), ("both", "beta,gamma", 5)).Keys);

    [Theory, Parity("KP-RES-03")]
    [InlineData("")]
    [InlineData("other")]
    public void A_tagged_instance_never_serves_a_call_that_did_not_ask_for_it(string tag) =>
        Assert.Empty(Shares(tag, ("canary", "canary", 5)));

    private static Dictionary<string, double> Shares(string tag, params (string Name, string Tag, int Weight)[] instances)
    {
        var balancer = new Balancer(new Random(20261223));
        Instance[] candidates = [.. instances.Select(instance => new Instance(new ServiceKey("s", "1"), new InstanceId(instance.Name, 1, "1", "")) { Tag = instance.Tag, Weight = instance.Weight })];
        return Enumerable.Range(0, Draws).Select(_ => Router.Choose(candidates, instance => instance, tag, balancer)).OfType<Instance>()
            .GroupBy(chosen => chosen.Id.Host).ToDictionary(group => group.Key, group => (double)group.Count() / Draws);
    }
}
