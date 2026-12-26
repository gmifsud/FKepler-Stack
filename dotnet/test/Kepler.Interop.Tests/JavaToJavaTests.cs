[assembly: AssemblyFixture(typeof(Kepler.Interop.Tests.Oracle))]

namespace Kepler.Interop.Tests;

/// <summary>Checks the oracle itself: Java against Java must give the results that the other pairings are measured by.</summary>
public class JavaToJavaTests(Oracle oracle)
{
    [Fact]
    public async Task Java_matches_the_expected_results_on_Hessian_1_and_2()
    {
        await using var provider = await oracle.ProviderAsync();

        // Together, because each run waits for several timeouts
        var results = await Task.WhenAll(oracle.ClientAsync("default", "table"), oracle.ClientAsync("hessian2", "table"));

        ExpectedResults.Match("java-java", 1, results[0]);
        ExpectedResults.Match("java-java", 2, results[1]);
    }

    /// <summary>What Java makes of values without types. The .NET provider deliberately differs in some lines.</summary>
    [Fact]
    public async Task Java_matches_the_expected_results_of_generic_calls()
    {
        var root = $"/generic{Guid.NewGuid():N}";
        await using var provider = await oracle.ProviderAsync(root, (Automatic, "true"));

        var results = await Task.WhenAll(
            oracle.ClientAsync(root, [("com.kepler.serial.serialid.serial", "default")], "generics"),
            oracle.ClientAsync(root, [("com.kepler.serial.serialid.serial", "hessian2")], "generics"));

        ExpectedResults.Match("java-java", 1, results[0], "generic.tsv");
        ExpectedResults.Match("java-java", 2, results[1], "generic.tsv");
    }

    /// <summary>Opens every operation to generic calls.</summary>
    internal const string Automatic = "com.kepler.generic.reflect.analyse.impl.defaultanalyser.automatic";
}
