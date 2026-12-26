using System.Buffers;
using System.Collections.Concurrent;
using Kepler.Contracts;
using Kepler.Hessian;
using Kepler.Messages;

namespace Kepler.Contract.Tests;

/// <summary>What a node says of results that do not fit its contract. The provider here is a second catalogue with the same Java names.</summary>
public class ContractDriftTests
{
    [KeplerType("test.StockException")]
    internal sealed class OwnStockException(string? message) : Exception(message)
    {
        public int Left { get; set; }
    }

    [KeplerType("test.Animal")]
    internal sealed class MisspeltAnimal
    {
        public string? Nmae { get; set; }
    }

    private readonly RecordedMismatches _heard = new();
    private readonly ConcurrentDictionary<Type, TypeCatalogue> _types = new();

    public static TheoryData<HessianVersion> Versions => [HessianVersion.Hessian1, HessianVersion.Hessian2];

    [Theory, MemberData(nameof(Versions))]
    public void A_result_that_fits_is_not_mentioned(HessianVersion version)
    {
        Read<Older, Older>(version, new Older { Known = ["a"], Loose = new Older() });

        Assert.Empty(_heard.All);
    }

    /// <summary>The silent cases of the pilot plan, a field that the contract lacks, and one that is misspelt.</summary>
    [Theory, MemberData(nameof(Versions))]
    public void Fields_that_only_one_side_has_are_reported_once(HessianVersion version)
    {
        var drift = new ContractDrift(_heard);

        for (var time = 0; time < 3; time++)
        {
            Read<Newer, Older>(version, new Newer { Known = ["a"] }, drift);
        }

        Assert.Equal(["UnknownField test.Versioned added", "UnknownField test.Versioned extra"], _heard.All.Order());
        Read<Older, Newer>(version, new Older(), drift);
        Assert.Equal(["MissingField test.Versioned added", "MissingField test.Versioned extra"], _heard.All.Skip(2).Order());
    }

    /// <summary>One report, because the fields that it adds follow from it.</summary>
    [Theory, MemberData(nameof(Versions))]
    public void A_class_that_is_not_registered_is_reported_as_one(HessianVersion version)
    {
        var read = Read<Dog, Animal>(version, new Dog { Name = "Rex", Age = 3 });

        Assert.Equal("Rex", read.Name);
        Assert.Equal(["UnknownClass test.Animal test.Dog"], _heard.All);
    }

    [Theory, MemberData(nameof(Versions))]
    public void A_class_that_is_not_registered_does_not_hide_a_misspelt_field(HessianVersion version)
    {
        Read<Dog, MisspeltAnimal>(version, new Dog { Name = "Rex" });

        Assert.Equal(["MissingField test.Animal nmae", "UnknownClass test.Animal test.Dog"], _heard.All.Order());
    }

    [Theory, MemberData(nameof(Versions))]
    public void A_registered_subclass_is_not_mentioned(HessianVersion version)
    {
        var types = new ServiceCatalogue([], [typeof(Animal), typeof(Dog)]).Types;
        var output = new ArrayBufferWriter<byte>();
        new HessianCodec(version, types).WriteResult(output, new byte[4], types.Shape(typeof(Animal)), new Dog { Name = "Rex" });

        Assert.IsType<Dog>(new HessianCodec(version, types, new ContractDrift(_heard)).ReadResult(output.WrittenMemory, types.Shape(typeof(Animal))));
        Assert.Empty(_heard.All);
    }

    /// <summary>Such as an operation that returns an Object, or a raw type.</summary>
    [Fact]
    public void A_map_in_the_place_of_a_class_has_a_name()
    {
        var own = Types(typeof(Animal));
        var output = new ArrayBufferWriter<byte>();
        new HessianCodec(HessianVersion.Hessian2, own).WriteResult(output, new byte[4], own.Untyped, new Dictionary<object, object?> { ["name"] = "Rex" });

        Assert.Equal("Rex", ((Animal)new HessianCodec(HessianVersion.Hessian2, own, new ContractDrift(_heard)).ReadResult(output.WrittenMemory, own.Shape(typeof(Animal)))!).Name);
        Assert.Equal(["UnknownClass test.Animal java.util.HashMap"], _heard.All);
    }

