using System.Collections.Concurrent;
using System.ComponentModel.DataAnnotations;
using System.Reflection;
using System.Text;
using Kepler.Contracts;
using Kepler.Validation;

namespace Kepler.Hosting;

/// <summary>
/// Applies the attributes of .NET's DataAnnotations to parameters, and to every object that an argument contains. .NET itself
/// looks at one object only.
/// </summary>
internal sealed class DataAnnotationsValidator(ServiceCatalogue catalogue) : IRequestValidator
{
    /// <summary>The most steps that a path shows. A reference can lead much deeper than the request itself nests.</summary>
    private const int MaxSteps = 32;

    private readonly TypeShape _untyped = catalogue.Types.Shape(typeof(object));
    private readonly ConcurrentDictionary<MethodInfo, IReadOnlyList<ValidationAttribute>[]> _rules = new();

    /// <summary>A value, and the way to it.</summary>
    private sealed record Place(object Value, TypeShape Shape, Place? Parent, string Step);

    public IReadOnlyList<Violation> Validate(Operation operation, IReadOnlyList<object?> arguments, CancellationToken cancellationToken)
    {
        var violations = new List<Violation>();
        var results = new List<ValidationResult>();
        // Not a recursion, because an object can be deeper than the stack
        var waiting = new Queue<Place>();
        var seen = new HashSet<object>(ReferenceEqualityComparer.Instance);
        // A call without a contract has no parameters, only what carries the arguments
        var rules = operation.Method is { } method ? _rules.GetOrAdd(method, RulesOf) : null;
        for (var index = 0; index < arguments.Count; index++)
        {
            var name = rules is null ? "" : operation.ParameterNames[index];
            if (rules?[index] is { Count: > 0 } own)
            {
                // It wants an object, and the argument can be null
                _ = Validator.TryValidateValue(arguments[index]!, new ValidationContext(arguments) { DisplayName = name, MemberName = name }, results, own);
                violations.AddRange(results.Select(result => new Violation(name, $"{result.ErrorMessage}")));
                results.Clear();
            }

            Add(arguments[index], operation.Parameters.ElementAtOrDefault(index) ?? _untyped, null, name);
        }

        while (violations.Count <= RequestValidation.MaxViolations && waiting.TryDequeue(out var place))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (place.Shape.Collection is not { } collection)
            {
                Check(place);
                continue;
            }

            var index = 0;
            foreach (var (key, item) in collection.Items(place.Value))
            {
                if (place.Shape.Key is { } keys)
                {
                    // The key itself can be a secret
                    Add(key, keys, place, ".(key)");
                    Add(item, place.Shape.Element!, place, ".(value)");
                }
                else
                {
                    Add(item, place.Shape.Element!, place, $"[{index++}]");
                }
            }
        }

        return violations;

        void Add(object? value, TypeShape declared, Place? parent, string step)
        {
            // Within the node, a value can have a type that the catalogue does not know. Then only the object itself is checked
            if (value is not null && CanHoldObjects(declared) && ActualOf(declared, value) is { } shape && CanHoldObjects(shape) && seen.Add(value))
            {
                waiting.Enqueue(new Place(value, shape, parent, step));
            }
        }

        void Check(Place place)
        {
            var members = place.Shape.Members;
            _ = Validator.TryValidateObject(place.Value, new ValidationContext(place.Value), results, validateAllProperties: true);
            foreach (var result in results)
            {
                var names = result.MemberNames.Select(name => "." + (members.FirstOrDefault(member => member.Name == name)?.JavaName ?? name)).DefaultIfEmpty("");
                violations.AddRange(names.Select(name => new Violation(PathTo(place, name), $"{result.ErrorMessage}")));
            }

            results.Clear();
            foreach (var member in members)
            {
                Add(member.GetValue(place.Value), member.Shape, place, "." + member.JavaName);
            }
        }
    }

    /// <summary>The shape that a codec would choose: the declared one, unless it allows other types.</summary>
    private TypeShape? ActualOf(TypeShape declared, object value) =>
        declared.Kind is TypeKind.Any or TypeKind.Bean or TypeKind.Fault ? catalogue.Types.FindNearest(value.GetType()) : declared;

    private static bool CanHoldObjects(TypeShape shape) =>
        shape.Kind is TypeKind.Any or TypeKind.Bean or TypeKind.Fault || (shape.Collection is not null && (CanHoldObjects(shape.Element!) || (shape.Key is { } key && CanHoldObjects(key))));

    private static IReadOnlyList<ValidationAttribute>[] RulesOf(MethodInfo method) =>
        [.. method.GetParameters().Select(parameter => parameter.GetCustomAttributes<ValidationAttribute>().ToList())];

    private static string PathTo(Place place, string member)
    {
        var steps = new List<string> { member };
        for (var at = place; at is not null; at = at.Parent)
        {
            if (steps.Count > MaxSteps)
            {
                steps.Add("…");
                break;
            }

            steps.Add(at.Step);
        }

        steps.Reverse();
        return new StringBuilder().AppendJoin("", steps).ToString().TrimStart('.');
    }
}
