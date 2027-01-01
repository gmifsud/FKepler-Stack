using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;

namespace Kepler.Shop.Tests;

/// <summary>
/// Plays the demo. The tests look at the processes and at what was counted, and never at what the shop says about it. Each begins with a
/// reset, so they can run in any order.
/// </summary>
public sealed class ShopTests(ShopProcess shop) : IClassFixture<ShopProcess>
{
    private static readonly string[] Six = ["stock-java", "stock-net", "prices-java", "prices-net", "payments-java", "delivery-net"];

    /// <summary>L-01.</summary>
    [Fact]
    public async Task Every_process_runs_and_both_languages_answer()
    {
        await shop.PostAsync("/api/reset");
        var before = await shop.StateAsync();

        var state = await shop.UntilAsync(now => Six[..4].All(name => now.CallsOf(name) > before.CallsOf(name)), "both languages answer");

        Assert.Equal(Six, state.Instances);
        Assert.All(Six, name => Assert.Equal("up", state.StateOf(name)));
        Assert.Equal(8, state.Processes.Append(shop.Process.Id).Distinct().Count(Processes.Run));
        Assert.Equal(before.Failed, state.Failed);
    }

    /// <summary>A Java instance decodes whatever it is sent, and the page kills processes.</summary>
    [Fact]
    public async Task Everything_listens_on_loopback_only()
    {
        await shop.PostAsync("/api/reset");

        foreach (var process in (await shop.StateAsync()).Processes.Append(shop.Process.Id))
        {
            Assert.Equal([IPAddress.Loopback], Processes.ListensOn(process).Distinct());
        }
    }

    /// <summary>L-02 to L-04.</summary>
    /// <param name="order">Scenes, and what somebody kills by hand between them.</param>
    [Theory]
    [InlineData("1 2 3 4 5")]
    [InlineData("5 4 3 2 1")]
    [InlineData("kill:stock-net 2")]
    public async Task Scenes_keep_their_promise_in_any_order(string order)
    {
        await shop.PostAsync("/api/reset");
        foreach (var each in order.Split(' '))
        {
            if (each.Split(':') is [_, var victim])
            {
                await shop.PostAsync($"/api/instances/{victim}/kill");
                continue;
            }

            await (each switch
            {
                "1" => TwoLanguagesAsync(),
                "2" => KillAsync(),
                "3" => SlowSupplierAsync(),
                "4" => UndoAsync(),
                _ => DriftAsync(),
            });
        }
    }

    /// <summary>Each of these leaves something behind that would spoil the next.</summary>
    [Fact]
    public async Task A_scene_first_puts_back_what_was_left()
    {
        await shop.PostAsync("/api/reset");
        await shop.PostAsync("/api/instances/stock-net/slow");
        Assert.Equal(800, (await shop.StateAsync()).DelayOf("stock-net"));
        await StepAsync(3, 0);
        Assert.Equal(0, (await shop.StateAsync()).DelayOf("stock-net"));
        await StepAsync(3, 1);
        Assert.True((await shop.StateAsync()).AsksTwo);

        await StepAsync(4, 0);
        await AllAsync();
        await StepAsync(5, 0);
        Assert.True((bool)(await shop.PostAsync("/api/orders"))["succeeded"]!);
        await StepAsync(1, 0);
        Assert.Equal(Six, (await shop.StateAsync()).Instances);
        await StepAsync(4, 0);
        await AllAsync();
    }

    /// <summary>The second step says that one of two is slow. So that has to be true, whatever the viewer did since the first.</summary>
    [Theory]
    [InlineData("normal")]
    [InlineData("kill")]
    public async Task Two_are_asked_while_one_of_them_is_slow(string command)
    {
        await shop.PostAsync("/api/reset");
        await StepAsync(3, 0);
        await shop.PostAsync($"/api/instances/prices-java/{command}");

        await StepAsync(3, 1);

        var state = await shop.StateAsync();
        Assert.Equal("up", state.StateOf("prices-java"));
        Assert.Equal(800, state.DelayOf("prices-java"));
    }

    /// <summary>It works without the internet.</summary>
    [Fact]
    public async Task The_page_loads_nothing_from_elsewhere()
    {
        using var response = await shop.Http.GetAsync("/", TestContext.Current.CancellationToken);

        Assert.Equal("text/html", response.Content.Headers.ContentType?.MediaType);
        var page = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Contains("<title>Kepler shop</title>", page, StringComparison.Ordinal);
        // The name of a namespace is the only address in it
        Assert.DoesNotContain("//", page.Replace("http://www.w3.org/2000/svg", "", StringComparison.Ordinal).Replace("// ", "", StringComparison.Ordinal), StringComparison.Ordinal);
    }

