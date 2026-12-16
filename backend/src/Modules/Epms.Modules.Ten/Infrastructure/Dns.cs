using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Epms.Modules.Ten.Infrastructure;

/// <summary>DNS lookups for custom-domain verification (TEN-07). Swappable for tests.</summary>
public interface IDnsResolver
{
    /// <summary>TXT strings published at <paramref name="name"/> (empty when none or on NXDOMAIN).</summary>
    Task<IReadOnlyList<string>> TxtAsync(string name, CancellationToken ct);
    /// <summary>Addresses the host resolves to (A/AAAA, following CNAMEs), empty when it doesn't resolve.</summary>
    Task<IReadOnlyList<IPAddress>> AddressesAsync(string host, CancellationToken ct);
}

/// <summary>
/// TXT over UDP to the configured server (Epms:Ten:DnsServer, else the first nameserver in /etc/resolv.conf, else 1.1.1.1); addresses through
/// the OS resolver. Minimal RFC 1035 client: random id and source port per query, answers accepted only from the server, for the exact question.
/// </summary>
public sealed class UdpDnsResolver(IOptions<TenOptions> options, ILogger<UdpDnsResolver> log) : IDnsResolver
{
    public async Task<IReadOnlyList<IPAddress>> AddressesAsync(string host, CancellationToken ct)
    {
        try { return await Dns.GetHostAddressesAsync(host, ct); }
        catch (SocketException) { return []; }
    }

    /// <summary>
    /// Two independent lookups (fresh socket, port and id each) must agree before a TXT answer counts; a spoofed or inconsistent answer
    /// yields nothing, so the domain is simply not verified.
    /// </summary>
    public async Task<IReadOnlyList<string>> TxtAsync(string name, CancellationToken ct)
    {
        var server = Server();
        var first = await LookupOnceAsync(server, name, ct);
        if (first is null) return [];
        var second = await LookupOnceAsync(server, name, ct);
        if (second is null || !DnsWire.Consistent(first, second))
        {
            log.LogWarning("TXT lookups for a custom domain disagreed; not trusted");
            return [];
        }
        return first;
    }

    /// <summary>One query; only a well-formed answer from the queried server, to the exact question, counts. Anything else is ignored until the timeout.</summary>
    private async Task<IReadOnlyList<string>?> LookupOnceAsync(IPAddress server, string name, CancellationToken ct)
    {
        try
        {
            using var udp = new UdpClient(server.AddressFamily);
            var id = (ushort)RandomNumberGenerator.GetInt32(ushort.MaxValue);
            await udp.SendAsync(DnsWire.TxtQuery(id, name), new IPEndPoint(server, 53), ct);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(3));
            while (true)
            {
                var res = await udp.ReceiveAsync(timeout.Token);
                if (!DnsWire.FromServer(res.RemoteEndPoint, server)) continue;
                var parsed = DnsWire.ParseTxt(res.Buffer, id, name);
                if (parsed is not null) return parsed;
            }
        }
        catch (Exception e) when (e is SocketException or OperationCanceledException or ArgumentException)
        {
            if (ct.IsCancellationRequested) throw;
            log.LogWarning("TXT lookup failed: {Message}", e.Message);
            return null;
        }
    }

    private IPAddress Server()
    {
        if (IPAddress.TryParse(options.Value.DnsServer, out var configured)) return configured;
        try
        {
            foreach (var line in File.ReadLines("/etc/resolv.conf"))
            {
                var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 2 && parts[0] == "nameserver" && IPAddress.TryParse(parts[1], out var ns)) return ns;
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return IPAddress.Parse("1.1.1.1");
    }
}

/// <summary>RFC 1035 wire format for a TXT question and its answers.</summary>
public static class DnsWire
{
    public static byte[] TxtQuery(ushort id, string name)
    {
        var ms = new MemoryStream();
        Span<byte> h = stackalloc byte[12];
        BinaryPrimitives.WriteUInt16BigEndian(h, id);
        BinaryPrimitives.WriteUInt16BigEndian(h[2..], 0x0100); // RD
        BinaryPrimitives.WriteUInt16BigEndian(h[4..], 1);      // QDCOUNT
        ms.Write(h);
        foreach (var label in name.TrimEnd('.').Split('.'))
        {
            var b = Encoding.ASCII.GetBytes(label);
            if (b.Length is 0 or > 63) throw new ArgumentException("bad label");
            ms.WriteByte((byte)b.Length);
            ms.Write(b);
        }
        ms.WriteByte(0);
        ms.Write([0, 16, 0, 1]); // QTYPE TXT, QCLASS IN
        return ms.ToArray();
    }

    /// <summary>Only the queried server's port 53 may answer (IPv4-mapped addresses compared as IPv4).</summary>
    public static bool FromServer(IPEndPoint from, IPAddress server) =>
        from.Port == 53 && Normalize(from.Address).Equals(Normalize(server));

    private static IPAddress Normalize(IPAddress a) => a.IsIPv4MappedToIPv6 ? a.MapToIPv4() : a;

    /// <summary>Two lookups agree when they return the same set of TXT strings.</summary>
    public static bool Consistent(IReadOnlyList<string> a, IReadOnlyList<string> b) =>
        a.Count == b.Count && a.Order(StringComparer.Ordinal).SequenceEqual(b.Order(StringComparer.Ordinal), StringComparer.Ordinal);

