using Kepler.ContractCheck;
using Kepler.Contracts;

namespace Kepler.Core.Tests;

public class JavaContractTests
{
    private const string Find = "shop.Orders.find(java.lang.String, int, list<long>)";

    private const string Java = """
        # Written by ContractText.java
        service shop.Orders 1.0.0 blue
          cancel(long): void
          find(java.lang.String, java.lang.Integer, list:java.util.Collection<java.lang.Long>): list:java.util.ArrayList<shop.Order> throws java.io.IOException, shop.NotFound
          unused(java.lang.Thread): shop.Unknown
        abstract shop.Base
          id: long
        class shop.Order extends shop.Base, shop.Item
          extras: map<java.lang.String, ?>
          id: long
          raw: byte[]
          state: shop.State
          when: java.sql.Timestamp
        interface shop.Item
        class shop.NotFound extends java.lang.Exception, java.lang.Throwable
        enum shop.State
          NEW
          PAID
        class shop.Unknown
        """;

    [KeplerService("shop.Orders", Version = "1.0.0", Catalog = "blue")]
    internal interface IOrders
    {
        Task CancelAsync(long id);

        [KeplerFault(typeof(NotFoundException))]
        Task<IReadOnlyList<Order>> FindAsync(string text, int limit, List<long> ids);
    }

    [KeplerType("shop.Order")]
    internal sealed class Order
    {
        public long? Id { get; set; }

        public byte[]? Raw { get; set; }

        public State? State { get; set; }

        public DateTimeOffset? When { get; set; }

        public Dictionary<string, int>? Extras { get; set; }
    }

    [KeplerType("shop.NotFound")]
    internal sealed class NotFoundException(string? message) : Exception(message);

    [KeplerType("shop.State")]
    internal enum State
    {
        [KeplerName("NEW")]
        New,

        [KeplerName("PAID")]
        Paid,
    }

    [Fact]
    public void A_contract_that_covers_what_it_uses_has_no_difference() => Assert.Empty(Differences(Java));

    /// <summary>The items arrive in a list all the same.</summary>
    [Theory]
    [InlineData("set<shop.Order>")]
    [InlineData("shop.Order[]")]
    public void A_list_can_take_another_kind_of_collection(string result) =>
        Assert.Empty(Differences(Java.Replace("): list:java.util.ArrayList<shop.Order>", $"): {result}", StringComparison.Ordinal)));

    /// <summary>The exit test of slice P1. ContractTextTests makes sure that this is the text of the real classes.</summary>
    [Fact]
    public void The_contract_of_the_oracle_has_no_difference()
    {
        var java = JavaContract.Parse(File.ReadAllText(Repository.PathOf("dotnet", "oracle", "oracle.contract")));

        Assert.Empty(java.Compare(new ServiceCatalogue([typeof(IOracleService)], [typeof(Everything)]), new Dictionary<string, string>
        {
            ["oracle.OracleService.pChar(char): No char reaches a Java provider as an argument"] = "Only .NET providers can take it",
            ["oracle.OracleService.bChar(java.lang.Character): No char reaches a Java provider as an argument"] = "Only .NET providers can take it",
        }));
    }

