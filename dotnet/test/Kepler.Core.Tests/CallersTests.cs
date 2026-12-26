using Kepler.Serving;

namespace Kepler.Core.Tests;

public sealed class CallersTests
{
    private const int Greed = 4;

    /// <summary>For any order of any calls: a model that adds up what is held knows who gets what, and nothing is left at the end.</summary>
    [Theory, Parity("KP-SRV-05")]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void What_a_caller_gets_depends_on_what_is_free(int seed)
    {
        var random = new Random(seed);
        for (var round = 0; round < 50; round++)
        {
            var limits = new ServerLimits { Requests = random.Next(1, 30), RequestBytes = random.Next(1, 2000), ReplyBytes = random.Next(1, 2000) };
            var callers = new Callers(limits);
            var joined = new List<(string Address, Callers.Caller Caller)>();
            var requests = new List<(string Address, Callers.Caller Caller, int Bytes, List<int> Replies)>();
            for (var step = 0; step < 300; step++)
            {
                switch (random.Next(6))
                {
                    case 0:
                        var address = $"10.0.0.{random.Next(4)}";
                        joined.Add((address, callers.Join($"{address}:{random.Next(1, 60_000)}")));
                        break;
                    case 1 when joined.Count > 0:
                        // Its requests may go on
                        callers.Leave(Take(joined, random).Caller);
                        break;
                    case 2 or 3 when joined.Count > 0:
                        var (from, caller) = joined[random.Next(joined.Count)];
                        var bytes = random.Next(300);
                        var own = requests.Where(request => request.Address == from).ToList();
                        var expected = Fits(limits.Requests, requests.Count, own.Count, 1)
                            && Fits(limits.RequestBytes, requests.Sum(request => request.Bytes), own.Sum(request => request.Bytes), bytes);
                        Assert.Equal(expected, callers.TryTakeRequest(caller, bytes));
                        if (expected)
                        {
                            requests.Add((from, caller, bytes, []));
                        }

                        break;
                    case 4 when requests.Count > 0:
                        var one = requests[random.Next(requests.Count)];
                        var size = random.Next(1, 600);
                        var room = Fits(limits.ReplyBytes, requests.Sum(request => request.Replies.Sum()), requests.Where(request => request.Address == one.Address).Sum(request => request.Replies.Sum()), size);
                        Assert.Equal(room, callers.TryTakeReply(one.Caller, size));
                        if (room)
                        {
                            one.Replies.Add(size);
                        }

                        break;
                    case 5 when requests.Count > 0:
                        End(Take(requests, random));
                        break;
                }

                Assert.Equal((requests.Sum(request => request.Bytes), requests.Sum(request => request.Replies.Sum())), (callers.RequestBytes, callers.ReplyBytes));
                Assert.Equal(joined.Select(entry => entry.Address).Concat(requests.Select(request => request.Address)).Distinct().Count(), callers.Count);
            }

            requests.ForEach(End);
            joined.ForEach(entry => callers.Leave(entry.Caller));
            Assert.Equal((0, 0, 0), (callers.Count, callers.RequestBytes, callers.ReplyBytes));

            void End((string Address, Callers.Caller Caller, int Bytes, List<int> Replies) request)
            {
                request.Replies.ForEach(bytes => callers.GiveBackReply(request.Caller, bytes));
                callers.GiveBackRequest(request.Caller, request.Bytes);
            }
        }
    }

    /// <summary>The numbers of the plan, for 256 MiB in pieces of 1 MiB.</summary>
    [Theory, Parity("KP-SRV-05")]
    [InlineData(1, 204)]
    [InlineData(2, 113)]
    [InlineData(8, 30)]
    public void Callers_that_take_all_they_can_get_about_the_same_and_leave_room(int greedy, int each)
    {
        const int piece = 1024 * 1024;
        var callers = new Callers(new ServerLimits());
        var all = Enumerable.Range(0, greedy).Select(number => callers.Join($"10.0.0.{number}:1")).ToList();

        for (var takes = true; takes;)
        {
            takes = false;
            foreach (var caller in all)
            {
                takes |= callers.TryTakeReply(caller, piece);
            }
        }

        Assert.All(all, caller => Assert.InRange(caller.ReplyBytes / piece, each - 1, each + 2));
        Assert.True(callers.TryTakeReply(callers.Join("10.0.1.1:1"), 4 * piece));
    }

    [Fact, Parity("KP-SRV-05")]
    public void Every_port_of_an_address_is_the_same_caller()
    {
        var callers = new Callers(new ServerLimits());

        Assert.Same(callers.Join("10.0.0.1:1"), callers.Join("10.0.0.1:2"));
        Assert.NotSame(callers.Join("10.0.0.1:1"), callers.Join("10.0.0.2:1"));
        Assert.Same(callers.Join("[2001:db8::1]:1"), callers.Join("[2001:db8::1]:2"));
        Assert.NotSame(callers.Join("[2001:db8::1]:1"), callers.Join("[2001:db8::2]:1"));
        // Not from a socket, so it cannot be split
        Assert.Same(callers.Join("elsewhere"), callers.Join("elsewhere"));
    }

    private static bool Fits(long limit, long all, long own, long amount) =>
        all + amount <= limit && (own == 0 || own + amount <= Greed * (limit - all - amount));

    private static T Take<T>(List<T> list, Random random)
    {
        var at = random.Next(list.Count);
        var item = list[at];
        list.RemoveAt(at);
        return item;
    }
}
