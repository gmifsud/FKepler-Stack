using System.Text;
using Kepler.Messages;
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

    [Fact, Parity("KP-CFG-04")]
    public void Pushed_settings_are_texts_by_name()
    {
        Assert.Equal(new Dictionary<string, string> { ["a"] = "é", [""] = "" }, BoardEntry.Read(BoardEntry.Write(new Dictionary<string, string> { ["a"] = "é", [""] = "" })));
        Assert.Empty(BoardEntry.Read("Mt\0\0z"u8.ToArray()));
        // The class that Java writes for some maps
        Assert.Equal(new Dictionary<string, string> { ["a"] = "b" }, BoardEntry.Read("Mt\0\u0011java.util.TreeMapS\0\u0001aS\0\u0001bz"u8.ToArray()));
    }

    [Fact, Parity("KP-CFG-04")]
    public void A_push_can_be_told_from_what_a_node_shows()
    {
        var settings = new Dictionary<string, string> { ["a"] = "é" };

        Assert.Equal("Mt\0\u0017java.util.LinkedHashMapS\0\u0001aS\0\u0001éz"u8.ToArray(), BoardEntry.WritePush(settings));
        Assert.Equal(settings, BoardEntry.Read(BoardEntry.WritePush(settings)));
        Assert.True(BoardEntry.IsPush(BoardEntry.WritePush(settings)));
        Assert.All([BoardEntry.Write(settings), [], "Mt\0\u0011java.util.TreeMapz"u8.ToArray()], shown => Assert.False(BoardEntry.IsPush(shown)));
    }

    [Theory, Parity("KP-CFG-04")]
    [InlineData("")]
    [InlineData("N")]
    [InlineData("S\0\u0001a")]
    [InlineData("Mt\0\0S\0\u0001aNz")]
    [InlineData("Mt\0\0NS\0\u0001az")]
    [InlineData("Mt\0\0S\0\u0001aI\0\0\0\u0001z")]
    [InlineData("Mt\0\0S\0\u0001aMt\0\0zz")]
    // Cut off
    [InlineData("Mt\0\0S\0\u0001aS\0\u0001b")]
    [InlineData("Mt\0\0S\0\u0001aS\0\u0005bz")]
    [InlineData("com.kepler.x=1")]
    public void Anything_else_is_refused(string pushed) => Assert.Throws<PayloadException>(() => BoardEntry.Read(Encoding.Latin1.GetBytes(pushed)));
}
