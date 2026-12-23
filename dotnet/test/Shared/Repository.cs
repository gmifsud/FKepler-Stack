namespace Kepler.Testing;

/// <summary>Locates files of this repository from a test binary.</summary>
internal static class Repository
{
    public static string Root { get; } = Find();

    public static string PathOf(params string[] parts) => Path.Combine([Root, .. parts]);

    private static string Find()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "dotnet", "Kepler.slnx")))
            {
                return directory.FullName;
            }
        }

        throw new InvalidOperationException($"No dotnet/Kepler.slnx above {AppContext.BaseDirectory}");
    }
}
