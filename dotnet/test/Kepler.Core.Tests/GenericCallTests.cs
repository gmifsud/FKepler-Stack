using System.Buffers;
using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using Kepler.Calls;
using Kepler.Configuration;
using Kepler.Contracts;
using Kepler.Hessian;
using Kepler.Messages;
using Kepler.Serving;
using Kepler.Telemetry;
using Kepler.Transport;

namespace Kepler.Core.Tests;

/// <summary>Calls without a contract, from the bytes of the request to those of the reply.</summary>
public abstract class GenericCallTests(HessianVersion version)
{
    private static readonly ServiceKey Key = new("a.Shop", "1");

    /// <summary>What a Java caller has on its side.</summary>
    private static readonly ServiceCatalogue JavaCaller = new([typeof(IShop)], [typeof(KeplerGenericException), typeof(Stranger), .. GenericClient.WireTypes]);

    private readonly ServiceCatalogue _catalogue = new([typeof(IShop)], [typeof(Item), typeof(Special), typeof(GoneException), .. GenericClient.WireTypes]);
    private readonly ManualTime _time = new() { Zone = TimeZoneInfo.CreateCustomTimeZone("test", TimeSpan.FromHours(2), null, null) };
    private readonly Shop _shop = new();
    private readonly Observer _observer = new();

    private HessianCodec Codec => new(version, _catalogue.Types);

    [KeplerService("a.Shop", Version = "1")]
    public interface IShop
    {
        [KeplerGeneric]
        Task<string> JoinAsync(string? first, [KeplerName("class")] int second);

        [KeplerGeneric]
        Task<string> PickAsync(string value);

        [KeplerGeneric]
        Task<string> PickAsync(int? value);

        [KeplerGeneric]
        Task<string> PickAsync(int? value, string other);

        // The name of the type decides only between overloads
        [KeplerGeneric(false)]
        Task<string> PickAsync(string value, string more, int most);

        [KeplerGeneric]
        Task<string> StoreAsync(Dictionary<string, int> amounts);

        [KeplerGeneric]
        Task<string> OrderAsync(Item item);

        [KeplerGeneric]
        Task<string> DateAsync(DateTimeOffset at);

        [KeplerGeneric]
        Task<Item> FindAsync();

        [KeplerGeneric]
        [KeplerFault(typeof(SoldOutException))]
        Task FailAsync(string how);

        [KeplerGeneric, KeplerOneWay]
        Task NoteAsync(string text);

        [KeplerGeneric]
        Task WaitAsync(CancellationToken cancellationToken);

        [KeplerGeneric]
        Task<object?> EchoAsync(object? value);

        [KeplerGeneric]
        Task PickyAsync(Picky picky);

        Task<string> CountAsync(Counted value);

        [KeplerGeneric(false)]
        Task<string> CloseAsync(Counted value);
    }

    [KeplerType("a.Item")]
    public class Item
    {
        public string? Name { get; set; }

        public int Amount { get; set; }
    }

    [KeplerType("a.Special")]
    public sealed class Special : Item;

    [KeplerType("a.Counted")]
    public sealed class Counted
    {
        private static int _created;

        public Counted() => Interlocked.Increment(ref _created);

        public static int Created => Volatile.Read(ref _created);
    }

    /// <summary>Only the caller has registered it.</summary>
    [KeplerType("b.Stranger")]
    public sealed class Stranger
    {
        public string? Name { get; set; }
    }

    [KeplerType("a.Picky")]
    public sealed class Picky
    {
        public string? Name
        {
            get;
            set => field = value is null ? null : throw new InvalidOperationException("secret");
        }
    }

    [KeplerType("a.SoldOut")]
    public class SoldOutException(string? message) : Exception(message)
    {
        public int Left { get; set; }

        public Item? Instead { get; set; }
    }

    /// <summary>Not registered.</summary>
    public class RareException(string? message) : SoldOutException(message);

    [KeplerType("a.Gone")]
    public sealed class GoneException(string? message) : RareException(message);

    [KeplerType("com.kepler.KeplerGenericException")]
    public sealed class KeplerGenericException(string? message) : Exception(message)
    {
        public List<string>? Classes { get; set; }

        public Dictionary<string, object?>? Fields { get; set; }

        public string? Code { get; set; }
    }