    /// <summary>Each line changes the Java side, and names the place that must be reported, and a part of the problem.</summary>
    [Theory]
    [InlineData("  id: long\n  raw", "  id: long\n  rate: int\n  raw", "shop.Order.rate", "only in Java, int")]
    [InlineData("  raw: byte[]\n", "", "shop.Order.raw", "only in .NET, Raw")]
    [InlineData("raw: byte[]", "raw: byte[][]", "shop.Order.raw", "byte[] in .NET, and byte[][] in Java")]
    [InlineData("  id: long\n  raw", "  id: int\n  raw", "shop.Order.id", "java.lang.Long in .NET, and int in Java")]
    [InlineData("map<java.lang.String, ?>", "map<java.lang.String, java.lang.Long>", "shop.Order.extras", "map<java.lang.String, int> in .NET, and map<java.lang.String, java.lang.Long> in Java")]
    [InlineData("  PAID\n", "  PAID\n  SENT\n", "shop.State.SENT", "only in Java")]
    [InlineData("  PAID\n", "", "shop.State.PAID", "only in .NET")]
    [InlineData("enum shop.State\n  NEW\n  PAID", "class shop.State\n  code: int", "shop.State", "an enum only in .NET")]
    [InlineData("class shop.NotFound extends java.lang.Exception, java.lang.Throwable", "enum shop.NotFound", "shop.NotFound", "an enum only in Java")]
    [InlineData("  id: long\n  raw", "  id: long\n  id: java.lang.String\n  raw", "shop.Order.id", "twice")]
    [InlineData("class shop.Unknown", "class shop.Unknown extends shop.Order", "shop.Unknown", "arrives as shop.Order")]
    [InlineData("class shop.Unknown", "abstract shop.Middle extends shop.Order\nclass shop.Unknown extends shop.Other, shop.Middle", "shop.Unknown", "arrives as shop.Order")]
    [InlineData("class shop.Unknown", "class shop.Unknown extends shop.NotFound", Find, "can also throw shop.Unknown")]
    [InlineData("  cancel(long): void\n", "", "shop.Orders.cancel(long)", "no such operation")]
    [InlineData("cancel(long)", "cancel(long, int)", "shop.Orders.cancel(long)", "only cancel(long, int)")]
    [InlineData("cancel(long)", "cancel(java.lang.String)", "shop.Orders.cancel(long)", "only cancel(java.lang.String)")]
    [InlineData("list:java.util.Collection<java.lang.Long>", "list:java.util.ArrayList<java.lang.Long>", Find, "Java has only find")]
    [InlineData("list:java.util.Collection<java.lang.Long>", "set<java.lang.Long>", Find, "Java has only find")]
    [InlineData("find(java.lang.String,", "find(char[],", Find, "Java has only find")]
    [InlineData("cancel(long): void", "cancel(long): boolean", "shop.Orders.cancel(long)", "returns void in .NET, and boolean in Java")]
    [InlineData("): list:java.util.ArrayList<shop.Order>", "): void", Find, "and void in Java")]
    [InlineData("): list:java.util.ArrayList<shop.Order>", "): set<shop.Item>", Find, "and set<shop.Item> in Java")]
    [InlineData("shop.NotFound\n  unused", "shop.NotFound, shop.TooMany\n  unused", Find, "also throws shop.TooMany")]
    [InlineData("1.0.0 blue", "1.0.1 blue", "shop.Orders", "1.0.1")]
    [InlineData("1.0.0 blue", "1.0.0", "shop.Orders", "in Java")]
    [InlineData("service shop.Orders", "service shop.Others", "shop.Orders", "does not have this service")]
    public void A_difference_is_reported_once_at_its_place(string text, string replacement, string place, string problem)
    {
        Assert.Contains(text, Java, StringComparison.Ordinal);

        var difference = Assert.Single(Differences(Java.Replace(text, replacement, StringComparison.Ordinal)));

        Assert.Equal(place, difference.Place);
        Assert.Contains(problem, difference.Problem, StringComparison.Ordinal);
    }

    /// <summary>The operation then has another result, and the class of the .NET contract is not in the text.</summary>
    [Fact]
    public void A_wrong_class_name_is_reported_where_it_is_used_and_where_it_is_written() =>
        Assert.Equal(["shop.Order", Find],
            Differences(Java.Replace("shop.Order ", "shop.Sale ", StringComparison.Ordinal).Replace("<shop.Order>", "<shop.Sale>", StringComparison.Ordinal)).Select(difference => difference.Place));

    /// <summary>A Java provider sends any other as a <c>KeplerRemoteException</c>, unchecked ones as well.</summary>
    [Theory]
    [InlineData("java.io.IOException", false)]
    [InlineData("shop.Unknown", false)]
    [InlineData("java.lang.Exception", true)]
    public void An_exception_arrives_only_if_Java_declares_it_or_a_base_of_it(string declared, bool arrives)
    {
        var differences = Differences(Java.Replace("java.io.IOException, shop.NotFound", declared, StringComparison.Ordinal));

        Assert.Equal(!arrives, differences.Any(difference => difference is { Place: Find } && difference.Problem.Contains("never arrives as itself", StringComparison.Ordinal)));
    }

    /// <summary>What one contract gets right, and another wrong.</summary>
    [Theory]
    [InlineData(typeof(IArguments), new string[0])]
    [InlineData(typeof(IWrongArguments), new[] { "dates", "letter", "loose", "numbers", "open", "things", "when" })]
    public void An_argument_must_have_a_type_that_Java_finds_the_method_by(Type contract, string[] wrong)
    {
        const string Text = """
            service shop.Arguments 1.0.0
              dates(java.sql.Timestamp[]): void
              item(shop.Item): void
              jdk(): void
              letter(char): void
              loose(list<java.lang.Long>): void
              numbers(java.lang.Integer[]): void
              open(java.lang.Object): java.lang.Object
              things(shop.Item[]): void
              when(java.sql.Timestamp): void
            interface shop.Item
            class shop.Book extends shop.Item
            """;

        var differences = JavaContract.Parse(Text).Compare(new ServiceCatalogue([contract], [typeof(Book)]));

        Assert.Equal(wrong, differences.Select(difference => difference.Place.Split('.', '(')[2]));
    }

