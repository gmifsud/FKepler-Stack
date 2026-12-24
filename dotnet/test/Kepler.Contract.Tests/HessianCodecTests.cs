using System.Buffers;
using System.Diagnostics;
using System.Numerics;
using System.Text;
using Kepler.Contracts;
using Kepler.Hessian;
using Kepler.Messages;

namespace Kepler.Contract.Tests;

[KeplerService("test.Codec")]
public interface ITestContract
{
    [KeplerFault(typeof(StockException))]
    Task EverythingAsync(Everything value);

    Task AnimalAsync(Animal value);

    Task OlderAsync(Older value);

    Task NumbersAsync(List<BigInteger> values);
}

[KeplerType("test.Animal")]
public class Animal
{
    public string? Name { get; set; }
}

[KeplerType("test.Dog")]
public sealed class Dog : Animal
{
    public int Age { get; set; }
}

/// <summary>Registered only by the peer.</summary>
[KeplerType("test.Parcel")]
public sealed class Parcel
{
    public string? Label { get; set; }

    public object? Content { get; set; }
}

[KeplerType("test.StockException")]
public sealed class StockException(string? message) : Exception(message)
{
    public int Left { get; set; }

    public StockException? Earlier { get; set; }
}

/// <summary>What an older node knows of <see cref="Newer"/>. Both have the same Java name.</summary>
[KeplerType("test.Cell")]
public sealed class Cell
{
    public Cell[]? Row { get; set; }
}

[KeplerType("test.Shared")]
public sealed class SharedView
{
    public object? First { get; set; }

    public object? Second { get; set; }

    public object? Third { get; set; }
}

/// <summary>The same Java type, with a type for each property that differs from the others.</summary>
[KeplerType("test.Shared")]
public sealed class Views
{
    public List<Animal>? First { get; set; }

    public List<Dog>? Second { get; set; }

    public List<Cell>? Third { get; set; }
}

[KeplerType("test.Shared")]
public sealed class Arrays
{
    public string[]? First { get; set; }

    public object[]? Second { get; set; }

    public IList<object>? Third { get; set; }
}

[KeplerType("test.Versioned")]
public sealed class Older
{
    public List<string>? Known { get; set; }

    public object? Loose { get; set; }
}

[KeplerType("test.Versioned")]
public sealed class Newer
{
    public List<string>? Added { get; set; }

    public object? Extra { get; set; }

    public List<string>? Known { get; set; }

    public object? Loose { get; set; }
}

public abstract class HessianCodecTests(HessianVersion version)
{
    private const int Seed = 20261223;

    private static readonly ServiceCatalogue Catalogue = new([typeof(IOracleService), typeof(ITestContract)], [typeof(Dog), typeof(Cell), typeof(Views)]);
    private static readonly RequestHead Head = new(new ServiceKey("a.B", "1", "c"), "run", new byte[] { 1, 2, 3, 4 }, new Dictionary<string, string?>());

    protected HessianCodec Codec { get; } = new(version, Catalogue.Types);

    [Fact, Parity("KP-WIRE-02", "KP-WIRE-03", "KP-WIRE-08", "KP-WIRE-09")]
    public void Random_values_survive()
    {
        var random = new Random(Seed);
        var shape = Shape<Everything>();
        for (var round = 0; round < 2000; round++)
        {
            var value = Values.Random(shape, random, KeepsSmallTypes);

            Assert.Equal(Values.Describe(value), Values.Describe(RoundTrip(shape, value)));
            // The scan must pass over whatever the decoder reads
            Assert.Equal(["oracle.Everything"], Codec.ScanRequest(Request(Head, [shape], [value])).ArgumentTypes);
        }
    }

    [Fact, Parity("KP-INV-02")]
    public void The_envelope_survives()
    {
        var head = Head with { Headers = new Dictionary<string, string?> { ["a"] = "1", ["b"] = null } };
        var payload = Request(head, [Shape<string>(), Shape<int?>()], ["x", null]);

        var scanned = Codec.ScanRequest(payload);

        Assert.Equal((head.Service, "run", "x"), (scanned.Head.Service, scanned.Head.Operation, Codec.ReadArguments(payload, [Shape<string>(), Shape<int?>()])[0]));
        Assert.Equal(head.Correlation.ToArray(), scanned.Head.Correlation.ToArray());
        Assert.Equal(head.Headers, scanned.Head.Headers);
        Assert.Equal(["java.lang.String", "java.lang.Integer"], scanned.ArgumentTypes);
    }

    /// <summary>The rules for a writer: which arguments Java can only find by their declared type.</summary>
    [Theory, Parity("KP-WIRE-06", "KP-WIRE-07", "KP-WIRE-09")]
    [InlineData(typeof(float), 1.5f, "java.lang.Float")]
    [InlineData(typeof(float?), null, "java.lang.Float")]
    [InlineData(typeof(char), 'c', "java.lang.Character")]
    [InlineData(typeof(short), (short)1, "short")]
    [InlineData(typeof(string), null, "java.lang.String")]
    [InlineData(typeof(object), "x", "java.lang.Object")]
    public void The_declared_type_is_sent_where_Java_needs_it(Type type, object? value, string expected)
    {
        var payload = Request(Head, [Types.Shape(type)], [value]);

        Assert.Equal([expected], Codec.ScanRequest(payload).ArgumentTypes);
        Assert.Equal(value, Codec.ReadArguments(payload, [Types.Shape(type)])[0]);
    }

