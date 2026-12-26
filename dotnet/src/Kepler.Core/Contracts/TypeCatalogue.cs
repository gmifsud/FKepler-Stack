using System.Collections.Frozen;
using System.Numerics;
using System.Reflection;

namespace Kepler.Contracts;

/// <summary>
/// The types that may cross the wire: the scalars, and what the registered contracts reach. It is the allow-list
/// of SEC-001. A codec creates no object of any other type, whatever a peer names.
/// </summary>
public sealed class TypeCatalogue
{
    private static readonly (Type Type, TypeKind Kind, string JavaName)[] Scalars =
    [
        (typeof(bool), TypeKind.Boolean, "boolean"), (typeof(bool?), TypeKind.Boolean, "java.lang.Boolean"),
        (typeof(sbyte), TypeKind.SByte, "byte"), (typeof(sbyte?), TypeKind.SByte, "java.lang.Byte"),
        (typeof(short), TypeKind.Int16, "short"), (typeof(short?), TypeKind.Int16, "java.lang.Short"),
        (typeof(int), TypeKind.Int32, "int"), (typeof(int?), TypeKind.Int32, "java.lang.Integer"),
        (typeof(long), TypeKind.Int64, "long"), (typeof(long?), TypeKind.Int64, "java.lang.Long"),
        (typeof(float), TypeKind.Single, "float"), (typeof(float?), TypeKind.Single, "java.lang.Float"),
        (typeof(double), TypeKind.Double, "double"), (typeof(double?), TypeKind.Double, "java.lang.Double"),
        (typeof(char), TypeKind.Char, "char"), (typeof(char?), TypeKind.Char, "java.lang.Character"),
        (typeof(string), TypeKind.String, "java.lang.String"),
        (typeof(byte[]), TypeKind.Bytes, "[B"),
        (typeof(decimal), TypeKind.Decimal, "java.math.BigDecimal"), (typeof(decimal?), TypeKind.Decimal, "java.math.BigDecimal"),
        (typeof(BigInteger), TypeKind.BigInteger, "java.math.BigInteger"), (typeof(BigInteger?), TypeKind.BigInteger, "java.math.BigInteger"),
        (typeof(DateTimeOffset), TypeKind.Instant, "java.util.Date"), (typeof(DateTimeOffset?), TypeKind.Instant, "java.util.Date"),
        (typeof(DateTime), TypeKind.LocalDateTime, "java.time.LocalDateTime"), (typeof(DateTime?), TypeKind.LocalDateTime, "java.time.LocalDateTime"),
        (typeof(object), TypeKind.Any, "java.lang.Object"),
    ];

    private static readonly Dictionary<Type, (TypeKind Kind, Type Operations, string JavaName)> Collections = new()
    {
        [typeof(List<>)] = (TypeKind.List, typeof(ListOperations<>), "java.util.List"),
        [typeof(IList<>)] = (TypeKind.List, typeof(ListOperations<>), "java.util.List"),
        [typeof(IReadOnlyList<>)] = (TypeKind.List, typeof(ListOperations<>), "java.util.List"),
        [typeof(ICollection<>)] = (TypeKind.List, typeof(ListOperations<>), "java.util.Collection"),
        [typeof(IReadOnlyCollection<>)] = (TypeKind.List, typeof(ListOperations<>), "java.util.Collection"),
        [typeof(IEnumerable<>)] = (TypeKind.List, typeof(ListOperations<>), "java.util.Collection"),
        [typeof(HashSet<>)] = (TypeKind.Set, typeof(SetOperations<>), "java.util.Set"),
        [typeof(ISet<>)] = (TypeKind.Set, typeof(SetOperations<>), "java.util.Set"),
        [typeof(IReadOnlySet<>)] = (TypeKind.Set, typeof(SetOperations<>), "java.util.Set"),
        [typeof(Dictionary<,>)] = (TypeKind.Map, typeof(MapOperations<,>), "java.util.Map"),
        [typeof(IDictionary<,>)] = (TypeKind.Map, typeof(MapOperations<,>), "java.util.Map"),
        [typeof(IReadOnlyDictionary<,>)] = (TypeKind.Map, typeof(MapOperations<,>), "java.util.Map"),
    };

    private readonly FrozenDictionary<Type, TypeShape> _byType;
    private readonly FrozenDictionary<string, TypeShape> _byJavaName;

    private TypeCatalogue(Dictionary<Type, TypeShape> shapes)
    {
        _byType = shapes.ToFrozenDictionary();
        _byJavaName = shapes.Values.Where(shape => shape.Kind is TypeKind.Enum or TypeKind.Bean or TypeKind.Fault && Nullable.GetUnderlyingType(shape.Type) is null)
            .ToFrozenDictionary(shape => shape.JavaName, StringComparer.Ordinal);
        UntypedList = Shape(typeof(List<object>));
        UntypedMap = Shape(typeof(Dictionary<object, object>));
    }

    /// <summary>The types that cross the wire under a Java name of their own: every bean, enum and fault.</summary>
    public IReadOnlyCollection<TypeShape> Named => _byJavaName.Values;

