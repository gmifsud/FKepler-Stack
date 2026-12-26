using Kepler.Contracts;

namespace Kepler.Core.Tests;

public class ServiceCatalogueTests
{
    [Fact, Parity("KP-INV-02")]
    public void Services_match_on_name_version_and_catalogue()
    {
        var catalogue = new ServiceCatalogue([typeof(IOracleService)]);

        Assert.NotNull(catalogue.Find(new ServiceKey("oracle.OracleService", " 1.2.3 ", "cat")));
        Assert.Null(catalogue.Find(new ServiceKey("oracle.OracleService", "1.2.3")));
        Assert.Null(catalogue.Find(new ServiceKey("oracle.OracleService", "1.2.4", "cat")));
        Assert.Null(catalogue.Find(new ServiceKey("oracle.oracleservice", "1.2.3", "cat")));
    }

    [Fact]
    public void Operations_get_their_Java_names_and_types()
    {
        var operations = new ServiceCatalogue([typeof(IOracleService)]).Contracts.Single().Operations.Select(operation => operation.ToString()).ToList();

        // The cancellation token does not travel
        Assert.Contains("oracle.OracleService/1.2.3(cat).text(java.lang.String)", operations);
        Assert.Contains("oracle.OracleService/1.2.3(cat).pByte(byte)", operations);
        Assert.Contains("oracle.OracleService/1.2.3(cat).bByte(java.lang.Byte)", operations);
        Assert.Contains("oracle.OracleService/1.2.3(cat).array([Ljava.lang.String;)", operations);
        Assert.Contains("oracle.OracleService/1.2.3(cat).set(java.util.Set)", operations);
        Assert.Contains("oracle.OracleService/1.2.3(cat).over(java.lang.Integer)", operations);
    }

    [Fact]
    public void An_operation_knows_its_result_and_faults()
    {
        var operation = new ServiceCatalogue([typeof(IOracleService)]).Contracts.Single().Operations.Single(each => each.Name == "declared");

        Assert.Equal(typeof(string), operation.Result?.Type);
        Assert.Equal(["oracle.OrderException"], operation.Faults.Select(fault => fault.JavaName));
    }

    [Theory]
    [InlineData(typeof(IUnnamed), "has no [KeplerService")]
    [InlineData(typeof(ITooMany), "has 16 parameters. The request format allows 15")]
    [InlineData(typeof(ISynchronous), "must return Task or Task<T>")]
    [InlineData(typeof(IGeneric), "is generic")]
    [InlineData(typeof(IUnsigned), "has no Java equivalent")]
    [InlineData(typeof(IUnnamedBean), "has no Java equivalent")]
    [InlineData(typeof(IBytes), "Use byte[]")]
    [InlineData(typeof(IOverloads), "more than one operation run(java.lang.Integer)")]
    [InlineData(typeof(ISameNames), "has two parameters with the same Java name")]
    [InlineData(typeof(IWrongFault), "is not an exception")]
    [InlineData(typeof(IOneWayResult), "is one-way, so it can have neither a result nor a fault")]
    [InlineData(typeof(IOneWayFault), "is one-way, so it can have neither a result nor a fault")]
    [Parity("KP-WIRE-11", "KP-WIRE-12")]
    public void A_contract_that_Java_cannot_express_is_refused(Type contract, string problem) =>
        Assert.Contains(problem, Assert.Throws<ContractException>(() => new ServiceCatalogue([contract])).Message, StringComparison.Ordinal);

    [Fact]
    public void All_problems_are_reported_together() =>
        Assert.Equal(3, Assert.Throws<ContractException>(() => new ServiceCatalogue([typeof(IUnnamed), typeof(ISynchronous), typeof(ITooMany)])).Problems.Count);

    [Fact]
    public void Two_types_cannot_share_a_Java_name() =>
        Assert.Contains("have the same Java name oracle.Order", Assert.Throws<ContractException>(() => new ServiceCatalogue([typeof(IOracleService)], [typeof(OtherOrder)])).Message, StringComparison.Ordinal);

    /// <summary>Such a value would get lost in both directions, and nobody would notice.</summary>
    [Fact, Parity("KP-WIRE-11")]
    public void A_property_that_cannot_be_set_is_refused_unless_it_is_left_out()
    {
        var problems = Assert.Throws<ContractException>(() => new ServiceCatalogue([], [typeof(Incomplete)])).Problems;

        Assert.Equal(["Count is a field", "Lines needs a public getter and setter"], problems.Select(Short));
        Assert.Equal(["name"], new ServiceCatalogue([], [typeof(Complete)]).Types.Shape(typeof(Complete)).MemberNames);
    }

    /// <summary>Java has no field for them, and the application cannot mark them.</summary>
    [Fact]
    public void A_fault_can_derive_from_any_exception_of_dotnet() =>
        Assert.Equal(["left"], new ServiceCatalogue([], [typeof(Refused)]).Types.Shape(typeof(Refused)).MemberNames);

    [KeplerType("t.Refused")]
    private sealed class Refused(string? message) : ArgumentException(message)
    {
        public int Left { get; set; }
    }

    private static string Short(string problem) => problem.Split("+Incomplete.")[1].Split(". ")[0];

    [KeplerType("t.Incomplete")]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1051", Justification = "This is what the test is about")]
    private sealed class Incomplete
    {
        public int Count = 1;

        public List<string> Lines { get; } = [];
    }

    [KeplerType("t.Complete")]
    private sealed class Complete
    {
        public string? Name { get; set; }

        [KeplerIgnore]
        public int Length => Name?.Length ?? 0;
    }

    private interface IUnnamed;

    [KeplerService("t.TooMany")]
    private interface ITooMany
    {
        Task RunAsync(int a, int b, int c, int d, int e, int f, int g, int h, int i, int j, int k, int l, int m, int n, int o, int p);
    }

    [KeplerService("t.Synchronous")]
    private interface ISynchronous
    {
        string Run();
    }

    [KeplerService("t.Generic")]
    private interface IGeneric
    {
        Task RunAsync<T>();
    }

    [KeplerService("t.Unsigned")]
    private interface IUnsigned
    {
        Task RunAsync(uint value);
    }

    [KeplerService("t.UnnamedBean")]
    private interface IUnnamedBean
    {
        Task RunAsync(List<UnnamedBean> value);
    }

    [KeplerService("t.Bytes")]
    private interface IBytes
    {
        Task RunAsync(sbyte[] value);
    }

    [KeplerService("t.Overloads")]
    private interface IOverloads
    {
        Task RunAsync(int value);

        Task RunAsync(int? value);
    }

    [KeplerService("t.SameNames")]
    private interface ISameNames
    {
        Task RunAsync(int value, [KeplerName("value")] int other);
    }

    [KeplerService("t.WrongFault")]
    private interface IWrongFault
    {
        [KeplerFault(typeof(string))]
        Task RunAsync();
    }

    [KeplerService("t.OneWayResult")]
    private interface IOneWayResult
    {
        [KeplerOneWay]
        Task<int> RunAsync();
    }

    [KeplerService("t.OneWayFault")]
    private interface IOneWayFault
    {
        [KeplerOneWay, KeplerFault(typeof(OrderException))]
        Task RunAsync();
    }

    private sealed class UnnamedBean;

    [KeplerType("oracle.Order")]
    private sealed class OtherOrder;
}
