using Xunit.v3;

namespace Kepler.Testing;

/// <summary>Names the parity-matrix rows a test proves. The parity coverage test reads these from source.</summary>
[AttributeUsage(AttributeTargets.Method | AttributeTargets.Class, AllowMultiple = true)]
internal sealed class ParityAttribute(params string[] ids) : Attribute, ITraitAttribute
{
    public IReadOnlyCollection<KeyValuePair<string, string>> GetTraits() =>
        [.. ids.Select(id => new KeyValuePair<string, string>("Parity", id))];
}
