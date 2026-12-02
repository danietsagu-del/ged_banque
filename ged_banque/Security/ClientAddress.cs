using System.Net;
using System.Net.Sockets;

namespace ged_banque.Security;

/// <summary>One canonical text form of a client address, so that 10.0.0.5 and ::ffff:10.0.0.5 are the same client everywhere.</summary>
public static class ClientAddress
{
    public static string Normalize(IPAddress? address) => address is null ? "unknown" : address.MapToIPv6().ToString();

    /// <summary>
    /// The key that counts attempts from one client in the rate limits. An IPv4 address (or its IPv6 transcription) is its own key;
    /// a native IPv6 address is counted by its /64 network, because one device holds a whole /64 and could change address at
    /// every attempt. The exact address (<see cref="Normalize"/>) stays the one written in the audit and the alerts.
    /// </summary>
    public static string RateLimitKey(IPAddress? address)
    {
        if (address is null) return "unknown";
        if (address.AddressFamily == AddressFamily.InterNetwork || address.IsIPv4MappedToIPv6) return Normalize(address);

        var bytes = address.GetAddressBytes();
        Array.Clear(bytes, 8, 8);
        return new IPAddress(bytes).ToString() + "/64";
    }
}
