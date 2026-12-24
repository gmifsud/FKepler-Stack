using System.Buffers;
using System.Buffers.Binary;
using System.Globalization;
using System.Numerics;
using Kepler.Contracts;
using Kepler.Messages;

namespace Kepler.Hessian;

/// <summary>Writes values in the form that the Java stack expects of the corresponding Java type.</summary>
internal sealed class ValueWriter(HessianVersion version, HessianWriter writer, TypeCatalogue types)
{
    private static readonly string[] ValueFields = [JavaNames.ValueField];
    private static readonly string[] NameFields = [JavaNames.NameField];
    private static readonly string[] HandleFields = [JavaNames.HandleField];
    private static readonly string[] BigIntegerFields = [JavaNames.SignField, JavaNames.MagnitudeField];

    /// <param name="boxed">
    /// Whether Java holds the value as an object: an argument, a result or an item of a collection. A primitive is one only
    /// as a field or an array item. Hessian 2 writes the two differently for byte, short and float.
    /// </param>
    public void Write(TypeShape declared, object? value, bool boxed = true)
    {
        if (value is null)
        {
            writer.Null();
            return;
        }

        // The place decides, not the value: a short in a field for any object is a Short
        boxed |= declared.AllowsNull;
        var shape = Actual(declared, value);
        switch (shape.Kind)
        {
            case TypeKind.Boolean:
                writer.Boolean((bool)value);
                break;
            case TypeKind.SByte:
                Small(JavaNames.ByteHandle, (sbyte)value, boxed);
                break;
            case TypeKind.Int16:
                Small(JavaNames.ShortHandle, (short)value, boxed);
                break;
            case TypeKind.Int32:
                writer.Int32((int)value);
                break;
            case TypeKind.Int64:
                writer.Int64((long)value);
                break;
            case TypeKind.Single:
                Single((float)value, boxed);
                break;
            case TypeKind.Double:
                writer.Double((double)value);
                break;
            case TypeKind.Char:
                writer.String([(char)value]);
                break;
            case TypeKind.String:
                writer.String((string)value);
                break;
            case TypeKind.Bytes:
                writer.Binary((byte[])value);
                break;
            case TypeKind.Instant:
                writer.Instant(((DateTimeOffset)value).ToUnixTimeMilliseconds());
                break;
            case TypeKind.LocalDateTime:
                BeginField(JavaNames.LocalDateTime, ValueFields);
                writer.Instant(Numbers.LocalDateTime((DateTime)value));
                writer.EndObject();
                break;
            case TypeKind.Decimal:
                BeginField(JavaNames.BigDecimal, ValueFields);
                writer.String(((decimal)value).ToString(CultureInfo.InvariantCulture));
                writer.EndObject();
                break;
            case TypeKind.BigInteger:
                BigInteger((BigInteger)value);
                break;
            case TypeKind.Enum:
                BeginField(shape.JavaName, NameFields);
                writer.String(shape.EnumNames.TryGetValue(value, out var name) ? name : throw new PayloadException($"{shape} has no member for {value}"));
                writer.EndObject();
                break;
            default:
                // A value that contains itself is written as a reference, so only real nesting counts
                if (!writer.TryReference(value))
                {
                    Container(shape, value);
                }

                break;
        }
    }

    /// <summary>Writes an exception that Java can throw.</summary>
    public void WriteFailure(RemoteFailure failure)
    {
        if (failure.Fault is null)
        {
            Throwable(failure.JavaType, failure.Message, failure.Code, null, null);
            return;
        }

        // The caller knows the declared type, and may not know what a service derives from it
        var shape = types.FindNearest(failure.Fault.GetType()) ?? throw new PayloadException($"{failure.Fault.GetType()} is not a registered fault");
        if (failure.JavaType == RemoteFailure.KeplerGenericException)
        {
            GenericFault(failure, shape);
            return;
        }

        writer.TryReference(failure.Fault);
        // Its members already hold every field that its type declares
        Throwable(shape.JavaName, failure.Message, null, shape, failure.Fault);
    }

    /// <summary>For a caller that has no class for the exception. Java's <c>KeplerGenericException</c> describes it.</summary>
    private void GenericFault(RemoteFailure failure, TypeShape shape)
    {
        BeginThrowable(failure.JavaType, failure.Message, [JavaNames.ClassesField, JavaNames.FieldsField]);
        writer.Field(JavaNames.ClassesField);
        var names = new List<string>();
        for (var type = shape.Type; type is not null; type = type.BaseType)
        {
            if (types.Find(type) is { Kind: TypeKind.Fault } fault)
            {
                names.Add(fault.JavaName);
            }
        }

        writer.BeginList(null, names.Count);
        names.ForEach(name => writer.String(name));
        writer.EndList();
        writer.Field(JavaNames.FieldsField);
        writer.BeginMap();
        foreach (var member in shape.Members)
        {
            writer.String(member.JavaName);
            Write(member.Shape, member.GetValue(failure.Fault!));
        }

        writer.EndMap();
        writer.EndObject();
    }

