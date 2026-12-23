namespace Kepler.Interop.Tests;

/// <summary>Reads <c>dotnet/oracle/expected.tsv</c>.</summary>
internal static class ExpectedResults
{
    private const string NotSupported = "-";

    /// <summary>
    /// Fails with one line for each case that is missing, unknown or different. A case that the pairing does not support is
    /// ignored, whether or not the client ran it.
    /// </summary>
    /// <param name="pairing">A column, client first, such as <c>net-java</c>.</param>
    /// <param name="serial">The Hessian version, 1 or 2.</param>
    /// <param name="lines">What the client printed. Only the CASE lines count.</param>
    public static void Match(string pairing, int serial, IEnumerable<string> lines)
    {
        var expected = Of(pairing, serial);
        var actual = Parse(lines);
        var differences = expected.Keys.Union(actual.Keys)
            .Where(name => expected.GetValueOrDefault(name) != NotSupported && expected.GetValueOrDefault(name) != actual.GetValueOrDefault(name))
            .Select(name => $"{name}: expected {expected.GetValueOrDefault(name) ?? "no such case"}, got {actual.GetValueOrDefault(name) ?? "nothing"}")
            .ToList();
        Assert.True(differences.Count == 0, $"{pairing}, Hessian {serial}:\n{string.Join('\n', differences)}");
    }

    private static Dictionary<string, string> Of(string pairing, int serial)
    {
        var rows = File.ReadAllLines(Repository.PathOf("dotnet", "oracle", "expected.tsv"))
            .Where(line => !line.StartsWith('#')).Select(line => line.Split('\t')).ToList();
        var column = Array.IndexOf(rows[0], pairing);
        Assert.True(column > 1, $"expected.tsv has no column {pairing}");
        return rows.Skip(1)
            .Where(row => row[1] == "*" || row[1] == $"{serial}")
            .ToDictionary(row => row[0], row => row[column]);
    }

    private static Dictionary<string, string> Parse(IEnumerable<string> lines) =>
        lines.Where(line => line.StartsWith("CASE ", StringComparison.Ordinal)).Select(line => line["CASE ".Length..].Split('\t'))
            .ToDictionary(cells => cells[0], cells => cells[1]);
}
