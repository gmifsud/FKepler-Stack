using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using Kepler.Configuration;

namespace Kepler.Hosting;

/// <summary>Chooses the address that this node publishes, by the Java stack's rules.</summary>
internal static class AdvertisedAddress
{
    private const string Loopback = "localhost";

    /// <exception cref="InvalidOperationException">No address satisfies the settings. Java publishes "localhost" then, which sends every other host's calls to itself.</exception>
    public static string Find(Settings settings) => Choose(
        settings,
        Dns.GetHostName(),
        NetworkInterface.GetAllNetworkInterfaces()
            .Where(network => network.OperationalStatus == OperationalStatus.Up || network.NetworkInterfaceType == NetworkInterfaceType.Loopback)
            .SelectMany(network => network.GetIPProperties().UnicastAddresses.Select(address => (network.Name, address.Address))));

    internal static string Choose(Settings settings, string hostName, IEnumerable<(string Interface, IPAddress Address)> addresses)
    {
        var check = settings.Get(KeplerKeys.AddressCheck);
        if (settings.Get(KeplerKeys.UseHostName))
        {
            return check && hostName.Equals(Loopback, StringComparison.OrdinalIgnoreCase)
                ? throw new InvalidOperationException($"This machine's name is {Loopback}, which other hosts cannot reach. {Remedy}")
                : hostName;
        }

        var pattern = Pattern(settings);
        AddressFamily? family = settings.Get(KeplerKeys.AddressPolicy) switch
        {
            "V4" => AddressFamily.InterNetwork,
            "V6" => AddressFamily.InterNetworkV6,
            "ALL" => null,
            _ => throw new InvalidSettingException(KeplerKeys.AddressPolicy.Name, "V4, V6 or ALL"),
        };
        var chosen = addresses
            .Where(candidate => pattern.IsMatch(candidate.Interface) && (family is null || candidate.Address.AddressFamily == family))
            .Select(candidate => candidate.Address)
            .OrderBy(IPAddress.IsLoopback)
            .FirstOrDefault(address => !check || IsPrivate(address));
        return chosen is not null
            // Without the scope, which means something on this machine only
            ? new IPAddress(chosen.GetAddressBytes()).ToString()
            : throw new InvalidOperationException($"No network interface has a private address to publish. {Remedy}");
    }

    private static string Remedy =>
        $"Set '{KeplerKeys.AddressPattern.Name}' to the interface to use, or '{KeplerKeys.AddressCheck.Name}' to false to publish any address, loopback included";

    /// <summary>What Java calls site-local, and the IPv6 range that replaced it.</summary>
    private static bool IsPrivate(IPAddress address) => address.AddressFamily == AddressFamily.InterNetworkV6
        ? address.IsIPv6UniqueLocal || address.IsIPv6SiteLocal
        : address.GetAddressBytes() is [10, ..] or [172, >= 16 and <= 31, ..] or [192, 168, ..];

    private static Regex Pattern(Settings settings)
    {
        try
        {
            return new Regex($"^(?:{settings.Get(KeplerKeys.AddressPattern)})$", RegexOptions.CultureInvariant);
        }
        catch (RegexParseException)
        {
            throw new InvalidSettingException(KeplerKeys.AddressPattern.Name, "a regular expression");
        }
    }
}