    [Fact, Parity("KP-WIRE-02", "KP-WIRE-03")]
    public void One_object_sent_twice_arrives_as_one_object()
    {
        var order = Order.Sample();

        var arguments = Codec.ReadArguments(Request(Head, [Shape<Order>(), Shape<Order>()], [order, order]), [Shape<Order>(), Shape<Order>()]);

        Assert.Same(arguments[0], arguments[1]);
    }

    [Fact]
    public void An_object_that_contains_itself_survives()
    {
        var value = new Everything();
        value.Next = value;

        var result = (Everything)RoundTrip(Shape<Everything>(), value)!;

        Assert.Same(result, result.Next);
    }

    /// <summary>A newer peer added a field that shares its value with a known one. The value must not get lost with the unknown field.</summary>
    [Fact, Parity("KP-WIRE-02", "KP-WIRE-03")]
    public void A_reference_into_an_unknown_field_is_resolved()
    {
        List<string> shared = ["x", "y"];
        var peer = new ServiceCatalogue([], [typeof(Newer)]).Types;
        var output = new ArrayBufferWriter<byte>();
        new HessianCodec(version, peer).WriteResult(
            output, Head.Correlation, peer.Shape(typeof(Newer)), new Newer { Added = shared, Known = shared, Loose = shared });

        var result = (Older)Codec.ReadResult(output.WrittenMemory, Shape<Older>())!;

        Assert.Equal(["x", "y"], result.Known);
        Assert.Same(result.Known, result.Loose);
    }

    [Fact]
    public void One_list_can_be_read_as_two_types()
    {
        List<object?> shared = ["x", "y"];
        var payload = Request(Head, [Shape<object>(), Shape<object>()], [shared, shared]);

        var arguments = Codec.ReadArguments(payload, [Shape<object>(), Shape<IReadOnlyList<string>>()]);

        Assert.IsType<List<object>>(arguments[0]);
        Assert.Equal(["x", "y"], Assert.IsType<List<string>>(arguments[1]));
    }

    [Fact]
    public void A_registered_subtype_keeps_its_type()
    {
        var dog = Assert.IsType<Dog>(RoundTrip(Shape<Animal>(), new Dog { Name = "Rex", Age = 3 }));

        Assert.Equal(("Rex", 3), (dog.Name, dog.Age));
    }

    /// <summary>Both sides count enums and numbers too, so a limit that one of them applies earlier would lose replies.</summary>
    [Fact]
    public void Whatever_can_be_written_can_be_read()
    {
        var written = 0;
        for (var depth = 1; depth <= 140; depth++)
        {
            var value = new Everything { State = OrderState.Paid, Number = 1, Big = 1 };
            for (var level = 1; level < depth; level++)
            {
                value = new Everything { Next = value };
            }

            byte[] payload;
            try
            {
                payload = Request(Head, [Shape<Everything>()], [value]);
            }
            catch (PayloadException)
            {
                continue;
            }

            written++;
            Codec.ScanRequest(payload);
            Codec.ReadArguments(payload, [Shape<Everything>()]);
        }

        Assert.InRange(written, 100, 139);
    }

