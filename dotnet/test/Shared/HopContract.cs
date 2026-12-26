namespace Kepler.Testing;

/// <summary>One node of a chain, as in Hop.java. This is the first after the caller.</summary>
[KeplerService("oracle.Hop", Version = "1")]
public interface IFirstHop
{
    Task<string> PassAsync(string seen);
}

/// <summary>The last node of a chain.</summary>
[KeplerService("oracle.Hop", Version = "2")]
public interface ILastHop
{
    Task<string> PassAsync(string seen, CancellationToken cancellationToken = default);
}
