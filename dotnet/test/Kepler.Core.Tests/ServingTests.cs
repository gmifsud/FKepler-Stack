using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using Kepler.Calls;
using Kepler.Configuration;
using Kepler.Contracts;
using Kepler.Hessian;
using Kepler.Messages;
using Kepler.Registry;
using Kepler.Serving;
using Kepler.Telemetry;
using Kepler.Transport;

namespace Kepler.Core.Tests;

/// <summary>The server from the channel to the service, called by the bytes that a client sends.</summary>
public sealed class ServingTests : IAsyncDisposable
{
    private readonly MemoryTransport _transport = new();
    private readonly HessianCodec _codec;
    private readonly ServiceCatalogue _catalogue = new([typeof(IDesk)], GenericClient.WireTypes);
    private readonly Desk _desk = new();
    private readonly Observer _observer = new();
    private readonly ManualTime _time = new();
    private readonly NodeTelemetry _telemetry = new(new Meter("test"));
    private readonly List<RequestServer> _servers = [];

    public ServingTests() => _codec = new HessianCodec(HessianVersion.Hessian1, _catalogue.Types);

    [KeplerService("a.Desk", Version = "1")]
    public interface IDesk
    {
        Task<string?> EchoAsync(string? value, CancellationToken cancellationToken = default);

        Task<string> PickAsync(string value);

        Task<string> PickAsync(int? value);

        Task<string> PickAsync(IReadOnlyList<string> value);

        Task<string> PickAsync(Animal value);

        Task<string> EitherAsync(Animal value, object other);

        Task<string> EitherAsync(object other, Animal value);

        [KeplerFault(typeof(ClosedException))]
        Task FailAsync(string how);

        Task<object?> ReturnAsync(string what);

        Task<string> WaitAsync(string value, CancellationToken cancellationToken);

        Task<int> BlockAsync();

        Task PauseAsync(int milliseconds, CancellationToken cancellationToken);

        [KeplerOneWay]
        Task NoteAsync(string value, CancellationToken cancellationToken);

        Task ReactAsync(string how, CancellationToken cancellationToken);

        Task KeepAsync(Fragile value);
    }

    [KeplerType("a.Fragile")]
    public class Fragile
    {
        public string? Name
        {
            get;
            set => field = value switch
            {
                null => throw new InvalidOperationException("secret"),
                "silent" => throw new SilentException(),
                _ => value,
            };
        }

        /// <summary>For the side that sends it.</summary>
        public static Fragile Silent()
        {
            var fragile = new Fragile();
            _name(fragile) = "silent";
            return fragile;
        }

        [System.Runtime.CompilerServices.UnsafeAccessor(System.Runtime.CompilerServices.UnsafeAccessorKind.Field, Name = "<Name>k__BackingField")]
        private static extern ref string? _name(Fragile fragile);
    }

    private sealed class SilentException : Exception
    {
        public override string Message => null!;
    }

    [KeplerType("a.Animal")]
    public class Animal
    {
        public string? Name { get; set; }
    }

    [KeplerType("a.Closed")]
    public class ClosedException : Exception
    {
        public ClosedException(string? message)
            : base(message)
        {
        }

        public ClosedException(string? message, Exception cause)
            : base(message, cause)
        {
        }
    }

    public sealed class EarlyException(string? message) : ClosedException(message);

    private sealed class Desk : IDesk
    {
        public ConcurrentQueue<CallContext> Contexts { get; } = new();

        public TaskCompletionSource Gate { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public ManualResetEventSlim Blocked { get; } = new();

        public int Running;

        public int Cancelled;

        public Task<string?> EchoAsync(string? value, CancellationToken cancellationToken)
        {
            Contexts.Enqueue(CallContext.Current);
            return Task.FromResult(value);
        }

        public Task<string> PickAsync(string value) => Task.FromResult("text");

        public Task<string> PickAsync(int? value) => Task.FromResult("number");

        public Task<string> PickAsync(IReadOnlyList<string> value) => Task.FromResult("list");

        public Task<string> PickAsync(Animal value) => Task.FromResult("animal");

        public Task<string> EitherAsync(Animal value, object other) => Task.FromResult("first");

        public Task<string> EitherAsync(object other, Animal value) => Task.FromResult("second");

        public Task FailAsync(string how) => how switch
        {
            "declared" => Task.FromException(new ClosedException("at noon", new InvalidOperationException("cause"))),
            "declared subtype" => throw new EarlyException("early"),
            "at once" => throw new InvalidOperationException("secret"),
            "cancelled" => Task.FromCanceled(new CancellationToken(true)),
            _ => Task.FromException(new InvalidOperationException("secret")),
        };

        public int Returned;

        public Task<object?> ReturnAsync(string what)
        {
            Interlocked.Increment(ref Returned);
            return Task.FromResult<object?>(what switch
            {
                "unregistered" => new Uri("http://secret"),
                "too large" => new string('x', 2 * 1024 * 1024),
                "large" => new string('x', 100_000),
                _ => null,
            });
        }

        public Task PauseAsync(int milliseconds, CancellationToken cancellationToken) => milliseconds is >= 0 and < 10
            ? Task.Delay(milliseconds, cancellationToken)
            : throw new ArgumentOutOfRangeException(nameof(milliseconds), "damaged");

        public async Task<string> WaitAsync(string value, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref Running);
            try
            {
                await Gate.Task.WaitAsync(cancellationToken);
                return value;
            }
            catch (OperationCanceledException)
            {
                Interlocked.Increment(ref Cancelled);
                throw;
            }
        }

        public int Noted;

        public async Task NoteAsync(string value, CancellationToken cancellationToken)
        {
            _ = await WaitAsync(value, cancellationToken);
            Interlocked.Increment(ref Noted);
        }

        /// <summary>Waits for its end, and has code that runs then.</summary>
        public Task ReactAsync(string how, CancellationToken cancellationToken)
        {
            cancellationToken.UnsafeRegister(
                _ =>
                {
                    if (how == "throw")
                    {
                        throw new InvalidOperationException("reaction");
                    }

                    Blocked.Wait();
                },
                null);
            return WaitAsync(how, cancellationToken);
        }