    private sealed class Shop : IShop
    {
        public ConcurrentQueue<string> Ran { get; } = new();

        public Task<string> JoinAsync(string? first, int second) => Task.FromResult($"{first}{second}");

        public Task<string> PickAsync(string value) => Task.FromResult($"text {value}");

        public Task<string> PickAsync(int? value) => Task.FromResult($"number {value}");

        public Task<string> PickAsync(int? value, string other) => Task.FromResult($"both {value} {other}");

        public Task<string> PickAsync(string value, string more, int most) => Task.FromResult("closed");

        public Task<string> StoreAsync(Dictionary<string, int> amounts) => Task.FromResult(string.Join(' ', amounts.OrderBy(each => each.Key).Select(each => $"{each.Key}={each.Value}")));

        public Task<string> OrderAsync(Item item) => Task.FromResult($"{item.GetType().Name} {item.Name} {item.Amount}");

        public Task<string> DateAsync(DateTimeOffset at) => Task.FromResult($"{at.ToUnixTimeSeconds()}");

        public Task<Item> FindAsync() => Task.FromResult(new Item { Name = "found" });

        public Task FailAsync(string how) => throw how switch
        {
            "declared" => new SoldOutException("no-stock") { Left = 2, Instead = new Item { Name = "x" } },
            "subtype" => new GoneException("gone") { Left = 2, Instead = new Item { Name = "x" } },
            _ => new InvalidOperationException("secret"),
        };

        public async Task NoteAsync(string text)
        {
            await Task.Yield();
            Ran.Enqueue(text);
        }

        public Task WaitAsync(CancellationToken cancellationToken) => Task.Delay(Timeout.Infinite, cancellationToken);

        public Task<object?> EchoAsync(object? value) => Task.FromResult(value);

        public Task PickyAsync(Picky picky) => Task.CompletedTask;

        public Task<string> CountAsync(Counted value) => Task.FromResult("counted");

        public Task<string> CloseAsync(Counted value) => Task.FromResult("closed");
    }

    [Theory, Parity("KP-INV-10")]
    [InlineData("join", new[] { "java.lang.String", "int" }, new object?[] { "n", "5" }, "n5")]
    [InlineData("join", null, new object?[] { 1, 5L }, "15")]
    [InlineData("join", null, new object?[] { null, 5 }, "5")]
    // In the time zone of the node
    [InlineData("date", null, new object?[] { "1970-01-01 03:00:00" }, "3600")]
    [InlineData("pick", new[] { "java.lang.String" }, new object?[] { 7 }, "text 7")]
    [InlineData("pick", new[] { "java.lang.Integer" }, new object?[] { "7" }, "number 7")]
    [InlineData("pick", null, new object?[] { "7", 8 }, "both 7 8")]
    [InlineData("pick", null, new object?[] { 7 }, "INVALID_ARGUMENT The arguments fit more than one operation a.Shop/1.pick. Send their types")]
    [InlineData("pick", new[] { "long" }, new object?[] { 7 }, "NOT_FOUND There is no operation a.Shop/1.pick with these arguments")]
    [InlineData("pick", null, new object?[] { "a", "b", 1 }, "PERMISSION_DENIED a.Shop/1.pick does not accept generic calls")]
    [InlineData("join", null, new object?[] { "n" }, "NOT_FOUND There is no operation a.Shop/1.join with these arguments")]
    [InlineData("join", null, null, "NOT_FOUND There is no operation a.Shop/1.join with these arguments")]
    [InlineData("join", new[] { "java.lang.String", "int" }, new object?[] { "n" }, "INVALID_ARGUMENT 2 types for 1 arguments")]
    [InlineData("join", null, new object?[] { "n", "secret" }, "INVALID_ARGUMENT Argument 2 is text, which does not fit int")]
    [InlineData("none", null, new object?[0], "NOT_FOUND There is no operation a.Shop/1.none with these arguments")]
    [InlineData("count", null, new object?[] { null }, "PERMISSION_DENIED a.Shop/1.count does not accept generic calls")]
    public async Task An_operation_is_found_by_its_types_or_by_the_number_of_arguments(string operation, string[]? types, object?[]? values, string expected) =>
        Assert.Equal(expected, await CallAsync(operation, new GenericClient.PositionalArguments { Types = types, Values = values }));