    /// <summary>What an untyped list becomes when the target is <see cref="object"/>.</summary>
    public TypeShape UntypedList { get; }

    /// <summary>What an untyped map becomes when the target is <see cref="object"/>.</summary>
    public TypeShape UntypedMap { get; }

    /// <summary>
    /// The arguments or the result of a generic call, whose caller has no classes. An object of a type that is not registered
    /// becomes an <see cref="UntypedMap"/> of its fields. Anywhere else it is an error.
    /// </summary>
    public TypeShape Untyped { get; } = new(typeof(object), TypeKind.Any, "java.lang.Object");

    /// <summary>The shape of a type the catalogue holds.</summary>
    /// <exception cref="KeyNotFoundException">No registered contract reaches the type.</exception>
    public TypeShape Shape(Type type) =>
        Find(type) ?? throw new KeyNotFoundException($"{type} is not part of a registered Kepler contract");

    public TypeShape? Find(Type type) => _byType.GetValueOrDefault(type);

    /// <summary>The type itself, or the nearest one that it derives from.</summary>
    public TypeShape? FindNearest(Type? type)
    {
        while (type is not null && Find(type) is null)
        {
            type = type.BaseType;
        }

        return type is null ? null : Find(type);
    }

    /// <summary>Finds a bean, enum or fault by its Java name.</summary>
    public TypeShape? FindJavaType(string javaName) => _byJavaName.GetValueOrDefault(javaName);

    /// <summary>Collects types and the problems with them.</summary>
    internal sealed class Builder(ICollection<string> problems)
    {
        private readonly Dictionary<Type, TypeShape> _shapes =
            Scalars.ToDictionary(scalar => scalar.Type, scalar => new TypeShape(scalar.Type, scalar.Kind, scalar.JavaName));

        public TypeCatalogue Build()
        {
            Add(typeof(List<object>), "an untyped list");
            Add(typeof(Dictionary<object, object>), "an untyped map");
            foreach (var clash in _shapes.Values.Where(shape => shape.Kind is TypeKind.Enum or TypeKind.Bean or TypeKind.Fault)
                .Where(shape => Nullable.GetUnderlyingType(shape.Type) is null)
                .GroupBy(shape => shape.JavaName).Where(group => group.Count() > 1))
            {
                problems.Add($"{string.Join(" and ", clash.Select(shape => shape.Type))} have the same Java name {clash.Key}");
            }

            return problems.Count == 0 ? new TypeCatalogue(_shapes) : throw new ContractException([.. problems]);
        }

        /// <summary>Adds a type and what it reaches. Returns null, and records why, if Java has no equivalent.</summary>
        public TypeShape? Add(Type type, string use)
        {
            if (_shapes.TryGetValue(type, out var known))
            {
                return known;
            }

            if (Nullable.GetUnderlyingType(type) is { IsEnum: true } underlying)
            {
                return Add(underlying, use) is { } shape
                    ? _shapes[type] = new TypeShape(type, TypeKind.Enum, shape.JavaName) { EnumValues = shape.EnumValues, EnumNames = shape.EnumNames }
                    : null;
            }

            if (type.IsEnum)
            {
                return AddEnum(type, use);
            }

            if (type.IsSZArray)
            {
                return AddArray(type, use);
            }

            if (type.IsGenericType && Collections.TryGetValue(type.GetGenericTypeDefinition(), out var collection))
            {
                return AddCollection(type, collection.Kind, collection.Operations, collection.JavaName, use);
            }

            if (typeof(Exception).IsAssignableFrom(type))
            {
                return AddFault(type, use);
            }

            return AddBean(type, use);
        }

        private TypeShape? AddEnum(Type type, string use)
        {
            if (JavaName(type, use) is not { } javaName)
            {
                return null;
            }

            var members = type.GetFields(BindingFlags.Public | BindingFlags.Static)
                .Select(field => (Name: field.GetCustomAttribute<KeplerNameAttribute>()?.Name ?? field.Name, Value: field.GetValue(null)!)).ToList();
            if (members.DistinctBy(member => member.Name).Count() != members.Count || members.DistinctBy(member => member.Value).Count() != members.Count)
            {
                return Refuse($"{type} has two members with the same name or value");
            }

            return _shapes[type] = new TypeShape(type, TypeKind.Enum, javaName)
            {
                EnumValues = members.ToFrozenDictionary(member => member.Name, member => member.Value, StringComparer.Ordinal),
                EnumNames = members.ToFrozenDictionary(member => member.Value, member => member.Name),
            };
        }

        private TypeShape? AddArray(Type type, string use)
        {
            if (type == typeof(sbyte[]) || type == typeof(char[]))
            {
                return Refuse($"{type}, {use}, does not travel as an array. Use {(type == typeof(char[]) ? "string" : "byte[]")}");
            }

            if (Add(type.GetElementType()!, use) is not { } element)
            {
                return null;
            }

            return _shapes[type] = new TypeShape(type, TypeKind.Array, "[" + Descriptor(element))
            {
                Element = element,
                Collection = CollectionOperations.For(typeof(ArrayOperations<>), element.Type),
            };
        }

