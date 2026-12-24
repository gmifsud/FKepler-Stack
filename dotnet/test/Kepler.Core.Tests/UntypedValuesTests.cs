using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using Kepler.Calls;
using Kepler.Contracts;
using Kepler.Serving;

namespace Kepler.Core.Tests;

/// <summary>What the values of a generic call become. The measured behaviour of Java is in docs/dotnet-port/wire-contract.md § Generic calls.</summary>
public class UntypedValuesTests
{
    private static readonly ServiceCatalogue Catalogue = new([typeof(IOracleService), typeof(IShapes)], [typeof(Everything), typeof(Dog)]);
    private static readonly TimeZoneInfo Zone = TimeZoneInfo.CreateCustomTimeZone("test", TimeSpan.FromHours(2), null, null);

    [KeplerService("a.Shapes")]
    public interface IShapes
    {
        Task RunAsync(Tree tree, List<Tree?> trees, List<string> texts, HashSet<int> numbers, Dictionary<int, string?> names, Pet pet, Picky picky, List<object?> anything, List<byte[]> blocks, Moody moody, List<Dictionary<decimal, string?>> prices, Many many);
    }

    /// <summary>So many that .NET looks them up by their hash.</summary>
    [KeplerType("a.Many")]
    public enum Many
    {
        A, B, C, D, E, F, G, H, I, J, K, L, M,
    }

    [KeplerType("a.Tree")]
    public class Tree
    {
        public string? Name { get; set; } = "default";

        public int Size { get; set; } = 3;

        public Tree? Left { get; set; }

        public Tree? Right { get; set; }

        public List<Tree?>? All { get; set; }
    }

    [KeplerType("a.Pet")]
    public class Pet
    {
        public string? Name { get; set; }
    }

    [KeplerType("a.Dog")]
    public class Dog : Pet;

    [KeplerType("a.Moody")]
    public class Moody
    {
        public Moody() => throw new InvalidOperationException("secret");
    }

    [KeplerType("a.Picky")]
    public class Picky
    {
        public string? Name
        {
            get;
            set => field = value is null ? null : throw new InvalidOperationException($"secret {value}");
        }
    }

    public static TheoryData<Type, object?, object?> Accepted { get; } = new()
    {
        { typeof(int), "7", 7 },
        { typeof(int), 7L, 7 },
        { typeof(int), "+7", 7 },
        { typeof(int?), null, null },
        { typeof(long), int.MaxValue, 2147483647L },
        { typeof(sbyte), -128, (sbyte)-128 },
        { typeof(short), (sbyte)3, (short)3 },
        { typeof(int), new BigInteger(7), 7 },
        { typeof(double), 7, 7.0 },
        { typeof(double), "1.0E300", 1e300 },
        { typeof(double), 0.1f, 0.1 },
        { typeof(float), 0.1, 0.1f },
        { typeof(float), 1.5, 1.5f },
        { typeof(bool), true, true },
        { typeof(bool), "TRUE", true },
        { typeof(bool), "false", false },
        { typeof(char), "c", 'c' },
        { typeof(decimal), "1.50", 1.50m },
        { typeof(decimal), 0.1, 0.1m },
        { typeof(decimal), "1E+3", 1000m },
        { typeof(BigInteger), "-123456789012345678901234567890", BigInteger.Parse("-123456789012345678901234567890", CultureInfo.InvariantCulture) },
        { typeof(BigInteger), 5, new BigInteger(5) },
        { typeof(DateTimeOffset), 5, DateTimeOffset.FromUnixTimeMilliseconds(5) },
        { typeof(DateTimeOffset), "-5", DateTimeOffset.FromUnixTimeMilliseconds(-5) },
        // In the time zone of the node
        { typeof(DateTimeOffset), "2026-01-02 03:04:05", new DateTimeOffset(2026, 1, 2, 1, 4, 5, TimeSpan.Zero) },
        { typeof(DateTime), new DateTime(2026, 1, 2), new DateTime(2026, 1, 2) },
        { typeof(OrderState), "PAID", OrderState.Paid },
        { typeof(OrderState?), OrderState.Paid, OrderState.Paid },
        // As Java writes them
        { typeof(string), 5, "5" },
        { typeof(string), true, "true" },
        { typeof(string), 7.0, "7.0" },
        { typeof(string), 1e300, "1.0E300" },
        { typeof(string), 1.25e-5, "1.25E-5" },
        { typeof(string), -1e7, "-1.0E7" },
        { typeof(string), 9999999.0, "9999999.0" },
        { typeof(string), 0.001, "0.001" },
        { typeof(string), 0.0005, "5.0E-4" },
        { typeof(string), 1.50m, "1.50" },
        { typeof(string), 0.000001m, "0.000001" },
        { typeof(string), 0.0000001m, "1E-7" },
        { typeof(string), -0.00000012m, "-1.2E-7" },
        { typeof(string), 0.0000000m, "0E-7" },
        { typeof(string), 123456789.125, "1.23456789125E8" },
        { typeof(string), 0.1f, "0.1" },
        { typeof(string), 1e10f, "1.0E10" },
        { typeof(string), -0.0, "-0.0" },
        { typeof(string), double.NaN, "NaN" },
        { typeof(string), double.NegativeInfinity, "-Infinity" },
        { typeof(string), 1.50m, "1.50" },
        { typeof(string), new BigInteger(-12), "-12" },
    };

