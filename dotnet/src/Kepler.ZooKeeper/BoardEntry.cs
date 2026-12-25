using System.Buffers;
using System.Globalization;
using Kepler.Contracts;
using Kepler.Hessian;
using Kepler.Registry;

namespace Kepler.ZooKeeper;

/// <summary>Something that this node shows of itself. See docs/dotnet-port/wire-contract.md § Registry.</summary>
internal sealed class BoardEntry(string parent, string sid, byte[] content)
{
    private static readonly TypeCatalogue Types = new ServiceCatalogue([], [typeof(DefaultHostStatus), typeof(Dictionary<string, string>)]).Types;

    // Java always uses its default format here, whatever format its calls use
    private static readonly HessianCodec Codec = new(HessianVersion.Hessian1, Types);

    /// <summary>Why the entry is not there.</summary>
    internal enum Problem
    {
        None,
        Taken,
        Permanent,
        Refused,
    }

    public string Parent => parent;

    public string Sid => sid;

    public string Path { get; } = $"{parent}/{sid}";

    /// <summary>What it should contain.</summary>
    public byte[] Content => content;

    // The rest belongs to the registry's loop

    /// <summary>Whether the next pass must look at it, even if it is not time for everything.</summary>
    public bool IsUnfinished { get; set; } = true;

    /// <summary>Whether this node has written it. Otherwise it can be from an earlier call of <see cref="INodeBoard.Show"/>.</summary>
    public bool IsWritten { get; set; }

    /// <summary>What has been logged.</summary>
    public Problem Known { get; set; }

    public static byte[] Write(NodeStatus status) => Write(new DefaultHostStatus
    {
        Sid = status.Sid,
        Pid = status.ProcessId,
        Host = status.Host,
        Port = status.Port.ToString(CultureInfo.InvariantCulture),
        Group = status.Group,
        Application = status.Application,
        Status = status.Facts.ToDictionary(fact => fact.Key, fact => (object?)fact.Value),
    });

    public static byte[] Write(IReadOnlyDictionary<string, string> settings) => Write(settings.ToDictionary());

    private static byte[] Write<T>(T value)
    {
        var output = new ArrayBufferWriter<byte>();
        Codec.WriteValue(output, Types.Shape(typeof(T)), value);
        return output.WrittenSpan.ToArray();
    }

    [KeplerType("com.kepler.host.impl.DefaultHostStatus")]
    internal sealed class DefaultHostStatus
    {
        public string? Sid { get; set; }

        public string? Pid { get; set; }

        public string? Host { get; set; }

        /// <summary>A text in Java.</summary>
        public string? Port { get; set; }

        public string? Group { get; set; }

        public string? Application { get; set; }

        public Dictionary<string, object?>? Status { get; set; }
    }
}
