using System.Buffers;
using System.Net;
using Kepler.Contracts;
using Kepler.Hessian;
using Kepler.Messages;
using Kepler.Registry;

namespace Kepler.ZooKeeper;

/// <summary>The content of an instance's node. See docs/dotnet-port/wire-contract.md § Registry.</summary>
internal static class InstanceNode
{
    /// <summary>Java writes this constant and never reads it.</summary>
    private const int Feature = 1;

    private static readonly TypeCatalogue Types = new ServiceCatalogue([], [typeof(ZkSerial)]).Types;
    private static readonly TypeShape Shape = Types.Shape(typeof(ZkSerial));

    // Java always uses its default format here, whatever format its calls use
    private static readonly HessianCodec Codec = new(HessianVersion.Hessian1, Types);

    public static byte[] Write(Instance instance)
    {
        var output = new ArrayBufferWriter<byte>();
        Codec.WriteValue(output, Shape, new ZkSerial
        {
            Service = instance.Service.Name,
            Version = instance.Service.Version,
            Catalog = instance.Service.Catalog,
            Host = new ServerHost
            {
                Sid = instance.Id.Sid,
                Local = new DefaultHost
                {
                    Host = instance.Id.Host,
                    Port = instance.Id.Port,
                    Pid = instance.Id.ProcessId,
                    Tag = instance.Tag,
                    Priority = instance.Weight,
                    Location = instance.Location,
                    Token = instance.Token,
                    Name = instance.Application,
                    Group = instance.Group,
                    Feature = Feature,
                },
            },
        });
        return output.WrittenSpan.ToArray();
    }

    /// <param name="service">The service that the node's path names.</param>
    /// <exception cref="PayloadException">The node is not a usable instance of the service.</exception>
    public static Instance Read(ReadOnlyMemory<byte> payload, ServiceKey service)
    {
        if (Codec.ReadValue(payload, Shape) is not ZkSerial { Host: { Local: { } local, Sid: { } sid } } node)
        {
            throw new PayloadException("The node has no host or sid");
        }

        if (local is not { Host.Length: > 0, Pid: not null, Port: > 0 and <= IPEndPoint.MaxPort })
        {
            throw new PayloadException($"The node has no address or process: {local.Host}:{local.Port}");
        }

        // Java files the instance under whatever service the content names, so a wrong node would receive another service's calls
        if (string.IsNullOrWhiteSpace(node.Service) || new ServiceKey(node.Service, node.Version ?? "", node.Catalog ?? "") != service)
        {
            throw new PayloadException($"The node is for {node.Service}/{node.Version}({node.Catalog})");
        }

        return new Instance(service, new InstanceId(local.Host, local.Port, local.Pid, sid))
        {
            Tag = local.Tag ?? "",
            Weight = Math.Max(0, local.Priority),
            Location = local.Location ?? "",
            Token = local.Token ?? "",
            Application = local.Name ?? "",
            Group = local.Group ?? "",
        };
    }

    [KeplerType("com.kepler.zookeeper.ZkSerial")]
    internal sealed class ZkSerial
    {
        public string? Version { get; set; }

        public string? Catalog { get; set; }

        public string? Service { get; set; }

        public ServerHost? Host { get; set; }
    }

    [KeplerType("com.kepler.host.impl.ServerHost")]
    internal sealed class ServerHost
    {
        public string? Sid { get; set; }

        public DefaultHost? Local { get; set; }
    }

    [KeplerType("com.kepler.host.impl.DefaultHost")]
    internal sealed class DefaultHost
    {
        public int Port { get; set; }

        public int Feature { get; set; }

        public int Priority { get; set; }

        public string? Pid { get; set; }

        public string? Tag { get; set; }

        public string? Host { get; set; }

        public string? Name { get; set; }

        public string? Token { get; set; }

        public string? Group { get; set; }

        public string? Location { get; set; }
    }
}
