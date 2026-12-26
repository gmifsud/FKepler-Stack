using System.Buffers;
using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using Kepler.Contracts;
using Kepler.Messages;

namespace Kepler.Hessian;

/// <param name="Drift">Hears of what is not read because the types do not have it.</param>
internal sealed record Readable(TypeCatalogue Types, ContractDrift? Drift = null);

/// <summary>Creates values. The target type decides what is created. A type name from the peer only selects among registered types.</summary>
/// <param name="unknownAsMaps">Whether an object whose type is not registered may become a map of its fields.</param>
internal sealed class ValueReader(HessianReader reader, Readable known, bool unknownAsMaps = false)
{
    /// <summary>The largest collection created at its declared size. A peer can declare more items than it sends.</summary>
    private const int MaxInitialCapacity = 64;

    private readonly StringBuilder _text = new();
    private readonly ArrayBufferWriter<byte> _bytes = new();
    // By slot. Not a dictionary, because the peer chooses the slots and could make them collide
    private readonly List<object?> _values = [];
    private readonly Dictionary<(int Slot, Type Type), object> _otherTypes = [];
    // The digits of a BigInteger, by the slot of the int[] that holds them. Boxed
    private readonly List<object?> _magnitudes = [];
    private int _created;

    public object? Read(TypeShape target)
    {
        _bytes.ResetWrittenCount();
        var token = reader.Read(_text.Clear(), _bytes);
        switch (token.Kind)
        {
            case TokenKind.Null:
                return target.AllowsNull ? null : throw new PayloadException($"Null for {target}");
            case TokenKind.Reference:
                return Resolve((int)token.Integer, target);
            // Something that contains this value is being read again
            case TokenKind.List or TokenKind.Map or TokenKind.Object when TryKnown(token.Slot, target, out var known):
                reader.SkipRest(token);
                return known;
            case TokenKind.List or TokenKind.Map or TokenKind.Object:
                reader.Enter();
                var value = token.Kind == TokenKind.List ? ReadList(token, target) : ReadObject(token, target);
                reader.Leave();
                reader.Ended(token);
                Remember(token.Slot, target, value);
                return value;
            default:
                return Scalar(token, target);
        }
    }

    /// <summary>Reads an exception.</summary>
    /// <param name="faults">The exceptions that are recreated. Any other becomes a description.</param>
    public RemoteFailure ReadFailure(IReadOnlyList<TypeShape> faults)
    {
        var token = reader.Read();
        if (token.Kind is not (TokenKind.Map or TokenKind.Object))
        {
            throw new PayloadException("A failure without an exception");
        }

        reader.Enter();
        if (faults.FirstOrDefault(fault => fault.JavaName == token.TypeName) is { } declared)
        {
            var fault = ReadFault(token, declared, declared, out var text);
            return new RemoteFailure(token.TypeName, text, Fault: fault);
        }

        string? message = null;
        string? code = null;
        for (var done = 0; NextField(token, done) is { } field; done++)
        {
            switch (field)
            {
                case JavaNames.MessageField:
                    message = reader.ReadNullableString();
                    break;
                // Other Java exceptions can have a field with this name and another type
                case JavaNames.CodeField when RemoteFailure.HasCode(token.TypeName):
                    code = reader.ReadNullableString();
                    break;
                default:
                    reader.Skip();
                    break;
            }
        }

        reader.Leave();
        return new RemoteFailure(token.TypeName, message, code);
    }

    private object? Resolve(int slot, TypeShape target)
    {
        // If it is not known, it was passed over with an unknown field, or created for a target of another type
        return TryKnown(slot, target, out var value) ? value : reader.ReadAgain(slot, () =>
        {
            reader.Enter();
            var again = Read(target);
            reader.Leave();
            return again;
        });
    }

    private bool TryKnown(int slot, TypeShape target, [NotNullWhen(true)] out object? value) =>
        ((value = At(_values, slot)) is not null && Fits(value, target.Type)) || _otherTypes.TryGetValue((slot, target.Type), out value);

    /// <summary>
    /// Whether a value serves for a target. .NET passes a string[] off as an object[] and as an IList of objects, but it cannot hold an object.
    /// </summary>
    private static bool Fits(object value, Type target) =>
        value.GetType() == target || target == typeof(object) || (value is not Array && target.IsInstanceOfType(value));

