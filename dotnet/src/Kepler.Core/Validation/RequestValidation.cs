using System.Text;
using Kepler.Contracts;
using Kepler.Messages;

namespace Kepler.Validation;

/// <summary>Runs all validators, and reports what they find together.</summary>
public sealed class RequestValidation(IReadOnlyList<IRequestValidator> validators)
{
    /// <summary>The most violations that a caller is told. A short request can break very many rules.</summary>
    public const int MaxViolations = 50;

    /// <summary>The most bytes of text. No limit counts replies below 4 KiB, and a refusal holds more than its text.</summary>
    private const int MaxBytes = 3000;

    /// <summary>Throws whatever a validator throws.</summary>
    /// <returns>The violations in Java's form, <c>[path=message][path=message]</c>. Null if there are none.</returns>
    internal string? Check(Operation operation, IReadOnlyList<object?> arguments, CancellationToken cancellationToken)
    {
        StringBuilder? text = null;
        var (count, bytes) = (0, 0);
        foreach (var violation in validators.SelectMany(validator => validator.Validate(operation, arguments, cancellationToken)))
        {
            text ??= new StringBuilder();
            var next = $"[{PeerText.Shown(violation.Path)}={PeerText.Shown(violation.Message)}]";
            bytes += next.Sum(BytesOf);
            if (count++ == MaxViolations || bytes > MaxBytes)
            {
                return $"{text} and more";
            }

            text.Append(next);
        }

        return text?.ToString();
    }

    // Hessian encodes each UTF-16 unit by itself, also in a surrogate pair
    private static int BytesOf(char unit) => unit < 0x80 ? 1 : unit < 0x800 ? 2 : 3;
}