    /// <summary>
    /// TXT strings of a response, or null when the packet must be ignored: wrong id, not a response, truncated (TC), not exactly the question
    /// asked (name, type TXT, class IN), or malformed. RCODE errors (NXDOMAIN…) are an empty answer. Only records whose owner is the queried
    /// name or a name reached from it through the CNAME chain in the same answer are taken.
    /// </summary>
    public static IReadOnlyList<string>? ParseTxt(byte[] msg, ushort id, string expectedName)
    {
        try
        {
            if (msg.Length < 12 || BinaryPrimitives.ReadUInt16BigEndian(msg) != id) return null;
            var flags = BinaryPrimitives.ReadUInt16BigEndian(msg.AsSpan(2));
            if ((flags & 0x8000) == 0 || (flags & 0x0200) != 0 || (flags & 0x7800) != 0) return null; // not a response, truncated, not QUERY
            int qd = BinaryPrimitives.ReadUInt16BigEndian(msg.AsSpan(4)), an = BinaryPrimitives.ReadUInt16BigEndian(msg.AsSpan(6));
            if (qd != 1) return null;
            var expected = Canonical(expectedName);
            var (qname, pos) = ReadName(msg, 12);
            if (qname != expected || BinaryPrimitives.ReadUInt16BigEndian(msg.AsSpan(pos)) != 16 || BinaryPrimitives.ReadUInt16BigEndian(msg.AsSpan(pos + 2)) != 1) return null;
            pos += 4;
            if ((flags & 0x000F) != 0) return [];
            var owners = new HashSet<string>(StringComparer.Ordinal) { expected };
            var result = new List<string>();
            for (var i = 0; i < an; i++)
            {
                var (owner, p) = ReadName(msg, pos);
                var type = BinaryPrimitives.ReadUInt16BigEndian(msg.AsSpan(p));
                var cls = BinaryPrimitives.ReadUInt16BigEndian(msg.AsSpan(p + 2));
                var len = BinaryPrimitives.ReadUInt16BigEndian(msg.AsSpan(p + 8));
                var data = p + 10;
                if (data + len > msg.Length) return null;
                if (cls == 1 && owners.Contains(owner))
                {
                    if (type == 5) owners.Add(ReadName(msg, data).Name); // CNAME: its target may own the TXT
                    else if (type == 16)
                    {
                        var sb = new StringBuilder();
                        for (var q = data; q < data + len;)
                        {
                            var l = msg[q];
                            if (q + 1 + l > data + len) return null;
                            sb.Append(Encoding.UTF8.GetString(msg, q + 1, l));
                            q += 1 + l;
                        }
                        result.Add(sb.ToString());
                    }
                }
                pos = data + len;
            }
            return result;
        }
        catch (Exception e) when (e is IndexOutOfRangeException or ArgumentOutOfRangeException or FormatException)
        {
            return null;
        }
    }

    private static string Canonical(string name) => name.Trim().TrimEnd('.').ToLowerInvariant();

    /// <summary>Reads a (possibly compressed) name; returns it lower case without the trailing dot, and the position after it.</summary>
    private static (string Name, int Next) ReadName(byte[] msg, int pos)
    {
        var labels = new List<string>();
        var next = -1;
        for (var jumps = 0; ; )
        {
            var l = msg[pos];
            if (l == 0) { pos++; break; }
            if ((l & 0xC0) == 0xC0)
            {
                if (++jumps > 16) throw new FormatException("pointer loop");
                if (next < 0) next = pos + 2;
                pos = ((l & 0x3F) << 8) | msg[pos + 1];
                continue;
            }
            if ((l & 0xC0) != 0) throw new FormatException("bad label");
            labels.Add(Encoding.ASCII.GetString(msg, pos + 1, l));
            pos += 1 + l;
        }
        return (string.Join('.', labels).ToLowerInvariant(), next < 0 ? pos : next);
    }
}

/// <summary>Managed TLS certificate for a verified custom domain (cert-manager in Kubernetes).</summary>
public interface ICertificateIssuer
{
    Task RequestAsync(Guid tenantId, string domain, CancellationToken ct);
    /// <summary>"issued", "pending" or "failed".</summary>
    Task<string> StatusAsync(Guid tenantId, string domain, CancellationToken ct);
}

/// <summary>
/// Development stand-in for cert-manager: a requested certificate counts as issued. Outside Development nothing reports "issued" until the
/// cert-manager status adapter lands (M23), so a domain stays "issuing" and never resolves without a real certificate.
/// </summary>
public sealed class DevCertificateIssuer(Microsoft.Extensions.Hosting.IHostEnvironment env) : ICertificateIssuer
{
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> Requested = new();
    public Task RequestAsync(Guid tenantId, string domain, CancellationToken ct) { Requested[$"{tenantId}:{domain}"] = true; return Task.CompletedTask; }
    public Task<string> StatusAsync(Guid tenantId, string domain, CancellationToken ct) =>
        Task.FromResult(Microsoft.Extensions.Hosting.HostEnvironmentEnvExtensions.IsDevelopment(env) && Requested.ContainsKey($"{tenantId}:{domain}") ? "issued" : "pending");
}