    /// <summary>
    /// The order of Java's MethodUtils: the same type, its primitive, a base, Object. The nearest overload has the result that .NET
    /// expects, and the others do not.
    /// </summary>
    [Theory]
    [InlineData("a(java.lang.Object): int", "a(shop.Book): shop.Book", "b(java.lang.Integer): int", "b(int): void", "c(shop.Book[]): shop.Book")]
    [InlineData("a(java.lang.Object): int", "a(shop.Item): shop.Book", "b(int): int", "b(java.lang.Object): void", "c(shop.Book[]): shop.Book")]
    [InlineData("a(shop.Item): int", "a(shop.Book): shop.Book", "b(java.lang.String): void", "b(int): int", "c(shop.Book[]): shop.Book")]
    [InlineData("a(shop.Book): shop.Book", "b(int): int", "c(java.lang.Object): shop.Book", "c(java.lang.Object[]): int")]
    [InlineData("a(shop.Book): shop.Book", "b(int): int", "c(shop.Book[]): shop.Book", "c(shop.Item[]): int")]
    public void The_overload_that_Java_calls_is_compared(params string[] operations) =>
        Assert.Empty(Overloads(operations));

    [Theory]
    [InlineData("a(java.lang.Object): shop.Book", "a(shop.Book): int", "returns shop.Book in .NET, and int in Java")]
    [InlineData("a(shop.Item): shop.Book", "a(shop.Thing): shop.Book", "Java has a(shop.Item) and a(shop.Thing). It is not certain")]
    public void An_overload_that_only_looks_right_does_not_hide_the_one_that_Java_calls(string first, string second, string problem) =>
        Assert.Contains(problem, Assert.Single(Overloads(first, second, "b(int): int", "c(shop.Book[]): shop.Book")).Problem, StringComparison.Ordinal);

    private static IReadOnlyList<ContractDifference> Overloads(params string[] operations) =>
        JavaContract.Parse($"service shop.Overloads 1.0.0\n  {string.Join("\n  ", operations)}\nclass shop.Book extends shop.Item, shop.Thing").Compare(new ServiceCatalogue([typeof(IOverloads)]));

    [KeplerService("shop.Overloads", Version = "1.0.0")]
    internal interface IOverloads
    {
        [KeplerName("a")]
        Task<Book> AAsync(Book value);

        [KeplerName("b")]
        Task<int> BAsync(int value);

        [KeplerName("c")]
        Task<Book> CAsync(Book[] value);
    }

    /// <summary>It fails the call as soon as a provider sends one, and nothing in the .NET contract shows it.</summary>
    [Fact]
    public void A_class_that_can_be_where_NET_has_an_object_must_be_registered()
    {
        const string Text = """
            service shop.Boxes 1.0.0
              all(): list<shop.Lid>
              pay(): shop.Payment
            class shop.Box
              item: shop.Item
              items: map<java.lang.String, shop.Kind[]>
            interface shop.Item
            class shop.Book extends shop.Item
            class shop.Ticket extends shop.Item
            enum shop.Code extends shop.Item
              B
            enum shop.Kind
              A
            class shop.Lid
            interface shop.Payment
            class shop.Cash extends shop.Payment
            """;
        Assert.Equal(["shop.Cash", "shop.Code", "shop.Kind", "shop.Lid", "shop.Ticket"], JavaContract.Parse(Text).Compare(new ServiceCatalogue([typeof(IBoxes)], [typeof(Box), typeof(Book)])).Select(difference => difference.Place));
    }

    [KeplerService("shop.Boxes", Version = "1.0.0")]
    internal interface IBoxes
    {
        Task<List<object>> AllAsync();

        /// <summary>The only way to take any payment, because an interface cannot be registered.</summary>
        Task<object?> PayAsync();
    }

    [KeplerType("shop.Box")]
    internal sealed class Box
    {
        public object? Item { get; set; }

        public Dictionary<string, object?>? Items { get; set; }
    }

    /// <summary>What Java sends then has nowhere to go, and the caller does not wait for it.</summary>
    [Fact]
    public void A_one_way_operation_is_compared_without_its_result() =>
        Assert.Empty(JavaContract.Parse("service shop.Notes 1.0.0\n  note(int): shop.Receipt throws shop.Full").Compare(new ServiceCatalogue([typeof(INotes)])));

