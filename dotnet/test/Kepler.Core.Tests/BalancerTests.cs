using Kepler.Configuration;
using Kepler.Registry;
using Kepler.Routing;

namespace Kepler.Core.Tests;

public class BalancerTests
{
    /// <summary>S5a-3. Java leaves out every instance from the 27th on.</summary>
    [Theory, Parity("KP-RES-02")]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(27)]
    [InlineData(200)]
    public void In_turn_each_instance_gets_its_exact_share_of_any_calls_in_a_row(int count)
    {
        var random = new Random(count);
        for (var round = 0; round < 5; round++)
        {
            var instances = Enumerable.Range(0, count).Select(number => Instance($"h{number}", weight: random.Next(0, 6))).Append(Instance("last", weight: 1)).ToList();
            var total = instances.Sum(instance => instance.Weight);
            var balancer = new Balancer(random, inTurn: true);
            var calls = Enumerable.Range(0, 3 * total).Select(_ => Router.Choose(instances, instance => instance, "", balancer)!).ToList();

            foreach (var start in (int[])[0, 1, total / 2, total, 2 * total])
            {
                var shares = calls.GetRange(start, total).GroupBy(instance => instance).ToDictionary(same => same.Key, same => same.Count());
                Assert.Equal(instances.Where(instance => instance.Weight > 0).ToDictionary(instance => instance, instance => instance.Weight), shares);
            }
        }
    }

    [Fact, Parity("KP-RES-02")]
    public void Without_any_weight_all_take_turns()
    {
        var balancer = new Balancer(new Random(1), inTurn: true);
        Instance[] instances = [Instance("a"), Instance("b"), Instance("c")];

        var calls = Enumerable.Range(0, 3).Select(_ => Router.Choose(instances, instance => instance, "", balancer)).ToList();

        Assert.Equal(instances, calls.OrderBy(instance => instance!.Id.Host));
    }

    [Fact, Parity("KP-RES-02")]
    public void The_largest_weights_do_not_overflow()
    {
        var balancer = new Balancer(new Random(1), inTurn: true);
        var instances = Enumerable.Range(0, 200).Select(number => Instance($"h{number}", weight: int.MaxValue)).ToList();

        // Evenly spread, so that 200 calls in a row meet nearly all of them
        Assert.InRange(Enumerable.Range(0, 200).Select(_ => Router.Choose(instances, instance => instance, "", balancer)).Distinct().Count(), 150, 200);
    }

    /// <summary>With one count for all, calls that alternate between two tags would each meet only every second place.</summary>
    [Fact, Parity("KP-RES-02")]
    public void Calls_with_different_tags_do_not_take_each_others_turns()
    {
        var balancer = new Balancer(new Random(1), inTurn: true);
        Instance[] instances = [Instance("a", weight: 1), Instance("b", weight: 1), Instance("c", weight: 1, tag: "canary"), Instance("d", weight: 1, tag: "canary")];

        var calls = Enumerable.Range(0, 4).Select(number => Router.Choose(instances, instance => instance, number % 2 == 0 ? "" : "canary", balancer)!.Id.Host);

        Assert.Equal(["a", "b", "c", "d"], calls.Order());
    }

    /// <summary>Otherwise a provider that refuses everything could be the first choice each time.</summary>
    [Fact, Parity("KP-RES-02")]
    public void Another_attempt_does_not_use_up_a_turn()
    {
        var balancer = new Balancer(new Random(1), inTurn: true);
        Instance[] instances = [Instance("a", weight: 1), Instance("b", weight: 1)];

        var first = Enumerable.Range(0, 10).Select(_ =>
        {
            var chosen = Router.Choose(instances, instance => instance, "", balancer)!;
            Assert.NotEqual(chosen, Router.Choose(instances, instance => instance, "", balancer, except: new HashSet<InstanceId> { chosen.Id }, isRepeated: true));
            return chosen.Id.Host;
        }).ToList();

        Assert.Equal(5, first.Count(host => host == "a"));
    }

    [Theory, Parity("KP-RES-04")]
    // The profile's value wins, and names do not depend on case
    [InlineData("true", "orders", "near", 12)]
    [InlineData("true", null, "near", 7)]
    [InlineData("true", "orders", "far", 0)]
    [InlineData("true", "orders", "unknown", 6)]
    [InlineData("true", "orders", "", 6)]
    [InlineData("false", "orders", "near", 5)]
    public void A_location_adds_to_the_weight(string enabled, string? profile, string location, int expected)
    {
        var balancer = Balancer.From(
            Settings(
                ("com.kepler.config.profile.enabled", "true"),
                ("com.kepler.router.routing.loadbalance.location_enabled", enabled),
                ("com.kepler.router.routing.loadbalance.location_priority", "1"),
                ("com.kepler.router.routing.loadbalance.location_priority.Near", "2"),
                ("orders.com.kepler.router.routing.loadbalance.location_priority.near", "7"),
                ("com.kepler.router.routing.loadbalance.location_priority.far", "-2147483648")),
            profile,
            Random.Shared);

        Assert.Equal(expected, balancer.WeightOf(Instance("a", weight: 5, location: location)));
    }

    /// <summary>What it is like among others does not depend on whether they have been tried.</summary>
    [Fact, Parity("KP-RES-04")]
    public void An_instance_that_its_location_rules_out_gets_no_second_attempts_either()
    {
        var balancer = new Balancer(Random.Shared, locations: new Dictionary<string, int> { ["far"] = -5 });
        Instance[] instances = [Instance("a", weight: 5, location: "far"), Instance("b", weight: 5)];

        Assert.Equal("b", Router.Choose(instances, instance => instance, "", balancer)!.Id.Host);
        Assert.Null(Router.Choose(instances, instance => instance, "", balancer, except: new HashSet<InstanceId> { instances[1].Id }));
    }

    /// <summary>Otherwise all clients that start together would call the same instance first.</summary>
    [Fact, Parity("KP-RES-02")]
    public void Clients_do_not_all_begin_with_the_same_instance()
    {
        Instance[] instances = [Instance("a", weight: 1), Instance("b", weight: 1), Instance("c", weight: 1)];

        var first = Enumerable.Range(0, 30).Select(client => Router.Choose(instances, instance => instance, "", new Balancer(new Random(client), inTurn: true)));

        Assert.Equal(3, first.Distinct().Count());
    }

    [Theory, Parity("KP-RES-02", "KP-RES-04")]
    [InlineData("com.kepler.host.impl.defaulthostcontext.routing", "random")]
    [InlineData("com.kepler.router.routing.loadbalance.location_priority.near", "abc")]
    public void A_setting_that_cannot_work_is_named(string key, string value) => Assert.Equal(
        key,
        Assert.Throws<InvalidSettingException>(() => Balancer.From(Settings((key, value), ("com.kepler.router.routing.loadbalance.location_enabled", "true")), null, Random.Shared)).Key);

    private static Settings Settings(params (string Key, string Value)[] values) => new(values.Select(entry => KeyValuePair.Create(entry.Key, entry.Value)));

    private static Instance Instance(string host, int weight = 0, string tag = "", string location = "") =>
        new(new ServiceKey("s", "1"), new InstanceId(host, 1, "1", host)) { Weight = weight, Tag = tag, Location = location };
}