    private static object? At(List<object?> table, int slot) => slot < table.Count ? table[slot] : null;

    private static void Put(List<object?> table, int slot, object value)
    {
        if (table.Count <= slot)
        {
            CollectionsMarshal.SetCount(table, slot + 1);
        }

        table[slot] = value;
    }

    /// <summary>Call as soon as the value exists, so that one inside it can refer to it.</summary>
    private void Remember(int slot, TypeShape target, object value)
    {
        var known = At(_values, slot);
        if (known is null)
        {
            Put(_values, slot, value);
        }

        var isNew = known is null || (!ReferenceEquals(known, value) && _otherTypes.TryAdd((slot, target.Type), value));
        // One value on the wire can be read as several types, so the reader's own limit does not cover this
        if (isNew && ++_created > HessianReader.MaxObjects)
        {
            throw new PayloadException($"More than {HessianReader.MaxObjects} objects");
        }
    }

    private object Scalar(in Token token, TypeShape target) => (target.Kind, token.Kind) switch
    {
        (TypeKind.Boolean or TypeKind.Any, TokenKind.Boolean) => token.Integer != 0,
        (TypeKind.Int32, TokenKind.Int32 or TokenKind.Int64) => checked((int)token.Integer),
        (TypeKind.Any, TokenKind.Int32) => (int)token.Integer,
        (TypeKind.Int64, TokenKind.Int32 or TokenKind.Int64) or (TypeKind.Any, TokenKind.Int64) => token.Integer,
        // Hessian 1 has no smaller integers and no float
        (TypeKind.SByte, TokenKind.Int32) => checked((sbyte)token.Integer),
        (TypeKind.Int16, TokenKind.Int32) => checked((short)token.Integer),
        (TypeKind.Single, TokenKind.Double) => (float)token.Number,
        (TypeKind.Double or TypeKind.Any, TokenKind.Double) => token.Number,
        (TypeKind.Double, TokenKind.Int32) => (double)token.Integer,
        (TypeKind.Instant or TypeKind.Any, TokenKind.Instant) => DateTimeOffset.FromUnixTimeMilliseconds(token.Integer),
        (TypeKind.String or TypeKind.Any, TokenKind.String) => _text.ToString(),
        (TypeKind.Char, TokenKind.String) when _text.Length == 1 => _text[0],
        (TypeKind.Bytes or TypeKind.Any, TokenKind.Binary) => _bytes.WrittenSpan.ToArray(),
        _ => throw Mismatch(token.Kind.ToString(), target),
    };

    private object ReadList(in Token token, TypeShape target)
    {
        var shape = target.Kind switch
        {
            TypeKind.Array or TypeKind.List or TypeKind.Set => target,
            TypeKind.Any => known.Types.UntypedList,
            _ => throw Mismatch($"a list {token.TypeName}", target),
        };
        var operations = shape.Collection!;
        if (shape.Kind == TypeKind.Array)
        {
            // An array needs its size at once, and the peer's own statement cannot be trusted
            var start = reader.Here;
            var count = 0;
            for (; reader.HasMore(token, count); count++)
            {
                reader.Skip();
            }

            reader.Return(start);
            var array = operations.Create(count);
            Remember(token.Slot, target, array);
            for (var done = 0; reader.HasMore(token, done); done++)
            {
                operations.Add(array, done, Read(shape.Element!));
            }

            return array;
        }

        var collection = operations.Create(Math.Clamp(token.Count, 0, MaxInitialCapacity));
        Remember(token.Slot, target, collection);
        for (var done = 0; reader.HasMore(token, done); done++)
        {
            operations.Add(collection, null, Read(shape.Element!));
        }

        return collection;
    }

    private object ReadObject(in Token token, TypeShape target)
    {
        if (JavaNames.Find(token.TypeName) is not JavaNames.WellKnown.None and var wellKnown)
        {
            var (kind, value) = ReadWellKnown(wellKnown, token);
            return target.Kind == kind || target.Kind == TypeKind.Any ? value : throw Mismatch(token.TypeName, target);
        }

        if (unknownAsMaps && target.Kind == TypeKind.Any && !IsPlainMap(token) && known.Types.FindJavaType(token.TypeName) is null)
        {
            // Both forms have a name. A map can have keys of any type, and the fields of an object are strings in either form
            return token.Kind == TokenKind.Map ? ReadMap(token, known.Types.UntypedMap, target) : ReadFields(token, target);
        }