        public Task KeepAsync(Fragile value) => Task.CompletedTask;

        public Task<int> BlockAsync()
        {
            Interlocked.Increment(ref Running);
            Blocked.Wait();
            return Task.FromResult(1);
        }
    }

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static ServiceKey Key => new("a.Desk", "1");

    public async ValueTask DisposeAsync()
    {
        _desk.Blocked.Set();
        _desk.Gate.TrySetResult();
        foreach (var server in _servers)
        {
            await server.DisposeAsync();
        }
    }

    [Fact, Parity("KP-SRV-01")]
    public async Task Every_request_that_names_its_call_gets_one_reply()
    {
        Serve();
        await using var peer = await ConnectAsync();
        var strange = Request("echo", ["x"], [typeof(string)]);

        await peer.SendAsync(Request("echo", ["ok"], [typeof(string)], correlation: 1), Cancel);
        await peer.SendAsync(Request("echo", [5], [typeof(int)], correlation: 2), Cancel);
        await peer.SendAsync(Request("nothing", [], [], correlation: 3), Cancel);
        await peer.SendAsync(Request("echo", ["x"], [typeof(string)], correlation: 4, service: new("a.Desk", "2")), Cancel);
        await peer.SendAsync(Request("fail", ["other"], [typeof(string)], correlation: 5), Cancel);
        await peer.SendAsync(Request("return", ["unregistered"], [typeof(string)], correlation: 6), Cancel);
        await peer.SendAsync(Request("return", ["too large"], [typeof(string)], correlation: 7), Cancel);
        await peer.SendAsync(Request("fail", ["cancelled"], [typeof(string)], correlation: 8), Cancel);
        // Not readable: no reply, and no harm to the others
        await peer.SendAsync(new Frame(0, strange.Payload[..^3]), Cancel);
        await peer.SendAsync(new Frame(10, strange.Payload), Cancel);

        var replies = new Dictionary<int, string>();
        while (replies.Count < 8)
        {
            var (correlation, text) = Read((await peer.ReceiveAsync(Cancel))!.Value);
            Assert.True(replies.TryAdd(correlation, text));
        }

        Assert.Equal("ok", replies[1]);
        Assert.Equal("INVALID_ARGUMENT The arguments of a.Desk/1.echo(java.lang.String) cannot be read", replies[2]);
        Assert.StartsWith("NOT_FOUND There is no operation a.Desk/1.nothing()", replies[3], StringComparison.Ordinal);
        Assert.StartsWith("NOT_FOUND a.Desk/2 is not provided", replies[4], StringComparison.Ordinal);
        Assert.Equal("INTERNAL The service failed", replies[5]);
        Assert.Equal("INTERNAL The result could not be sent", replies[6]);
        Assert.Equal("INTERNAL The result could not be sent", replies[7]);
        Assert.Equal("INTERNAL The service failed", replies[8]);
        await UntilAsync(() => _observer.Lost == 2 && _servers[0].Admission.Requests == 0);
        Assert.Equal(4, _observer.Failures.Count);
    }

    /// <summary>
    /// Goal G3, for any requests, damage, load and moment to stop: the server answers exactly those that a reader of the same
    /// bytes can assign to a call, once each.
    /// </summary>
    [Theory, Parity("KP-SRV-01", "KP-SRV-08")]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public async Task Whatever_is_sent_each_request_that_can_be_answered_is_answered_once(int seed)
    {
        _desk.Gate.SetResult();
        var random = new Random(seed);
        for (var round = 0; round < 25; round++)
        {
            var host = $"h{round}";
            var server = Serve(host, limits: new ServerLimits { Requests = random.Next(1, 40), RequestBytes = random.Next(200, 20_000) }, limit: new ServiceLimit(random.Next(1, 10), random.Next(10)));
            var frames = Enumerable.Range(0, 150).Select(id => Damage(random, AnyRequest(random, id))).ToList();
            var expected = frames.Select(CorrelationOf).OfType<string>().Order().ToList();
            var stopAt = random.Next(2 * frames.Count);
            await using var peer = await ConnectAsync(host);

            var receiving = Task.Run(async () =>
            {
                var replies = new List<string>();
                while (replies.Count < expected.Count)
                {
                    replies.Add(Convert.ToHexString(_codec.ScanReply((await peer.ReceiveAsync(Cancel))!.Value.Payload).Correlation.Span));
                }

                return replies;
            }, Cancel);
            var draining = Task.CompletedTask;
            for (var sent = 0; sent < frames.Count; sent++)
            {
                if (sent == stopAt)
                {
                    draining = Task.Run(() => server.Admission.DrainAsync(TimeSpan.FromMilliseconds(random.Next(20)), Cancel), Cancel);
                }

                await peer.SendAsync(frames[sent], Cancel);
                // Some budgets end while the call waits for its turn
                _time.Advance(TimeSpan.FromMilliseconds(random.Next(3)));
            }

            Assert.Equal(expected, (await receiving.WaitAsync(TimeSpan.FromSeconds(10), Cancel)).Order());
            await draining;
            await UntilAsync(() => server.Admission.Requests == 0);
            // No second reply is ahead of this one
            await peer.SendAsync(Request("echo", ["last"], [typeof(string)], correlation: -1), Cancel);
            Assert.Equal(-1, Read((await peer.ReceiveAsync(Cancel))!.Value).Correlation);
        }
    }