    [Theory, Parity("KP-INV-10")]
    [InlineData("join", new[] { "class", "first" }, new object?[] { 5, "n" }, "n5")]
    [InlineData("join", new[] { "second", "first" }, new object?[] { 5, "n" }, null)]
    [InlineData("join", new[] { "class" }, new object?[] { 5 }, null)]
    [InlineData("join", new[] { "class", "first", "more" }, new object?[] { 5, "n", 1 }, null)]
    [InlineData("join", new[] { "Class", "First" }, new object?[] { 5, "n" }, null)]
    [InlineData("pick", new[] { "value" }, new object?[] { 5 }, "INVALID_ARGUMENT The arguments fit more than one operation a.Shop/1.pick. Send their types")]
    [InlineData("pick", new[] { "other", "value" }, new object?[] { 5, 6 }, "both 6 5")]
    [InlineData("find", new string[0], new object?[0], "a.Item found 0")]
    [InlineData("join", new[] { "class", "first" }, new object?[] { "x", "n" }, "INVALID_ARGUMENT Argument 'class' is text, which does not fit int")]
    // The arguments are the only parameter
    [InlineData("store", new[] { "a", "b" }, new object?[] { 1, "2" }, "a=1 b=2")]
    [InlineData("order", new[] { "name", "amount", "other" }, new object?[] { "x", "2", 1 }, "Item x 2")]
    [InlineData("order", new[] { "other" }, new object?[] { "x" }, null)]
    [InlineData("order", new[] { "amount" }, new object?[] { "x" }, "INVALID_ARGUMENT The arguments.amount is text, which does not fit int")]
    public async Task An_operation_is_found_by_the_names_of_its_parameters(string operation, string[] names, object?[] values, string? expected) => Assert.Equal(
        expected ?? $"NOT_FOUND There is no operation a.Shop/1.{operation} with these arguments",
        await CallAsync(operation, new GenericClient.NamedArguments { Values = names.Zip(values).ToDictionary(each => each.First, each => each.Second) }));

    [Fact, Parity("KP-INV-10")]
    public async Task A_parameter_that_is_named_itself_comes_before_the_fields_of_it()
    {
        var item = new Dictionary<object, object?> { ["name"] = "x" };

        Assert.Equal("Item x 0", await CallAsync("order", new GenericClient.NamedArguments { Values = new() { ["item"] = item } }));
        Assert.Equal("Special x 0", await CallAsync("order", new GenericClient.PositionalArguments { Values = [new Special { Name = "x" }] }));
    }

    [Fact, Parity("KP-INV-10", "KP-WIRE-12")]
    public async Task An_object_of_an_unknown_class_counts_as_a_map_of_its_fields()
    {
        var output = new ArrayBufferWriter<byte>();
        var arguments = new GenericClient.PositionalArguments { Values = [new Stranger { Name = "x" }] };
        new HessianCodec(version, JavaCaller.Types).WriteRequest(output, new RequestHead(Key, "order", new byte[4], new Dictionary<string, string?> { [GenericClient.Marker] = GenericClient.MarkerValue }), [JavaCaller.Types.Shape(typeof(object))], [arguments]);

        Assert.Equal("Item x 0", Read(await DispatchAsync(new Frame(Codec.SerialId, output.WrittenMemory))));
    }

    [Fact, Parity("KP-INV-10", "KP-SRV-02")]
    public async Task Only_the_log_learns_why_an_argument_could_not_be_created()
    {
        Assert.Equal("INVALID_ARGUMENT Argument 1.name cannot be created", await CallAsync("picky", new GenericClient.PositionalArguments { Values = [new Dictionary<object, object?> { ["name"] = "x" }] }));

        Assert.Equal("secret", Assert.Single(_observer.Causes)!.Message);
    }

    /// <summary>A short request can ask for a long reply, so nobody may write all of it before looking at its size.</summary>
    [Theory, Parity("KP-WIRE-13", "KP-SRV-02")]
    [InlineData(1000, false)]
    [InlineData(100_000, true)]
    public async Task A_reply_is_not_written_beyond_what_can_be_sent(int max, bool fits)
    {
        var asked = 0;
        var values = Enumerable.Range(0, 1000).Select(number => (object?)number).ToList();

        var reply = await DispatchAsync(Request("echo", new GenericClient.PositionalArguments { Values = [values] }), maxReply: max, takes: _ => ++asked > 0);

        Assert.Equal(fits ? 1 : 0, asked);
        if (!fits)
        {
            Assert.Equal("INTERNAL The result could not be sent", Read(reply));
        }
    }