    [Theory, MemberData(nameof(Accepted), DisableDiscoveryEnumeration = true), Parity("KP-INV-10")]
    public void A_value_becomes_what_the_operation_declares(Type target, object? sent, object? expected)
    {
        var converted = To(target, sent);

        Assert.Equal(expected, converted);
        Assert.Equal(expected?.GetType(), converted?.GetType());
    }

    public static TheoryData<Type, object?, string> Refused { get; } = new()
    {
        { typeof(int), null, "null, which does not fit int" },
        { typeof(int), 2.7, "a number, which does not fit int" },
        { typeof(int), "secret", "text, which does not fit int" },
        { typeof(int), 2147483648L, "a number, which does not fit int" },
        { typeof(int), true, "a boolean, which does not fit int" },
        { typeof(sbyte), 300, "a number, which does not fit byte" },
        { typeof(short), "-32769", "text, which does not fit short" },
        { typeof(long), "9223372036854775808", "text, which does not fit long" },
        // Java takes these two for false and "p"
        { typeof(bool), "yes", "text, which does not fit boolean" },
        { typeof(bool), " true", "text, which does not fit boolean" },
        { typeof(string), new List<object?> { "p", "q" }, "a list, which does not fit java.lang.String" },
        { typeof(char), "ab", "text, which does not fit char" },
        { typeof(char), 5, "a number, which does not fit char" },
        { typeof(double), "x", "text, which does not fit double" },
        { typeof(decimal), "0.12345678901234567890123456789", "text, which does not fit java.math.BigDecimal" },
        { typeof(BigInteger), "1.5", "text, which does not fit java.math.BigInteger" },
        { typeof(BigInteger), new string('9', 2501), "text, which does not fit java.math.BigInteger" },
        { typeof(string), BigInteger.One << 256, "a number, which does not fit java.lang.String" },
        { typeof(DateTimeOffset), "2026-01-02T03:04:05Z", "text, which does not fit java.util.Date" },
        { typeof(DateTime), "2026-01-02 03:04:05", "text, which does not fit java.time.LocalDateTime" },
        { typeof(OrderState), "NOPE", "text, which does not fit oracle.Order$State" },
        { typeof(OrderState), 1, "a number, which does not fit oracle.Order$State" },
        { typeof(Order), "x", "text, which does not fit oracle.Order" },
        { typeof(Order), new List<object?>(), "a list, which does not fit oracle.Order" },
        { typeof(List<string>), "x", "text, which does not fit java.util.List" },
        { typeof(string?[]), "x", "text, which does not fit [Ljava.lang.String;" },
        { typeof(Dog), new Pet(), "an object, which does not fit a.Dog" },
        { typeof(byte[]), new List<object?> { 1, 128 }, null! },
    };

    [Theory, MemberData(nameof(Refused), DisableDiscoveryEnumeration = true), Parity("KP-INV-10")]
    public void A_value_that_would_have_to_be_guessed_is_refused_without_naming_it(Type target, object? sent, string problem)
    {
        var refusal = Assert.Throws<RefusedCallException>(() => To(target, sent));

        Assert.Equal(FailureCode.InvalidArgument, refusal.Code);
        Assert.Equal(problem is null ? "Argument 1[1] is a number, which does not fit [B" : $"Argument 1 is {problem}", refusal.Message);
    }