    private Frame AnyRequest(Random random, int id) => random.Next(12) switch
    {
        0 => Request("echo", [new string('x', random.Next(500))], [typeof(string)], correlation: id),
        1 => Request("echo", [5], [typeof(int)], correlation: id),
        2 => Request("fail", ["declared"], [typeof(string)], correlation: id),
        3 => Request("fail", ["cancelled"], [typeof(string)], correlation: id),
        4 => Request("return", ["unregistered"], [typeof(string)], correlation: id),
        5 => Request("wait", ["x"], [typeof(string)], correlation: id),
        // So that others have to wait
        6 or 7 => Request("pause", [random.Next(5)], [typeof(int)], new() { ["kepler.budget"] = $"{random.Next(8)};desk" }, correlation: id),
        8 or 9 => Generic(random, id),
        _ => Request("nothing", [], [], correlation: id, service: new("a.Desk", $"{random.Next(3)}")),
    };

    /// <summary>Some fit, some fit nothing, and the wait of some ends in the queue.</summary>
    private Frame Generic(Random random, int id)
    {
        var (operation, value) = random.GetItems<(string, object?)>([("pause", random.Next(5)), ("pause", "x"), ("echo", "x"), ("echo", new List<object?>()), ("return", "unregistered"), ("fail", "declared"), ("note", "x"), ("pick", 1), ("wait", "x")], 1)[0];
        object arguments = random.Next(2) == 0 ? new GenericClient.PositionalArguments { Values = [value] } : new GenericClient.NamedArguments { Values = new() { ["value"] = value } };
        return Request(operation, [arguments], [arguments.GetType()], new() { [GenericClient.Marker] = GenericClient.MarkerValue, ["kepler.budget"] = $"{random.Next(8)};desk" }, correlation: id);
    }

    /// <summary>Leaves about half of the requests alone.</summary>
    private static Frame Damage(Random random, Frame frame)
    {
        var bytes = frame.Payload.ToArray();
        switch (random.Next(8))
        {
            case 0:
                return frame with { Payload = bytes.AsMemory(0, random.Next(bytes.Length)) };
            case 1:
                return frame with { Serial = 10 };
            case 2 or 3:
                bytes[random.Next(bytes.Length)] = (byte)random.Next(256);
                return frame with { Payload = bytes };
            default:
                return frame;
        }
    }

    private string? CorrelationOf(Frame frame)
    {
        try
        {
            return frame.Serial == _codec.SerialId ? Convert.ToHexString(_codec.ScanRequest(frame.Payload).Head.Correlation.Span) : null;
        }
        catch (PayloadException)
        {
            return null;
        }
    }

    [Theory, Parity("KP-SRV-02")]
    [InlineData("declared", "a.Closed at noon")]
    [InlineData("declared subtype", "a.Closed early")]
    [InlineData("at once", "INTERNAL The service failed")]
    [InlineData("later", "INTERNAL The service failed")]
    public async Task A_caller_gets_a_declared_exception_and_nothing_about_any_other(string how, string expected)
    {
        Serve();

        Assert.Equal(expected, await CallAsync("fail", [how], [typeof(string)]));

        Assert.Equal(expected.StartsWith("INTERNAL", StringComparison.Ordinal), _observer.Failures.Any(failure => failure.Message == "secret"));
    }

    [Theory, Parity("KP-INV-14")]
    [InlineData("java.lang.String", "text")]
    [InlineData("java.lang.Integer", "number")]
    [InlineData("java.util.ArrayList", "list")]
    [InlineData("java.util.List", "list")]
    [InlineData("a.Animal", "animal")]
    [InlineData("java.lang.Long", null)]
    [InlineData("a.Unknown", null)]
    public void An_overload_is_chosen_by_the_types_of_the_arguments(string type, string? expected)
    {
        var found = Overloads.Find(_catalogue.Contracts.Single(), _catalogue.Types, "pick", [type]);

        Assert.Equal(expected, found.Count == 0 ? null : Assert.Single(found).Parameters[0].Kind switch
        {
            TypeKind.String => "text",
            TypeKind.Int32 => "number",
            TypeKind.List => "list",
            _ => "animal",
        });
    }

    [Fact, Parity("KP-INV-14")]
    public async Task A_request_that_fits_two_overloads_equally_is_refused()
    {
        Serve();
        object?[] both = [new Animal(), new Animal()];

        Assert.Equal("first", await CallAsync("either", both, [typeof(Animal), typeof(object)]));
        Assert.Equal("second", await CallAsync("either", both, [typeof(object), typeof(Animal)]));
        Assert.StartsWith("INVALID_ARGUMENT", await CallAsync("either", both, [typeof(Animal), typeof(Animal)]), StringComparison.Ordinal);
    }

    [Theory, Parity("KP-SEC-01")]
    [InlineData("s3cret", null)]
    [InlineData("s3creT", "UNAUTHENTICATED")]
    [InlineData("", "UNAUTHENTICATED")]
    [InlineData(null, "UNAUTHENTICATED")]
    public async Task A_credential_is_checked_before_the_arguments_are_created(string? sent, string? expected)
    {
        Serve(access: new AccessPolicy { Credentials = new Dictionary<string, string> { ["token"] = "s3cret" } });
        Dictionary<string, string?> headers = sent is null ? [] : new() { ["token"] = sent };

        // A wrong argument is found only when arguments are created
        var reply = await CallAsync("echo", [5], [typeof(int)], headers);

        Assert.StartsWith(expected ?? "INVALID_ARGUMENT", reply, StringComparison.Ordinal);
    }

    [Fact, Parity("KP-SEC-03")]
    public async Task A_rule_can_refuse_a_peer_for_one_service_or_for_the_whole_node()
    {
        Serve("h1", access: new AccessPolicy { Refuses = peer => peer.StartsWith("client", StringComparison.Ordinal) });
        Serve("h2", refuses: peer => peer.StartsWith("client", StringComparison.Ordinal));

        Assert.StartsWith("PERMISSION_DENIED", await CallAsync("echo", ["x"], [typeof(string)]), StringComparison.Ordinal);
        await using var refused = await ConnectAsync("h2");
        Assert.Null(await refused.ReceiveAsync(Cancel));
        Assert.Single(_observer.RefusedConnections);
    }

