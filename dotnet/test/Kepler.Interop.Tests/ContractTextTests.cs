using Kepler.Calls;
using Kepler.ContractCheck;
using Kepler.Contracts;

namespace Kepler.Interop.Tests;

/// <summary>What ContractText.java finds in compiled Java classes.</summary>
public sealed class ContractTextTests(Oracle oracle)
{
    /// <summary>On every JDK the same. If this fails after a change to the oracle, write the file anew with <c>oracle.sh run contract</c>.</summary>
    [Fact]
    public async Task The_text_of_the_oracle_is_up_to_date() =>
        Assert.Equal(
            await File.ReadAllTextAsync(Repository.PathOf("dotnet", "oracle", "oracle.contract"), TestContext.Current.CancellationToken),
            await TextAsync("oracle.OracleService", "oracle.Everything"));

    /// <summary>Generics, inherited operations and fields, and classes that only a provider knows. Its static initialisers throw.</summary>
    [Fact]
    public async Task It_finds_all_that_can_be_sent_and_runs_none_of_it() =>
        Assert.Equal("""
            # Written by ContractText.java
            service oracle.Shop 1.0.0
              find(map<java.lang.String, java.lang.Number>, list:java.util.Collection<?>): list<?> throws java.io.IOException, oracle.Shop$NotFound
              later(): list<oracle.Shop$Customer>
              page(list:oracle.Shop$Labels<?>, list<oracle.Shop$Customer>[]): oracle.Shop$Page
              ping(): void
              size(): int
            class oracle.Shop$Customer
            abstract oracle.Shop$Entity
              id: long
              name: java.lang.String
            class oracle.Shop$Gift
              text: char[]
            class oracle.Shop$Gone extends oracle.Shop$NotFound
              SQLState: java.lang.String
              key: java.lang.String
              next: java.sql.SQLException
              vendorCode: int
            interface oracle.Shop$Item
            enum oracle.Shop$Kind extends oracle.Shop$Item
              LARGE
              SMALL
            class oracle.Shop$NotFound extends java.lang.Exception, java.lang.Throwable, java.sql.SQLException
              SQLState: java.lang.String
              key: java.lang.String
              next: java.sql.SQLException
              vendorCode: int
            class oracle.Shop$Order extends oracle.Shop$Entity
              id: long
              kind: oracle.Shop$Kind
              name: java.lang.Integer
              name: java.lang.String
            class oracle.Shop$Page
              first: ?
              item: oracle.Shop$Item
              items: list<?>
            class oracle.Shop$Special extends oracle.Shop$Order
              gift: oracle.Shop$Gift
              id: long
              kind: oracle.Shop$Kind
              name: java.lang.Integer
              name: java.lang.String
            class oracle.Shop$Ticket extends oracle.Shop$Item
              seat: int

            """, await TextAsync("oracle.Shop"));

    /// <summary>As the guide says: from the source file, with a jar file, and with only the annotations of Kepler. Before JDK 11, the source must be compiled.</summary>
    [Fact]
    public async Task It_reads_a_jar_file_and_names_what_it_had_to_skip()
    {
        const string Commands = """
            set -e
            cd "$1"
            mkdir -p kepler/com/kepler
            cp -r "$2/kepler/com/kepler/annotation" kepler/com/kepler/
            "$JAVA_HOME/bin/jar" cf contract.jar -C "$2/classes" oracle
            tool="$3"
            if [ -e "$JAVA_HOME/jre/lib/rt.jar" ]; then
              "$JAVA_HOME/bin/javac" -d kepler "$3"
              tool=ContractText
            fi
            "$JAVA_HOME/bin/java" -cp contract.jar:kepler "$tool" shop.contract oracle.Shop 2>&1
            "$JAVA_HOME/bin/java" -cp contract.jar:kepler "$tool" part.contract oracle.ShopPart 2>&1
            "$JAVA_HOME/bin/java" -cp contract.jar:kepler "$tool" rest.contract oracle.ShopRest 2>&1 && exit 1 || true
            """;
        var directory = Directory.CreateTempSubdirectory("kepler-contract");
        try
        {
            await using var commands = OracleProcess.Start("-c", [Commands, "sh", directory.FullName, Repository.PathOf("dotnet", "oracle", "target"), Repository.PathOf("dotnet", "src", "Kepler.ContractCheck", "ContractText.java")]);
            var lines = await commands.CompletedAsync(TimeSpan.FromSeconds(60));

            Assert.Equal(await TextAsync("oracle.Shop"), await File.ReadAllTextAsync(Path.Combine(directory.FullName, "shop.contract"), TestContext.Current.CancellationToken));
            // The one needs a class for its code, the other for the type of a field
            Assert.Contains(lines, line => line.StartsWith("Skipped oracle.Codec$1: java.lang.NoClassDefFoundError", StringComparison.Ordinal));
            Assert.Contains(lines, line => line.Contains("Cannot read oracle.ShopRest, because", StringComparison.Ordinal));
            Assert.Contains(lines, line => line.StartsWith("Skipped oracle.ShopRest: java.lang.TypeNotPresentException", StringComparison.Ordinal));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [KeplerService("oracle.OracleService", Version = "1.2.3", Catalog = "cat")]
    internal interface ILoose
    {
        Task<IReadOnlyList<string>> ListAsync(IEnumerable<string> value);
    }

    /// <summary>Java looks for a method that takes a Collection, and has one that takes a List.</summary>
    [Fact]
    public async Task An_argument_that_the_check_refuses_does_not_reach_a_Java_method()
    {
        var java = JavaContract.Parse(await TextAsync("oracle.OracleService"));
        Assert.Contains("Java has only list(list<java.lang.String>)", Assert.Single(java.Compare(new ServiceCatalogue([typeof(ILoose)]))).Problem, StringComparison.Ordinal);

        var root = $"/loose{Guid.NewGuid():N}";
        await using var provider = await oracle.ProviderAsync(root);
        await using var node = await Node.StartAsync(oracle, root, kepler => kepler.AddClient<ILoose>());

        Assert.Equal("java.lang.NoSuchMethodException", (await Assert.ThrowsAsync<KeplerException>(() => node.Get<ILoose>().ListAsync(["a"]))).RemoteType);
    }

    [Fact]
    public async Task An_interface_that_is_no_service_is_refused() =>
        Assert.Contains("has no @Service", (await Assert.ThrowsAsync<InvalidOperationException>(() => TextAsync("oracle.ShopSearch"))).Message, StringComparison.Ordinal);

    private async Task<string> TextAsync(params string[] classes)
    {
        Assert.NotNull(oracle);
        var file = Path.GetTempFileName();
        try
        {
            await Oracle.ContractAsync(file, classes);
            return await File.ReadAllTextAsync(file, TestContext.Current.CancellationToken);
        }
        finally
        {
            File.Delete(file);
        }
    }
}