    [Theory, Parity("KP-WIRE-08")]
    [InlineData("12345.0000000000000000000000000", "12345")]
    [InlineData("1E+3", "1000")]
    [InlineData("1.5E-7", "0.00000015")]
    [InlineData("79228162514264337593543950336", null)]
    [InlineData("1E-29", null)]
    [InlineData("0.10000000000000000000000000001", null)]
    public void A_decimal_is_read_exactly_or_not_at_all(string text, string? expected)
    {
        var java = new ServiceCatalogue([], [typeof(JavaDecimal)]).Types;
        var output = new ArrayBufferWriter<byte>();
        new HessianCodec(version, java).WriteResult(output, Head.Correlation, java.Shape(typeof(JavaDecimal)), new JavaDecimal { Value = text });

        if (expected is null)
        {
            Assert.Throws<PayloadException>(() => Codec.ReadResult(output.WrittenMemory, Shape<decimal>()));
        }
        else
        {
            Assert.Equal(decimal.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), Codec.ReadResult(output.WrittenMemory, Shape<decimal>()));
        }
    }

    [Theory, Parity("KP-WIRE-02", "KP-WIRE-03")]
    [InlineData(32_767)]
    [InlineData(32_768)]
    [InlineData(70_000)]
    public void Long_text_and_data_are_split(int length)
    {
        // Every pair of the emoji crosses a boundary somewhere
        var text = "a" + string.Concat(Enumerable.Repeat("\U0001F600", length / 2));

        Assert.Equal(text, RoundTrip(Shape<string>(), text));
        Assert.Equal(Encoding.UTF8.GetBytes(text), RoundTrip(Shape<byte[]>(), Encoding.UTF8.GetBytes(text)));
    }

    [Fact, Parity("KP-WIRE-02", "KP-WIRE-03")]
    public void A_surrogate_pair_is_not_split_between_chunks()
    {
        // The 32,768th unit is the first half of a pair, so the first chunk must be one unit shorter
        var payload = Request(Head, [Shape<string>()], ["a" + string.Concat(Enumerable.Repeat("\U0001F600", 20_000))]);

        Assert.True(payload.AsSpan().IndexOf((byte[])[TextChunkTag, 0x7f, 0xff, (byte)'a']) > 0);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("4294967296")]
    [InlineData("-340282366920938463463374607431768211456")]
    public void Big_integers_survive(string text) =>
        Assert.Equal(BigInteger.Parse(text), RoundTrip(Shape<BigInteger>(), BigInteger.Parse(text)));

    /// <summary>+8 is wrong in most places, but it is what Java nodes read and write.</summary>
    [Fact, Parity("KP-WIRE-10")]
    public void A_local_time_keeps_milliseconds_and_refuses_what_Java_cannot_read()
    {
        var value = new DateTime(2026, 1, 2, 3, 4, 5, 123, DateTimeKind.Unspecified);
        var first = new DateTime(1970, 1, 1, 8, 0, 0, DateTimeKind.Unspecified);

        Assert.Equal(value, RoundTrip(Shape<DateTime>(), value));
        Assert.Equal(first.AddSeconds(-1), RoundTrip(Shape<DateTime>(), first.AddSeconds(-1)));
        Assert.Throws<PayloadException>(() => RoundTrip(Shape<DateTime>(), first.AddMilliseconds(-1)));
    }

    [Fact]
    public void A_declared_fault_arrives_as_itself()
    {
        var output = new ArrayBufferWriter<byte>();
        Codec.WriteFailure(output, Head.Correlation, new RemoteFailure("", "no stock", Fault: new StockException("no stock") { Left = 2 }));

        var failure = Codec.ReadFailure(output.WrittenMemory, [Shape<StockException>()]);

        var fault = Assert.IsType<StockException>(failure.Fault);
        Assert.Equal(("no stock", 2, "test.StockException"), (fault.Message, fault.Left, failure.JavaType));
        Assert.Null(Codec.ReadFailure(output.WrittenMemory, []).Fault);
    }

    [Fact]
    public void A_fault_within_a_fault_keeps_its_message()
    {
        var output = new ArrayBufferWriter<byte>();
        var inner = new StockException("first") { Left = 1 };
        Codec.WriteFailure(output, Head.Correlation, new RemoteFailure("", "second", Code: "X", Fault: new StockException("second") { Left = 2, Earlier = inner }));

        var fault = (StockException)Codec.ReadFailure(output.WrittenMemory, [Shape<StockException>()]).Fault!;

        Assert.Equal(("second", 2, "first", 1), (fault.Message, fault.Left, fault.Earlier?.Message, fault.Earlier?.Left));
    }

    /// <summary>Java's exceptions are their own cause until they get another.</summary>
    [Fact]
    public void A_fault_that_contains_itself_survives()
    {
        var output = new ArrayBufferWriter<byte>();
        var fault = new StockException("out") { Left = 2 };
        fault.Earlier = fault;
        Codec.WriteFailure(output, Head.Correlation, new RemoteFailure("", "out", Fault: fault));

        var read = (StockException)Codec.ReadFailure(output.WrittenMemory, [Shape<StockException>()]).Fault!;

        Assert.Equal(("out", 2), (read.Message, read.Left));
        Assert.Same(read, read.Earlier);
    }

    [Fact]
    public void An_array_that_contains_itself_survives()
    {
        var row = Enumerable.Range(0, 50).Select(_ => new Cell()).ToArray();
        Array.ForEach(row, cell => cell.Row = row);

        var read = Survive(row);

        Assert.Equal(row.Length, read.Length);
        Assert.All(read, cell => Assert.Same(read, cell.Row));
    }

    [Fact]
    public void A_reply_is_read_only_as_what_it_is()
    {
        var (failure, result) = (new ArrayBufferWriter<byte>(), new ArrayBufferWriter<byte>());
        Codec.WriteFailure(failure, Head.Correlation, new RemoteFailure("java.lang.IllegalStateException", "x"));
        Codec.WriteResult(result, Head.Correlation, Shape<Order>(), Order.Sample());

        // An object of an unknown type fills any bean, so this would be an empty order
        Assert.Throws<PayloadException>(() => Codec.ReadResult(failure.WrittenMemory, Shape<Order>()));
        Assert.Throws<PayloadException>(() => Codec.ReadFailure(result.WrittenMemory, []));
    }

    [Fact]
    public void A_code_arrives_with_its_failure()
    {
        var output = new ArrayBufferWriter<byte>();
        var failure = new RemoteFailure(RemoteFailure.KeplerRemoteException, "The service failed", "INTERNAL");

        Codec.WriteFailure(output, Head.Correlation, failure);

        Assert.Equal(new ReplyHead(Head.Correlation, false).Succeeded, Codec.ScanReply(output.WrittenMemory).Succeeded);
        Assert.Equal(failure, Codec.ReadFailure(output.WrittenMemory, []));
    }

    [Theory, Parity("KP-WIRE-12")]
    [InlineData(typeof(object))]
    [InlineData(typeof(Everything))]
    public void An_unregistered_type_is_refused(Type target)
    {
        // Only this catalogue knows the type
        var other = new ServiceCatalogue([typeof(ITestContract)], [typeof(Unregistered)]);
        var output = new ArrayBufferWriter<byte>();
        new HessianCodec(version, other.Types).WriteRequest(
            output, Head, [other.Types.Shape(typeof(Everything))], [new Everything { Anything = new Unregistered() }]);

        var refused = Assert.Throws<PayloadException>(() => Codec.ReadArguments(output.WrittenMemory, [Types.Shape(target)]));

        Assert.Contains("test.Unregistered is not a registered type", refused.Message, StringComparison.Ordinal);
        Assert.Equal(["oracle.Everything"], Codec.ScanRequest(output.WrittenMemory).ArgumentTypes);
    }

    /// <summary>A generic caller has no classes, so it gets the fields, at any depth. Other callers do not.</summary>
    [Fact, Parity("KP-INV-09")]
    public void A_generic_result_of_an_unregistered_type_is_a_map_of_its_fields()
    {
        var other = new ServiceCatalogue([typeof(ITestContract)], [typeof(Unregistered), typeof(Parcel), typeof(Dog)]);
        var inner = new Parcel { Label = "in" };
        inner.Content = inner;
        var output = new ArrayBufferWriter<byte>();
        new HessianCodec(version, other.Types).WriteResult(output, Head.Correlation, other.Types.Shape(typeof(object)), new Parcel { Label = "out", Content = new List<object?> { inner, new Dog { Name = "Rex" } } });

        var fields = Assert.IsAssignableFrom<IDictionary<object, object?>>(Codec.ReadResult(output.WrittenMemory, Types.Untyped));

        Assert.Equal("out", fields["label"]);
        var items = Assert.IsAssignableFrom<IEnumerable<object?>>(fields["content"]).ToList();
        var nested = Assert.IsAssignableFrom<IDictionary<object, object?>>(items[0]);
        Assert.Equal("in", nested["label"]);
        Assert.Same(nested, nested["content"]);
        Assert.Equal("Rex", Assert.IsType<Dog>(items[1]).Name);
        Assert.Throws<PayloadException>(() => Codec.ReadResult(output.WrittenMemory, Types.Shape(typeof(object))));
    }

    /// <summary>Java reads the keys of a map class that it does not know as they are.</summary>
    [Fact, Parity("KP-INV-09")]
    public void A_generic_result_can_be_a_map_of_an_unknown_class()
    {
        byte[] map = version == HessianVersion.Hessian1
            ? [(byte)'M', (byte)'t', 0, 5, .. "x.Map"u8, (byte)'I', 0, 0, 0, 7, (byte)'S', 0, 1, (byte)'a', (byte)'z']
            : [(byte)'M', 5, .. "x.Map"u8, 0x97, 1, (byte)'a', (byte)'Z'];
        var output = new ArrayBufferWriter<byte>();
        Codec.WriteResult(output, Head.Correlation, null, null);
        // The result comes last, and null is one byte
        byte[] payload = [.. output.WrittenSpan[..^1], .. map];

        var result = Assert.IsAssignableFrom<IDictionary<object, object?>>(Codec.ReadResult(payload, Types.Untyped));

        Assert.Equal((7, "a"), (Assert.Single(result).Key, Assert.Single(result).Value));
    }

    [Theory]
    [InlineData(typeof(long), long.MaxValue, typeof(int))]
    [InlineData(typeof(string), "x", typeof(int))]
    [InlineData(typeof(int?), null, typeof(int))]
    [InlineData(typeof(string), "xy", typeof(char))]
    public void A_value_that_does_not_fit_is_refused(Type sent, object? value, Type target)
    {
        var payload = Request(Head, [Types.Shape(sent)], [value]);

        Assert.Throws<PayloadException>(() => Codec.ReadArguments(payload, [Types.Shape(target)]));
    }

    [Fact]
    public void Deep_nesting_is_refused_by_both_sides()
    {
        var value = new Everything();
        for (var depth = 0; depth < 200; depth++)
        {
            value = new Everything { Next = value };
        }

        Assert.Throws<PayloadException>(() => Request(Head, [Shape<Everything>()], [value]));
        Assert.Throws<PayloadException>(() => Codec.ScanRequest(NestedLists(1_000_000)));
    }

    /// <summary>
    /// Changes random bytes of valid requests. The scan runs before authentication, so whatever a peer sends, it must
    /// either succeed or refuse, quickly, and with memory in proportion to the payload.
    /// </summary>
    [Fact, Parity("KP-WIRE-12")]
    public void Damaged_requests_are_refused_cheaply()
    {
        const int Rounds = 10_000;
        const int BytesPerByte = 64;
        const int Overhead = 8_192;
        var random = new Random(Seed);
        var shape = Shape<Everything>();
        var refused = 0;
        for (var round = 0; round < Rounds; round++)
        {
            var payload = Request(Head, [shape], [Values.Random(shape, random, KeepsSmallTypes)]);
            for (var changes = random.Next(1, 4); changes > 0; changes--)
            {
                payload[random.Next(payload.Length)] = (byte)random.Next(256);
            }

            payload = random.Next(4) == 0 ? payload[..random.Next(payload.Length)] : payload;
            var before = GC.GetAllocatedBytesForCurrentThread();
            var started = Stopwatch.GetTimestamp();
            refused += Refuses(() => Codec.ScanRequest(payload)) ? 1 : 0;
            Assert.True(Stopwatch.GetElapsedTime(started) < TimeSpan.FromSeconds(1), "slow");
            // An exception costs memory too, so the overhead is generous
            Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, (payload.Length * BytesPerByte) + Overhead);
            Refuses(() => Codec.ReadArguments(payload, [shape]));
        }

        Assert.InRange(refused, Rounds / 10, Rounds - 1);
    }

    /// <summary>The name of a list's type is translated for the scan's caller, one dimension after another.</summary>
    [Fact, Parity("KP-WIRE-12")]
    public void A_list_type_with_very_many_dimensions_is_refused_cheaply() =>
        AssertCheap(1_000_000, () => Assert.Throws<PayloadException>(() => Codec.ScanRequest(ListOfDimensions(60_000))));

    /// <summary>Each of these numbers is a few bytes that refer to the digits of the first.</summary>
    [Fact, Parity("KP-WIRE-12")]
    public void Big_integers_that_share_their_digits_share_their_memory()
    {
        const int Digits = 256;
        const int Numbers = 100_000;
        var payload = SharedMagnitude(Digits, Numbers);

        AssertCheap(60_000_000, () =>
        {
            var numbers = (List<BigInteger>)Codec.ReadResult(payload, Shape<List<BigInteger>>())!;
            Assert.Equal(Numbers, numbers.Count);
            Assert.Equal(numbers[0], -numbers[^1]);
        });
    }

    /// <summary>The lists were passed over with an unknown field. Each reference to one must not create those inside it again.</summary>
    [Fact, Parity("KP-WIRE-02", "KP-WIRE-03", "KP-WIRE-12")]
    public void Lists_that_are_read_again_are_created_once()
    {
        const int Depth = 100;
        var lists = new List<object?> { Enumerable.Range(0, 10_000).Select(number => (object?)number).ToList() };
        while (lists.Count < Depth)
        {
            lists.Add(new List<object?> { lists[^1] });
        }

        var peer = new ServiceCatalogue([], [typeof(Newer)]).Types;
        var output = new ArrayBufferWriter<byte>();
        new HessianCodec(version, peer).WriteResult(output, Head.Correlation, peer.Shape(typeof(Newer)), new Newer { Extra = lists[^1], Loose = lists });

        AssertCheap(5_000_000, () =>
        {
            var again = (List<object>)((Older)Codec.ReadResult(output.WrittenMemory, Shape<Older>())!).Loose!;
            Assert.Equal(Depth, again.Count);
            Assert.All(again.Skip(1).Zip(again), pair => Assert.Same(pair.Second, ((List<object>)pair.First)[0]));
        });
    }

    /// <summary>The same, where only the time to pass over them again gives it away.</summary>
    [Fact, Parity("KP-WIRE-12")]
    public void Lists_that_are_read_again_are_passed_over_once()
    {
        var lists = new List<object?> { Enumerable.Repeat((object?)1, 2_000_000).ToList() };
        while (lists.Count < 100)
        {
            lists.Add(new List<object?> { lists[^1] });
        }

        var peer = new ServiceCatalogue([], [typeof(Newer)]).Types;
        var output = new ArrayBufferWriter<byte>();
        new HessianCodec(version, peer).WriteResult(output, Head.Correlation, peer.Shape(typeof(Newer)), new Newer { Extra = lists[^1], Loose = lists });

        AssertCheap(200_000_000, () => Codec.ReadResult(output.WrittenMemory, Shape<Older>()));
    }

    /// <summary>An array of text is also an array of objects in .NET, but cannot hold one.</summary>
    [Fact]
    public void One_array_can_be_read_as_two_types()
    {
        var peer = new ServiceCatalogue([], [typeof(SharedView)]).Types;
        var items = new List<object?> { "a" };
        var output = new ArrayBufferWriter<byte>();
        new HessianCodec(version, peer).WriteResult(output, Head.Correlation, peer.Shape(typeof(SharedView)), new SharedView { First = items, Second = items, Third = items });

        var own = new ServiceCatalogue([], [typeof(Arrays)]).Types;
        var read = (Arrays)new HessianCodec(version, own).ReadResult(output.WrittenMemory, own.Shape(typeof(Arrays)))!;

        read.Second![0] = 1;
        read.Third!.Add(2);
        Assert.Equal(["a"], read.First!);
    }

    /// <summary>Each property has another type, so one list on the wire becomes three.</summary>
    [Fact, Parity("KP-WIRE-12")]
    public void Too_many_views_of_one_object_are_refused()
    {
        var peer = new ServiceCatalogue([], [typeof(SharedView), typeof(Unregistered)]).Types;
        var items = Enumerable.Range(0, 400_000).Select(_ => (object?)new Unregistered()).ToList();
        var output = new ArrayBufferWriter<byte>();
        new HessianCodec(version, peer).WriteResult(output, Head.Correlation, peer.Shape(typeof(SharedView)), new SharedView { First = items, Second = items, Third = items });

        Assert.Contains("objects", Assert.Throws<PayloadException>(() => Codec.ReadResult(output.WrittenMemory, Shape<Views>())).Message, StringComparison.Ordinal);
    }

    [Fact, Parity("KP-WIRE-12")]
    public void A_very_large_integer_is_refused_by_both_sides()
    {
        var largest = (BigInteger.One << 8192) - 1;

        Assert.Equal(largest, Survive(largest));
        Assert.Throws<PayloadException>(() => Survive(largest + 1));
        Assert.Throws<PayloadException>(() => Codec.ReadResult(SharedMagnitude(257, 1), Shape<List<BigInteger>>()));
    }

    /// <summary>.NET's hash of a long is its halves combined, so a peer can choose keys that all have the same one.</summary>
    [Theory, Parity("KP-WIRE-12")]
    [InlineData(false)]
    [InlineData(true)]
    public void Keys_chosen_to_collide_are_not_slow(bool againstHashCode)
    {
        var keys = Enumerable.Range(1, 60_000).Select(half => againstHashCode ? CollidingInHashCode((uint)half) : ((long)half << 32) | (uint)half).ToList();
        Assert.InRange(keys.Select(key => againstHashCode ? HashCode.Combine((int)key, (int)(key >> 32)) : key.GetHashCode()).Distinct().Count(), 1, 8);
        var types = new ServiceCatalogue([], [typeof(Dictionary<long, int>)]).Types;
        var shape = types.Shape(typeof(Dictionary<long, int>));
        var output = new ArrayBufferWriter<byte>();
        new HessianCodec(version, types).WriteResult(output, Head.Correlation, shape, keys.ToDictionary(key => key, _ => 1, new HalfComparer()));

        AssertCheap(100_000_000, () =>
        {
            Assert.Equal(keys.Count, ((Dictionary<long, int>)new HessianCodec(version, types).ReadResult(output.WrittenMemory, shape)!).Count);
            Assert.Equal(keys.Count, ((Dictionary<object, object>)Codec.ReadResult(output.WrittenMemory, Shape<object>())!).Count);
        });
    }

    /// <summary>The seed of <see cref="HashCode"/> is secret, but it is only added. The second half can cancel out all of the first except for carries.</summary>
    private static long CollidingInHashCode(uint low)
    {
        const uint Prime3 = 3266489917;
        const uint Prime4 = 668265263;
        var inverse = Prime3;
        for (var step = 0; step < 5; step++)
        {
            inverse *= 2 - (Prime3 * inverse);
        }

        var high = unchecked(0 - (BitOperations.RotateLeft(low * Prime3, 17) * Prime4 * inverse));
        return ((long)high << 32) | low;
    }

    /// <summary>The hash of a key must not tell equal keys apart.</summary>
    [Fact]
    public void Equal_keys_stay_equal()
    {
        var types = new ServiceCatalogue([], [typeof(Dictionary<decimal, int>), typeof(Dictionary<double, int>)]).Types;
        var decimals = (Dictionary<decimal, int>)types.Shape(typeof(Dictionary<decimal, int>)).Collection!.Create(0);
        var doubles = (Dictionary<double, int>)types.Shape(typeof(Dictionary<double, int>)).Collection!.Create(0);
        (decimals[1.0m], decimals[-0.5m], doubles[0.0], doubles[double.NaN], decimals[0m]) = (1, 2, 3, 4, 5);

        Assert.Equal((1, 2, 3, 4, 5), (decimals[1.000m], decimals[-0.50m], doubles[-0.0], doubles[BitConverter.Int64BitsToDouble(0x7ff8000000000001)], decimals[decimal.Negate(0m)]));
    }

    /// <summary>In a place for any key, a peer could choose a class whose own comparison never ends, such as this one.</summary>
    [Fact, Parity("KP-WIRE-12")]
    public void A_key_that_contains_itself_is_harmless()
    {
        var types = new ServiceCatalogue([], [typeof(Knot), typeof(Dictionary<object, object?>), typeof(HashSet<object>)]).Types;
        var knot = new Knot();
        knot.Next = knot;
        foreach (var (shape, value) in new (Type, object)[]
        {
            (typeof(Dictionary<object, object?>), new Dictionary<object, object?>(ReferenceEqualityComparer.Instance) { [knot] = 1 }),
            (typeof(HashSet<object>), new HashSet<object>(ReferenceEqualityComparer.Instance) { knot }),
        })
        {
            var output = new ArrayBufferWriter<byte>();
            var codec = new HessianCodec(version, types);
            codec.WriteResult(output, Head.Correlation, types.Shape(shape), value);

            var again = codec.ReadResult(output.WrittenMemory, types.Shape(shape))!;

            var key = (Knot)types.Shape(shape).Collection!.Items(again).Select(entry => entry.Key ?? entry.Value).Single()!;
            Assert.Same(key, key.Next);
        }
    }

    [KeplerType("test.Knot")]
    public sealed record Knot
    {
        public Knot? Next { get; set; }
    }

    private sealed class HalfComparer : IEqualityComparer<long>
    {
        public bool Equals(long x, long y) => x == y;

        public int GetHashCode(long obj) => (int)obj;
    }

    /// <summary>Damage alone rarely makes a payload expensive, so the attacks above are explicit.</summary>
    protected static void AssertCheap(long bytes, Action read)
    {
        const double LimitSeconds = 2;
        var fastest = double.MaxValue;
        // Other processes can only make an attempt slower
        for (var attempt = 0; attempt < 3 && fastest > LimitSeconds; attempt++)
        {
            var before = GC.GetAllocatedBytesForCurrentThread();
            var started = Stopwatch.GetTimestamp();
            read();
            fastest = Math.Min(fastest, Stopwatch.GetElapsedTime(started).TotalSeconds);
            Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, bytes);
        }

        Assert.InRange(fastest, 0, LimitSeconds);
    }

    [Fact]
    public void Random_bytes_cause_no_other_exception()
    {
        var random = new Random(Seed);
        for (var round = 0; round < 20_000; round++)
        {
            var payload = new byte[random.Next(200)];
            random.NextBytes(payload);

            Refuses(() => Codec.ScanRequest(payload));
            Refuses(() => Codec.ReadArguments(payload, [Shape<object>()]));
            Refuses(() => Codec.ReadFailure(payload, [Shape<StockException>()]));
        }
    }

    /// <summary>Whether a byte, short or float in a place for any object keeps its type.</summary>
    protected abstract bool KeepsSmallTypes { get; }

    /// <summary>The start of a request whose only argument is a list with an array type of many dimensions.</summary>
    protected abstract byte[] ListOfDimensions(int count);

    /// <summary>A result: a list of numbers, all with the magnitude of the first. The last is negative.</summary>
    protected abstract byte[] SharedMagnitude(int digits, int numbers);

    protected static byte[] BigEndian(int value) => [(byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value];

    protected static byte[] Ascii(string text) => Encoding.ASCII.GetBytes(text);

    protected static TypeCatalogue Types => Catalogue.Types;

    protected static TypeShape Shape<T>() => Types.Shape(typeof(T));

    private T Survive<T>(T value)
    {
        var output = new ArrayBufferWriter<byte>();
        Codec.WriteResult(output, Head.Correlation, Shape<T>(), value);
        return (T)Codec.ReadResult(output.WrittenMemory, Shape<T>())!;
    }

    /// <summary>Starts a chunk of text that is not the last one.</summary>
    protected abstract byte TextChunkTag { get; }

    /// <summary>A request whose only argument is lists within lists, without an end.</summary>
    protected abstract byte[] NestedLists(int depth);

    protected byte[] Request(RequestHead head, TypeShape[] parameters, object?[] arguments)
    {
        var output = new ArrayBufferWriter<byte>();
        Codec.WriteRequest(output, head, parameters, arguments);
        return output.WrittenSpan.ToArray();
    }

    private object? RoundTrip(TypeShape shape, object? value)
    {
        var output = new ArrayBufferWriter<byte>();
        Codec.WriteResult(output, Head.Correlation, shape, value);
        Assert.Equal(Head.Correlation.ToArray(), Codec.ScanReply(output.WrittenMemory).Correlation.ToArray());
        return Codec.ReadResult(output.WrittenMemory, shape);
    }

    /// <summary>Any other exception than a <see cref="PayloadException"/> fails the test.</summary>
    private static bool Refuses(Action read)
    {
        try
        {
            read();
            return false;
        }
        catch (PayloadException)
        {
            return true;
        }
    }
}

