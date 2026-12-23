using System.Text;
using Kepler.Hosting.Configuration;
using Microsoft.Extensions.Configuration;
using Kepler.Configuration;
using Microsoft.Extensions.Logging;

namespace Kepler.Core.Tests;

/// <summary>The .properties grammar. The interop tests compare the same reader with Java's on random files.</summary>
public class KeplerConfTests
{
    [Theory, Parity("KP-CFG-02")]
    [InlineData("a=1", "a=1")]
    [InlineData("a:1", "a=1")]
    [InlineData("a 1", "a=1")]
    [InlineData("  a \t=  1 ", "a=1 ")]
    [InlineData("a==1", "a==1")]
    [InlineData("a", "a=")]
    [InlineData("# c\n! c\n\n \t\na=1", "a=1")]
    [InlineData("a=1\r\nb=2\rc=3", "a=1;b=2;c=3")]
    [InlineData("a=1,\\\n   2", "a=1,2")]
    [InlineData("a=1\\\\\nb=2", "a=1\\;b=2")]
    [InlineData("a=x\\\n#y", "a=x#y")]
    [InlineData("# c \\\na=1", "a=1")]
    [InlineData("a\\=b\\ c=d", "a=b c=d")]
    [InlineData("a=\\t\\u0041\\q", "a=\tAq")]
    [InlineData("a=1\na=2", "a=1;a=2")]
    [InlineData("a=C:\\\\temp", "a=C:\\temp")]
    [InlineData("a=1\\", "a=1")]
    public void Reads_the_properties_grammar(string text, string expected) =>
        Assert.Equal(expected, string.Join(';', JavaProperties.Read(Latin1(text)).Select(entry => $"{entry.Key}={entry.Value}")));

    [Fact, Parity("KP-CFG-02")]
    public void Reads_bytes_as_Latin_1_like_Java() =>
        Assert.Equal("é", JavaProperties.Read(new MemoryStream([(byte)'a', (byte)'=', 0xE9])).Single().Value);

    [Theory]
    [InlineData("a=\\u12G4")]
    [InlineData("a=\\u12")]
    public void A_malformed_unicode_escape_is_an_error_that_names_the_line(string text) =>
        Assert.Contains("line 2", Assert.Throws<FormatException>(() => JavaProperties.Read(Latin1("ok=1\n" + text))).Message, StringComparison.Ordinal);

    [Fact, Parity("KP-CFG-02")]
    public void A_later_source_overrides_the_file()
    {
        using var file = new TemporaryFile("com.kepler.a=file\ncom.kepler.b=file");
        var configuration = new ConfigurationBuilder()
            .AddKeplerConf(file.Path)
            .AddInMemoryCollection([KeyValuePair.Create<string, string?>("COM.KEPLER.B", "override")])
            .Build();

        var settings = configuration.ToKeplerSettings();

        Assert.Equal(("file", "override"), (settings.Get(SettingKey.Text("com.kepler.a", "")), settings.Get(SettingKey.Text("com.kepler.b", ""))));
    }

    [Fact]
    public void A_missing_file_is_an_error_unless_optional()
    {
        Assert.Throws<FileNotFoundException>(() => new ConfigurationBuilder().AddKeplerConf("missing.conf").Build());
        Assert.Empty(new ConfigurationBuilder().AddKeplerConf("missing.conf", optional: true).Build().AsEnumerable());
    }

    [Fact, Parity("KP-CFG-02")]
    public void A_malformed_file_is_an_error_that_names_the_file()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, "a=\\uZZZZ");

            Assert.Contains(path, Assert.Throws<FormatException>(() => new ConfigurationBuilder().AddKeplerConf(path).Build()).Message, StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact, Parity("KP-CFG-01")]
    public void Unused_keys_are_logged_by_name_only()
    {
        var log = new RecordingLogger();
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection([KeyValuePair.Create<string, string?>("com.kepler.typo", "secret")]).Build();

        configuration.ToKeplerSettings(log);

        var entry = Assert.Single(log.Entries);
        Assert.Contains("com.kepler.typo", entry, StringComparison.Ordinal);
        Assert.DoesNotContain("secret", entry, StringComparison.Ordinal);
    }

    private static MemoryStream Latin1(string text) => new(Encoding.Latin1.GetBytes(text));

    private sealed class TemporaryFile : IDisposable
    {
        public TemporaryFile(string text) => File.WriteAllText(Path, text);

        public string Path { get; } = System.IO.Path.GetTempFileName();

        public void Dispose() => File.Delete(Path);
    }

    private sealed class RecordingLogger : ILogger
    {
        public List<string> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            Assert.Equal(LogLevel.Warning, logLevel);
            Entries.Add(formatter(state, exception));
        }
    }
}
