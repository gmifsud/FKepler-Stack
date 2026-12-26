using System.Buffers;
using System.Globalization;
using Kepler.Contracts;
using Kepler.Hessian;
using Kepler.Messages;
using Kepler.Registry;

namespace Kepler.ZooKeeper;

/// <summary>Something that this node shows of itself. See docs/dotnet-port/wire-contract.md § Registry.</summary>
/// <param name="onPush">Null if nobody may change it.</param>
internal sealed class BoardEntry(string parent, string sid, byte[] content, Func<IReadOnlyDictionary<string, string>, IReadOnlyDictionary<string, string>>? onPush = null)
{
    private static readonly TypeCatalogue Types = new ServiceCatalogue([], [typeof(DefaultHostStatus), typeof(Dictionary<string, string>)]).Types;

    private volatile bool _isUnfinished = true;

    // A map without the name of a class
    private static ReadOnlySpan<byte> ShownStart => "Mt\0\0"u8;

    private static ReadOnlySpan<byte> PushStart => "Mt\0\u0017java.util.LinkedHashMap"u8;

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

    public Func<IReadOnlyDictionary<string, string>, IReadOnlyDictionary<string, string>>? OnPush => onPush;

    /// <summary>Whether the next pass must look at it, even if it is not time for everything. A watch can say so at any time.</summary>
    public bool IsUnfinished
    {
        get => _isUnfinished;
        set => _isUnfinished = value;
    }

    // The rest belongs to the registry's loop

    /// <summary>What it should contain.</summary>
    public byte[] Content { get; set; } = content;

    /// <summary>The last version that this node knows of. ZooKeeper counts every change from zero.</summary>
    public int Version { get; set; }

    /// <summary>Whether this node may have written the version after that one.</summary>
    public bool IsUnconfirmed { get; set; }

    /// <summary>Whether this node has tried to write it. Otherwise it can be from an earlier call of <see cref="INodeBoard.Show"/>.</summary>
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

    /// <summary>The same map under the name of another class, which no node uses for what it shows. All of them read it.</summary>
    public static byte[] WritePush(IReadOnlyDictionary<string, string> settings) => [.. PushStart, .. Write(settings).AsSpan(ShownStart.Length)];

    /// <summary>Whether the node has not answered yet. Not every sender can be recognised.</summary>
    public static bool IsPush(ReadOnlySpan<byte> data) => data.StartsWith(PushStart);

    /// <exception cref="PayloadException">It is anything else than a map from texts to texts. No object is created then.</exception>
    public static IReadOnlyDictionary<string, string> Read(ReadOnlyMemory<byte> pushed) =>
        Codec.ReadValue(pushed, Types.Shape(typeof(Dictionary<string, string>))) is Dictionary<string, string> settings && !settings.ContainsValue(null!)
            ? settings
            : throw new PayloadException("There is no text for a name, or nothing at all");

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