    [Fact, Parity("KP-INV-10")]
    public void Collections_are_converted_item_by_item()
    {
        Assert.Equal(["1", "x", null], (List<string?>)To(typeof(List<string>), new List<object?> { 1, "x", null })!);
        Assert.Equal(["1"], (string?[])To(typeof(string?[]), new List<object?> { 1 })!);
        Assert.Equal([1, 2], ((HashSet<int>)To(typeof(HashSet<int>), new List<object?> { 1, "2", 2L })!).Order());
        Assert.Equal(new Dictionary<int, string?> { [1] = "2", [3] = null }, (Dictionary<int, string?>)To(typeof(Dictionary<int, string?>), Map(("1", 2), (3L, null)))!);
        Assert.Equal(new byte[] { 1, 255 }, (byte[])To(typeof(byte[]), new List<object?> { 1, -1 })!);
    }

    [Fact, Parity("KP-INV-10")]
    public void A_map_becomes_a_bean()
    {
        var tree = (Tree)To(typeof(Tree), Map(("name", null), ("size", "5"), ("unknown", new object()), ("Left", 1), ("right", Map(("name", 7))), ("all", new List<object?> { null, Map() })))!;

        // As in Java, null leaves a field as it is
        Assert.Equal(("default", 5, null, "7"), (tree.Name, tree.Size, tree.Left, tree.Right!.Name));
        Assert.Equal([null, "default"], tree.All!.Select(each => each?.Name));
    }

    [Theory, Parity("KP-INV-10")]
    [InlineData("size", "x", "Argument 1.size is text, which does not fit int")]
    [InlineData("left", "x", "Argument 1.left is text, which does not fit a.Tree")]
    public void A_refusal_says_where(string field, string value, string expected)
    {
        Assert.Equal(expected, Assert.Throws<RefusedCallException>(() => To(typeof(Tree), Map((field, value)))).Message);
        Assert.Equal(
            expected.Replace("1.", "1.all[1].left.", StringComparison.Ordinal),
            Assert.Throws<RefusedCallException>(() => To(typeof(Tree), Map(("all", new List<object?> { Map(("left", Map())), Map(("left", Map((field, value)))) })))).Message);
        Assert.Equal("Argument 1.(value)", Assert.Throws<RefusedCallException>(() => To(typeof(Dictionary<int, string?>), Map((1, Map())))).Message[..18]);
        Assert.Equal("Argument 1.(key)", Assert.Throws<RefusedCallException>(() => To(typeof(Dictionary<int, string?>), Map(("secret", "x")))).Message[..16]);
    }

    [Fact, Parity("KP-INV-10")]
    public void What_a_class_throws_does_not_reach_the_caller()
    {
        var refusal = Assert.Throws<RefusedCallException>(() => To(typeof(Picky), Map(("name", "x"))));

        Assert.Equal((FailureCode.InvalidArgument, "Argument 1.name cannot be created"), (refusal.Code, refusal.Message));
        Assert.Equal("Argument 1 cannot be created", Assert.Throws<RefusedCallException>(() => To(typeof(Moody), Map())).Message);
        Assert.Equal("secret x", refusal.InnerException!.Message);
    }

    [Fact, Parity("KP-INV-10")]
    public void An_object_that_has_its_type_already_stays_the_same()
    {
        var dog = new Dog();
        var items = new List<object?> { dog, Map() };

        Assert.Same(dog, To(typeof(Pet), dog));
        Assert.Same(items, To(typeof(object), items));
    }

    /// <summary>Taking a value apart and converting it back gives an equal one: conversion is a retraction of erasure.</summary>
    [Fact, Parity("KP-INV-10")]
    public void Any_value_can_be_taken_apart_and_put_together_again()
    {
        var random = new Random(8);
        Type[] all = [typeof(Everything), typeof(Order), .. Catalogue.Contracts.SelectMany(contract => contract.Operations).SelectMany(operation => operation.Parameters).Select(shape => shape.Type).Where(type => type != typeof(Picky) && type != typeof(Moody)).Distinct()];
        for (var round = 0; round < 500; round++)
        {
            foreach (var type in all)
            {
                var shape = Catalogue.Types.Shape(type);
                var value = Values.Random(shape, random, keepsSmallTypes: true);

                var erased = Erase(shape, value, random);

                Assert.Equal(Values.Describe(value), Values.Describe(To(type, erased)));
            }
        }
    }

