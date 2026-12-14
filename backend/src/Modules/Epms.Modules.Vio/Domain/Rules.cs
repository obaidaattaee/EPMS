using System.Security.Cryptography;
using System.Text;
using Konscious.Security.Cryptography;

namespace Epms.Modules.Vio.Domain;

/// <summary>
/// Case keys (VIO-02). <c>VC-XXXX-XXXX</c>: 8 symbols from a 32-letter alphabet without 0/O/1/I = 40 bits from a CSPRNG (the spec's
/// <c>VC-XXXX-NN</c> has 30 bits, below its own ≥ 40-bit rule; the rule wins, D-M16-2). People type the key, so case, spaces and dashes
/// don't matter when it is checked.
/// </summary>
public static class CaseKeys
{
    public const string Alphabet = "23456789ABCDEFGHJKLMNPQRSTUVWXYZ";
    public const int Symbols = 8;
    public static readonly double EntropyBits = Symbols * Math.Log2(Alphabet.Length);

    public static string Generate()
    {
        Span<byte> bytes = stackalloc byte[Symbols];
        RandomNumberGenerator.Fill(bytes);
        var sb = new StringBuilder("VC-", 12);
        for (var i = 0; i < Symbols; i++)
        {
            if (i == 4) sb.Append('-');
            sb.Append(Alphabet[bytes[i] & 31]); // 256 is a multiple of 32: no modulo bias
        }
        return sb.ToString();
    }

    /// <summary>Upper case, no spaces or dashes, the "VC" prefix optional: "vc-7k2p 91" → "VC7K2P91".</summary>
    public static string Normalise(string? input)
    {
        if (string.IsNullOrWhiteSpace(input)) return "";
        var sb = new StringBuilder(input.Length);
        foreach (var ch in input.Trim().ToUpperInvariant())
            if (char.IsAsciiLetterOrDigit(ch)) sb.Append(ch);
        var s = sb.ToString();
        if (!s.StartsWith("VC", StringComparison.Ordinal)) s = "VC" + s;
        return s.Length is >= 6 and <= 20 ? s : "";
    }

    public static string Hint(string key) => Normalise(key)[^2..];
}

/// <summary>Argon2id (RFC 9106 / OWASP: 19 MiB, t=2, p=1) for the stored key; a keyed HMAC to find the row without scanning.</summary>
public static class KeyHashing
{
    private const int MemoryKib = 19 * 1024, Iterations = 2, Parallelism = 1, SaltBytes = 16, HashBytes = 32;

    public static string Hash(string normalisedKey)
    {
        var salt = RandomNumberGenerator.GetBytes(SaltBytes);
        return $"argon2id$v=19$m={MemoryKib},t={Iterations},p={Parallelism}${Convert.ToBase64String(salt)}${Convert.ToBase64String(Derive(normalisedKey, salt, MemoryKib, Iterations, Parallelism))}";
    }

    /// <summary>Constant-time comparison of the derived hash.</summary>
    public static bool Verify(string normalisedKey, string stored)
    {
        var parts = stored.Split('$');
        if (parts.Length != 5 || parts[0] != "argon2id") return false;
        var p = parts[2].Split(',').Select(x => x.Split('=')).ToDictionary(x => x[0], x => int.Parse(x[1], System.Globalization.CultureInfo.InvariantCulture));
        var salt = Convert.FromBase64String(parts[3]);
        var expected = Convert.FromBase64String(parts[4]);
        return CryptographicOperations.FixedTimeEquals(Derive(normalisedKey, salt, p["m"], p["t"], p["p"]), expected);
    }

    /// <summary>
    /// Each derivation holds 19 MiB, so a burst of reports or follow-ups must not run them all at once: at most one per CPU core runs,
    /// the rest wait their turn. Memory stays bounded at cores × 19 MiB whatever the traffic.
    /// </summary>
    private static readonly SemaphoreSlim Gate = new(Math.Max(2, Environment.ProcessorCount));

    private static byte[] Derive(string key, byte[] salt, int m, int t, int p)
    {
        Gate.Wait();
        try
        {
            using var a = new Argon2id(Encoding.UTF8.GetBytes(key)) { Salt = salt, MemorySize = m, Iterations = t, DegreeOfParallelism = p };
            return a.GetBytes(HashBytes);
        }
        finally { Gate.Release(); }
    }

    /// <summary>The lookup index: HMAC-SHA256 of the normalised key under a secret derived from the tenant key (never the key itself).</summary>
    public static byte[] Lookup(byte[] tenantKey, string normalisedKey)
    {
        var secret = HMACSHA256.HashData(tenantKey, "epms.vio.key-lookup"u8);
        return HMACSHA256.HashData(secret, Encoding.UTF8.GetBytes(normalisedKey));
    }
}

/// <summary>Failed key attempts: after 10 on one key it locks, doubling from 15 minutes (capped at a day) for each further failure.</summary>
public static class Lockout
{
    public const int Threshold = 10;
    public const int IpAttempts = 5;
    public static readonly TimeSpan IpWindow = TimeSpan.FromMinutes(15);

    public static DateTimeOffset? LockUntil(int failedAttempts, DateTimeOffset now)
    {
        if (failedAttempts < Threshold) return null;
        var minutes = 15 * Math.Pow(2, Math.Min(failedAttempts - Threshold, 7));
        return now.AddMinutes(Math.Min(minutes, 24 * 60));
    }
}

/// <summary>The case state machine (VIO-03).</summary>
public static class CaseFlow
{
    public static bool Allowed(string from, string to) => (from, to) switch
    {
        (CaseStatus.New, CaseStatus.Triage) => true,
        (CaseStatus.Triage, CaseStatus.Investigating) => true,
        (CaseStatus.Triage, CaseStatus.ClosedUnsub) => true,
        (CaseStatus.Investigating, CaseStatus.ClosedSub or CaseStatus.ClosedUnsub) => true,
        (CaseStatus.ClosedSub or CaseStatus.ClosedUnsub, CaseStatus.Investigating) => true, // reopen (lead, reason)
        _ => false,
    };

    public static IReadOnlyList<string> Next(string from) => CaseStatus.All.Where(to => Allowed(from, to)).ToList();

    public static bool IsReopen(string from, string to) => CaseStatus.IsClosed(from) && to == CaseStatus.Investigating;

    /// <summary>The reporter's stepper: new → triage → investigating → closed (the outcome only if the tenant opts in).</summary>
    public static string ReporterStatus(string status, bool showOutcome) => CaseStatus.IsClosed(status) && !showOutcome ? "closed" : status;
}

/// <summary>Anonymous cases keep coarse times only (reduces correlation with door logs, VPN logs and the like).</summary>
public static class Coarse
{
    public static DateTimeOffset Hour(DateTimeOffset t) => new(t.Year, t.Month, t.Day, t.Hour, 0, 0, t.Offset);
}

/// <summary>k-anonymity for statistics: buckets under k are merged into "other" so a count never points at a person.</summary>
public static class KAnonymity
{
    public const int K = 3;
    public const string Other = "other";

    public static IReadOnlyList<(string Key, int Count)> Bucket(IEnumerable<(string Key, int Count)> counts, int k = K)
    {
        var list = counts.Where(c => c.Count > 0).ToList();
        var kept = list.Where(c => c.Count >= k && c.Key != Other).OrderByDescending(c => c.Count).ThenBy(c => c.Key, StringComparer.Ordinal).ToList();
        var other = list.Where(c => c.Count < k || c.Key == Other).Sum(c => c.Count);
        if (other > 0) kept.Add((Other, other));
        return kept;
    }
}
