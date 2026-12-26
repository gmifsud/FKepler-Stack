using Kepler.Validation;

namespace Kepler.Hosting;

/// <summary>Whose arguments a node checks.</summary>
[Flags]
public enum ValidatedCalls
{
    None = 0,

    /// <summary>Those of the calls that it makes. An invalid one never leaves the node.</summary>
    Made = 1,

    /// <summary>Those of the calls that it answers. An invalid one never reaches the service.</summary>
    Served = 2,

    All = Made | Served,
}

/// <summary>What one use of <see cref="KeplerBuilder.AddValidation"/> has asked for.</summary>
internal sealed record ValidationScope(ValidatedCalls Calls);

internal sealed class Validations(IEnumerable<IRequestValidator> validators, IEnumerable<ValidationScope> scopes)
{
    private readonly RequestValidation _all = new([.. validators]);
    private readonly ValidatedCalls _calls = scopes.Aggregate(ValidatedCalls.None, (all, scope) => all | scope.Calls);

    /// <summary>Null if nothing is to be checked, so that such calls cost nothing.</summary>
    public RequestValidation? For(ValidatedCalls calls) => (_calls & calls) != 0 ? _all : null;
}
