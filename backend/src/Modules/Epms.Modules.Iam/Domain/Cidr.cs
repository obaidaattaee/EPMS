using System.Net;
using System.Net.Sockets;

namespace Epms.Modules.Iam.Domain;

/// <summary>CIDR blocks for the IP allow-list (IAM-07).</summary>
public sealed record CidrBlock(IPAddress Network, int PrefixLength)
{
    public static bool TryParse(string text, out CidrBlock? block)
    {
        block = null;
        var s = text.Trim();
        var slash = s.IndexOf('/');
        var addr = slash < 0 ? s : s[..slash];
        if (!IPAddress.TryParse(addr, out var ip)) return false;
        var max = ip.AddressFamily == AddressFamily.InterNetwork ? 32 : 128;
        var prefix = max;
        if (slash >= 0 && (!int.TryParse(s[(slash + 1)..], out prefix) || prefix < 0 || prefix > max)) return false;
        block = new CidrBlock(Mask(ip, prefix), prefix);
        return true;
    }

    public bool Contains(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        return address.AddressFamily == Network.AddressFamily && Mask(address, PrefixLength).Equals(Network);
    }

    public override string ToString() => $"{Network}/{PrefixLength}";

    private static IPAddress Mask(IPAddress ip, int prefix)
    {
        var bytes = ip.GetAddressBytes();
        for (var i = 0; i < bytes.Length; i++)
        {
            var bits = Math.Clamp(prefix - i * 8, 0, 8);
            bytes[i] &= (byte)(0xFF << (8 - bits));
        }
        return new IPAddress(bytes);
    }

    /// <summary>Parses one CIDR per line. Returns the 1-based numbers of invalid lines.</summary>
    public static (IReadOnlyList<CidrBlock> Blocks, IReadOnlyList<int> InvalidLines) ParseList(IEnumerable<string> lines)
    {
        var blocks = new List<CidrBlock>();
        var bad = new List<int>();
        var n = 0;
        foreach (var raw in lines)
        {
            n++;
            if (string.IsNullOrWhiteSpace(raw)) continue;
            if (TryParse(raw, out var b)) blocks.Add(b!); else bad.Add(n);
        }
        return (blocks, bad);
    }

    public static bool Allowed(IReadOnlyList<CidrBlock> allowList, IPAddress? address) =>
        allowList.Count == 0 || (address is not null && allowList.Any(b => b.Contains(address)));
}