    /// <summary>100 levels that each hold the next one twice describe a tree of 2^100 nodes.</summary>
    [Fact, Parity("KP-INV-10", "KP-WIRE-12")]
    public void A_shared_value_is_converted_once()
    {
        var shared = Map();
        for (var level = 0; level < 100; level++)
        {
            shared = Map(("left", shared), ("right", shared));
        }

        var started = Stopwatch.StartNew();
        var tree = (Tree)To(typeof(Tree), shared)!;

        Assert.InRange(started.Elapsed.TotalSeconds, 0, 5);
        Assert.Same(tree.Left, tree.Right);
    }

    [Fact, Parity("KP-INV-10", "KP-WIRE-12")]
    public void A_value_can_contain_itself()
    {
        var node = Map();
        var list = new List<object?> { node };
        (node["left"], node["all"]) = (node, list);
        list.Add(node);

        var tree = (Tree)To(typeof(Tree), node)!;

        Assert.Same(tree, tree.Left);
        Assert.Equal([tree, tree], tree.All!);
        var trees = (List<Tree?>)To(typeof(List<Tree?>), list)!;
        Assert.Same(trees, trees[0]!.All);
    }

    /// <summary>A reference is three bytes on the wire, so what it leads to must not be copied for each.</summary>
    [Fact, Parity("KP-INV-10", "KP-WIRE-12")]
    public void Shared_bytes_and_numbers_are_converted_once()
    {
        var bytes = new List<object?> { 1, 2 };
        object large = BigInteger.One << 200;
        object small = 0.25m;

        var arrays = (List<byte[]>)To(typeof(List<byte[]>), new List<object?> { bytes, bytes })!;
        var texts = (List<string>)To(typeof(List<string>), new List<object?> { large, large })!;

        Assert.Equal(new byte[] { 1, 2 }, arrays[0]);
        Assert.Same(arrays[0], arrays[1]);
        Assert.Same(texts[0], texts[1]);
        texts = (List<string>)To(typeof(List<string>), new List<object?> { small, small })!;
        Assert.Same(texts[0], texts[1]);
    }

    /// <summary>What is not an object, but remembered like one, must not let the count step over the limit.</summary>
    [Fact, Parity("KP-INV-10", "KP-WIRE-12")]
    public void A_long_number_does_not_lift_the_limit_on_objects()
    {
        // The list and two maps make three
        var maps = new List<object?> { Map(), Map((new string('0', 40), "x")), Map(), Map() };

        Assert.Throws<RefusedCallException>(() => new UntypedValues(Zone, "yyyy", maxObjects: 3).Convert(maps, Catalogue.Types.Shape(typeof(List<Dictionary<decimal, string?>>)), "Argument 1"));
    }

    /// <summary>The name of a field is in the request once, however many objects have it.</summary>
    [Fact, Parity("KP-INV-10", "KP-WIRE-12")]
    public void A_long_number_is_parsed_once()
    {
        var name = $"1{new string('0', 100)}E-100";
        var maps = Enumerable.Range(0, 200_000).Select(_ => (object?)Map((name, null))).ToList();

        var started = Stopwatch.StartNew();
        var numbers = (List<Dictionary<decimal, string?>>)To(typeof(List<Dictionary<decimal, string?>>), maps)!;

        Assert.InRange(started.Elapsed.TotalSeconds, 0, 1);
        Assert.Equal(1m, numbers[^1].Keys.Single());
    }

    /// <summary>An untyped value can be an object of any registered class, and its code must not run for a type that it is not.</summary>
    [Fact, Parity("KP-INV-10", "KP-WIRE-12")]
    public void Only_an_enum_is_compared_with_the_members_of_one() =>
        Assert.Equal("Argument 1 is an object, which does not fit a.Many", Assert.Throws<RefusedCallException>(() => To(typeof(Many), new Hostile())).Message);

    private sealed class Hostile
    {
        public override int GetHashCode() => throw new InvalidOperationException();

        public override bool Equals(object? obj) => throw new InvalidOperationException();
    }