    /// <summary>A writer asks for the most that a text can need, which says nothing about its size.</summary>
    [Theory, Parity("KP-WIRE-13")]
    [InlineData("")]
    [InlineData("long")]
    public async Task A_reply_can_be_as_long_as_the_limit(string text)
    {
        text = text.Length == 0 ? text : new string('x', 40_000);
        var request = Request("echo", new GenericClient.PositionalArguments { Values = [text] });
        var size = (await DispatchAsync(request)).Payload.Length;

        Assert.Equal(text, Codec.ReadResult((await DispatchAsync(request, maxReply: size)).Payload, _catalogue.Types.Shape(typeof(object))));
        Assert.Equal("INTERNAL The result could not be sent", Read(await DispatchAsync(request, maxReply: size - 1)));
    }

    /// <summary>The request holds an object of a registered type, so nothing but the refusal keeps it from being created.</summary>
    [Theory, Parity("KP-INV-10")]
    [InlineData("count", true, false)]
    [InlineData("close", true, true)]
    [InlineData("join", false, true)]
    public async Task A_closed_operation_is_refused_before_anything_is_created(string operation, bool isEnabled, bool isAutomatic)
    {
        var request = Request(operation, new GenericClient.PositionalArguments { Values = [new Counted()] });
        var before = Counted.Created;

        var reply = await DispatchAsync(request, isEnabled, isAutomatic);

        Assert.Equal($"PERMISSION_DENIED a.Shop/1.{operation} does not accept generic calls", Read(reply));
        Assert.Equal(before, Counted.Created);
        Assert.Equal([FailureCode.PermissionDenied], _observer.Refused);
    }

    [Fact, Parity("KP-INV-10")]
    public async Task A_setting_opens_the_operations_that_are_not_marked() =>
        Assert.Equal("counted", Read(await DispatchAsync(Request("count", new GenericClient.PositionalArguments { Values = [new Counted()] }), isAutomatic: true)));

    [Fact, Parity("KP-INV-10")]
    public async Task A_call_that_only_claims_to_be_generic_is_refused()
    {
        Assert.Equal("INVALID_ARGUMENT The argument of a generic call must be a DelegateArgs or a DelegateBean", await CallAsync("join", "n"));
        Assert.Equal("INVALID_ARGUMENT The arguments of a.Shop/1.join cannot be read", Read(await DispatchAsync(Request("join", ["n", 5], [typeof(string), typeof(int)]))));
        // Without the header, its argument is one like any other
        Assert.StartsWith("NOT_FOUND ", Read(await DispatchAsync(Request("join", [new GenericClient.PositionalArguments()], [typeof(GenericClient.PositionalArguments)], marker: null))), StringComparison.Ordinal);
        Assert.Equal("n5", Read(await DispatchAsync(Request("join", ["n", 5], [typeof(string), typeof(int)], marker: "other"))));
    }

    /// <summary>Java calls it by its own type. Before the operation is looked up, nothing is known to be generic.</summary>
    [Fact, Parity("KP-INV-10", "KP-SRV-02")]
    public async Task Every_failure_has_the_type_that_Java_callers_expect()
    {
        var arguments = new GenericClient.PositionalArguments { Values = ["x"] };
        async Task<string> TypeAsync(string operation, ServiceKey? service = null, int? budget = null) => Codec.ReadFailure((await DispatchAsync(Request(operation, [arguments], [typeof(object)], service: service, budget: budget))).Payload, []).JavaType;

        Assert.Equal("com.kepler.KeplerGenericException", await TypeAsync("none"));
        Assert.Equal("com.kepler.KeplerGenericException", await TypeAsync("count"));
        Assert.Equal("com.kepler.KeplerGenericException", await TypeAsync("fail"));
        // Too late when it arrives
        Assert.Equal("com.kepler.KeplerGenericException", await TypeAsync("join", budget: 0));
        Assert.Equal("com.kepler.KeplerRemoteException", await TypeAsync("join", new("a.Other", "1")));
    }