/// <summary>Writes any text as a BigDecimal.</summary>
[KeplerType("java.math.BigDecimal")]
public sealed class JavaDecimal
{
    public string? Value { get; set; }
}

[KeplerType("test.Unregistered")]
public sealed class Unregistered;

public sealed class Hessian1CodecTests() : HessianCodecTests(HessianVersion.Hessian1)
{
    protected override byte TextChunkTag => (byte)'s';

    protected override bool KeepsSmallTypes => false;

    protected override byte[] ListOfDimensions(int count) =>
        [(byte)'I', 0, 0, 0, 1, (byte)'T', (byte)'V', (byte)'t', (byte)(count >> 8), (byte)count, .. Enumerable.Repeat((byte)'[', count), (byte)'z'];

    protected override byte[] SharedMagnitude(int digits, int numbers) =>
    [
        (byte)'B', 0, 0, (byte)'T', (byte)'V',
        .. Number(1, [(byte)'V', .. Name('t', "[int"), .. Enumerable.Repeat((byte[])[(byte)'I', 1, 1, 1, 1], digits).SelectMany(item => item), (byte)'z']),
        // The list is value 0, the first number is 1 and its magnitude 2
        .. Enumerable.Range(2, numbers - 1).SelectMany(index => Number(index == numbers ? -1 : 1, [(byte)'R', 0, 0, 0, 2])),
        (byte)'z',
    ];