    private void Throwable(string javaType, string? message, string? code, TypeShape? shape, object? fault)
    {
        BeginThrowable(javaType, message, [.. code is null ? Array.Empty<string>() : [JavaNames.CodeField], .. shape?.MemberNames ?? []]);
        if (code is not null)
        {
            writer.Field(JavaNames.CodeField);
            writer.String(code);
        }

        foreach (var member in shape?.Members ?? [])
        {
            writer.Field(member.JavaName);
            Write(member.Shape, member.GetValue(fault!), boxed: false);
        }

        writer.EndObject();
    }

    /// <param name="others">The fields that follow.</param>
    private void BeginThrowable(string javaType, string? message, IReadOnlyList<string> others)
    {
        writer.BeginObject(javaType, [JavaNames.MessageField, JavaNames.StackTraceField, .. others]);
        writer.Field(JavaNames.MessageField);
        Write(types.Shape(typeof(string)), message);
        // Java fails to print an exception whose stack trace is null
        writer.Field(JavaNames.StackTraceField);
        writer.BeginList(JavaNames.StackTrace, 0);
        writer.EndList();
    }

    /// <summary>The shape to write: the declared one, unless it allows other types.</summary>
    private TypeShape Actual(TypeShape declared, object value)
    {
        var allowsSubtypes = declared.Kind == TypeKind.Any || (declared.Kind is TypeKind.Bean or TypeKind.Fault && value.GetType() != declared.Type);
        return allowsSubtypes
            ? types.Find(value.GetType()) is { Kind: not TypeKind.Any } actual ? actual : throw new PayloadException($"{value.GetType()} is not a registered type")
            : declared;
    }

    private void Container(TypeShape shape, object value)
    {
        if (shape.Kind == TypeKind.Bean)
        {
            Object(shape, value);
            return;
        }

        if (shape.Kind == TypeKind.Fault)
        {
            Throwable(shape.JavaName, ((Exception)value).Message, null, shape, value);
            return;
        }

        var items = shape.Collection!.Items(value);
        if (shape.Kind == TypeKind.Map)
        {
            writer.BeginMap();
            foreach (var (key, item) in items)
            {
                Write(shape.Key!, key);
                Write(shape.Element!, item);
            }

            writer.EndMap();
            return;
        }

        writer.BeginList(
            shape.Kind switch
            {
                TypeKind.Array => JavaNames.ArrayOf(shape.Element!),
                // Java reads an untyped list as an ArrayList, which is not a Set
                TypeKind.Set => JavaNames.HashSet,
                _ => null,
            },
            items.Count);
        foreach (var (_, item) in items)
        {
            Write(shape.Element!, item, boxed: shape.Kind != TypeKind.Array);
        }

        writer.EndList();
    }

    private void Object(TypeShape shape, object value)
    {
        writer.BeginObject(shape.JavaName, shape.MemberNames);
        foreach (var member in shape.Members)
        {
            writer.Field(member.JavaName);
            Write(member.Shape, member.GetValue(value), boxed: false);
        }

        writer.EndObject();
    }

    private void Small(string handle, int value, bool boxed)
    {
        if (version == HessianVersion.Hessian1 || !boxed)
        {
            writer.Int32(value);
            return;
        }

        BeginField(handle, HandleFields);
        writer.Int32(value);
        writer.EndObject();
    }

    private void Single(float value, bool boxed)
    {
        if (version == HessianVersion.Hessian1 || !boxed)
        {
            writer.Double(value);
            return;
        }

        BeginField(JavaNames.FloatHandle, HandleFields);
        writer.Double(value);
        writer.EndObject();
    }

    private void BigInteger(BigInteger value)
    {
        if (System.Numerics.BigInteger.Abs(value).GetByteCount(isUnsigned: true) > Numbers.MaxMagnitude)
        {
            throw Numbers.TooLarge();
        }

        writer.BeginObject(JavaNames.BigInteger, BigIntegerFields);
        writer.Field(JavaNames.SignField);
        writer.Int32(value.Sign);
        writer.Field(JavaNames.MagnitudeField);
        // Java keeps the magnitude as big-endian ints without leading zeros
        var bytes = System.Numerics.BigInteger.Abs(value).ToByteArray(isUnsigned: true, isBigEndian: true);
        var length = value.IsZero ? 0 : (bytes.Length + 3) / 4;
        var padded = new byte[length * 4];
        if (length > 0)
        {
            bytes.CopyTo(padded, padded.Length - bytes.Length);
        }

        writer.BeginList(JavaNames.Array + "int", length);
        for (var index = 0; index < length; index++)
        {
            writer.Int32(BinaryPrimitives.ReadInt32BigEndian(padded.AsSpan(index * 4)));
        }

        writer.EndList();
        writer.EndObject();
    }

    private void BeginField(string type, string[] fields)
    {
        writer.BeginObject(type, fields);
        writer.Field(fields[0]);
    }
}