    [Fact, Parity("KP-SRV-05")]
    public async Task Connections_over_the_limit_are_refused_and_a_free_place_is_used_again()
    {
        var server = Serve(limits: new ServerLimits { Connections = 2 });
        var first = await ConnectAsync();
        await using var second = await ConnectAsync();
        await UntilAsync(() => server.Connections == 2);

        await using var third = await ConnectAsync();
        Assert.Null(await third.ReceiveAsync(Cancel));

        await first.DisposeAsync();
        await UntilAsync(() => server.Connections == 1);
        Assert.Equal("x", await CallAsync("echo", ["x"], [typeof(string)]));
    }

    [Theory, Parity("KP-SRV-03", "KP-SRV-05")]
    // A quarter of what one caller holds must stay free for others
    [InlineData(4, long.MaxValue)]
    [InlineData(int.MaxValue, 400)]
    public async Task Requests_over_the_limit_are_refused_and_not_kept(int requests, long bytes)
    {
        var size = Request("wait", ["x"], [typeof(string)]).Payload.Length;
        var server = Serve(limits: new ServerLimits { Requests = requests, RequestBytes = bytes == long.MaxValue ? bytes : 4 * size });
        await using var peer = await ConnectAsync();
        for (var call = 0; call < 3; call++)
        {
            await peer.SendAsync(Request("wait", ["x"], [typeof(string)], correlation: call), Cancel);
        }

        await UntilAsync(() => _desk.Running == 3);
        await peer.SendAsync(Request("wait", ["x"], [typeof(string)], correlation: 3), Cancel);

        var (correlation, text) = Read((await peer.ReceiveAsync(Cancel))!.Value);
        Assert.Equal(3, correlation);
        Assert.StartsWith("RESOURCE_EXHAUSTED", text, StringComparison.Ordinal);
        _desk.Gate.SetResult();
        await UntilAsync(() => server.Admission.Requests == 0);
        Assert.Equal("x", await CallAsync("wait", ["x"], [typeof(string)]));
    }

    [Fact, Parity("KP-SRV-03")]
    public async Task A_service_that_blocks_does_not_hold_up_its_connection()
    {
        Serve();
        await using var peer = await ConnectAsync();
        await peer.SendAsync(Request("block", [], [], correlation: 1), Cancel);
        await UntilAsync(() => _desk.Running == 1);

        await peer.SendAsync(Request("echo", ["x"], [typeof(string)], correlation: 2), Cancel);

        Assert.Equal((2, "x"), Read((await peer.ReceiveAsync(Cancel))!.Value));
    }

    [Fact]
    public async Task A_peer_that_does_not_read_its_replies_loses_its_connection()
    {
        _transport.Room = 1;
        var server = Serve(limits: new ServerLimits { SendTimeout = TimeSpan.FromMilliseconds(200) });
        await using var peer = await ConnectAsync();
        for (var call = 0; call < 3; call++)
        {
            await peer.SendAsync(Request("echo", ["x"], [typeof(string)], correlation: call), Cancel);
        }

        await UntilAsync(() => server is { Connections: 0, Admission.Requests: 0 });
    }

    [Fact]
    public async Task A_caller_that_hangs_up_cancels_its_calls()
    {
        var server = Serve();
        var peer = await ConnectAsync();
        await peer.SendAsync(Request("wait", ["x"], [typeof(string)]), Cancel);
        await UntilAsync(() => _desk.Running == 1);

        await peer.DisposeAsync();

        await UntilAsync(() => _desk.Cancelled == 1 && server.Admission.Requests == 0);
    }

    /// <summary>As a client does that sends its last request and ends, or that notices that the node is leaving.</summary>
    [Fact, Parity("KP-SRV-08", "KP-INV-04")]
    public async Task A_one_way_call_outlives_its_connection_and_a_drain_waits_for_it()
    {
        var server = Serve();
        var peer = await ConnectAsync();
        await peer.SendAsync(Request("note", ["x"], [typeof(string)]), Cancel);
        await UntilAsync(() => _desk.Running == 1);

        await peer.DisposeAsync();
        await UntilAsync(() => server.Connections == 0);
        var draining = server.Admission.DrainAsync(TimeSpan.FromSeconds(30), Cancel);
        Assert.False(draining.IsCompleted);
        _desk.Gate.SetResult();

        await draining.WaitAsync(TimeSpan.FromSeconds(5), Cancel);
        Assert.Equal((1, 0), (_desk.Noted, _desk.Cancelled));
    }

    /// <summary>Its caller never hears of it.</summary>
    [Fact, Parity("KP-SRV-08")]
    public async Task A_one_way_call_that_a_stop_cancels_is_reported()
    {
        var server = Serve();
        await using var peer = await ConnectAsync();
        await peer.SendAsync(Request("note", ["x"], [typeof(string)]), Cancel);
        await UntilAsync(() => _desk.Running == 1);

        await server.Admission.DrainAsync(TimeSpan.FromMilliseconds(50), Cancel);

        Assert.IsAssignableFrom<OperationCanceledException>(Assert.Single(_observer.Failures));
    }

