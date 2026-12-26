using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Kepler.Hosting.Configuration;

namespace Kepler.Interop.Tests;

/// <summary>Java is the reference for the <c>.properties</c> format. Both readers get the same random files.</summary>
public partial class PropertiesDifferentialTests
{
    private const int Files = 400;
    private const int Seed = 20261223;

    /// <summary>Mostly the characters that the grammar treats specially.</summary>
    private static readonly string[] Tokens =
        ["a", "b", "=", ":", " ", "\t", "\f", "\n", "\r", "\r\n", "\\", "\\\\", "\\\n", "\\\r\n", "\\\n  ", "#", "!", "\\u0041", "\\u00e9", "\\n", "\\t", "\\=", "\\:", "\\ ", "\u00e9", "\\u12G4"];

    [Fact, Parity("KP-CFG-02")]
    public async Task Reads_random_files_as_Java_does()
    {
        var random = new Random(Seed);
        var directory = Directory.CreateTempSubdirectory("kepler-props");
        try
        {
            // JDK 8 reads past the end of a file that ends inside an escape, so every file ends with a plain entry
            var files = Enumerable.Range(0, int.MaxValue)
                .Select(_ => string.Concat(random.GetItems(Tokens, random.Next(1, 40))) + "\n\nend=1\n")
                .Where(text => !JdksDisagree().IsMatch(text))
                .Take(Files)
                .Select((text, index) =>
                {
                    var path = Path.Combine(directory.FullName, $"{index}.properties");
                    File.WriteAllText(path, text, Encoding.Latin1);
                    return path;
                }).ToArray();

            var java = (await Oracle.PropertiesAsync(files)).Select(line => line.Split('\t')[1]);

            Assert.Equal(java, files.Select(Read));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static string Read(string path)
    {
        try
        {
            using var file = File.OpenRead(path);
            var entries = new SortedDictionary<string, string>(StringComparer.Ordinal);
            foreach (var (key, value) in JavaProperties.Read(file))
            {
                entries[key] = value;
            }

            return string.Concat(entries.Select(entry => $"{Hex(entry.Key)}={Hex(entry.Value)};"));
        }
        catch (FormatException)
        {
            return "malformed";
        }
    }

    /// <summary>
    /// A comment that ends with a backslash, or a line that is only a backslash. JDK 8 and JDK 11+ read these differently,
    /// so there is no Java behaviour to match.
    /// </summary>
    [GeneratedRegex(@"(?:^|[\r\n])[ \t\f]*(?:[#!][^\r\n]*)?\\[\r\n]")]
    private static partial Regex JdksDisagree();

    private static string Hex(string text) => string.Concat(text.Select(unit => ((int)unit).ToString("x4", CultureInfo.InvariantCulture)));
}
