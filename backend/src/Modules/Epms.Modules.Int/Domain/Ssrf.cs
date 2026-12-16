using System.Net;
using System.Net.Sockets;

namespace Epms.Modules.Int.Domain;

/// <summary>
/// SSRF guard rules (API-06, COM-03). Outbound targets must be HTTPS, carry no credentials in the URL, and resolve only to public unicast
/// addresses; private, loopback, link-local (incl. cloud metadata 169.254.169.254), CGNAT, multicast, reserved and documentation ranges are
/// refused, also when hidden inside IPv4-mapped / NAT64 / 6to4 IPv6 forms. On-prem, a host on the tenant allow-list may resolve to a private
/// address. The address check runs again at connect time on the resolved IP (DNS rebinding) and redirects are never followed.
/// </summary>
public static class SsrfRules
{
    public sealed record Verdict(bool Allowed, string? Code)
    {
        public static readonly Verdict Ok = new(true, null);
        public static Verdict Deny(string code) => new(false, code);
    }

    private static readonly (IPAddress Net, int Bits)[] BlockedV4 =
    [
        (IPAddress.Parse("0.0.0.0"), 8), (IPAddress.Parse("10.0.0.0"), 8), (IPAddress.Parse("100.64.0.0"), 10), (IPAddress.Parse("127.0.0.0"), 8),
        (IPAddress.Parse("169.254.0.0"), 16), (IPAddress.Parse("172.16.0.0"), 12), (IPAddress.Parse("192.0.0.0"), 24), (IPAddress.Parse("192.0.2.0"), 24),
        (IPAddress.Parse("192.88.99.0"), 24), (IPAddress.Parse("192.168.0.0"), 16), (IPAddress.Parse("198.18.0.0"), 15),
        (IPAddress.Parse("198.51.100.0"), 24), (IPAddress.Parse("203.0.113.0"), 24), (IPAddress.Parse("224.0.0.0"), 4), (IPAddress.Parse("240.0.0.0"), 4),
    ];

    private static readonly (IPAddress Net, int Bits)[] BlockedV6 =
    [
        (IPAddress.Parse("::"), 128), (IPAddress.Parse("::1"), 128), (IPAddress.Parse("fc00::"), 7), (IPAddress.Parse("fe80::"), 10),
        (IPAddress.Parse("fec0::"), 10), (IPAddress.Parse("ff00::"), 8), (IPAddress.Parse("2001:db8::"), 32), (IPAddress.Parse("100::"), 64),
        (IPAddress.Parse("2001::"), 32), // Teredo
    ];

