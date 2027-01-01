using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;

namespace Kepler.Shop.Estate;

/// <summary>The compiled Java part: Kepler itself, the services of the shop, and the next version of the stock level.</summary>
internal sealed class JavaBuild
{
    private const int ShownLines = 20;

    private static readonly string Sources = typeof(JavaBuild).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(each => each.Key == "Sources").Value!;

    private readonly string _target = Path.Combine(Sources, "target");

    private JavaBuild()
    {
    }

    private string Kepler => Path.Combine(_target, "kepler");

    private string Shop => Path.Combine(_target, "shop");

    private string Next => Path.Combine(_target, "next");

    private string Libraries => Path.Combine(_target, "classpath");

    /// <summary>Written last, so that it means that the build is complete.</summary>
    private string Stamp => Path.Combine(_target, "stamp");

    /// <param name="isNext">With the stock level of the next version.</param>
    public string ClassPath(bool isNext) => string.Join(Path.PathSeparator, (IEnumerable<string>)[.. isNext ? [Next] : Array.Empty<string>(), Shop, Path.Combine(Kepler, "target", "classes"), File.ReadAllText(Libraries).Trim()]);

    /// <summary>Builds only what has changed since the last time. That is nothing, mostly.</summary>
    public static async Task<JavaBuild> RunAsync(Jdk jdk, CancellationToken cancellationToken)
    {
        var build = new JavaBuild();
        var root = Path.GetFullPath(Path.Combine(Sources, "..", "..", ".."));
        string[] kepler = [Path.Combine(root, "pom.xml"), .. Files(Path.Combine(root, "src", "main"))];
        string[] shop = [.. Files(Path.Combine(Sources, "java")), .. Files(Path.Combine(Sources, "java-next"))];
        var fingerprint = Fingerprint([.. kepler, .. shop]);
        using var turn = await build.TurnAsync(cancellationToken);
        if (File.Exists(build.Stamp) && await File.ReadAllTextAsync(build.Stamp, cancellationToken) == fingerprint && build.HasLibraries())
        {
            return build;
        }

        Console.WriteLine("Building the Java part. The first time, Maven downloads what it needs.");
        File.Delete(build.Stamp);
        foreach (var output in (string[])[build.Kepler, build.Shop, build.Next])
        {
            if (Directory.Exists(output))
            {
                Directory.Delete(output, recursive: true);
            }
        }

        // In a copy, because the tests of the port build the original, and may do so right now
        foreach (var file in kepler)
        {
            var copy = Path.Combine(build.Kepler, Path.GetRelativePath(root, file));
            Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
            File.Copy(file, copy);
        }

        await ToolAsync(OperatingSystem.IsWindows() ? "mvn.cmd" : "mvn", ["-B", "-q", "-DskipTests", "compile", "dependency:build-classpath", $"-Dmdep.outputFile={build.Libraries}"], build.Kepler, jdk, cancellationToken);
        await CompileAsync("java", build.Shop);
        await CompileAsync("java-next", build.Next);
        foreach (var resource in Directory.EnumerateFiles(Path.Combine(Sources, "java")))
        {
            File.Copy(resource, Path.Combine(build.Shop, Path.GetFileName(resource)));
        }

        await File.WriteAllTextAsync(build.Stamp, fingerprint, cancellationToken);
        return build;

        // -g, because Kepler reads the names of parameters from debug information. -options: Java 8 is old
        Task CompileAsync(string directory, string output) => ToolAsync(
            jdk.Javac,
            ["-nowarn", "-g", "-Xlint:-options", "-source", "8", "-target", "8", "-encoding", "UTF-8", "-proc:none", "-cp", build.ClassPath(isNext: false), "-d", Directory.CreateDirectory(output).FullName, .. Directory.EnumerateFiles(Path.Combine(Sources, directory), "*.java", SearchOption.AllDirectories)],
            Sources,
            jdk,
            cancellationToken);
    }

    /// <summary>Two shops can start at once.</summary>
    private async Task<FileStream> TurnAsync(CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(_target);
        while (true)
        {
            try
            {
                return new FileStream(Path.Combine(_target, "lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException)
            {
                await Task.Delay(200, cancellationToken);
            }
        }
    }

    /// <summary>Somebody may have emptied the repository of Maven since.</summary>
    private bool HasLibraries() => File.ReadAllText(Libraries).Trim().Split(Path.PathSeparator).All(File.Exists);

    private static IEnumerable<string> Files(string directory) => Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal);

    private static string Fingerprint(IEnumerable<string> files)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var file in files)
        {
            hash.AppendData(Encoding.UTF8.GetBytes(file));
            hash.AppendData(File.ReadAllBytes(file));
        }

        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static async Task ToolAsync(string tool, IEnumerable<string> arguments, string directory, Jdk jdk, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo(tool, arguments) { WorkingDirectory = directory, RedirectStandardOutput = true, RedirectStandardError = true };
        start.Environment["JAVA_HOME"] = jdk.Home;
        Process process;
        try
        {
            process = Process.Start(start)!;
        }
        catch (Win32Exception failure)
        {
            throw new ShopException($"{tool} is not there. Install Maven, and see that it is on the PATH.", failure);
        }

        using (process)
        {
            try
            {
                var output = process.StandardOutput.ReadToEndAsync(cancellationToken);
                var errors = process.StandardError.ReadToEndAsync(cancellationToken);
                await process.WaitForExitAsync(cancellationToken);
                if (process.ExitCode != 0)
                {
                    var lines = (await output + await errors).Split('\n', StringSplitOptions.RemoveEmptyEntries);
                    throw new ShopException($"{Path.GetFileName(tool)} has failed.\n{string.Join('\n', lines.Take(ShownLines))}");
                }
            }
            catch (OperationCanceledException)
            {
                process.Kill(entireProcessTree: true);
                throw;
            }
        }
    }
}
