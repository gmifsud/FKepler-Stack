using Kepler.Configuration;
using Kepler.Hosting;

namespace Kepler.Core.Tests;

public class AddressRulesTests
{
    private static readonly SettingKey<string> Key = SettingKey.Text("a.list", "");

    [Theory, Parity("KP-SEC-03")]
    [InlineData("10.0.0.7", "10.0.0.7:5000", true)]
    [InlineData("10.0.0.7", "10.0.0.70:5000", false)]
    [InlineData("[10.0.0.7][10.0.0.8]", "10.0.0.8:1", true)]
    [InlineData("10.0.0.7, 10.1.0.0/16", "10.1.200.3:1", true)]
    [InlineData("10.1.0.0/16", "10.2.0.1:1", false)]
    [InlineData("10.1.0.0/16", "[::ffff:10.1.0.1]:80", true)]
    [InlineData("::ffff:10.1.0.1", "10.1.0.1:80", true)]
    [InlineData("fd00::/8", "[fd12::1]:80", true)]
    [InlineData("10.1.0.0/16", "somewhere", true)]
    public void A_peer_is_compared_by_its_address(string list, string peer, bool expected) => Assert.Equal(expected, AddressRules.Parse(Key, list)(peer));

    [Theory, Parity("KP-SEC-03")]
    [InlineData("")]
    [InlineData("[build-7.example.org]")]
    [InlineData("10.0.0.7,10.1.0.0/40")]
    public void A_list_that_would_refuse_nobody_or_somebody_else_is_an_error(string list) =>
        Assert.Contains("a.list", Assert.Throws<InvalidSettingException>(() => AddressRules.Parse(Key, list)).Message, StringComparison.Ordinal);
}