    private static byte[] Number(int sign, byte[] magnitude) =>
        [(byte)'M', .. Name('t', "java.math.BigInteger"), .. Name('S', "signum"), (byte)'I', .. BigEndian(sign), .. Name('S', "mag"), .. magnitude, (byte)'z'];

    private static byte[] Name(char tag, string text) => [(byte)tag, 0, (byte)text.Length, .. Ascii(text)];

    protected override byte[] NestedLists(int depth) => [(byte)'I', 0, 0, 0, 1, (byte)'T', .. Enumerable.Repeat((byte)'V', depth)];
}

public sealed class Hessian2CodecTests() : HessianCodecTests(HessianVersion.Hessian2)
{
    protected override byte TextChunkTag => (byte)'R';

    protected override bool KeepsSmallTypes => true;

    protected override byte[] ListOfDimensions(int count) =>
        [0x91, (byte)'T', 0x55, (byte)'S', (byte)(count >> 8), (byte)count, .. Enumerable.Repeat((byte)'[', count), (byte)'Z'];

    protected override byte[] SharedMagnitude(int digits, int numbers) =>
    [
        0x20, (byte)'T', 0x57,
        (byte)'C', (byte)BigIntegerName.Length, .. Ascii(BigIntegerName), 0x92, 6, .. Ascii("signum"), 3, .. Ascii("mag"),
        0x60, 0x91, (byte)'V', 4, .. Ascii("[int"), (byte)'I', .. BigEndian(digits), .. Enumerable.Repeat((byte[])[(byte)'I', 1, 1, 1, 1], digits).SelectMany(item => item),
        // The list is value 0, the first number is 1 and its magnitude 2
        .. Enumerable.Range(2, numbers - 1).SelectMany(index => (byte[])[0x60, (byte)(index == numbers ? 0x8f : 0x91), 0x51, 0x92]),
        (byte)'Z',
    ];

