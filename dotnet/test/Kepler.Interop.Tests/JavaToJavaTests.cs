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
}