    /// <summary>True when the address must never be reached from SaaS (private, internal, metadata, reserved).</summary>
    public static bool IsBlocked(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6) return IsBlocked(ip.MapToIPv4());
        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
        {
            var b = ip.GetAddressBytes();
            // NAT64 64:ff9b::/96 and 6to4 2002::/16 embed an IPv4 address.
            if (b[0] == 0x00 && b[1] == 0x64 && b[2] == 0xff && b[3] == 0x9b && b[4..12].All(x => x == 0)) return IsBlocked(new IPAddress(b[12..16]));
            if (b[0] == 0x20 && b[1] == 0x02) return IsBlocked(new IPAddress(b[2..6]));
            // IPv4-compatible ::a.b.c.d (deprecated) also counts.
            if (b[..12].All(x => x == 0)) return true;
            return BlockedV6.Any(n => InRange(ip, n.Net, n.Bits));
        }
        if (ip.AddressFamily == AddressFamily.InterNetwork)
            return ip.Equals(IPAddress.Broadcast) || BlockedV4.Any(n => InRange(ip, n.Net, n.Bits));
        return true;
    }

    public static bool InRange(IPAddress ip, IPAddress network, int bits)
    {
        if (ip.AddressFamily != network.AddressFamily) return false;
        var a = ip.GetAddressBytes();
        var n = network.GetAddressBytes();
        var full = bits / 8;
        for (var i = 0; i < full; i++) if (a[i] != n[i]) return false;
        var rest = bits % 8;
        if (rest == 0) return true;
        var mask = (byte)(0xFF << (8 - rest));
        return (a[full] & mask) == (n[full] & mask);
    }

    /// <summary>Host matches an allow-list entry: exact name, <c>*.suffix</c>, or an IP / CIDR for IP literals.</summary>
    public static bool HostAllowed(string host, IReadOnlyCollection<string> allowList)
    {
        host = host.TrimEnd('.').ToLowerInvariant();
        foreach (var raw in allowList)
        {
            var entry = raw.Trim().TrimEnd('.').ToLowerInvariant();
            if (entry.Length == 0) continue;
            if (entry == host) return true;
            if (entry.StartsWith("*.", StringComparison.Ordinal) && host.EndsWith(entry[1..], StringComparison.Ordinal)) return true;
            if (entry.Contains('/') && IPAddress.TryParse(host, out var ip))
            {
                var parts = entry.Split('/');
                if (IPAddress.TryParse(parts[0], out var net) && int.TryParse(parts[1], out var bits) && InRange(ip, net, bits)) return true;
            }
        }
        return false;
    }

    /// <summary>
    /// Static checks on the URL before any DNS lookup: scheme (HTTPS; plain HTTP only for an on-prem allow-listed host), no userinfo, a host,
    /// a normal port, and for an IP literal the address rules.
    /// </summary>
    public static Verdict CheckUrl(string? url, OutboundPolicy policy)
    {
        if (string.IsNullOrWhiteSpace(url) || url.Length > 2000 || !Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri)) return Verdict.Deny("url_invalid");
        var allowListed = policy.AllowList.Count > 0 && HostAllowed(uri.IdnHost, policy.AllowList);
        if (uri.Scheme != Uri.UriSchemeHttps && !(uri.Scheme == Uri.UriSchemeHttp && policy.OnPrem && allowListed)) return Verdict.Deny("url_not_https");
        if (!string.IsNullOrEmpty(uri.UserInfo)) return Verdict.Deny("url_has_credentials");
        if (string.IsNullOrEmpty(uri.IdnHost) || uri.IdnHost == "localhost" || uri.IdnHost.EndsWith(".localhost", StringComparison.Ordinal))
            return policy.OnPrem && allowListed ? Verdict.Ok : Verdict.Deny("url_not_allowed");
        if (policy.AllowList.Count > 0 && policy.EnforceAllowList && !allowListed) return Verdict.Deny("host_not_allowed");
        if (IPAddress.TryParse(uri.IdnHost.Trim('[', ']'), out var literal)) return CheckAddress(literal, uri.IdnHost, policy);
        return Verdict.Ok;
    }

    /// <summary>An on-prem proxy may be private, but never loopback, link-local (cloud metadata), multicast or unspecified.</summary>
    public static bool ProxyAddressAllowed(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (IPAddress.IsLoopback(ip) || ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any) || ip.Equals(IPAddress.Broadcast)) return false;
        if (ip.AddressFamily == AddressFamily.InterNetwork)
            return !InRange(ip, IPAddress.Parse("169.254.0.0"), 16) && !InRange(ip, IPAddress.Parse("224.0.0.0"), 4) && !InRange(ip, IPAddress.Parse("0.0.0.0"), 8);
        return !InRange(ip, IPAddress.Parse("fe80::"), 10) && !InRange(ip, IPAddress.Parse("ff00::"), 8);
    }

    /// <summary>Checks one resolved address of <paramref name="host"/>.</summary>
    public static Verdict CheckAddress(IPAddress ip, string host, OutboundPolicy policy)
    {
        if (!IsBlocked(ip)) return Verdict.Ok;
        return policy.OnPrem && HostAllowed(host.Trim('[', ']'), policy.AllowList) ? Verdict.Ok : Verdict.Deny("url_not_allowed");
    }
}

/// <summary>
/// Outbound policy for one tenant (COM-03). <see cref="OnPrem"/> comes from the deployment; the allow-list from the tenant's proxy settings.
/// With <see cref="EnforceAllowList"/> (on-prem with a list) every target must be on it.
/// </summary>
public sealed record OutboundPolicy(bool OnPrem, bool AirGapped, IReadOnlyCollection<string> AllowList, string? ProxyUrl, IReadOnlyCollection<string> NoProxy)
{
    public bool EnforceAllowList => OnPrem && AllowList.Count > 0;
    public static readonly OutboundPolicy SaaS = new(false, false, [], null, []);
}
