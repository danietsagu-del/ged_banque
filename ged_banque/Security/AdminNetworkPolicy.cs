using System.Net;
using ged_banque.Options;
using Microsoft.Extensions.Options;

namespace ged_banque.Security;

/// <summary>Q11: administrator logins are only accepted from the internal networks (<c>Security:AdminAllowedNetworks</c>).</summary>
public interface IAdminNetworkPolicy
{
    bool IsAllowed(IPAddress? address);
}

public sealed class AdminNetworkPolicy(IOptions<SecurityOptions> options) : IAdminNetworkPolicy
{
    public bool IsAllowed(IPAddress? address)
    {
        var settings = options.Value;
        if (settings.AdminNetworkRestriction != AdminNetworkRestrictionMode.Enforced) return true; // Development only

        if (address is null) return false;
        var normalized = address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;

        foreach (var text in settings.AdminAllowedNetworks)
            if (IPNetwork.TryParse(text, out var network) && network.Contains(normalized))
                return true;

        return false;
    }
}