    /// <summary>An object takes two bytes here, but each one becomes a map that hashes the name again.</summary>
    [Fact, Parity("KP-WIRE-12")]
    public void A_name_cannot_be_long()
    {
        byte[] Objects(int type, int field) =>
        [
            0x20, (byte)'T', 0x57, (byte)'C', .. LongText(type), 0x91, .. LongText(field), .. Enumerable.Repeat((byte[])[0x60, (byte)'N'], 100_000).SelectMany(item => item), (byte)'Z',
        ];

        Assert.Equal(100_000, ((List<object?>)Codec.ReadResult(Objects(256, 256), Types.Untyped)!).Count);
        Assert.Throws<PayloadException>(() => Codec.ReadResult(Objects(257, 1), Types.Untyped));
        Assert.Throws<PayloadException>(() => Codec.ReadResult(Objects(1, 257), Types.Untyped));
    }

    private static byte[] LongText(int length) => [(byte)'S', (byte)(length >> 8), (byte)length, .. Enumerable.Repeat((byte)'x', length)];

    private const string BigIntegerName = "java.math.BigInteger";

    /// <summary>
    /// The peer chooses which of its values are read again. These have numbers that a table of about their number would put in one place.
    /// </summary>
    [Fact, Parity("KP-WIRE-12")]
    public void Values_chosen_to_collide_are_not_slow()
    {
        const int Prime = 919;
        static byte[] Reference(int slot) => slot == Prime ? [0x51, (byte)(0xc8 + (slot >> 8)), (byte)slot] : [0x51, (byte)'I', .. BigEndian(slot)];
        byte[] payload =
        [
            0x20, (byte)'T', (byte)'C', 14, .. Ascii("test.Versioned"), 0x92, 5, .. Ascii("extra"), 5, .. Ascii("loose"), 0x60,
            0x57, .. Enumerable.Repeat((byte)0x78, 260_000 * 3), (byte)'Z',
            0x57, .. Enumerable.Range(1, 840).SelectMany(index => Reference(index * Prime)),
            .. Enumerable.Repeat(Reference(Prime), 1_500_000).SelectMany(item => item), (byte)'Z',
        ];

        AssertCheap(300_000_000, () => Codec.ReadResult(payload, Shape<Older>()));
    }