    /// <summary>The caller is at fault there, and callers are many. The provider's log is no place for them.</summary>
    [Theory, MemberData(nameof(Versions))]
    public void Arguments_are_not_compared(HessianVersion version)
    {
        var (peer, own) = (Types(typeof(Newer)), Types(typeof(Older)));
        var output = new ArrayBufferWriter<byte>();
        new HessianCodec(version, peer).WriteRequest(output, new RequestHead(new ServiceKey("test.Service", "1.0.0", ""), "run", new byte[4], new Dictionary<string, string?>()), [peer.Shape(typeof(Newer))], [new Newer { Known = ["a"] }]);

        var argument = Assert.Single(new HessianCodec(version, own, new ContractDrift(_heard)).ReadArguments(output.WrittenMemory, [own.Shape(typeof(Older))]));

        Assert.Equal(["a"], Assert.IsType<Older>(argument).Known);
        Assert.Empty(_heard.All);
    }

    /// <summary>A result that has arrived must not get lost because the log is full.</summary>
    [Fact]
    public void An_observer_that_fails_does_not_fail_the_call()
    {
        var drift = new ContractDrift(new BrokenObserver());

        Assert.Equal(["a"], Read<Newer, Older>(HessianVersion.Hessian2, new Newer { Known = ["a"] }, drift).Known);
        for (var number = 0; number < ContractDrift.MaxMismatches; number++)
        {
            drift.Report(MismatchKind.UnknownField, Types(typeof(Animal)).Shape(typeof(Animal)), $"field{number}");
        }
    }

    /// <summary>Java sends the fields of Throwable with every exception.</summary>
    [Theory, MemberData(nameof(Versions))]
    public void An_exception_is_compared_without_what_all_exceptions_have(HessianVersion version)
    {
        var (peer, own) = (Types(typeof(StockException)), Types(typeof(OwnStockException)));
        var output = new ArrayBufferWriter<byte>();
        var sent = new StockException("none left") { Left = 2 };
        new HessianCodec(version, peer).WriteFailure(output, new byte[4], new RemoteFailure("test.StockException", sent.Message, Fault: sent));

        var failure = new HessianCodec(version, own, new ContractDrift(_heard)).ReadFailure(output.WrittenMemory, [own.Shape(typeof(OwnStockException))]);

        Assert.Equal(2, Assert.IsType<OwnStockException>(failure.Fault).Left);
        Assert.Equal(["UnknownField test.StockException earlier"], _heard.All);
    }

    [Fact]
    public void A_value_of_every_type_fits_itself()
    {
        Read<Everything, Everything>(HessianVersion.Hessian2, new Everything { Next = new Everything(), Order = Order.Sample(), Anything = Order.Sample() });

        Assert.Empty(_heard.All);
    }

    [Fact]
    public void Names_from_a_peer_are_bounded_and_cannot_forge_a_line()
    {
        var drift = new ContractDrift(_heard);
        var type = Types(typeof(Animal)).Shape(typeof(Animal));

        drift.Report(MismatchKind.UnknownField, type, "a\nb" + new string('x', 10_000));
        Parallel.For(0, 10_000, number => drift.Report(MismatchKind.UnknownField, type, $"field{number}"));

        var first = _heard.All.First();
        Assert.StartsWith("UnknownField test.Animal a?bxxx", first, StringComparison.Ordinal);
        Assert.InRange(first.Length, 200, 300);
        Assert.Equal(ContractDrift.MaxMismatches, _heard.All.Count);
        Assert.Equal(1, _heard.TooMany);
    }