    [Fact, Parity("KP-INV-10")]
    public void One_value_can_become_several_types()
    {
        var values = new UntypedValues(Zone, "yyyy");
        var sent = new List<object?> { 1, "2" };

        Assert.Equal(["1", "2"], (List<string>)values.Convert(sent, Catalogue.Types.Shape(typeof(List<string>)), "Argument 1")!);
        Assert.Equal([1, 2], ((HashSet<int>)values.Convert(sent, Catalogue.Types.Shape(typeof(HashSet<int>)), "Argument 2")!).Order());
    }

    [Fact, Parity("KP-INV-10", "KP-WIRE-12")]
    public void A_call_can_create_only_so_many_objects()
    {
        object? Convert(int items) => new UntypedValues(Zone, "yyyy", maxObjects: 10).Convert(Enumerable.Range(0, items).Select(_ => (object?)Map()).ToList(), Catalogue.Types.Shape(typeof(List<Tree?>)), "Argument 1");

        Assert.Equal(9, ((List<Tree?>)Convert(9)!).Count);
        Assert.Equal("The arguments hold more than 10 objects", Assert.Throws<RefusedCallException>(() => Convert(10)).Message);
    }

    /// <summary>On the wire, a reference to a value elsewhere leads deeper without any nesting, so the reader does not see this.</summary>
    [Fact, Parity("KP-INV-10", "KP-WIRE-12")]
    public void A_path_that_is_too_deep_is_refused()
    {
        Assert.NotNull(To(typeof(Tree), Chain(127)));
        Assert.Equal("The arguments nest more than 128 deep", Assert.Throws<RefusedCallException>(() => To(typeof(Tree), Chain(128))).Message);
        Assert.Throws<RefusedCallException>(() => To(typeof(Tree), Chain(1_000_000)));
    }

    private static Dictionary<object, object?> Chain(int length)
    {
        var chain = Map();
        for (; length > 0; length--)
        {
            chain = Map(("left", chain));
        }

        return chain;
    }

    private static object? To(Type target, object? value) => new UntypedValues(Zone, "yyyy-MM-dd HH:mm:ss").Convert(value, Catalogue.Types.Shape(target), "Argument 1");

    private static Dictionary<object, object?> Map(params (object Key, object? Value)[] entries) => entries.ToDictionary(entry => entry.Key, entry => entry.Value);

    /// <summary>The value as a caller without classes would send it.</summary>
    private static object? Erase(TypeShape shape, object? value, Random random)
    {
        switch (shape.Kind)
        {
            case TypeKind.Any or TypeKind.LocalDateTime:
                return value;
            case var _ when value is null:
                return null;
            case TypeKind.Bean:
                var fields = Map();
                foreach (var member in shape.Members)
                {
                    // Null does not undo a default, so such a value has no erased form
                    if (member.GetValue(value) is null)
                    {
                        member.SetValue(value, member.GetValue(shape.Create!()));
                    }

                    fields[member.JavaName] = Erase(member.Shape, member.GetValue(value), random);
                }

                return fields;
            case TypeKind.Map:
                return shape.Collection!.Items(value).ToDictionary(entry => Erase(shape.Key!, entry.Key, random)!, entry => Erase(shape.Element!, entry.Value, random));
            case TypeKind.Array or TypeKind.List or TypeKind.Set:
                return shape.Collection!.Items(value).Select(entry => Erase(shape.Element!, entry.Value, random)).ToList();
            case TypeKind.Bytes when random.Next(2) == 0:
                return value;
            case TypeKind.Bytes:
                return ((byte[])value).Select(item => unchecked((sbyte)item)).Select(item => random.Next(4) switch
                {
                    0 => (object?)item,
                    1 => (int)item,
                    2 => (long)item,
                    _ => $"{item}",
                }).ToList();
            case TypeKind.Enum:
                return shape.EnumNames[value];
            case TypeKind.Char:
                return $"{value}";
            case TypeKind.Instant:
                return random.Next(2) == 0 ? value : ((DateTimeOffset)value).ToUnixTimeMilliseconds();
            // Text says as much as the value itself
            case TypeKind.Double or TypeKind.Single:
                return random.Next(2) == 0 ? value : value is double number ? JavaText.Of(number) : JavaText.Of((float)value);
            default:
                return random.Next(2) == 0 ? value : Convert.ToString(value, CultureInfo.InvariantCulture);
        }
    }
}