    /// <summary>One byte creates an object if its class has no fields.</summary>
    [Fact, Parity("KP-WIRE-12")]
    public void Too_many_objects_are_refused()
    {
        byte[] payload = [0x20, (byte)'T', 0x57, (byte)'C', 12, .. Ascii("oracle.Order"), 0x90, .. Enumerable.Repeat((byte)0x60, 2_000_000), (byte)'Z'];

        Assert.Contains("objects", Assert.Throws<PayloadException>(() => Codec.ReadResult(payload, Shape<object>())).Message, StringComparison.Ordinal);
        Assert.True(Codec.ScanReply(payload).Succeeded);
    }

    protected override byte[] NestedLists(int depth) => [0x91, (byte)'T', .. Enumerable.Repeat((byte)0x57, depth)];

    /// <summary>A reference is followed by an int. If the reader accepted any value there, this would exhaust the stack.</summary>
    [Theory, Parity("KP-WIRE-12")]
    [InlineData(0x51)]
    [InlineData('V')]
    [InlineData('M')]
    [InlineData('O')]
    [InlineData('C')]
    public void A_run_of_one_tag_does_not_exhaust_the_stack(byte tag) =>
        Assert.Throws<PayloadException>(() => Codec.ScanRequest((byte[])[0x91, (byte)'T', .. Enumerable.Repeat(tag, 1_000_000)]));

    [Fact, Parity("KP-WIRE-12")]
    public void A_declared_length_is_not_trusted()
    {
        // An untyped list of 2^31-1 items
        byte[] payload = [0x91, (byte)'T', 0x58, (byte)'I', 0x7f, 0xff, 0xff, 0xff];

        Assert.StartsWith("2147483647 items declared", Assert.Throws<PayloadException>(() => Codec.ScanRequest(payload)).Message, StringComparison.Ordinal);
        Assert.StartsWith("2147483647 items declared", Assert.Throws<PayloadException>(() => Codec.ReadArguments(payload, [Shape<object>()])).Message, StringComparison.Ordinal);
    }
}
