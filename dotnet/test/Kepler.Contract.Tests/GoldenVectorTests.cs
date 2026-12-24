using System.Buffers;
using Kepler.Calls;
using Kepler.Contracts;
using Kepler.Hessian;
using Kepler.Messages;

namespace Kepler.Contract.Tests;

/// <summary>Decodes bytes that live Java nodes sent. See docs/dotnet-port/golden-vectors.txt.</summary>
public class GoldenVectorTests
{
    private static readonly Dictionary<string, byte[]> Vectors = File.ReadLines(Repository.PathOf("docs", "dotnet-port", "golden-vectors.txt"))
        .Where(line => !line.StartsWith('#') && line.Length > 0).Select(line => line.Split('\t'))
        .ToDictionary(cells => cells[0], cells => Convert.FromHexString(cells[2]));

    private static readonly TypeCatalogue Types = new ServiceCatalogue([typeof(IOracleService)], GenericClient.WireTypes).Types;

    private const string OrderText = "Order(Id=42:Int64, Total=19.90m, State=Paid:OrderState, When=1766448000000ms, Lines=[\"a\", \"b\"], Quantities={\"a\"=2:Int32})";

    /// <summary>Request, service, operation, the argument types that the scan reports, the parameter types, and the arguments.</summary>
    public static TheoryData<string, string, string, string, Type[], string> Requests => new()
    {
        { "H1-REQ-ECHO", "oracle.EchoService/1.2.3(cat)", "echo", "java.lang.String", [typeof(string)], "[\"hi\"]" },
        { "H1-REQ-ADD", "oracle.EchoService/1.2.3(cat)", "add", "java.lang.Integer java.lang.Integer", [typeof(int), typeof(int)], "[2:Int32, 3:Int32]" },
        { "H1-REQ-ORDER", "oracle.EchoService/1.2.3(cat)", "order", "oracle.Order java.util.List", [typeof(Order), typeof(IReadOnlyList<string>)], $"[{OrderText}, [\"x\", \"y\"]]" },
        { "H1-REQ-SHARED-REF", "probe.ProbeService/1.0.0", "order", "oracle.Order ", [typeof(Order), typeof(Order)], $"[{OrderText}, {OrderText}]" },
        { "H1-REQ-SHORT", "probe.ProbeService/1.0.0", "pshort", "short", [typeof(short)], "[7:Int16]" },
        { "H1-REQ-EMOJI", "probe.ProbeService/1.0.0", "text", "java.lang.String", [typeof(string)], "[\"\U0001F600\"]" },
        { "H1-REQ-HEADERS", "probe.ProbeService/1.0.0", "text", "java.lang.String", [typeof(string)], "[\"hi\"]" },
        { "H2-REQ-EMOJI", "probe.ProbeService/1.0.0", "text", "java.lang.String", [typeof(string)], "[\"\U0001F600\"]" },
        { "H2-REQ-BYTE", "probe.ProbeService/1.0.0", "bbyte", "java.lang.Byte", [typeof(sbyte?)], "[7:SByte]" },
        { "H2-REQ-SHARED-REF", "probe.ProbeService/1.0.0", "order", "oracle.Order ", [typeof(Order), typeof(Order)], $"[{OrderText}, {OrderText}]" },
    };

    [Theory, Parity("KP-WIRE-02", "KP-WIRE-03", "KP-INV-02")]
    [MemberData(nameof(Requests))]
    public void Reads_a_request(string id, string service, string operation, string scannedTypes, Type[] parameters, string arguments)
    {
        var (codec, payload) = Open(id);

        var scanned = codec.ScanRequest(payload);
        var values = codec.ReadArguments(payload, [.. parameters.Select(Types.Shape)]);

        Assert.Equal((service, operation, scannedTypes), ($"{scanned.Head.Service}", scanned.Head.Operation, string.Join(' ', scanned.ArgumentTypes)));
        Assert.Equal(arguments, Values.Describe(values));
        Assert.Equal(4, scanned.Head.Correlation.Length);
    }