    /// <summary>A page of somebody else could show this one unseen, and have the user click on it.</summary>
    [Fact]
    public async Task No_other_page_can_frame_this_one()
    {
        using var response = await shop.Http.GetAsync("/", TestContext.Current.CancellationToken);

        Assert.Equal("DENY", Assert.Single(response.Headers.GetValues("X-Frame-Options")));
        Assert.Contains("frame-ancestors 'none'", Assert.Single(response.Headers.GetValues("Content-Security-Policy")), StringComparison.Ordinal);
    }

    [Fact]
    public async Task What_is_down_cannot_be_killed()
    {
        await shop.PostAsync("/api/reset");
        await shop.PostAsync("/api/instances/stock-net/kill");

        using var response = await shop.Http.PostAsync("/api/instances/stock-net/kill", null, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    private async Task TwoLanguagesAsync()
    {
        await StepAsync(1, 0);
        await OnlyAsync(running: "net", stopped: "java");
        await StepAsync(1, 1);
        await OnlyAsync(running: "java", stopped: "net");
        await StepAsync(1, 2);
        await AllAsync();

        async Task OnlyAsync(string running, string stopped)
        {
            var before = await shop.StateAsync();
            Assert.Equal("down", before.StateOf($"stock-{stopped}"));
            Assert.Equal("down", before.StateOf($"prices-{stopped}"));
            var after = await shop.UntilAsync(
                now => now.CallsOf($"stock-{running}") > before.CallsOf($"stock-{running}") + 5 && now.CallsOf($"prices-{running}") > before.CallsOf($"prices-{running}") + 5,
                $"{running} goes on alone");
            Assert.Equal(before.CallsOf($"stock-{stopped}"), after.CallsOf($"stock-{stopped}"));
            Assert.Equal(before.Failed, after.Failed);
        }
    }

    private async Task KillAsync()
    {
        // The step puts back what came before, which can start the process anew. So its process is known only afterwards
        var before = await shop.StateAsync();

        await StepAsync(2, 0);

        var after = await shop.StateAsync();
        Assert.Equal("down", after.StateOf("stock-java"));
        Assert.Null(after.ProcessOf("stock-java"));
        Assert.Equal("up", after.StateOf("stock-net"));
        Assert.True(after.Repeated > before.Repeated, "No call was repeated");
        Assert.Equal(before.Failed, after.Failed);
        await StepAsync(2, 1);
        await AllAsync();
    }

    private async Task SlowSupplierAsync()
    {
        await StepAsync(3, 0);
        await shop.UntilAsync(now => now.SlowestMs >= 800, "a price takes long");

        await StepAsync(3, 1);

        // Those of the time before have to leave the last ten seconds first
        var fast = await shop.UntilAsync(now => now.SlowestMs < 400, "no price takes long", seconds: 40);
        await shop.UntilAsync(now => now.CallsOf("prices-net") > fast.CallsOf("prices-net") + 5, "prices arrive");
        Assert.True((await shop.StateAsync()).SlowestMs < 400);
        await StepAsync(3, 2);
        await AllAsync();
    }

    private async Task UndoAsync()
    {
        var order = await shop.PostAsync("/api/orders");
        Assert.True((bool)order["succeeded"]!);
        var before = await shop.StateAsync();
        Assert.True(before.Taken > 0);

        await StepAsync(4, 0);

        var after = await shop.StateAsync();
        Assert.Equal(before.Taken, after.Taken);
        Assert.Equal(before.Failed, after.Failed);
        // To have no courier is an answer, and no error. The page draws it like that
        Assert.Equal(before.CallsOf("delivery-net") + 1, after.CallsOf("delivery-net"));
        // Nothing of the scene is left behind
        await StepAsync(4, 1);
        order = await shop.PostAsync("/api/orders");
        Assert.True((bool)order["succeeded"]!);
    }

    private async Task DriftAsync()
    {
        await StepAsync(5, 0);

        var state = await shop.UntilAsync(now => now.CallsOf("stock-java-next") > 0, "the new version answers");
        Assert.Contains(("shop.StockLevel", "reserved"), state.Mismatches);
        await StepAsync(5, 1);
        state = await shop.StateAsync();
        Assert.Equal(Six, state.Instances);
    }

    /// <summary>L-06. A web site that the user visits can send requests to this machine.</summary>
    [Theory]
    [InlineData("Host", "evil.example")]
    [InlineData("Origin", "http://evil.example")]
    [InlineData("Origin", "null")]
    [InlineData("Origin", "http://127.0.0.1:1")]
    public async Task A_foreign_host_or_origin_changes_nothing(string header, string value)
    {
        await shop.PostAsync("/api/reset");
        var process = (await shop.StateAsync()).ProcessOf("stock-java");
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/instances/stock-java/kill");
        request.Headers.TryAddWithoutValidation(header, value);

        using var response = await shop.Http.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(process, (await shop.StateAsync()).ProcessOf("stock-java"));
        Assert.True(Processes.Run(process!.Value));
    }

    [Fact]
    public async Task The_page_itself_may_give_commands()
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/reset");
        request.Headers.TryAddWithoutValidation("Origin", shop.Http.BaseAddress!.GetLeftPart(UriPartial.Authority));

        using var response = await shop.Http.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task A_command_during_another_is_refused()
    {
        await shop.PostAsync("/api/reset");
        var process = (await shop.StateAsync()).ProcessOf("prices-net");
        var scene = shop.PostAsync("/api/scenes/3/0");
        await shop.UntilAsync(now => now.IsBusy, "the scene starts");

        using var response = await shop.Http.PostAsync("/api/instances/prices-net/kill", null, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        await scene;
        Assert.Equal(process, (await shop.StateAsync()).ProcessOf("prices-net"));
    }

    [Theory]
    [InlineData("/api/scenes/2/1", HttpStatusCode.Conflict)]
    [InlineData("/api/scenes/6/0", HttpStatusCode.NotFound)]
    [InlineData("/api/scenes/2/9", HttpStatusCode.Conflict)]
    [InlineData("/api/instances/payments-java/kill", HttpStatusCode.NotFound)]
    [InlineData("/api/instances/nobody/kill", HttpStatusCode.NotFound)]
    [InlineData("/api/instances/stock-net/explode", HttpStatusCode.NotFound)]
    [InlineData("/api/instances/stock-net/start", HttpStatusCode.Conflict)]
    public async Task What_makes_no_sense_is_refused(string path, HttpStatusCode expected)
    {
        await shop.PostAsync("/api/reset");

        using var response = await shop.Http.PostAsync(path, null, TestContext.Current.CancellationToken);

        Assert.Equal(expected, response.StatusCode);
        await AllAsync();
    }

    [Fact]
    public async Task Without_any_stock_customers_see_failures_until_a_reset()
    {
        await shop.PostAsync("/api/reset");
        var before = await shop.StateAsync();

        await shop.PostAsync("/api/instances/stock-java/kill");
        await shop.PostAsync("/api/instances/stock-net/kill");

        await shop.UntilAsync(now => now.Failed > before.Failed, "customers see failures");
        await shop.PostAsync("/api/reset");
        // Calls that wait since before the reset find an instance now
        var mended = await shop.StateAsync();
        await shop.UntilAsync(now => now.CallsOf("stock-net") > mended.CallsOf("stock-net") + 10, "stock answers again");
        Assert.Equal(mended.Failed, (await shop.StateAsync()).Failed);
        await AllAsync();
    }

    [Fact]
    public async Task An_instance_that_dies_by_itself_is_noticed()
    {
        await shop.PostAsync("/api/reset");
        using (var process = Process.GetProcessById((await shop.StateAsync()).ProcessOf("prices-net")!.Value))
        {
            process.Kill();
        }

        await shop.UntilAsync(now => now.StateOf("prices-net") == "down", "it is noticed");

        await shop.PostAsync("/api/instances/prices-net/start");
        await AllAsync();
    }

    /// <summary>A process that hangs cannot finish its work, so only force ends it at once. The shop gives one that it stops 8 s.</summary>
    [Fact]
    public async Task To_kill_is_not_to_stop()
    {
        await shop.PostAsync("/api/reset");
        var process = (await shop.StateAsync()).ProcessOf("prices-net")!.Value;
        await Processes.SignalAsync(process, "STOP");

        var took = Stopwatch.StartNew();
        await shop.PostAsync("/api/instances/prices-net/kill");

        Assert.True(took.Elapsed < TimeSpan.FromSeconds(4), $"It took {took.Elapsed}");
        Assert.False(Processes.Run(process));
    }

    /// <summary>The page reads these.</summary>
    [Fact]
    public async Task Calls_arrive_as_events()
    {
        await shop.PostAsync("/api/reset");
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(20));
        using var reader = new StreamReader(await shop.Http.GetStreamAsync("/api/events", limit.Token));
        var kinds = new HashSet<string>();

        while (kinds.Count < 2 && await reader.ReadLineAsync(limit.Token) is { } line)
        {
            if (line.StartsWith("event: ", StringComparison.Ordinal))
            {
                kinds.Add(line["event: ".Length..]);
            }
        }

        Assert.Equal(["call", "state"], kinds.Order());
    }

    private async Task StepAsync(int scene, int step)
    {
        var result = await shop.PostAsync(string.Create(CultureInfo.InvariantCulture, $"/api/scenes/{scene}/{step}"));
        // Only that it does not contradict what the test has seen for itself
        Assert.True((bool?)result["isKept"] is not false, $"Scene {scene}, step {step}: {result.ToJsonString()}");
    }

    private async Task AllAsync()
    {
        var state = await shop.StateAsync();
        Assert.Equal(Six, state.Instances);
        Assert.All(Six, name => Assert.Equal(("up", 0), (state.StateOf(name), state.DelayOf(name))));
        Assert.False(state.AsksTwo);
    }
}

/// <summary>L-05. Each needs a shop of its own.</summary>
public sealed class ShopEndTests
{
    [Theory]
    [InlineData("TERM")]
    [InlineData("KILL")]
    public async Task No_process_outlives_the_shop(string signal)
    {
        await using var shop = new ShopProcess();
        await shop.InitializeAsync();
        var all = (await shop.StateAsync()).Processes;
        Assert.Equal(7, all.Count(Processes.Run));

        await shop.SignalAsync(signal);

        await EndedAsync(shop, all, signal);
    }

    private static async Task EndedAsync(ShopProcess shop, IReadOnlyList<int> all, string signal)
    {
        var limit = Stopwatch.StartNew();
        while (all.Any(Processes.Run) || !shop.Process.HasExited)
        {
            Assert.True(limit.Elapsed < TimeSpan.FromSeconds(10), $"Still there: {string.Join(", ", all.Where(Processes.Run))}");
            await Task.Delay(100, TestContext.Current.CancellationToken);
        }

        if (signal == "TERM")
        {
            AssertOrderly(shop);
        }
    }

    /// <summary>While it waits for the instances, which is when people lose patience.</summary>
    [Theory]
    [InlineData("TERM")]
    [InlineData("KILL")]
    public async Task It_can_be_ended_before_it_is_open(string signal)
    {
        await using var shop = new ShopProcess();
        await shop.StartAsync("Starting the instances.");
        IReadOnlyList<int> all;
        while ((all = Processes.ChildrenOf(shop.Process.Id)).Count < 7)
        {
            Assert.DoesNotContain("The shop is open", shop.Output, StringComparison.Ordinal);
            await Task.Delay(5, TestContext.Current.CancellationToken);
        }

        await shop.SignalAsync(signal);

        await EndedAsync(shop, all, signal);
    }

    [Fact]
    public async Task A_port_in_use_is_said_in_one_sentence()
    {
        using var other = new TcpListener(IPAddress.Loopback, 0);
        other.Start();
        await using var shop = new ShopProcess();

        await shop.StartAsync("is in use", ((IPEndPoint)other.LocalEndpoint).Port);

        await shop.Process.WaitForExitAsync(TestContext.Current.CancellationToken);
        Assert.Equal(1, shop.Process.ExitCode);
        Assert.DoesNotContain("   at ", shop.Output, StringComparison.Ordinal);
    }

    /// <summary>Instances that know each other need no registry. Kepler keeps what it has last read.</summary>
    [Fact]
    public async Task Without_ZooKeeper_the_shop_goes_on_and_says_so()
    {
        await using var shop = new ShopProcess();
        await shop.InitializeAsync();
        await Processes.SignalAsync((await shop.StateAsync()).ZooKeeper!.Value, "KILL");

        var before = await shop.UntilAsync(now => now.ZooKeeper is null, "it is noticed");

        // Longer than the session of 5 s that each of them had
        await Task.Delay(TimeSpan.FromSeconds(8), TestContext.Current.CancellationToken);
        var after = await shop.StateAsync();
        Assert.True(after.Calls > before.Calls + 40, $"{after.Calls - before.Calls} calls");
        Assert.Equal(before.Failed, after.Failed);
    }

    private static void AssertOrderly(ShopProcess shop)
    {
        Assert.Equal(0, shop.Process.ExitCode);
        Assert.DoesNotContain("   at ", shop.Output, StringComparison.Ordinal);
    }
}
