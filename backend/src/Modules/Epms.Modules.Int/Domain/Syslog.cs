using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;

namespace Epms.Modules.Int.Domain;

/// <summary>One audit event as shipped to the SIEM (AUD-06): who, what, which object, when, and the chain hash. Never before/after bodies.</summary>
public sealed record SiemEvent(long Seq, Guid Id, DateTimeOffset At, string? ActorId, string ActorType, string Action, string ObjectType, string ObjectId,
    string Hash, string? Ip, string? TraceId);

/// <summary>
/// RFC 5424 messages with a JSON payload (MSG) and RFC 5425/6587 octet-counting framing ("LEN SP MSG") for syslog over TLS.
/// Facility local0 (16), severity informational (6) → PRI 134.
/// </summary>
public static class SyslogFormatter
{
    public const int Pri = 16 * 8 + 6;

    public static string Message(SiemEvent e, string tenant, string hostName, string appName = "epms")
    {
        var json = Json(e, tenant).ToJsonString();
        var ts = e.At.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'", CultureInfo.InvariantCulture);
        // HEADER: <PRI>VERSION TIMESTAMP HOSTNAME APP-NAME PROCID MSGID; STRUCTURED-DATA with the tenant and seq; then the JSON message.
        var sd = $"[epms@32473 tenant=\"{SdEscape(tenant)}\" seq=\"{e.Seq.ToString(CultureInfo.InvariantCulture)}\"]";
        return $"<{Pri}>1 {ts} {Token(hostName)} {Token(appName)} - {Token(e.Action, 32)} {sd} {json}";
    }

    public static JsonObject Json(SiemEvent e, string tenant) => new()
    {
        ["tenant"] = tenant,
        ["seq"] = e.Seq,
        ["id"] = e.Id,
        ["time"] = e.At.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
        ["actor"] = new JsonObject { ["id"] = e.ActorId, ["type"] = e.ActorType },
        ["action"] = e.Action,
        ["object"] = new JsonObject { ["type"] = e.ObjectType, ["id"] = e.ObjectId },
        ["ip"] = e.Ip,
        ["traceId"] = e.TraceId,
        ["hash"] = e.Hash,
    };

    /// <summary>Octet-counting frame: the byte length of the UTF-8 message, a space, the message.</summary>
    public static byte[] Frame(string message)
    {
        var bytes = Encoding.UTF8.GetBytes(message);
        return [.. Encoding.ASCII.GetBytes(bytes.Length.ToString(CultureInfo.InvariantCulture) + " "), .. bytes];
    }

    /// <summary>HEADER fields are printable US-ASCII without spaces, at most <paramref name="max"/> characters; empty is "-".</summary>
    public static string Token(string? s, int max = 48)
    {
        if (string.IsNullOrEmpty(s)) return "-";
        var sb = new StringBuilder();
        foreach (var ch in s) if (ch is > (char)32 and < (char)127) sb.Append(ch);
        var r = sb.Length == 0 ? "-" : sb.ToString();
        return r.Length > max ? r[..max] : r;
    }

    /// <summary>SD-PARAM values escape '"', '\' and ']'.</summary>
    public static string SdEscape(string s) => s.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("]", "\\]");
}