    /// <summary>Java declares the same type for both forms.</summary>
    [Theory, Parity("KP-WIRE-02", "KP-WIRE-03")]
    [InlineData("H1-REQ-GENERIC-ARRAY", "com.kepler.generic.reflect.impl.DelegateArgs")]
    [InlineData("H1-REQ-GENERIC-MAP", "com.kepler.generic.reflect.impl.DelegateArgs")]
    public void Reads_a_generic_request(string id, string type)
    {
        var (codec, payload) = Open(id);

        var scanned = codec.ScanRequest(payload);

        Assert.Equal([type], scanned.ArgumentTypes);
        Assert.Equal("generic_reflect", scanned.Head.Headers["com.kepler.generic.reflect.impl.defaultdelegate.delegate"]);
        Assert.Contains(Assert.Single(codec.ReadArguments(payload, [Types.Untyped]))!.GetType(), GenericClient.WireTypes);
    }

    [Fact, Parity("KP-WIRE-02")]
    public void Reads_the_headers()
    {
        var (codec, payload) = Open("H1-REQ-HEADERS");

        var headers = codec.ScanRequest(payload).Head.Headers;

        Assert.Equal(["com.kepler.host.host.tag", "span", "start_time", "trace"], headers.Keys.Order(StringComparer.Ordinal));
        Assert.Equal("blue", headers["com.kepler.host.host.tag"]);
    }

    [Theory, Parity("KP-WIRE-02", "KP-WIRE-03")]
    [InlineData("H1-RSP-ECHO", typeof(string), "\"echo:hi\"")]
    [InlineData("H1-RSP-VOID", null, "null")]
    [InlineData("H2-RSP-FLOAT", typeof(float?), "1.5S")]
    [InlineData("H2-RSP-FLOAT", typeof(object), "1.5S")]
    public void Reads_a_result(string id, Type? type, string expected)
    {
        var (codec, payload) = Open(id);

        Assert.True(codec.ScanReply(payload).Succeeded);
        Assert.Equal(expected, Values.Describe(codec.ReadResult(payload, type is null ? null : Types.Shape(type))));
    }

    [Theory, Parity("KP-WIRE-02", "KP-WIRE-03")]
    [InlineData("H1-RSP-FAIL-JDK", "java.lang.IllegalStateException", "bad")]
    [InlineData("H1-RSP-FAIL-KEPLER", "com.kepler.KeplerRemoteException", "class probe.ProbeImpl$Custom (cust) ")]
    [InlineData("H2-RSP-FAIL-KEPLER", "com.kepler.KeplerRemoteException", "class probe.ProbeImpl$Custom (cust) ")]
    public void Reads_a_failure(string id, string type, string message)
    {
        var (codec, payload) = Open(id);

        Assert.False(codec.ScanReply(payload).Succeeded);
        Assert.Equal(new RemoteFailure(type, message), codec.ReadFailure(payload, []));
    }

    /// <summary>Vectors whose bytes have only one correct form.</summary>
    [Theory, Parity("KP-WIRE-02", "KP-WIRE-03", "KP-WIRE-09")]
    [InlineData("H1-REQ-ECHO", typeof(string))]
    [InlineData("H1-REQ-ADD", typeof(int), typeof(int))]
    [InlineData("H1-REQ-SHORT", typeof(short))]
    [InlineData("H1-REQ-EMOJI", typeof(string))]
    [InlineData("H2-REQ-EMOJI", typeof(string))]
    [InlineData("H2-REQ-BYTE", typeof(sbyte?))]
    public void Writes_the_bytes_that_Java_writes(string id, params Type[] parameters)
    {
        var (codec, payload) = Open(id);
        TypeShape[] shapes = [.. parameters.Select(Types.Shape)];
        var output = new ArrayBufferWriter<byte>();

        codec.WriteRequest(output, codec.ScanRequest(payload).Head, shapes, codec.ReadArguments(payload, shapes));

        Assert.Equal(Convert.ToHexString(payload.Span), Convert.ToHexString(output.WrittenSpan));
    }

    [Fact]
    public void Every_Hessian_vector_is_used()
    {
        string[] used = [.. Requests.Select(row => row.Data.Item1), "H1-REQ-GENERIC-ARRAY", "H1-REQ-GENERIC-MAP", "H1-RSP-ECHO", "H1-RSP-VOID", "H2-RSP-FLOAT", "H1-RSP-FAIL-JDK", "H1-RSP-FAIL-KEPLER", "H2-RSP-FAIL-KEPLER"];

        Assert.Empty(Vectors.Keys.Where(id => id.StartsWith('H')).Except(used));
    }

    private static (HessianCodec Codec, ReadOnlyMemory<byte> Payload) Open(string id)
    {
        var frame = Vectors[id];
        return (new HessianCodec((HessianVersion)frame[0], Types), frame.AsMemory(1));
    }
}
