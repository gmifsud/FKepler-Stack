using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Kepler.Shop.Estate;
using Kepler.Telemetry;

namespace Kepler.Shop.Tests;

public sealed class JdkTests : IDisposable
{
    private readonly DirectoryInfo _home = Directory.CreateTempSubdirectory("kepler-jdk");

    public void Dispose() => _home.Delete(recursive: true);

    [Theory]
    [InlineData("1.8.0_452", 8)]
    [InlineData("11.0.27", 11)]
    [InlineData("21", 21)]
    public void A_version_that_Kepler_supports_is_accepted(string version, int expected)
    {
        Install(version);

        Assert.Equal(expected, Jdk.At(_home.FullName).Version);
    }

    [Theory]
    [InlineData("25.0.1")]
    [InlineData("1.7.0_80")]
    public void Another_version_is_refused_and_the_sentence_says_which_ones_work(string version)
    {
        Install(version);

        var problem = Assert.Throws<ShopException>(() => Jdk.At(_home.FullName));

        Assert.Contains("8 to 21", problem.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("/there/is/nothing")]
    public void Without_a_JDK_the_sentence_names_the_variable(string? home)
    {
        var problem = Assert.Throws<ShopException>(() => Jdk.At(home));

        Assert.Contains("JAVA_HOME", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_compiler_that_cannot_run_is_no_JDK()
    {
        File.WriteAllText(Path.Combine(_home.CreateSubdirectory("bin").FullName, "javac"), "");

        var problem = Assert.Throws<ShopException>(() => Jdk.At(_home.FullName));

        Assert.Contains("JAVA_HOME", problem.Message, StringComparison.Ordinal);
    }

    /// <summary>The message, and not a stack trace.</summary>
    [Fact]
    public async Task The_shop_says_it_in_one_sentence_and_ends()
    {
        var start = new ProcessStartInfo("dotnet", [Path.Combine(AppContext.BaseDirectory, "Shop.dll"), "--port", "0"]) { RedirectStandardError = true, RedirectStandardOutput = true };
        start.Environment["JAVA_HOME"] = "";
        using var process = Process.Start(start)!;
        var errors = await process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        await process.WaitForExitAsync(TestContext.Current.CancellationToken);

        Assert.Equal(1, process.ExitCode);
        Assert.Single(errors.Split('\n', StringSplitOptions.RemoveEmptyEntries));
        Assert.Contains("JAVA_HOME", errors, StringComparison.Ordinal);
    }

    private void Install(string version)
    {
        var bin = _home.CreateSubdirectory("bin");
        var javac = Path.Combine(bin.FullName, "javac");
        // As JDK 8 does it, and with what it says first if there are options in the environment
        File.WriteAllText(javac, $"#!/bin/sh\necho 'Picked up JAVA_TOOL_OPTIONS: -Dx=1' >&2\necho 'javac {version}' >&2\n");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(javac, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }
}

public sealed class JournalTests
{
    [Fact]
    public async Task A_listener_that_does_not_read_loses_the_oldest_events_and_holds_up_nobody()
    {
        var journal = new Journal(TimeProvider.System);
        using var slow = journal.Listen();

        for (var number = 0; number < 10 * Listener.MaxWaiting; number++)
        {
            journal.Ended(new CallSeen("stock-net", "shop.Stock", number, Outcome.Answered));
        }

        slow.Dispose();
        var waiting = await slow.Calls.ReadAllAsync(TestContext.Current.CancellationToken).ToListAsync(TestContext.Current.CancellationToken);
        Assert.Equal(Listener.MaxWaiting, waiting.Count);
        Assert.Equal(9 * Listener.MaxWaiting, waiting[0].Ms);
        Assert.Equal(10 * Listener.MaxWaiting - 1, waiting[^1].Ms);
    }

    /// <summary>The instances need a while to start, and nobody calls them in that time.</summary>
    [Fact]
    public void The_rate_counts_from_the_first_call()
    {
        var clock = new Clock();
        var journal = new Journal(clock);
        clock.Now += TimeSpan.FromSeconds(6);

        for (var number = 0; number < 20; number++)
        {
            journal.Ended(new CallSeen("stock-net", "shop.Stock", 1, Outcome.Answered));
            clock.Now += TimeSpan.FromMilliseconds(100);
        }

        Assert.Equal(10, journal.View().PerSecond, tolerance: 0.1);
    }

    [Fact]
    public void A_listener_that_has_gone_is_forgotten()
    {
        var journal = new Journal(TimeProvider.System);
        journal.Listen().Dispose();

        Assert.Equal(0, journal.Listeners);
    }

    private sealed class Clock : TimeProvider
    {
        public TimeSpan Now { get; set; }

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => Now.Ticks;
    }
}

public sealed class LoopbackChannelsTests
{
    /// <summary>As on WSL2: the address is one of this machine, but nobody listens there.</summary>
    [Fact]
    public async Task What_an_instance_has_published_does_not_matter()
    {
        using var instance = new TcpListener(IPAddress.Loopback, 0);
        instance.Start();

        await using var channel = await new LoopbackChannels().ConnectAsync("10.255.255.254", ((IPEndPoint)instance.LocalEndpoint).Port, TestContext.Current.CancellationToken);

        Assert.True(instance.Pending());
    }
}

public sealed class CallWatchTests
{
    /// <summary>The instance that took over is not to blame for the time at the one that was lost.</summary>
    [Fact]
    public void Each_attempt_has_its_own_time()
    {
        var journal = new Journal(TimeProvider.System);
        journal.Begun(InstanceSpec.StockJava, 1, 11);
        journal.Begun(InstanceSpec.StockNet, 2, 12);
        using var watch = new CallWatch(journal);
        using var listener = journal.Listen();
        using var source = new ActivitySource(NodeTelemetry.Name);
        var began = new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        using (var call = source.StartActivity("call", ActivityKind.Client)!)
        {
            call.SetStartTime(began).SetTag("rpc.method", "shop.Stock/level").SetTag("server.port", 2);
            call.AddEvent(new ActivityEvent("retry", began.AddMilliseconds(700), new ActivityTagsCollection { ["server.port"] = 1 }));
            call.SetEndTime(began.AddMilliseconds(703));
        }

        Assert.True(listener.Calls.TryRead(out var lost));
        Assert.Equal(("stock-java", 700.0, Outcome.Repeated), (lost.Instance, lost.Ms, lost.Outcome));
        Assert.True(listener.Calls.TryRead(out var answered));
        Assert.Equal(("stock-net", 3.0, Outcome.Answered), (answered.Instance, answered.Ms, answered.Outcome));
    }
}

public sealed class ProcessesTests
{
    [Theory]
    [InlineData("0100007F", "127.0.0.1")]
    [InlineData("0000000000000000FFFF00000100007F", "127.0.0.1")]
    [InlineData("00000000", "0.0.0.0")]
    [InlineData("00000000000000000000000000000000", "::")]
    public void An_address_is_read_as_the_kernel_writes_it(string text, string expected) => Assert.Equal(expected, Processes.AddressOf(text).ToString());
}
