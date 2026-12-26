namespace Kepler.Core.Tests;

public class BackoffTests
{
    private static readonly Backoff Example = new(TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(5000));

    [Theory, Parity("KP-RES-11")]
    [InlineData(1, 100)]
    [InlineData(2, 200)]
    [InlineData(6, 3200)]
    [InlineData(7, 5000)]
    [InlineData(100_000, 5000)]
    public void Pauses_double_up_to_the_longest_and_their_upper_half_is_random(int failures, double full)
    {
        var random = new Random(1);
        var pauses = Enumerable.Range(0, 1000).Select(_ => Example.After(failures, random).TotalMilliseconds).ToList();

        Assert.InRange(pauses.Min(), full * 0.5, full * 0.52);
        Assert.InRange(pauses.Max(), full * 0.98, full);
    }
}
