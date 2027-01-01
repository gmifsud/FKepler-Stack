using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;

namespace Kepler.Shop.Estate;

/// <summary>A problem that the user can solve. The message says how, and is all that they see.</summary>
internal sealed class ShopException(string message, Exception? cause = null) : Exception(message, cause);

/// <summary>The JDK that builds and runs the Java part.</summary>
internal sealed record Jdk(string Home, int Version)
{
    private const int Oldest = 8;
    private const int Newest = 21;

    public string Java => Tool("java");

    public string Javac => Tool("javac");

    /// <summary>What reaches into the JDK: old versions of Spring and Hessian. See docs/build-and-run.md.</summary>
    public IReadOnlyList<string> Flags => Version == Oldest ? [] : ["--add-opens", "java.base/java.lang=ALL-UNNAMED", "--add-opens", "java.base/java.math=ALL-UNNAMED"];

    /// <param name="home">The value of <c>JAVA_HOME</c>.</param>
    public static Jdk At(string? home)
    {
        if (string.IsNullOrEmpty(home) || !File.Exists(new Jdk(home, 0).Javac))
        {
            throw new ShopException($"Set JAVA_HOME to a JDK, version {Oldest} to {Newest}.");
        }

        string? version;
        try
        {
            version = VersionsOf(home).FirstOrDefault();
        }
        catch (Win32Exception failure)
        {
            throw new ShopException($"The JDK in JAVA_HOME does not run: {failure.Message}", failure);
        }

        return int.TryParse(version, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number is >= Oldest and <= Newest
            ? new Jdk(home, number)
            : throw new ShopException($"JAVA_HOME has JDK {version ?? "of an unknown version"}, but Kepler needs version {Oldest} to {Newest}.");
    }

    /// <summary>Asks the compiler, because JDK 8 as Debian and Ubuntu install it has no file that says it.</summary>
    private static IEnumerable<string> VersionsOf(string home)
    {
        const string before = "javac ";
        using var process = Process.Start(new ProcessStartInfo(new Jdk(home, 0).Javac, ["-version"]) { RedirectStandardOutput = true, RedirectStandardError = true })!;
        // JDK 8 writes it to standard error, and later ones to standard output. Neither is long enough to fill a pipe
        var lines = (process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd()).Split('\n');
        process.WaitForExit();
        return lines
            .Where(line => line.StartsWith(before, StringComparison.Ordinal))
            .Select(line => line[before.Length..].Trim().Split('.', '-', '_', '+'))
            .Select(parts => parts is ["1", var second, ..] ? second : parts[0]);
    }

    private string Tool(string name) => Path.Combine(Home, "bin", OperatingSystem.IsWindows() ? name + ".exe" : name);
}