    [Fact, Parity("KP-SRV-05")]
    public async Task A_service_that_fails_to_react_to_the_end_of_a_call_costs_no_connection()
    {
        var server = Serve();
        var peer = await ConnectAsync();
        await peer.SendAsync(Request("react", ["throw"], [typeof(string)]), Cancel);
        await UntilAsync(() => _desk.Running == 1);

        await peer.DisposeAsync();

        await UntilAsync(() => server is { Connections: 0, Admission.Requests: 0 } && !_observer.Reactions.IsEmpty);
        await server.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5), Cancel);
    }

    [Fact, Parity("KP-SRV-08")]
    public async Task A_service_that_blocks_when_it_is_cancelled_holds_up_neither_the_stop_nor_other_calls()
    {
        var server = Serve();
        await using var one = await ConnectAsync();
        await using var two = await ConnectAsync();
        // The last one is cancelled first
        foreach (var (peer, operation, how, correlation) in new[] { (one, "wait", "x", 1), (two, "wait", "x", 2), (two, "react", "block", 3) })
        {
            var running = _desk.Running;
            await peer.SendAsync(Request(operation, [how], [typeof(string)], correlation: correlation), Cancel);
            await UntilAsync(() => _desk.Running == running + 1);
        }

        var draining = server.Admission.DrainAsync(TimeSpan.FromMilliseconds(50), Cancel);

        Assert.Equal("INTERNAL The service failed", Read((await one.ReceiveAsync(Cancel))!.Value).Text);
        // In either order
        var replies = new[] { Read((await two.ReceiveAsync(Cancel))!.Value), Read((await two.ReceiveAsync(Cancel))!.Value) };
        Assert.Equal([(2, "INTERNAL The service failed"), (3, "INTERNAL The service failed")], replies.Order());
        await draining.WaitAsync(TimeSpan.FromSeconds(5), Cancel);
        await server.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5), Cancel);
    }

    [Fact, Parity("KP-SRV-01")]
    public async Task A_log_that_fails_costs_neither_a_reply_nor_the_next_connection()
    {
        _observer.Fails = true;
        Serve(limits: new ServerLimits { Connections = 1 });
        await using (var peer = await ConnectAsync())
        {
            await peer.SendAsync(Request("fail", ["at once"], [typeof(string)]), Cancel);
            Assert.Equal("INTERNAL The service failed", Read((await peer.ReceiveAsync(Cancel))!.Value).Text);
            await using var refused = await ConnectAsync();
            Assert.Null(await refused.ReceiveAsync(Cancel));
        }

        await UntilAsync(() => _servers[0].Connections == 0);
        Assert.Equal("x", await CallAsync("echo", ["x"], [typeof(string)]));
    }

    [Fact]
    public async Task Failures_to_accept_are_told_once_and_do_not_end_it()
    {
        await using var server = new RequestServer(new Failing(_transport.Listen("h1"), times: 3), Dispatcher(), new Admission(new ServerLimits(), _observer, _telemetry), _observer);
        server.Start();

        Assert.Equal("x", await CallAsync("echo", ["x"], [typeof(string)]));
        Assert.Equal("too many files", Assert.Single(_observer.AcceptFailures).Message);
    }

    /// <summary>A peer could otherwise ask for much and read nothing.</summary>
    [Fact, Parity("KP-SRV-05")]
    public async Task Results_that_wait_for_their_peer_have_a_limit()
    {
        _transport.Room = 1;
        // Enough for one result, and not for two
        var server = Serve(limits: new ServerLimits { ReplyBytes = 150_000 });
        await using var greedy = await ConnectAsync();
        await greedy.SendAsync(Request("return", ["large"], [typeof(string)], correlation: 1), Cancel);
        // In the channel now
        await UntilAsync(() => _desk.Returned == 1 && server.Admission.Requests == 0);
        await greedy.SendAsync(Request("return", ["large"], [typeof(string)], correlation: 2), Cancel);
        await UntilAsync(() => server.Admission.ReplyBytes > 100_000);

        await greedy.SendAsync(Request("return", ["large"], [typeof(string)], correlation: 3), Cancel);
        await UntilAsync(() => _observer.Failures.Count == 1);
        await using var other = await ConnectAsync();
        await other.SendAsync(Request("return", ["large"], [typeof(string)], correlation: 4), Cancel);
        Assert.Equal((4, "INTERNAL The result could not be sent"), Read((await other.ReceiveAsync(Cancel))!.Value));
        await other.SendAsync(Request("echo", ["small"], [typeof(string)], correlation: 5), Cancel);
        Assert.Equal((5, "small"), Read((await other.ReceiveAsync(Cancel))!.Value));

        var texts = new Dictionary<int, string>();
        while (texts.Count < 3)
        {
            var (correlation, text) = Read((await greedy.ReceiveAsync(Cancel))!.Value);
            Assert.True(texts.TryAdd(correlation, text));
        }

        Assert.Equal((100_000, 100_000, "INTERNAL The result could not be sent"), (texts[1].Length, texts[2].Length, texts[3]));
        await UntilAsync(() => server.Admission is { Requests: 0, ReplyBytes: 0 });
        await other.SendAsync(Request("return", ["large"], [typeof(string)], correlation: 6), Cancel);
        Assert.Equal(100_000, Read((await other.ReceiveAsync(Cancel))!.Value).Text.Length);
    }

    /// <summary>S5c-3, with smaller numbers. More connections do not help the first one.</summary>
    [Fact, Parity("KP-SRV-05")]
    public async Task A_caller_that_reads_nothing_costs_another_nothing_however_many_connections_it_has()
    {
        const int connections = 100;
        _transport.Room = 1;
        var server = Serve(limits: new ServerLimits { ReplyBytes = 800_000 });
        var greedy = new List<IChannel>();
        for (var connection = 0; connection < connections; connection++)
        {
            _transport.Client = $"10.0.0.1:{connection + 1}";
            greedy.Add(await ConnectAsync());
        }

        // The first one waits in the channel, and the second one in the node
        for (var call = 0; call < 2; call++)
        {
            foreach (var peer in greedy)
            {
                await peer.SendAsync(Request("return", ["large"], [typeof(string)], correlation: call), Cancel);
            }

            await UntilAsync(() => _desk.Returned == (call + 1) * connections);
        }

        await UntilAsync(() => !_observer.Failures.IsEmpty && server.Admission.ReplyBytes >= 500_000);
        Assert.InRange(server.Admission.ReplyBytes, 500_000, 700_000);

        _transport.Client = "10.0.0.2:1";
        await using var other = await ConnectAsync();
        await other.SendAsync(Request("return", ["large"], [typeof(string)], correlation: 4), Cancel);
        Assert.Equal(100_000, Read((await other.ReceiveAsync(Cancel))!.Value).Text.Length);

        foreach (var peer in greedy)
        {
            await peer.DisposeAsync();
        }

        await UntilAsync(() => server.Admission is { Requests: 0, ReplyBytes: 0, RequestBytes: 0, CallersCount: 1 });
    }

    /// <summary>The queue is part of the service: whoever finds it full is told so, and the rest is served in turn.</summary>
    [Fact, Parity("KP-SRV-04")]
    public async Task A_service_runs_only_so_many_calls_and_lets_only_so_many_wait()
    {
        var limit = new ServiceLimit(running: 2, waiting: 1);
        var server = Serve(limit: limit);
        await using var peer = await ConnectAsync();
        for (var call = 0; call < 2; call++)
        {
            await peer.SendAsync(Request("wait", [$"{call}"], [typeof(string)], correlation: call), Cancel);
        }

        await UntilAsync(() => _desk.Running == 2);
        await peer.SendAsync(Request("wait", ["2"], [typeof(string)], correlation: 2), Cancel);
        await UntilAsync(() => limit.Waiting == 1);
        await peer.SendAsync(Request("echo", ["3"], [typeof(string)], correlation: 3), Cancel);

        Assert.Equal((3, "RESOURCE_EXHAUSTED The service has too many calls"), Read((await peer.ReceiveAsync(Cancel))!.Value));
        Assert.Equal(2, _desk.Running);
        _desk.Gate.SetResult();
        var replies = new List<(int, string)>();
        while (replies.Count < 3)
        {
            replies.Add(Read((await peer.ReceiveAsync(Cancel))!.Value));
        }

        Assert.Equal([(0, "0"), (1, "1"), (2, "2")], replies.Order());
        await UntilAsync(() => server.Admission.Requests == 0);
        Assert.Equal(0, limit.Waiting);
        // No place is lost
        Assert.Equal("x", await CallAsync("echo", ["x"], [typeof(string)]));
    }

    public enum Leaves
    {
        OutOfTime,
        WithItsCaller,
        WithTheNode,
    }

    [Theory, Parity("KP-SRV-04")]
    [InlineData(Leaves.OutOfTime, "DEADLINE_EXCEEDED The time for the call is up")]
    [InlineData(Leaves.WithItsCaller, null)]
    [InlineData(Leaves.WithTheNode, "UNAVAILABLE The provider is stopping")]
    public async Task A_call_that_waits_can_leave_without_having_run(Leaves how, string? reply)
    {
        var limit = new ServiceLimit(running: 1, waiting: 1);
        var server = Serve(limit: limit);
        await using var first = await ConnectAsync();
        await first.SendAsync(Request("wait", ["x"], [typeof(string)]), Cancel);
        await UntilAsync(() => _desk.Running == 1);
        await using var second = await ConnectAsync();
        await second.SendAsync(Request("wait", ["y"], [typeof(string)], how == Leaves.OutOfTime ? new() { ["kepler.budget"] = "100;desk" } : null), Cancel);

        await UntilAsync(() => limit.Waiting == 1);

        if (how == Leaves.OutOfTime)
        {
            _time.Advance(TimeSpan.FromMilliseconds(100));
        }
        else if (how == Leaves.WithItsCaller)
        {
            await second.DisposeAsync();
        }
        else if (how == Leaves.WithTheNode)
        {
            await server.Admission.DrainAsync(TimeSpan.Zero, Cancel);
        }

        if (reply is not null)
        {
            Assert.Equal(reply, Read((await second.ReceiveAsync(Cancel))!.Value).Text);
        }

        await UntilAsync(() => limit.Waiting == 0 && server.Admission.Requests == (how == Leaves.WithTheNode ? 0 : 1));
        Assert.Equal(1, _desk.Running);
        if (how != Leaves.WithTheNode)
        {
            // Its place is free, and nobody waits in front of this one
            await using var third = await ConnectAsync();
            await third.SendAsync(Request("wait", ["z"], [typeof(string)]), Cancel);
            await UntilAsync(() => limit.Waiting == 1);
            _desk.Gate.SetResult();
            Assert.Equal("z", Read((await third.ReceiveAsync(Cancel))!.Value).Text);
        }
    }

    /// <summary>The one that runs may hear of it first, and pass its turn on to one that has not heard yet.</summary>
    [Fact, Parity("KP-SRV-04")]
    public async Task No_call_that_waits_runs_when_its_caller_hangs_up()
    {
        var server = Serve(limit: new ServiceLimit(running: 1, waiting: 20));
        for (var round = 1; round <= 30; round++)
        {
            await using var peer = await ConnectAsync();
            for (var call = 0; call < 20; call++)
            {
                await peer.SendAsync(Request("wait", ["x"], [typeof(string)], correlation: call), Cancel);
            }

            await UntilAsync(() => _desk.Running == round && server.Admission.Requests == 20);
            await peer.DisposeAsync();
            await UntilAsync(() => server.Admission.Requests == 0);
            Assert.Equal(round, _desk.Running);
        }
    }

    /// <summary>Callers that hang up at the same moment can pass a turn on to each other.</summary>
    [Fact, Parity("KP-SRV-04")]
    public async Task A_call_that_has_ended_does_not_take_a_turn_and_passes_it_on()
    {
        var limit = new ServiceLimit(running: 1, waiting: 1);
        var runs = limit.TryJoin()!;
        await runs.TurnAsync(Cancel);
        using var ending = new CancellationTokenSource();
        var waits = limit.TryJoin()!;
        var turn = waits.TurnAsync(ending.Token);
        // Called before the wait hears of it, because it was added later
        using var first = ending.Token.Register(runs.Dispose);

        await ending.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => turn);
        waits.Dispose();
        using var next = limit.TryJoin()!;
        await next.TurnAsync(Cancel).WaitAsync(TimeSpan.FromSeconds(5), Cancel);
    }

    [Fact, Parity("KP-SRV-01")]
    public async Task What_a_peer_calls_things_does_not_make_the_reply_large()
    {
        Serve();
        var name = new string('x', 900_000);

        Assert.InRange((await CallAsync(name, [], [])).Length, 100, 400);
        Assert.InRange((await CallAsync("echo", [], [], service: new(name, "1"))).Length, 100, 400);
    }

    [Fact, Parity("KP-SRV-01")]
    public async Task An_ACK_that_no_client_would_send_is_none()
    {
        Serve();
        await using var peer = await ConnectAsync();
        var output = new System.Buffers.ArrayBufferWriter<byte>();
        _codec.WriteRequest(output, new RequestHead(Key, "echo", new byte[65], new Dictionary<string, string?>()), [_catalogue.Types.Shape(typeof(string))], ["x"]);

        await peer.SendAsync(new Frame(_codec.SerialId, output.WrittenMemory), Cancel);

        await UntilAsync(() => _observer.Lost == 1);
    }

    [Fact, Parity("KP-SRV-02")]
    public async Task What_the_code_of_an_argument_throws_is_for_the_log_and_not_for_the_caller()
    {
        Serve();

        Assert.Equal("INVALID_ARGUMENT The arguments of a.Desk/1.keep(a.Fragile) cannot be read", await CallAsync("keep", [new Fragile()], [typeof(Fragile)]));
        Assert.Equal("secret", Assert.Single(_observer.Causes).InnerException?.Message);
    }

    [Fact, Parity("KP-SRV-02")]
    public async Task An_exception_without_a_message_costs_its_call_a_refusal_and_not_the_connection()
    {
        Serve();

        Assert.Equal("INVALID_ARGUMENT The arguments of a.Desk/1.keep(a.Fragile) cannot be read", await CallAsync("keep", [Fragile.Silent()], [typeof(Fragile)]));
        Assert.IsType<SilentException>(Assert.Single(_observer.Causes).InnerException);
    }

    /// <summary>Java sends it if <c>timeout_propagate</c> is on, and gives no reply itself.</summary>
    [Theory, Parity("KP-RES-08")]
    [InlineData("4999", "DEADLINE_EXCEEDED The deadline of the call had passed when it arrived")]
    [InlineData("5000", "x")]
    [InlineData("-9223372036854775000", "x")]
    [InlineData("soon", "x")]
    [InlineData(null, "x")]
    public async Task A_request_that_arrives_after_its_deadline_is_refused(string? deadline, string expected)
    {
        _time.Advance(TimeSpan.FromSeconds(5));
        Serve();

        Assert.Equal(expected, await CallAsync("echo", ["x"], [typeof(string)], new() { ["com.kepler.ack.impl.ackfuture.timeout_propagate"] = deadline }));
    }

    /// <summary>
    /// The secret, because callers can be ahead of this node. The deadline, because a Java provider never answers if it is negative.
    /// </summary>
    [Theory, Parity("KP-SEC-01")]
    [InlineData("token_header")]
    [InlineData("com.kepler.ack.impl.ackfuture.timeout_propagate")]
    public async Task What_is_meant_for_this_node_alone_is_not_forwarded(string header)
    {
        Serve(access: new AccessPolicy { Secrets = ["token_header"] });

        await CallAsync("echo", ["x"], [typeof(string)], new() { [header] = "-1" });

        Assert.Empty(Assert.Single(_desk.Contexts).Headers);
    }

    [Fact, Parity("KP-RES-13")]
    public async Task Headers_and_the_tag_go_on_to_the_calls_that_a_service_makes_but_credentials_do_not()
    {
        Serve(access: new AccessPolicy { Credentials = new Dictionary<string, string> { ["secret"] = "s" } });

        await CallAsync("echo", ["x"], [typeof(string)], new() { ["user"] = "kim", ["secret"] = "s", ["com.kepler.host.host.tag"] = "canary" });
        await CallAsync("echo", ["x"], [typeof(string)], new() { ["secret"] = "s", ["com.kepler.host.host.token"] = "t" });

        var contexts = _desk.Contexts.ToList();
        Assert.Equal("kim", contexts[0].Headers["user"]);
        Assert.False(contexts[0].Headers.ContainsKey("secret"));
        Assert.Equal("canary", contexts[0].Tag);
        Assert.Empty(contexts[1].Headers);
        Assert.Null(contexts[1].Tag);
    }

    [Fact, Parity("KP-SRV-08")]
    public async Task Draining_refuses_new_requests_and_lets_the_others_finish()
    {
        var server = Serve();
        await using var peer = await ConnectAsync();
        await peer.SendAsync(Request("wait", ["old"], [typeof(string)], correlation: 1), Cancel);
        await UntilAsync(() => _desk.Running == 1);

        var draining = server.Admission.DrainAsync(TimeSpan.FromSeconds(30), Cancel);
        await peer.SendAsync(Request("wait", ["new"], [typeof(string)], correlation: 2), Cancel);

        Assert.StartsWith("UNAVAILABLE", Read((await peer.ReceiveAsync(Cancel))!.Value).Text, StringComparison.Ordinal);
        Assert.False(draining.IsCompleted);
        _desk.Gate.SetResult();
        Assert.Equal((1, "old"), Read((await peer.ReceiveAsync(Cancel))!.Value));
        await draining.WaitAsync(TimeSpan.FromSeconds(5), Cancel);
        await server.DisposeAsync();
        Assert.Null(await peer.ReceiveAsync(Cancel));
    }

    [Fact, Parity("KP-SRV-08")]
    public async Task Calls_that_do_not_finish_in_time_are_cancelled_and_answered()
    {
        var server = Serve();
        await using var peer = await ConnectAsync();
        await peer.SendAsync(Request("wait", ["x"], [typeof(string)]), Cancel);
        await UntilAsync(() => _desk.Running == 1);
        var started = Stopwatch.StartNew();

        await server.Admission.DrainAsync(TimeSpan.FromMilliseconds(200), Cancel);

        Assert.InRange(started.ElapsedMilliseconds, 190, 1500);
        Assert.Equal("INTERNAL The service failed", Read((await peer.ReceiveAsync(Cancel))!.Value).Text);
        Assert.Equal(1, _observer.Abandoned);
    }

    [Fact, Parity("KP-REG-13")]
    public async Task One_implementation_can_have_several_names_and_versions()
    {
        ServiceKey[] keys = [new("a.Desk", "1"), new("a.Desk", "2"), new("a.OldDesk", "")];
        Serve(keys: keys);

        foreach (var key in keys)
        {
            Assert.Equal("x", await CallAsync("echo", ["x"], [typeof(string)], service: key));
        }
    }

    [Fact, Parity("KP-REG-13")]
    public void One_key_cannot_have_two_implementations() =>
        Assert.Contains("a.Desk/1", Assert.Throws<ContractException>(() => new ServiceExports([Export(Key), Export(Key)])).Message, StringComparison.Ordinal);

    private ServiceExport Export(ServiceKey key, AccessPolicy? access = null, ServiceLimit? limit = null) => new(key, _catalogue.Contracts.Single(), call => call(_desk), access is null ? null : new Derived<ExportRules>(new CurrentSettings(new Settings([])), _ => new ExportRules(access))) { Limit = limit };

    private RequestServer Serve(string host = "h1", AccessPolicy? access = null, ServerLimits? limits = null, Func<string, bool>? refuses = null, ServiceKey[]? keys = null, ServiceLimit? limit = null)
    {
        var server = new RequestServer(_transport.Listen(host), Dispatcher(access, keys, limit), new Admission(limits ?? new ServerLimits(), _observer, _telemetry), _observer, refuses);
        server.Start();
        _servers.Add(server);
        return server;
    }

    private RequestDispatcher Dispatcher(AccessPolicy? access = null, ServiceKey[]? keys = null, ServiceLimit? limit = null) => new(
        new ServiceExports((keys ?? [Key]).Select(key => Export(key, access, limit))),
        _catalogue.Types,
        serial => serial == _codec.SerialId ? _codec : throw new PayloadException($"No format {serial}"),
        new GenericCalls(_catalogue.Types, isEnabled: true, isAutomatic: true, "yyyy-MM-dd HH:mm:ss", _time),
        _observer,
        _time,
        _telemetry,
        sid: "desk");

    private Task<IChannel> ConnectAsync(string host = "h1") => _transport.ConnectAsync(host, 9876, Cancel);

    private async Task<string> CallAsync(string operation, object?[] arguments, Type[] types, Dictionary<string, string?>? headers = null, ServiceKey? service = null)
    {
        await using var peer = await ConnectAsync();
        await peer.SendAsync(Request(operation, arguments, types, headers, service: service), Cancel);
        return Read(Assert.NotNull(await peer.ReceiveAsync(Cancel))).Text;
    }

    private Frame Request(string operation, object?[] arguments, Type[] types, Dictionary<string, string?>? headers = null, int correlation = 0, ServiceKey? service = null)
    {
        var output = new System.Buffers.ArrayBufferWriter<byte>();
        _codec.WriteRequest(output, new RequestHead(service ?? Key, operation, BitConverter.GetBytes(correlation), headers ?? []), [.. types.Select(_catalogue.Types.Shape)], arguments);
        return new Frame(_codec.SerialId, output.WrittenMemory);
    }

    /// <summary>The result, or the code or Java type of the failure and its message.</summary>
    private (int Correlation, string Text) Read(Frame reply)
    {
        var head = _codec.ScanReply(reply.Payload);
        var correlation = BitConverter.ToInt32(head.Correlation.Span);
        if (head.Succeeded)
        {
            return (correlation, $"{_codec.ReadResult(reply.Payload, _catalogue.Types.Shape(typeof(object)))}");
        }

        var failure = _codec.ReadFailure(reply.Payload, [_catalogue.Types.Shape(typeof(ClosedException))]);
        return (correlation, $"{failure.Code ?? failure.JavaType} {failure.Message}");
    }

    private static async Task UntilAsync(Func<bool> condition)
    {
        for (var started = Stopwatch.StartNew(); !condition();)
        {
            Assert.InRange(started.Elapsed.TotalSeconds, 0, 10);
            await Task.Delay(5, Cancel);
        }
    }

    private sealed class Observer : IServerObserver
    {
        public ConcurrentQueue<Exception> Failures { get; } = new();

        public ConcurrentQueue<Exception> Causes { get; } = new();

        public ConcurrentQueue<Exception> Reactions { get; } = new();

        public ConcurrentQueue<Exception> AcceptFailures { get; } = new();

        public ConcurrentQueue<string> RefusedConnections { get; } = new();

        public bool Fails;

        public int Lost;

        public int Abandoned;

        public void OperationFailed(Operation operation, Exception failure) => Hear(Failures, failure);

        public void RequestRefused(string peer, RequestHead request, FailureCode code, string reason, Exception? cause)
        {
            if (cause is not null)
            {
                Causes.Enqueue(cause);
            }
        }

        public void RequestLost(string peer, PayloadException failure) => Interlocked.Increment(ref Lost);

        public void ConnectionRefused(string peer, string reason) => Hear(RefusedConnections, reason);

        public void ConnectionFailed(string peer, Exception failure)
        {
        }

        public void AcceptFailed(Exception failure) => Hear(AcceptFailures, failure);

        public void CancellationFailed(Exception failure) => Hear(Reactions, failure);

        public void CallsAbandoned(int count) => Abandoned = count;

        private void Hear<T>(ConcurrentQueue<T> all, T one)
        {
            all.Enqueue(one);
            if (Fails)
            {
                throw new IOException("disk full");
            }
        }
    }

    /// <summary>Cannot accept anything at first.</summary>
    private sealed class Failing(IChannelListener listener, int times) : IChannelListener
    {
        public int Port => listener.Port;

        public ValueTask<IChannel?> AcceptAsync(CancellationToken cancellationToken = default) =>
            times-- > 0 ? throw new IOException("too many files") : listener.AcceptAsync(cancellationToken);

        public ValueTask DisposeAsync() => listener.DisposeAsync();
    }
}