        var shape = target.Kind switch
        {
            TypeKind.Map when token.Kind == TokenKind.Map => target,
            TypeKind.Bean or TypeKind.Enum or TypeKind.Fault => Specific(token.TypeName, target),
            TypeKind.Any => known.Types.FindJavaType(token.TypeName)
                ?? (IsPlainMap(token)
                    ? known.Types.UntypedMap
                    : throw new PayloadException($"{token.TypeName} is not a registered type")),
            _ => throw Mismatch($"an object {token.TypeName}", target),
        };
        return shape.Kind switch
        {
            TypeKind.Map => ReadMap(token, shape, target),
            TypeKind.Enum => ReadEnum(token, shape),
            TypeKind.Fault => ReadFault(token, shape, target, out _),
            _ => ReadBean(token, shape, target),
        };
    }

    private static bool IsPlainMap(in Token token) =>
        token.Kind == TokenKind.Map && (token.TypeName.Length == 0 || token.TypeName.StartsWith("java.util.", StringComparison.Ordinal));

    /// <summary>The registered type if the peer sent a subtype of the target. Like Java, takes an unknown name as the target itself.</summary>
    private TypeShape Specific(string javaName, TypeShape target)
    {
        if (javaName == target.JavaName)
        {
            return target;
        }

        if (known.Types.FindJavaType(javaName) is not { } sent)
        {
            known.Drift?.Report(MismatchKind.UnknownClass, target, javaName.Length == 0 ? JavaNames.HashMap : javaName);
            return target;
        }

        return target.Type.IsAssignableFrom(sent.Type) ? sent : throw Mismatch(javaName, target);
    }

    private object ReadMap(in Token token, TypeShape shape, TypeShape target)
    {
        var map = shape.Collection!.Create(0);
        Remember(token.Slot, target, map);
        for (var done = 0; reader.HasMore(token, done); done++)
        {
            var key = Read(shape.Key!) ?? throw new PayloadException("A map has a null key");
            shape.Collection.Add(map, key, Read(shape.Element!));
        }

        return map;
    }

    private object ReadFields(in Token token, TypeShape target)
    {
        var fields = known.Types.UntypedMap.Collection!.Create(0);
        Remember(token.Slot, target, fields);
        for (var done = 0; NextField(token, done) is { } field; done++)
        {
            known.Types.UntypedMap.Collection.Add(fields, field, Read(target));
        }

        return fields;
    }

    private object ReadEnum(in Token token, TypeShape shape)
    {
        string? name = null;
        for (var done = 0; NextField(token, done) is { } field; done++)
        {
            if (field == JavaNames.NameField)
            {
                name = reader.ReadString();
            }
            else
            {
                reader.Skip();
            }
        }

        return name is not null && shape.EnumValues.TryGetValue(name, out var value) ? value : throw new PayloadException($"{shape} has no member {name}");
    }

    private object ReadBean(in Token token, TypeShape shape, TypeShape target)
    {
        var bean = shape.Create!();
        Remember(token.Slot, target, bean);
        ReadMembers(token, shape, bean);
        return bean;
    }

    private void ReadMembers(in Token token, TypeShape shape, object value)
    {
        // Of an unknown class, the class has been reported. That it has more fields follows from that, but not that it has fewer
        var added = token.TypeName == shape.JavaName ? known.Drift : null;
        Span<bool> seen = stackalloc bool[known.Drift is null ? 0 : shape.Members.Count];
        for (var done = 0; NextField(token, done) is { } field; done++)
        {
            if (shape.FindMember(field) is { } member)
            {
                if (known.Drift is not null)
                {
                    seen[member.Index] = true;
                }

                member.SetValue(value, Read(member.Shape));
            }
            else
            {
                if (added is not null && !(shape.Kind == TypeKind.Fault && JavaNames.IsOfThrowable(field)))
                {
                    added.Report(MismatchKind.UnknownField, shape, field);
                }

                reader.Skip();
            }
        }

        for (var index = 0; index < seen.Length; index++)
        {
            if (!seen[index])
            {
                known.Drift!.Report(MismatchKind.MissingField, shape, shape.Members[index].JavaName);
            }
        }
    }

