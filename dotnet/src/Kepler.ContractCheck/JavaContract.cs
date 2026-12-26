using Kepler.Contracts;

namespace Kepler.ContractCheck;

/// <summary>Something that a .NET contract and the Java contract do not have in common.</summary>
/// <param name="Place">The Java name of what differs, such as <c>com.acme.Order.quantity</c>.</param>
/// <param name="Problem">What differs, for a reader.</param>
public sealed record ContractDifference(string Place, string Problem)
{
    public override string ToString() => $"{Place}: {Problem}";
}

/// <summary>
/// What a Java contract sends, as ContractText.java has written it down. For a test in the application that uses the contract: a running
/// node loses a field that its contract does not have.
/// </summary>
public sealed class JavaContract
{
    private readonly Dictionary<string, JavaService> _services = [];
    private readonly Dictionary<string, JavaClass> _classes = [];

    private JavaContract()
    {
    }

    /// <summary>Reads the text that ContractText.java has written.</summary>
    /// <exception cref="FormatException">It is another text.</exception>
    public static JavaContract Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var contract = new JavaContract();
        Action<string>? member = null;
        // A checkout can have changed the ends of the lines
        foreach (var line in text.Split('\n').Select(line => line.TrimEnd()).Where(line => line.Length > 0 && line[0] != '#'))
        {
            if (line.StartsWith("  ", StringComparison.Ordinal))
            {
                (member ?? throw Unreadable(line))(line[2..]);
            }
            else
            {
                member = contract.Begin(line);
            }
        }

