using System.Globalization;
using System.Text;

namespace Kepler.Hosting.Configuration;

/// <summary>Reads the <c>.properties</c> format as <c>java.util.Properties.load(InputStream)</c> does.</summary>
internal static class JavaProperties
{
    /// <summary>Returns the entries in file order, duplicates included.</summary>
    /// <exception cref="FormatException">A <c>\u</c> escape does not have four hexadecimal digits.</exception>
    public static IReadOnlyList<KeyValuePair<string, string>> Read(Stream input)
    {
        // Java fixes the encoding to ISO 8859-1. Other characters need \u escapes
        using var reader = new StreamReader(input, Encoding.Latin1, detectEncodingFromByteOrderMarks: false);
        return [.. LogicalLines(reader.ReadToEnd()).Select(line => Entry(line.Text, line.Number))];
    }

    /// <summary>Joins continued lines, and drops comments and blank lines.</summary>
    private static IEnumerable<(string Text, int Number)> LogicalLines(string text)
    {
        var lines = text.ReplaceLineEndingsLikeJava();
        for (var index = 0; index < lines.Length; index++)
        {
            var number = index + 1;
            var line = lines[index].TrimStart(Blanks);
            // A comment does not continue, even if it ends with a backslash
            if (line.Length == 0 || line[0] is '#' or '!')
            {
                continue;
            }

            var logical = new StringBuilder();
            while (EndsWithOpenBackslash(line))
            {
                logical.Append(line, 0, line.Length - 1);
                line = ++index < lines.Length ? lines[index].TrimStart(Blanks) : "";
            }

            logical.Append(line);
            if (logical.Length > 0)
            {
                yield return (logical.ToString(), number);
            }
        }
    }

    private static readonly char[] Blanks = [' ', '\t', '\f'];

    private static string[] ReplaceLineEndingsLikeJava(this string text) =>
        text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n');

    private static bool EndsWithOpenBackslash(string line) => (line.Length - line.TrimEnd('\\').Length) % 2 == 1;

    private static KeyValuePair<string, string> Entry(string line, int number)
    {
        var keyEnd = 0;
        while (keyEnd < line.Length && line[keyEnd] is not ('=' or ':' or ' ' or '\t' or '\f'))
        {
            keyEnd += line[keyEnd] == '\\' ? 2 : 1;
        }

        keyEnd = Math.Min(keyEnd, line.Length);
        var value = line[keyEnd..].TrimStart(Blanks);
        if (value.Length > 0 && value[0] is '=' or ':')
        {
            value = value[1..].TrimStart(Blanks);
        }

        return KeyValuePair.Create(Unescape(line[..keyEnd], number), Unescape(value, number));
    }

    private static string Unescape(string text, int number)
    {
        if (!text.Contains('\\', StringComparison.Ordinal))
        {
            return text;
        }

        var result = new StringBuilder(text.Length);
        for (var index = 0; index < text.Length; index++)
        {
            if (text[index] != '\\' || ++index == text.Length)
            {
                result.Append(index < text.Length ? text[index] : "");
                continue;
            }

            switch (text[index])
            {
                case 'u':
                    if (index + 4 >= text.Length || !ushort.TryParse(text.AsSpan(index + 1, 4), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var unit))
                    {
                        throw new FormatException($"Malformed \\u escape in the entry on line {number}");
                    }

                    result.Append((char)unit);
                    index += 4;
                    break;
                case 't': result.Append('\t'); break;
                case 'n': result.Append('\n'); break;
                case 'r': result.Append('\r'); break;
                case 'f': result.Append('\f'); break;
                default: result.Append(text[index]); break;
            }
        }

        return result.ToString();
    }
}
