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
/// the OS resolver. Minimal RFC 1035 client: one question, random id, answers matched by id, compression pointers followed.
/// </summary>
public sealed class UdpDnsResolver(IOptions<TenOptions> options, ILogger<UdpDnsResolver> log) : IDnsResolver
{
    public async Task<IReadOnlyList<IPAddress>> AddressesAsync(string host, CancellationToken ct)
    {
        try { return await Dns.GetHostAddressesAsync(host, ct); }
        catch (SocketException) { return []; }
    }

    public async Task<IReadOnlyList<string>> TxtAsync(string name, CancellationToken ct)
    {
        var server = Server();
        try
        {
            using var udp = new UdpClient(server.AddressFamily);
            var id = (ushort)RandomNumberGenerator.GetInt32(ushort.MaxValue);
            var query = DnsWire.TxtQuery(id, name);
            await udp.SendAsync(query, new IPEndPoint(server, 53), ct);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(3));
            var res = await udp.ReceiveAsync(timeout.Token);
            return DnsWire.ParseTxt(res.Buffer, id);
        }
        catch (Exception e) when (e is SocketException or OperationCanceledException or FormatException or IndexOutOfRangeException or ArgumentException)
        {
            if (ct.IsCancellationRequested) throw;
            log.LogWarning("TXT lookup failed: {Message}", e.Message);
            return [];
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

    public static IReadOnlyList<string> ParseTxt(byte[] msg, ushort id)
    {
        if (msg.Length < 12 || BinaryPrimitives.ReadUInt16BigEndian(msg) != id) return [];
        var flags = BinaryPrimitives.ReadUInt16BigEndian(msg.AsSpan(2));
        if ((flags & 0x8000) == 0 || (flags & 0x000F) != 0) return []; // not a response, or an error / NXDOMAIN
        int qd = BinaryPrimitives.ReadUInt16BigEndian(msg.AsSpan(4)), an = BinaryPrimitives.ReadUInt16BigEndian(msg.AsSpan(6));
        var pos = 12;
        for (var i = 0; i < qd; i++) { pos = SkipName(msg, pos) + 4; }
        var result = new List<string>();
        for (var i = 0; i < an; i++)
        {
            pos = SkipName(msg, pos);
            var type = BinaryPrimitives.ReadUInt16BigEndian(msg.AsSpan(pos));
            var len = BinaryPrimitives.ReadUInt16BigEndian(msg.AsSpan(pos + 8));
            var data = pos + 10;
            if (data + len > msg.Length) return result;
            if (type == 16)
            {
                // One TXT record = one or more <length><bytes> strings, joined.
                var sb = new StringBuilder();
                for (var p = data; p < data + len;)
                {
                    var l = msg[p];
                    if (p + 1 + l > data + len) break;
                    sb.Append(Encoding.UTF8.GetString(msg, p + 1, l));
                    p += 1 + l;
                }
                result.Add(sb.ToString());
            }
            pos = data + len;
        }
        return result;
    }

    private static int SkipName(byte[] msg, int pos)
    {
        while (true)
        {
            var l = msg[pos];
            if (l == 0) return pos + 1;
            if ((l & 0xC0) == 0xC0) return pos + 2;
            pos += 1 + l;
        }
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
