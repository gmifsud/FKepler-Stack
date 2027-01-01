using System.Text.RegularExpressions;

namespace Kepler.Core.Tests;

/// <summary>
/// Goal G2: a parity-matrix row is done when a passing test names its ID. Fails when a delivered row has no test,
/// or when a test names a row that does not exist. It reads the source line by line, so write <c>Skip</c> and
/// <c>Parity</c> on one line.
/// </summary>
public partial class ParityCoverageTests
{
    /// <summary>Add a slice here when it is delivered. They need not come in order.</summary>
    private static readonly int[] Delivered = [0, 1, 2, 3, 4, 5, 6, 7, 8, 9];

    private sealed record Row(string Id, string Disposition, int? Slice);

    [Fact]
    public void Every_delivered_row_has_a_test()
    {
        var rows = Rows(File.ReadAllText(Repository.PathOf("docs", "dotnet-port", "parity-matrix.md")));
        var named = NamedIds(Directory.GetFiles(Repository.PathOf("dotnet", "test"), "*.cs", SearchOption.AllDirectories).Select(File.ReadAllText));

        Assert.Equal(88, rows.Count);
        Assert.Empty(named.Except(rows.Select(row => row.Id)));
        Assert.Empty(Untested(rows, named, Delivered));
        // Without a slice, nobody would ever miss its test
        Assert.Empty(rows.Where(row => IsKept(row) && row.Slice is null).Select(row => row.Id));
    }

    [Fact]
    public void An_untested_row_is_reported()
    {
        const string Matrix = """
            | KP-AAA-01 | Tested | - | Yes | **Keep** | S0 |
            | KP-AAA-02 | Untested | - | Yes | **Fix:** something | S0 |
            | KP-AAA-03 | Later slice | - | Yes | **Keep** | S1 |
            | KP-AAA-04 | Not ported | - | Yes | **Drop:** reason | — |
            """;

        Assert.Equal(["KP-AAA-02"], Untested(Rows(Matrix), NamedIds(["[Fact, Parity(\"KP-AAA-01\", \"KP-AAA-03\")]"]), 0));
    }

    [Theory]
    [InlineData("// [Fact, Parity(\"KP-AAA-01\")]")]
    [InlineData("[Fact(Skip = \"later\"), Parity(\"KP-AAA-01\")]")]
    public void A_test_that_does_not_run_does_not_count(string source) => Assert.Empty(NamedIds([source]));

    private static bool IsKept(Row row) => row.Disposition is "Keep" or "Fix" or "Enhance";

    private static string[] Untested(IEnumerable<Row> rows, IReadOnlySet<string> named, params int[] slices) =>
        [.. rows.Where(row => IsKept(row) && row.Slice is { } slice && slices.Contains(slice) && !named.Contains(row.Id)).Select(row => row.Id)];

    private static List<Row> Rows(string matrix) =>
        [.. RowPattern().Matches(matrix).Select(row => new Row(
            row.Groups["id"].Value,
            row.Groups["disposition"].Value,
            row.Groups["slice"].Success ? int.Parse(row.Groups["slice"].ValueSpan) : null))];

    private static HashSet<string> NamedIds(IEnumerable<string> sources) =>
        [.. sources.SelectMany(source => source.Split('\n'))
            .Where(line => !line.TrimStart().StartsWith("//", StringComparison.Ordinal) && !line.Contains("Skip =", StringComparison.Ordinal))
            .SelectMany(line => ParityPattern().Matches(line)).SelectMany(use => IdPattern().Matches(use.Value)).Select(id => id.Value)];

    [GeneratedRegex(@"^\| (?<id>KP-[A-Z]+-\d\d) \|.*\| \*\*(?<disposition>\w+)[^|]*\| (?:S(?<slice>\d)|—) \|\r?$", RegexOptions.Multiline)]
    private static partial Regex RowPattern();

    [GeneratedRegex(@"Parity\((?:""KP-[A-Z]+-\d\d""(?:, )?)+\)")]
    private static partial Regex ParityPattern();

    [GeneratedRegex(@"KP-[A-Z]+-\d\d")]
    private static partial Regex IdPattern();
}