    private Exception ReadFault(in Token token, TypeShape shape, TypeShape target, out string? message)
    {
        // An exception is created with its message, which can follow fields that refer to the exception
        message = null;
        var start = reader.Here;
        for (var done = 0; NextField(token, done) is { } field; done++)
        {
            if (field == JavaNames.MessageField)
            {
                message = reader.ReadNullableString();
            }
            else
            {
                reader.Skip();
            }
        }

        reader.Return(start);
        var fault = shape.CreateFault!(message);
        Remember(token.Slot, target, fault);
        ReadMembers(token, shape, fault);
        return fault;
    }

    private (TypeKind Kind, object Value) ReadWellKnown(JavaNames.WellKnown type, in Token token)
    {
        string? text = null;
        long? integer = null;
        double? number = null;
        BigInteger? magnitude = null;
        for (var done = 0; NextField(token, done) is { } field; done++)
        {
            switch (field)
            {
                case JavaNames.MagnitudeField when type == JavaNames.WellKnown.BigInteger:
                    magnitude = ReadMagnitude();
                    break;
                case JavaNames.ValueField or JavaNames.HandleField or JavaNames.SignField:
                    var value = reader.Read(_text.Clear());
                    reader.SkipRest(value);
                    text = value.Kind == TokenKind.String ? _text.ToString() : null;
                    integer = value.Kind is TokenKind.Int32 or TokenKind.Instant ? value.Integer : null;
                    number = value.Kind == TokenKind.Double ? value.Number : null;
                    break;
                default:
                    reader.Skip();
                    break;
            }
        }

        return type switch
        {
            JavaNames.WellKnown.SByte when integer is { } value => (TypeKind.SByte, checked((sbyte)value)),
            JavaNames.WellKnown.Int16 when integer is { } value => (TypeKind.Int16, checked((short)value)),
            JavaNames.WellKnown.Single when number is { } value => (TypeKind.Single, (float)value),
            JavaNames.WellKnown.Instant when integer is { } value => (TypeKind.Instant, DateTimeOffset.FromUnixTimeMilliseconds(value)),
            JavaNames.WellKnown.LocalDateTime when integer is { } value => (TypeKind.LocalDateTime, Numbers.LocalDateTime(value)),
            JavaNames.WellKnown.Decimal when text is not null => (TypeKind.Decimal, JavaText.ParseDecimal(text)),
            JavaNames.WellKnown.BigInteger when integer is { } sign && magnitude is { } value =>
                // Negation shares the digits
                (TypeKind.BigInteger, sign < 0 ? -value : sign == 0 ? BigInteger.Zero : value),
            _ => throw new PayloadException($"{token.TypeName} has no usable value"),
        };
    }

    /// <summary>
    /// Reads an <c>int[]</c>. A number and its negation share one, so it can be a reference. It is kept as a number,
    /// because every number with the same digits then shares them.
    /// </summary>
    private BigInteger ReadMagnitude()
    {
        var token = reader.Read();
        if (token.Kind != TokenKind.Reference)
        {
            return ReadMagnitudeItems(token);
        }

        var slot = (int)token.Integer;
        return At(_magnitudes, slot) is BigInteger known ? known : reader.ReadAgain(slot, () => ReadMagnitudeItems(reader.Read()));
    }

    private BigInteger ReadMagnitudeItems(in Token token)
    {
        if (token.Kind != TokenKind.List)
        {
            throw new PayloadException("A BigInteger has no magnitude");
        }

        var bytes = new ArrayBufferWriter<byte>();
        for (var done = 0; reader.HasMore(token, done); done++)
        {
            BinaryPrimitives.WriteInt32BigEndian(bytes.GetSpan(4), reader.ReadInt32());
            bytes.Advance(4);
            if (bytes.WrittenCount > Numbers.MaxMagnitude)
            {
                throw Numbers.TooLarge();
            }
        }

        var magnitude = new BigInteger(bytes.WrittenSpan, isUnsigned: true, isBigEndian: true);
        Put(_magnitudes, token.Slot, magnitude);
        return magnitude;
    }

    /// <summary>The name of the next field of an object, whose value follows. Null at the end.</summary>
    private string? NextField(in Token token, int done)
    {
        if (!reader.HasMore(token, done))
        {
            return null;
        }

        return token.Kind == TokenKind.Object ? token.Fields[done] : reader.ReadString();
    }

    private static PayloadException Mismatch(string sent, TypeShape target) => new($"{sent} does not fit {target}");
}