        return contract._services.Count + contract._classes.Count > 0 ? contract : throw new FormatException("The text has no contract");
    }

    /// <summary>
    /// Finds what would get lost or fail between the two. Java operations that the .NET contract leaves out are no difference.
    /// Neither is a value that can be null in only one of them: such a null fails the call, or Java reads it as 0.
    /// </summary>
    /// <param name="catalogue">The .NET contracts. Every one of them must be in this text.</param>
    /// <param name="accepted">Differences that are meant to be: the whole text of each, and why. One that no longer exists is reported.</param>
    public IReadOnlyList<ContractDifference> Compare(ServiceCatalogue catalogue, IReadOnlyDictionary<string, string>? accepted = null)
    {
        ArgumentNullException.ThrowIfNull(catalogue);
        accepted ??= new Dictionary<string, string>();
        var differences = catalogue.Contracts.SelectMany(contract => Compare(contract, catalogue.Types))
            .Concat(catalogue.Types.Named.SelectMany(shape => Compare(shape, catalogue.Types)))
            .Concat(Unregistered(catalogue.Types))
            .Concat(Underived(catalogue.Types))
            .Distinct().OrderBy(difference => $"{difference}", StringComparer.Ordinal).ToList();
        return
        [
            .. differences.Where(difference => !accepted.ContainsKey($"{difference}")),
            .. accepted.Keys.Except(differences.Select(difference => $"{difference}")).Select(gone => new ContractDifference(gone, "There is no such difference to accept")),
        ];
    }

    private IEnumerable<ContractDifference> Compare(ServiceContract contract, TypeCatalogue types)
    {
        var key = contract.Key;
        if (!_services.TryGetValue(key.Name, out var java))
        {
            yield return new(key.Name, "The text does not have this service");
            yield break;
        }

        if (key != java.Key)
        {
            yield return new(key.Name, $"is {key} in .NET, and {java.Key} in Java");
        }

        foreach (var operation in contract.Operations)
        {
            var parameters = $"({string.Join(", ", operation.Parameters.Select(Describe))})";
            var place = $"{key.Name}.{operation.Name}{parameters}";
            var overloads = java.Operations.Where(candidate => candidate.Name == operation.Name).ToList();
            var fitting = overloads.Select(overload => (Overload: overload, Distances: Distances(overload, operation))).Where(candidate => candidate.Distances.All(distance => distance is not null)).ToList();
            // Java adds the distances up. So it surely takes one that is nearer in every parameter, or has the same type there
            var nearest = fitting.Where(one => fitting.All(other => one.Overload.Parameters.Select((parameter, index) =>
                one.Distances[index] < other.Distances[index] || $"{parameter}" == $"{other.Overload.Parameters[index]}").All(isNearer => isNearer))).Select(candidate => candidate.Overload).ToList();
            if (nearest is not [var match])
            {
                yield return new(place, fitting.Count > 0 ? $"Java has {Join(fitting.Select(candidate => candidate.Overload))}. It is not certain which of them it calls"
                    : overloads.Count == 0
                    ? "Java has no such operation"
                    : operation.Parameters.Any(parameter => parameter.Kind == TypeKind.Char) ? "No char reaches a Java provider as an argument"
                    : $"Java has only {Join(overloads)}");
                continue;
            }

            if (operation.IsOneWay)
            {
                continue;
            }

            if (operation.Result is { } result ? match.Result.Name == "void" || !match.Result.ArrivesAs(result) : match.Result.Name != "void")
            {
                yield return new(place, $"returns {(operation.Result is null ? "void" : Describe(operation.Result))} in .NET, and {match.Result} in Java");
            }

            foreach (var difference in operation.Result is { } expected ? Unnamed(match.Result, expected, types) : [])
            {
                yield return difference;
            }

            // A provider sends these as they are. For any other, it sends a KeplerRemoteException
            bool Arrives(string fault) => IsOfJava(fault) || Parents(fault).Prepend(fault).Intersect(match.Faults).Any();
            foreach (var fault in match.Faults.Where(fault => !IsOfJava(fault)).Except(operation.Faults.Select(fault => fault.JavaName)))
            {
                yield return new(place, $"Java also throws {fault}");
            }

            foreach (var fault in Subclasses(operation.Faults.Select(fault => fault.JavaName)).Except(operation.Faults.Select(fault => fault.JavaName)).Where(Arrives))
            {
                yield return new(place, $"Java can also throw {fault}. It arrives as a KeplerException, not as its base class");
            }

            foreach (var fault in operation.Faults.Select(fault => fault.JavaName).Where(fault => !Arrives(fault)))
            {
                yield return new(place, $"Java does not declare {fault}, so it never arrives as itself");
            }
        }
    }

    private IEnumerable<ContractDifference> Compare(TypeShape shape, TypeCatalogue types)
    {
        if (!_classes.TryGetValue(shape.JavaName, out var java))
        {
            return IsOfJava(shape.JavaName) ? [] : [new(shape.JavaName, "The text does not have this class")];
        }

        if (java.IsEnum != (shape.Kind == TypeKind.Enum))
        {
            return [new(shape.JavaName, java.IsEnum ? "is an enum only in Java" : "is an enum only in .NET")];
        }

        ContractDifference At(string member, string problem) => new($"{shape.JavaName}.{member}", problem);
        if (java.IsEnum)
        {
            return java.Members.Keys.Except(shape.EnumValues.Keys).Select(name => At(name, "is a member only in Java. A result with it fails the call"))
                .Concat(shape.EnumValues.Keys.Except(java.Members.Keys).Select(name => At(name, "is a member only in .NET. An argument with it fails the call")));
        }

        return java.Repeated.Select(name => At(name, "is sent twice by Java, for a class and for one that it extends. Only the last arrives"))
            .Concat(java.Members.Where(field => shape.FindMember(field.Key) is null).Select(field => At(field.Key, $"is a field only in Java, {field.Value}. What it has is lost")))
            .Concat(shape.Members.Where(member => !java.Repeated.Contains(member.JavaName)).Select(member => !java.Members.TryGetValue(member.JavaName, out var type)
                ? At(member.JavaName, $"is a field only in .NET, {member.Name}. Java loses what it has, and never sends it")
                : type!.Matches(member.Shape) ? null : At(member.JavaName, $"is {Describe(member.Shape)} in .NET, and {type} in Java")).OfType<ContractDifference>())
            .Concat(shape.Members.SelectMany(member => java.Members.GetValueOrDefault(member.JavaName) is { } type ? Unnamed(type, member.Shape, types) : []));
    }

    private int?[] Distances(JavaOperation overload, Operation operation) => overload.Parameters.Count == operation.Parameters.Count
        ? [.. overload.Parameters.Zip(operation.Parameters, (java, own) => java.DistanceFrom(own, (type, parent) => Parents(type).Contains(parent)))]
        : [null];

    /// <summary>What Java can send where .NET has an object, which holds only what is registered.</summary>
    private IEnumerable<ContractDifference> Unnamed(JavaType java, TypeShape shape, TypeCatalogue types)
    {
        var names = java.NamesForObjects(shape).Where(_classes.ContainsKey).ToList();
        return names.Where(name => !_classes[name].IsAbstract).Union(Subclasses(names)).Where(name => types.FindJavaType(name) is null)
            .Select(name => new ContractDifference(name, "is not registered. Java can send it where .NET has an object, and that fails the call"));
    }

    /// <summary>What a provider can send in the place of a registered class.</summary>
    private IEnumerable<ContractDifference> Unregistered(TypeCatalogue types) =>
        from name in Subclasses(types.Named.Where(shape => shape.Kind == TypeKind.Bean).Select(shape => shape.JavaName))
        where types.FindJavaType(name) is null
        select new ContractDifference(name, $"is not registered, so it arrives as {Parents(name).First(parent => types.FindJavaType(parent) is not null)}. What it adds is lost");

    /// <summary>Two registered classes, of which one can be sent in the place of the other only in Java.</summary>
    private IEnumerable<ContractDifference> Underived(TypeCatalogue types) =>
        from shape in types.Named
        where shape.Kind == TypeKind.Bean
        from parent in Parents(shape.JavaName).Select(types.FindJavaType).OfType<TypeShape>()
        where !parent.Type.IsAssignableFrom(shape.Type)
        select new ContractDifference(shape.JavaName, $"derives from {parent.JavaName} only in Java. If it is sent in the place of that, the call fails");

    private IEnumerable<string> Subclasses(IEnumerable<string> parents) =>
        _classes.Where(entry => !entry.Value.IsAbstract && Parents(entry.Key).Intersect(parents).Any()).Select(entry => entry.Key);

    /// <summary>Every class and interface that it derives from, the nearest first.</summary>
    private IEnumerable<string> Parents(string name)
    {
        var (seen, open) = (new HashSet<string>(), new Queue<string>([name]));
        while (open.TryDequeue(out var next))
        {
            foreach (var parent in (_classes.GetValueOrDefault(next)?.Parents ?? []).Where(seen.Add))
            {
                open.Enqueue(parent);
                yield return parent;
            }
        }
    }

    private Action<string> Begin(string line)
    {
        var words = line.Split(' ');
        switch (words)
        {
            case ["service", var name, .. var key]:
                var service = new JavaService(new ServiceKey(name, key.FirstOrDefault() ?? "", string.Join(' ', key.Skip(1))), []);
                Once(_services.TryAdd(name, service), line);
                return text => service.Operations.Add(JavaOperation.Parse(text));
            case ["enum", var name, .. var above] when above is [] or ["extends", _, ..]:
                var members = new Dictionary<string, JavaType?>();
                Once(_classes.TryAdd(name, new JavaClass(IsEnum: true, IsAbstract: false, ParentsIn(above), members, [])), line);
                return text => Once(members.TryAdd(text, null), text);
            case ["class" or "abstract" or "interface", var name, .. var rest] when rest is [] or ["extends", _, ..]:
                var (fields, repeated) = (new Dictionary<string, JavaType?>(), new HashSet<string>());
                Once(_classes.TryAdd(name, new JavaClass(IsEnum: false, IsAbstract: words[0] != "class", ParentsIn(rest), fields, repeated)), line);
                return text =>
                {
                    var parts = text.Split(": ");
                    if (!fields.TryAdd(parts[0], parts.Length == 2 ? JavaType.Parse(parts[1]) : throw Unreadable(text)))
                    {
                        repeated.Add(parts[0]);
                    }
                };
            default:
                throw Unreadable(line);
        }
    }

    private static string Join(IEnumerable<JavaOperation> overloads) => string.Join(" and ", overloads.Select(overload => $"{overload.Name}({string.Join(", ", overload.Parameters)})"));

    /// <summary>Such as <c>extends A, B</c>.</summary>
    private static IReadOnlyList<string> ParentsIn(string[] words) => [.. words.Skip(1).Select(parent => parent.TrimEnd(','))];

    private static void Once(bool isNew, string line)
    {
        if (!isNew)
        {
            throw new FormatException($"'{line}' is there twice");
        }
    }

    /// <summary>In the words of the text, so that both sides of a difference look alike.</summary>
    private static string Describe(TypeShape shape) => shape.Kind switch
    {
        TypeKind.Bytes => "byte[]",
        TypeKind.Array => $"{Describe(shape.Element!)}[]",
        TypeKind.List => $"list{(shape.JavaName == "java.util.List" ? "" : $":{shape.JavaName}")}<{Describe(shape.Element!)}>",
        TypeKind.Set => $"set<{Describe(shape.Element!)}>",
        TypeKind.Map => $"map<{Describe(shape.Key!)}, {Describe(shape.Element!)}>",
        _ => shape.JavaName,
    };

    private static bool IsOfJava(string name) => name.StartsWith("java.", StringComparison.Ordinal) || name.StartsWith("javax.", StringComparison.Ordinal);

    private static FormatException Unreadable(string line) => new($"'{line}' is not a line of ContractText.java");

    private sealed record JavaService(ServiceKey Key, List<JavaOperation> Operations);

    /// <param name="Parents">What it extends and implements itself.</param>
    /// <param name="Members">The fields and their types, or the members of an enum.</param>
    /// <param name="Repeated">The fields that a class has in common with one that it extends.</param>
    private sealed record JavaClass(bool IsEnum, bool IsAbstract, IReadOnlyList<string> Parents, Dictionary<string, JavaType?> Members, HashSet<string> Repeated);

    private sealed record JavaOperation(string Name, IReadOnlyList<JavaType> Parameters, JavaType Result, IReadOnlyList<string> Faults)
    {
        /// <summary>Such as <c>find(java.lang.String, int): list&lt;Order&gt; throws A, B</c>.</summary>
        public static JavaOperation Parse(string line)
        {
            var (open, close) = (line.IndexOf('(', StringComparison.Ordinal), line.IndexOf("): ", StringComparison.Ordinal));
            if (open <= 0 || close < open)
            {
                throw Unreadable(line);
            }

            var parameters = line[(open + 1)..close];
            var rest = line[(close + 3)..].Split(" throws ");
            // As the arguments of a type, which have the same form
            return new(line[..open], parameters.Length == 0 ? [] : JavaType.Parse($"parameters<{parameters}>").Arguments, JavaType.Parse(rest[0]), rest.Length == 2 ? rest[1].Split(", ") : []);
        }
    }
}