    [Theory, Parity("KP-INV-10", "KP-SRV-02")]
    [InlineData("declared", "no-stock", "a.SoldOut")]
    [InlineData("subtype", "gone", "a.Gone", "a.SoldOut")]
    public async Task A_declared_exception_is_described(string how, string message, params string[] classes)
    {
        var reply = await DispatchAsync(Request("fail", new GenericClient.PositionalArguments { Values = [how] }));

        var failure = Assert.IsType<KeplerGenericException>(new HessianCodec(version, JavaCaller.Types).ReadFailure(reply.Payload, [JavaCaller.Types.Shape(typeof(KeplerGenericException))]).Fault);
        Assert.Equal($"[exception=class {classes[0]}][message={message}]", failure.Message);
        Assert.Equal(classes, failure.Classes!);
        Assert.Equal(["instead", "left"], failure.Fields!.Keys.Order());
        Assert.Equal((2, "x", null), (failure.Fields["left"], ((Item)failure.Fields["instead"]!).Name, failure.Code));
        Assert.Empty(_observer.Failures);
    }

    [Fact, Parity("KP-INV-10", "KP-SRV-02")]
    public async Task Another_exception_stays_here()
    {
        var reply = await DispatchAsync(Request("fail", new GenericClient.PositionalArguments { Values = ["otherwise"] }));

        Assert.Equal("INTERNAL The service failed", Read(reply));
        Assert.DoesNotContain("secret", System.Text.Encoding.Latin1.GetString(reply.Payload.Span), StringComparison.Ordinal);
        Assert.DoesNotContain("InvalidOperation", System.Text.Encoding.Latin1.GetString(reply.Payload.Span), StringComparison.Ordinal);
        Assert.Equal("secret", Assert.Single(_observer.Failures).Message);
    }

    /// <summary>Its caller waits, because without the contract it cannot know that nobody would answer.</summary>
    [Fact, Parity("KP-INV-10", "KP-INV-12")]
    public async Task A_one_way_operation_answers_a_generic_caller_when_it_is_done()
    {
        Assert.Equal(" ", await CallAsync("note", new GenericClient.PositionalArguments { Values = ["done"] }));

        Assert.Equal(["done"], _shop.Ran);
    }

