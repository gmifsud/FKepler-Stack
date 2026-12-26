using System.Buffers;
using Kepler.Contracts;
using Kepler.Hessian;
using Kepler.Messages;

namespace Kepler.Interop.Tests;

[KeplerService("oracle.Values")]
public interface IValuesContract
{
    Task EverythingAsync(Everything value);
}

/// <summary>Random values must survive a trip through Java's codec, which decodes them into real Java objects.</summary>
public class CodecDifferentialTests
{
    private const int Count = 1000;
    private const int Seed = 20261223;

    [Theory, Parity("KP-WIRE-02", "KP-WIRE-03", "KP-WIRE-08", "KP-WIRE-10")]
    [InlineData(HessianVersion.Hessian1)]
    [InlineData(HessianVersion.Hessian2)]
    public async Task Random_values_survive_Java(HessianVersion version)
    {
        var types = new ServiceCatalogue([typeof(IOracleService), typeof(IValuesContract)]).Types;
        var codec = new HessianCodec(version, types);
        var shape = types.Shape(typeof(Everything));
        var head = new RequestHead(new ServiceKey("oracle.Values", "1", "c"), "everything", new byte[] { 0, 0, 0, 1 }, new Dictionary<string, string?> { ["k"] = "v" });
        var random = new Random(Seed);
        var values = Enumerable.Range(0, Count).Select(_ => Values.Random(shape, random, keepsSmallTypes: version == HessianVersion.Hessian2) ?? new Everything()).ToList();
        var file = Path.GetTempFileName();
        try
        {
            await File.WriteAllLinesAsync(file, values.Select(value =>
            {
                var output = new ArrayBufferWriter<byte>();
                codec.WriteRequest(output, head, [shape], [value]);
                return Convert.ToHexString(output.WrittenSpan);
            }), TestContext.Current.CancellationToken);

            var lines = await Oracle.CodecAsync((int)version, file);

            Assert.DoesNotContain(lines, line => line.StartsWith("ERR", StringComparison.Ordinal));
            Assert.Equal((2 * Count) + 1, lines.Count);
            // Java writes a fraction of a second correctly, although it reads one wrongly
            var local = Convert.FromHexString(lines[^1]["LOCAL ".Length..]);
            Assert.Equal(new DateTime(2026, 1, 2, 3, 4, 5, 123, DateTimeKind.Unspecified), codec.ReadResult(local, types.Shape(typeof(DateTime))));
            for (var index = 0; index < Count; index++)
            {
                var expected = Values.Describe(values[index]);
                var request = Convert.FromHexString(lines[2 * index]["REQ ".Length..]);
                var reply = Convert.FromHexString(lines[(2 * index) + 1]["RSP ".Length..]);
                Assert.Equal(expected, Values.Describe(codec.ReadArguments(request, [shape])[0]));
                Assert.Equal(expected, Values.Describe(codec.ReadResult(reply, shape)));
                Assert.Equal((head.Service, head.Operation), (codec.ScanRequest(request).Head.Service, codec.ScanRequest(request).Head.Operation));
            }
        }
        finally
        {
            File.Delete(file);
        }
    }
}