    [KeplerService("shop.Notes", Version = "1.0.0")]
    internal interface INotes
    {
        [KeplerOneWay]
        Task NoteAsync(int value);
    }

    [Fact]
    public void A_service_without_a_version_has_an_empty_one() =>
        Assert.Contains("in Java", Assert.Single(JavaContract.Parse("service shop.Notes\n  note(int): void").Compare(new ServiceCatalogue([typeof(INotes)]))).Problem, StringComparison.Ordinal);

    [KeplerType("shop.Book")]
    internal sealed class Book;

    [KeplerType("java.lang.IllegalStateException")]
    internal sealed class IllegalStateException(string? message) : Exception(message);

    [KeplerService("shop.Arguments", Version = "1.0.0")]
    internal interface IArguments
    {
        Task ItemAsync(Book value);

        /// <summary>Java sends its own exceptions even if nothing declares them.</summary>
        [KeplerFault(typeof(IllegalStateException))]
        Task JdkAsync();

        Task LooseAsync(IReadOnlyList<long> value);

        Task NumbersAsync(int?[] value);

        Task<object?> OpenAsync(Book value);

        Task ThingsAsync(Book[] value);
    }

    [KeplerService("shop.Arguments", Version = "1.0.0")]
    internal interface IWrongArguments
    {
        Task DatesAsync(DateTimeOffset[] value);

        Task LetterAsync(char value);

        Task LooseAsync(IEnumerable<long> value);

        Task NumbersAsync(int[] value);

        Task OpenAsync(Book value);

        Task ThingsAsync(object[] value);

        Task WhenAsync(DateTimeOffset value);
    }

    /// <summary>Java then sends one where .NET cannot hold it.</summary>
    [Fact]
    public void A_registered_subclass_must_derive_in_both()
    {
        var java = JavaContract.Parse("class shop.Order\nclass shop.Book extends shop.Order");

        Assert.Contains("derives from shop.Order only in Java", Assert.Single(java.Compare(new ServiceCatalogue([], [typeof(Book), typeof(EmptyOrder)]))).Problem, StringComparison.Ordinal);
    }

    [KeplerType("shop.Order")]
    internal sealed class EmptyOrder;

    [Fact]
    public void An_accepted_difference_is_not_reported_until_it_is_gone()
    {
        var changed = Java.Replace("  raw: byte[]\n", "", StringComparison.Ordinal);
        var accepted = new Dictionary<string, string> { [$"{Assert.Single(Differences(changed))}"] = "Providers get it with their next release" };

        Assert.Empty(Differences(changed, accepted));
        Assert.Contains("no such difference", Assert.Single(Differences(Java, accepted)).Problem, StringComparison.Ordinal);
        // The reason was for something else
        Assert.Equal(2, Differences(Java.Replace("raw: byte[]", "raw: int", StringComparison.Ordinal), accepted).Count);
    }

    [Fact]
    public void A_checkout_may_change_the_ends_of_the_lines() => Assert.Empty(Differences(Java.Replace("\n", "\r\n", StringComparison.Ordinal)));

    [Fact]
    public void Classes_that_extend_each_other_end() =>
        Assert.Empty(JavaContract.Parse("class a.B extends a.C\nclass a.C extends a.B").Compare(new ServiceCatalogue([])));

    [Theory]
    [InlineData("")]
    [InlineData("# Written by ContractText.java")]
    [InlineData("  id: long")]
    [InlineData("something else")]
    [InlineData("class a.B\n  id")]
    [InlineData("class a.B\n  id: list<int")]
    [InlineData("class a.B\n  id: ")]
    [InlineData("service a.B 1.0.0\n  find")]
    [InlineData("class a.B\n  id: list")]
    [InlineData("class a.B\n  id: map<int>")]
    [InlineData("class a.B\nclass a.B")]
    [InlineData("enum a.B\n  C\n  C")]
    [InlineData("service a.B 1.0.0\nservice a.B 1.0.0")]
    public void Another_text_is_refused(string text) => Assert.Throws<FormatException>(() => JavaContract.Parse(text));

    /// <summary>An exhausted stack would end the whole test run.</summary>
    [Theory]
    [InlineData("a<")]
    [InlineData("[]")]
    public void A_type_without_an_end_is_refused(string part) =>
        Assert.Throws<FormatException>(() => JavaContract.Parse($"class a.B\n  id: a{string.Concat(Enumerable.Repeat(part, 100_000))}"));

    private static IReadOnlyList<ContractDifference> Differences(string java, Dictionary<string, string>? accepted = null) =>
        JavaContract.Parse(java).Compare(new ServiceCatalogue([typeof(IOrders)]), accepted);
}