    [Fact, Parity("KP-INV-10", "KP-RES-13")]
    public async Task The_budget_of_a_generic_call_ends_it()
    {
        var running = DispatchAsync(Request("wait", new GenericClient.PositionalArguments(), budget: 50));

        _time.Advance(TimeSpan.FromMilliseconds(50));

        Assert.Equal("DEADLINE_EXCEEDED The time for the call is up", Read(await running.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken)));
    }

    /// <summary>It waits as it was sent, like any other.</summary>
    [Fact, Parity("KP-INV-10", "KP-SRV-04")]
    public async Task A_generic_call_takes_a_place_in_the_queue()
    {
        var limit = new ServiceLimit(1, 0);
        var arguments = new GenericClient.PositionalArguments { Values = ["n", 5] };
        using (limit.TryJoin())
        {
            Assert.Equal("RESOURCE_EXHAUSTED The service has too many calls", Read(await DispatchAsync(Request("join", arguments), limit: limit)));
        }

        Assert.Equal("n5", Read(await DispatchAsync(Request("join", arguments), limit: limit)));
        Assert.Equal("n5", Read(await DispatchAsync(Request("join", arguments), limit: limit)));
    }

    [Theory, Parity("KP-INV-10")]
    [InlineData("dd/MM/yyyy 'at' HH:mm", "02/01/2026 at 03:04", "02.01.2026 03:04:00.000")]
    [InlineData("yyyy-MM-dd'T'HH:mm:ss.SSS", "2026-01-02T03:04:05.678", "02.01.2026 03:04:05.678")]
    [InlineData("yyyy-MM-dd HH 'o''clock'''", "2026-01-02 03 o'clock'", "02.01.2026 03:00:00.000")]
    [InlineData("yyyyMMddHHmm", "202601020304", "02.01.2026 03:04:00.000")]
    [InlineData("yyyy-MM-dd z", null, null)]
    [InlineData("dd MMM", null, null)]
    [InlineData("dd.MM.yy", null, null)]
    [InlineData("HH:mm:ss.S", null, null)]
    [InlineData("hh:mm", null, null)]
    [InlineData("yyyy 'at", null, null)]
    public void The_format_of_dates_can_be_set(string java, string? text, string? expected)
    {
        var settings = new Settings([new KeyValuePair<string, string>(KeplerKeys.GenericDateFormat.Name, java)]);
        if (text is null)
        {
            Assert.Contains(KeplerKeys.GenericDateFormat.Name, Assert.Throws<InvalidSettingException>(() => GenericCalls.From(settings, _catalogue.Types, _time)).Message, StringComparison.Ordinal);
            return;
        }

        Assert.Equal(expected, DateTime.ParseExact(text, GenericCalls.From(settings, _catalogue.Types, _time).DateFormat, System.Globalization.CultureInfo.InvariantCulture).ToString("dd.MM.yyyy HH:mm:ss.fff", System.Globalization.CultureInfo.InvariantCulture));
    }

    private async Task<string> CallAsync(string operation, object argument) => Read(await DispatchAsync(Request(operation, argument)));

    private Frame Request(string operation, object argument, int? budget = null) => Request(operation, [argument], [typeof(object)], budget: budget);

    private Frame Request(string operation, object?[] arguments, Type[] types, string? marker = GenericClient.MarkerValue, ServiceKey? service = null, int? budget = null)
    {
        var headers = new Dictionary<string, string?>();
        if (marker is not null)
        {
            headers[GenericClient.Marker] = marker;
        }

        if (budget is not null)
        {
            headers["kepler.budget"] = $"{budget};shop";
        }

        var output = new ArrayBufferWriter<byte>();
        Codec.WriteRequest(output, new RequestHead(service ?? Key, operation, new byte[4], headers), [.. types.Select(_catalogue.Types.Shape)], arguments);
        return new Frame(Codec.SerialId, output.WrittenMemory);
    }

    private async Task<Frame> DispatchAsync(Frame request, bool isEnabled = true, bool isAutomatic = false, ServiceLimit? limit = null, int maxReply = int.MaxValue, Func<int, bool>? takes = null)
    {
        var dispatcher = new RequestDispatcher(
            new ServiceExports([new ServiceExport(Key, _catalogue.Contracts.Single(), call => call(_shop)) { Limit = limit }]),
            _catalogue.Types,
            _ => Codec,
            new GenericCalls(_catalogue.Types, isEnabled, isAutomatic, "yyyy-MM-dd HH:mm:ss", _time),
            _observer,
            _time,
            new NodeTelemetry(new Meter("test")),
            sid: "shop");
        return Assert.NotNull(await dispatcher.DispatchAsync(request, "client", maxReply, takes ?? (_ => true), CancellationToken.None, CancellationToken.None));
    }

    /// <summary>The result, or the code of the failure and its message.</summary>
    private string Read(Frame reply)
    {
        if (Codec.ScanReply(reply.Payload).Succeeded)
        {
            return Codec.ReadResult(reply.Payload, _catalogue.Types.Shape(typeof(object))) switch
            {
                null => " ",
                Item item => $"a.Item {item.Name} {item.Amount}",
                var result => $"{result}",
            };
        }

        var failure = Codec.ReadFailure(reply.Payload, []);
        return $"{failure.Code ?? failure.JavaType} {failure.Message}";
    }

    private sealed class Observer : IServerObserver
    {
        public ConcurrentQueue<Exception> Failures { get; } = new();

        public ConcurrentQueue<FailureCode> Refused { get; } = new();

        public ConcurrentQueue<Exception?> Causes { get; } = new();

        public void OperationFailed(Operation operation, Exception failure) => Failures.Enqueue(failure);

        public void RequestRefused(string peer, RequestHead request, FailureCode code, string reason, Exception? cause)
        {
            Refused.Enqueue(code);
            Causes.Enqueue(cause);
        }

        public void RequestLost(string peer, PayloadException failure)
        {
        }

        public void ConnectionRefused(string peer, string reason)
        {
        }

        public void ConnectionFailed(string peer, Exception failure)
        {
        }

        public void AcceptFailed(Exception failure)
        {
        }

        public void CancellationFailed(Exception failure)
        {
        }

        public void CallsAbandoned(int count)
        {
        }
    }
}

[Collection("Counted")]
public sealed class GenericCallsInHessian1Tests() : GenericCallTests(HessianVersion.Hessian1);

[Collection("Counted")]
public sealed class GenericCallsInHessian2Tests() : GenericCallTests(HessianVersion.Hessian2);