    /// <summary>The first calls of a node often arrive together.</summary>
    [Fact]
    public async Task Calls_that_find_the_same_at_once_report_it_once()
    {
        const int Callers = 4;
        // Two rarely meet at the very same moment, so they get many chances
        ContractDrift[] nodes = [.. Enumerable.Range(0, 20).Select(_ => new ContractDrift(_heard))];
        var type = Types(typeof(Animal)).Shape(typeof(Animal));
        using var start = new Barrier(Callers);

        await Task.WhenAll(Enumerable.Range(0, Callers).Select(_ => Task.Factory.StartNew(() =>
        {
            foreach (var drift in nodes)
            {
                for (var number = 0; number < ContractDrift.MaxMismatches; number++)
                {
                    start.SignalAndWait(TestContext.Current.CancellationToken);
                    drift.Report(MismatchKind.UnknownField, type, $"field{number}");
                }
            }
        }, TestContext.Current.CancellationToken, TaskCreationOptions.LongRunning, TaskScheduler.Default)));

        Assert.Equal(ContractDrift.MaxMismatches, _heard.All.Distinct().Count());
        Assert.Equal(nodes.Length * ContractDrift.MaxMismatches, _heard.All.Count);
        Assert.Equal(0, _heard.TooMany);
    }

    /// <summary>The cost of a payload that fits, or whose mismatches are known, must not depend on whether anybody hears of them.</summary>
    [Theory, MemberData(nameof(Versions))]
    public void Comparing_allocates_nothing(HessianVersion version)
    {
        var (peer, own) = (Types(typeof(Newer)), Types(typeof(Older)));
        var output = new ArrayBufferWriter<byte>();
        new HessianCodec(version, peer).WriteResult(output, new byte[4], peer.Shape(typeof(Newer)), new Newer());
        var (silent, heard) = (new HessianCodec(version, own), new HessianCodec(version, own, new ContractDrift(_heard)));

        Assert.Equal(Allocated(silent), Allocated(heard));

        long Allocated(HessianCodec codec)
        {
            var shape = own.Shape(typeof(Older));
            for (var time = 0; time < 100; time++)
            {
                codec.ReadResult(output.WrittenMemory, shape);
            }

            var before = GC.GetAllocatedBytesForCurrentThread();
            for (var time = 0; time < 100; time++)
            {
                codec.ReadResult(output.WrittenMemory, shape);
            }

            return GC.GetAllocatedBytesForCurrentThread() - before;
        }
    }

    private TOwn Read<TSent, TOwn>(HessianVersion version, TSent value, ContractDrift? drift = null)
    {
        var (peer, own) = (Types(typeof(TSent)), Types(typeof(TOwn)));
        var output = new ArrayBufferWriter<byte>();
        new HessianCodec(version, peer).WriteResult(output, new byte[4], peer.Shape(typeof(TSent)), value);
        return (TOwn)new HessianCodec(version, own, drift ?? new ContractDrift(_heard)).ReadResult(output.WrittenMemory, own.Shape(typeof(TOwn)))!;
    }

    /// <summary>One for each type, as a node has only one.</summary>
    private TypeCatalogue Types(Type type) => _types.GetOrAdd(type, only => new ServiceCatalogue([], [only]).Types);

    private sealed class BrokenObserver : IContractObserver
    {
        public void Mismatched(ContractMismatch mismatch) => throw new IOException("The disk is full");

        public void TooManyMismatches() => throw new IOException("The disk is full");
    }

    private sealed class RecordedMismatches : IContractObserver
    {
        private int _tooMany;

        public ConcurrentQueue<string> All { get; } = new();

        public int TooMany => _tooMany;

        public void Mismatched(ContractMismatch mismatch) => All.Enqueue($"{mismatch.Kind} {mismatch.Type.JavaName} {mismatch.Name}");

        public void TooManyMismatches() => Interlocked.Increment(ref _tooMany);
    }
}
