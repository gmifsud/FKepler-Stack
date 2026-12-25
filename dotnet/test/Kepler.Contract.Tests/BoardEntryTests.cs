using System.Text;
using Kepler.Registry;
using Kepler.ZooKeeper;

namespace Kepler.Contract.Tests;

/// <summary>The bytes of a node's own entries. Whether Java reads them is up to the interoperability tests.</summary>
public class BoardEntryTests
{
    [Fact, Parity("KP-OBS-05")]
    public void The_status_has_the_class_and_the_fields_of_Java()
    {
        var text = Encoding.UTF8.GetString(BoardEntry.Write(new NodeStatus("sid-1", "42", "10.0.0.1", 9876, "team", "shop", new Dictionary<string, object> { ["app_uptime"] = 5L })));

        Assert.StartsWith("Mt\0&com.kepler.host.impl.DefaultHostStatus", text, StringComparison.Ordinal);
        Assert.All(["sid", "sid-1", "pid", "42", "host", "10.0.0.1", "port", "9876", "group", "team", "application", "shop", "status", "app_uptime"], part => Assert.Contains($"S\0{(char)part.Length}{part}", text, StringComparison.Ordinal));
    }
}
