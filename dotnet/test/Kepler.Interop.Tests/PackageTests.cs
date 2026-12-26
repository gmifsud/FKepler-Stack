using System.Diagnostics;

namespace Kepler.Interop.Tests;

/// <summary>What an application outside this repository gets. Alone, because it compiles everything, and other tests measure time.</summary>
[CollectionDefinition(nameof(PackageTests), DisableParallelization = true), Collection(nameof(PackageTests))]
public sealed class PackageTests(Oracle oracle) : IDisposable
{
    private readonly DirectoryInfo _outside = Directory.CreateTempSubdirectory("kepler-packages");

    public void Dispose() => _outside.Delete(recursive: true);

    [Fact(Timeout = 180_000)]
    public async Task An_application_with_the_packages_calls_a_Java_provider()
    {
        var cancel = TestContext.Current.CancellationToken;
        var root = $"/packages{Guid.NewGuid():N}";
        var feed = In("feed");
        // A cache can have others with the version of the project
        var version = $"0.0.0-test{Guid.NewGuid():N}";
        // Elsewhere, because other tests use what is built here
        await DotnetAsync(Repository.PathOf("dotnet"), ["pack", "Kepler.slnx", "-p:KeplerPack=true", $"-p:Version={version}", "-o", feed, "--artifacts-path", In("artifacts")], cancel);
        var packages = Directory.GetFiles(feed).Select(file => Path.GetFileName(file)!).Order(StringComparer.Ordinal).ToList();
        Assert.Equal(((string[])["ContractCheck", "Core", "Hessian", "Hosting", "Sockets", "ZooKeeper"]).Select(name => $"Kepler.{name}.{version}.nupkg"), packages);

        var application = Directory.CreateDirectory(In("application")).FullName;
        foreach (var file in Directory.GetFiles(Repository.PathOf("dotnet", "sample", "Consumer"), "*.cs*"))
        {
            File.Copy(file, Path.Combine(application, Path.GetFileName(file)));
        }

        // The usual cache serves for everything else, and gets nothing from here
        var cache = Environment.GetEnvironmentVariable("NUGET_PACKAGES") is { Length: > 0 } set ? set : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".nuget", "packages");
        await DotnetAsync(application, ["build", $"-p:KeplerVersion={version}", $"-p:RestoreAdditionalProjectSources={feed}", $"-p:RestorePackagesPath={In("cache")}", $"-p:RestoreFallbackFolders={cache}", "-o", In("built")], cancel);

        await using var provider = await oracle.ProviderAsync(root);
        var lines = await DotnetAsync(application, [Path.Combine(In("built"), "Consumer.dll"), $"--com.kepler.zookeeper.zkfactory.host={oracle.ZooKeeper}", $"--com.kepler.zookeeper.zkcontext.root={root}"], cancel);

        Assert.Contains("ORDER 42 19.90 Paid", lines);
    }

    private string In(string name) => Path.Combine(_outside.FullName, name);

    private static async Task<string[]> DotnetAsync(string directory, string[] arguments, CancellationToken cancel)
    {
        var start = new ProcessStartInfo("dotnet", arguments) { WorkingDirectory = directory, RedirectStandardOutput = true, RedirectStandardError = true };
        // Or else a build server would outlive the test, with this output open
        start.Environment["MSBUILDDISABLENODEREUSE"] = "1";
        start.Environment["UseSharedCompilation"] = "false";
        // The sample prints an amount
        start.Environment["DOTNET_SYSTEM_GLOBALIZATION_INVARIANT"] = "1";
        using var process = Process.Start(start)!;
        try
        {
            var (output, errors) = (process.StandardOutput.ReadToEndAsync(cancel), process.StandardError.ReadToEndAsync(cancel));
            await process.WaitForExitAsync(cancel);
            Assert.True(process.ExitCode == 0, $"dotnet {arguments[0]} failed:\n{await output}\n{await errors}");
            return (await output).Split('\n', StringSplitOptions.TrimEntries);
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync(CancellationToken.None);
            }
        }
    }
}
