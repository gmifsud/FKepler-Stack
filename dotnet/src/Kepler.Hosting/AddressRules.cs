using System.Net;
using Kepler.Configuration;

namespace Kepler.Hosting;

/// <summary>Addresses and ranges from a setting.</summary>
internal static class AddressRules
{
    // Java writes [one][another]
    private static readonly char[] Separators = ['[', ']', ',', ' '];

    /// <returns>Whether a peer, given as <c>address:port</c>, is in the list.</returns>
    public static Func<string, bool> Parse(SettingKey<string> key, string list)
    {
        var networks = list.Split(Separators, StringSplitOptions.RemoveEmptyEntries).Select(entry => Network(key, entry)).ToList();
        return networks.Count == 0
            ? throw Invalid(key)
            // Without a readable address there is no telling whether a rule applies
            : peer => !IPEndPoint.TryParse(peer, out var end) || networks.Exists(network => network.Contains(Plain(end.Address)));
    }

    private static IPNetwork Network(SettingKey<string> key, string entry) =>
        IPAddress.TryParse(entry, out var address) ? new IPNetwork(Plain(address), Plain(address).GetAddressBytes().Length * 8)
        : IPNetwork.TryParse(entry, out var network) ? network
        : throw Invalid(key);

    /// <summary>A socket for both versions shows IPv4 peers as ::ffff:1.2.3.4.</summary>
    private static IPAddress Plain(IPAddress address) => address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;

    private static InvalidSettingException Invalid(SettingKey<string> key) =>
        new(key.Name, "a list of IP addresses or ranges, such as 10.0.0.7,10.1.0.0/16. Unlike Java, .NET does not look up host names, because whoever owns an address decides what its name is");
}
