using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace Irregulars.Core.Feed;

/// <summary>Who may use the feed: devices on the home network that know the access code.</summary>
public static class FeedAccess
{
    // Crockford base32: no I, L, O or U, so codes are easy to read off a screen and type on a tablet.
    private const string Alphabet = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";

    /// <summary>A new 80-bit access code like "7KQ2-MX9D-4RTB-ZP3N".</summary>
    public static string NewCode()
    {
        var bytes = RandomNumberGenerator.GetBytes(16);
        var chars = new char[16];
        for (var i = 0; i < 16; i++) chars[i] = Alphabet[bytes[i] & 31];
        var s = new string(chars);
        return $"{s[..4]}-{s[4..8]}-{s[8..12]}-{s[12..]}";
    }

    /// <summary>Uppercase, no dashes or spaces, so "7kq2 mx9d…" matches "7KQ2-MX9D-…".</summary>
    public static string Normalize(string? code) =>
        new((code ?? "").Where(char.IsLetterOrDigit).Select(char.ToUpperInvariant).ToArray());

    /// <summary>Constant-time comparison of a presented code with the expected one.</summary>
    public static bool Matches(string? presented, string expected)
    {
        var a = Encoding.ASCII.GetBytes(Normalize(presented));
        var b = Encoding.ASCII.GetBytes(Normalize(expected));
        return b.Length > 0 && CryptographicOperations.FixedTimeEquals(a, b);
    }

    /// <summary>
    /// True for this PC and private home-network addresses (10/8, 172.16/12, 192.168/16, link-local,
    /// IPv6 unique-local/link-local). Anything routed in from the internet is refused even with the code.
    /// </summary>
    public static bool IsLocalNetwork(IPAddress? ip)
    {
        if (ip is null) return false;
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (IPAddress.IsLoopback(ip)) return true;

        if (ip.AddressFamily == AddressFamily.InterNetwork)
        {
            var b = ip.GetAddressBytes();
            return b[0] == 10
                || (b[0] == 172 && b[1] is >= 16 and <= 31)
                || (b[0] == 192 && b[1] == 168)
                || (b[0] == 169 && b[1] == 254);
        }
        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
            return ip.IsIPv6LinkLocal || ip.IsIPv6UniqueLocal;
        return false;
    }

    /// <summary>This PC's home-network IPv4 addresses, with the adapter name, best first.</summary>
    public static IReadOnlyList<(string Address, string Adapter)> LanAddresses()
    {
        var list = new List<(string, string, int)>();
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up) continue;
                if (nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
                var props = nic.GetIPProperties();
                // Virtual adapters (Hyper-V, WSL, VPNs) rarely reach a tablet; rank them last.
                var virt = nic.Description.Contains("Virtual", StringComparison.OrdinalIgnoreCase) ||
                           nic.Name.StartsWith("vEthernet", StringComparison.OrdinalIgnoreCase);
                var rank = (props.GatewayAddresses.Count > 0 ? 0 : 2) + (virt ? 4 : 0);
                foreach (var a in props.UnicastAddresses)
                    if (a.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a.Address) &&
                        IsLocalNetwork(a.Address))
                        list.Add((a.Address.ToString(), nic.Name, rank));
            }
        }
        catch (NetworkInformationException) { }
        return list.OrderBy(x => x.Item3).Select(x => (x.Item1, x.Item2)).ToList();
    }
}