        private TypeShape? AddCollection(Type type, TypeKind kind, Type operations, string javaName, string use)
        {
            var items = type.GetGenericArguments();
            // Entered first, because an item can contain this collection
            var shape = _shapes[type] = new TypeShape(type, kind, javaName) { Collection = CollectionOperations.For(operations, items) };
            shape.Element = Add(items[^1], use);
            shape.Key = kind == TypeKind.Map ? Add(items[0], use) : null;
            return shape;
        }

        private TypeShape? AddFault(Type type, string use)
        {
            if (JavaName(type, use) is not { } javaName)
            {
                return null;
            }

            if (type.GetConstructor([typeof(string)]) is not { } constructor)
            {
                return Refuse($"{type} needs a public constructor with one string, its message");
            }

            var shape = _shapes[type] = new TypeShape(type, TypeKind.Fault, javaName)
            {
                CreateFault = message => (Exception)constructor.Invoke([message]),
            };
            shape.SetMembers(Members(type));
            return shape;
        }

        private TypeShape? AddBean(Type type, string use)
        {
            if (type.GetCustomAttribute<KeplerTypeAttribute>() is null)
            {
                return Refuse($"{type}, {use}, has no Java equivalent. Give a class or enum of your own [KeplerType(\"its Java name\")]");
            }

            if (type.IsAbstract || type.IsGenericType || type.GetConstructor([]) is null)
            {
                return Refuse($"{type} must be a class that is not abstract or generic and has a public constructor without parameters");
            }

            var shape = _shapes[type] = new TypeShape(type, TypeKind.Bean, JavaName(type, use)!)
            {
                Create = (Func<object>)Delegate.CreateDelegate(typeof(Func<object>), NewMethod.MakeGenericMethod(type)),
            };
            shape.SetMembers(Members(type));
            return shape;
        }

        private static readonly MethodInfo NewMethod = typeof(Builder).GetMethod(nameof(New), BindingFlags.NonPublic | BindingFlags.Static)!;

        private static T New<T>() where T : new() => new();

        private List<MemberShape> Members(Type type)
        {
            var members = new List<MemberShape>();
            foreach (var field in type.GetFields(BindingFlags.Public | BindingFlags.Instance).Where(field => !field.IsDefined(typeof(KeplerIgnoreAttribute))))
            {
                problems.Add($"{type}.{field.Name} is a field. Make it a property, or leave it out with [KeplerIgnore]");
            }

            foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Where(property => property.GetIndexParameters().Length == 0 && !property.IsDefined(typeof(KeplerIgnoreAttribute)))
                .Where(property => !IsOfDotnetException((property.GetMethod ?? property.SetMethod)!.GetBaseDefinition().DeclaringType!)))
            {
                if (property.GetMethod is not { IsPublic: true } || property.SetMethod is not { IsPublic: true })
                {
                    // Its value would get lost without a trace
                    problems.Add($"{type}.{property.Name} needs a public getter and setter. If Java has no such field, leave it out with [KeplerIgnore]");
                    continue;
                }

                var javaName = property.GetCustomAttribute<KeplerNameAttribute>()?.Name ?? LowerFirst(property.Name);
                if (members.Any(member => member.JavaName == javaName))
                {
                    problems.Add($"{type} has two properties with the Java name {javaName}");
                }
                else if (Add(property.PropertyType, $"the type of {type}.{property.Name}") is { } shape)
                {
                    members.Add((MemberShape)Activator.CreateInstance(
                        typeof(MemberShape<,>).MakeGenericType(property.DeclaringType!, property.PropertyType), javaName, shape, property)!);
                }
            }

            return members;
        }

        /// <summary>Whether these are members that Java does not have, on a class that the application cannot change.</summary>
        private static bool IsOfDotnetException(Type declaring) =>
            typeof(Exception).IsAssignableFrom(declaring) && $"{declaring.Namespace}.".StartsWith("System.", StringComparison.Ordinal);

        private string? JavaName(Type type, string use)
        {
            if (type.GetCustomAttribute<KeplerTypeAttribute>(inherit: false)?.Name is { Length: > 0 } name)
            {
                return name;
            }

            problems.Add($"{type}, {use}, has no Java name. Add [KeplerType(\"its Java name\")]");
            return null;
        }

        private TypeShape? Refuse(string problem)
        {
            problems.Add(problem);
            return null;
        }

        private static string Descriptor(TypeShape element) => element.JavaName switch
        {
            "boolean" => "Z",
            "byte" => "B",
            "char" => "C",
            "double" => "D",
            "float" => "F",
            "int" => "I",
            "long" => "J",
            "short" => "S",
            ['[', ..] array => array,
            var name => $"L{name};",
        };
    }

    internal static string LowerFirst(string name) => char.ToLowerInvariant(name[0]) + name[1..];
}
