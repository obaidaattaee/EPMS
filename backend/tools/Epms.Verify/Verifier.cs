using System.IO.Compression;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;

namespace EpmsVerify;

/// <param name="FailedFiles">Files whose hash differs from the manifest, or that are missing / not listed.</param>
public sealed record VerifyResult(bool Ok, bool SignatureValid, int FilesOk, IReadOnlyList<string> FailedFiles, string? Signer, string? Fingerprint,
    string? AnchorDate, string? AnchorHash, bool? AnchorMatches, IReadOnlyList<string> Messages);

/// <summary>
/// Checks an EPMS evidence pack offline: the detached CMS signature over manifest.json (optionally pinned to a published certificate), every
/// file's SHA-256 against the manifest, no unlisted files, and optionally a downloaded anchor object against the manifest's anchor reference.
/// </summary>
public static class Verifier
{
    private static readonly HashSet<string> Envelope = new(StringComparer.Ordinal) { "manifest.json", "manifest.sig", "signer.pem" };

    public static VerifyResult VerifyPack(string zipPath, string? pinnedCertPem, string? anchorPath)
    {
        var messages = new List<string>();
        var failed = new List<string>();
        using var zip = ZipFile.OpenRead(zipPath);
        // Entry names must be safe and unique: a second "manifest.json" or "csv/A.csv" vs "./csv/a.csv" could make a reader check one copy
        // while a person opens the other.
        var nameProblems = CheckEntryNames(zip.Entries.Select(e => e.FullName));
        if (nameProblems.Count > 0)
            return new VerifyResult(false, false, 0, nameProblems.Select(p => p.Name).Distinct().ToList(), null, null, null, null, null,
                [.. nameProblems.Select(p => $"UNSAFE ENTRY: {p.Name} ({p.Reason})")]);
        byte[]? Read(string name)
        {
            var e = zip.GetEntry(name);
            if (e is null) return null;
            using var s = e.Open();
            using var ms = new MemoryStream();
            s.CopyTo(ms);
            return ms.ToArray();
        }

        var manifestBytes = Read("manifest.json");
        var sigBytes = Read("manifest.sig");
        if (manifestBytes is null || sigBytes is null)
            return new VerifyResult(false, false, 0, ["manifest.json"], null, null, null, null, null, ["manifest.json or manifest.sig is missing"]);

        // 1. Signature over the manifest.
        X509Certificate2? signer = null;
        var signatureValid = false;
        try
        {
            var cms = new SignedCms(new ContentInfo(manifestBytes), detached: true);
            cms.Decode(sigBytes);
            cms.CheckSignature(verifySignatureOnly: true);
            signer = cms.SignerInfos[0].Certificate;
            signatureValid = signer is not null;
        }
        catch (CryptographicException e) { messages.Add($"Signature INVALID: {e.Message}"); }

        var fingerprint = signer?.GetCertHashString(HashAlgorithmName.SHA256).ToLowerInvariant();
        if (signatureValid && pinnedCertPem is not null)
        {
            using var pinned = X509Certificate2.CreateFromPem(pinnedCertPem);
            var expected = pinned.GetCertHashString(HashAlgorithmName.SHA256).ToLowerInvariant();
            if (expected != fingerprint)
            {
                signatureValid = false;
                messages.Add($"Signature made with a different key: signer {fingerprint}, expected {expected}");
            }
        }
        if (signatureValid) messages.Add($"Signature valid (signer: {signer!.Subject}, SHA-256 fingerprint {fingerprint})");

        // 2. Every file against the manifest; nothing unlisted.
        using var manifest = JsonDocument.Parse(manifestBytes);
        var listed = new HashSet<string>(StringComparer.Ordinal);
        var ok = 0;
        foreach (var f in manifest.RootElement.GetProperty("files").EnumerateArray())
        {
            var path = f.GetProperty("path").GetString()!;
            listed.Add(path);
            var content = Read(path);
            if (content is null) { failed.Add(path); messages.Add($"MISSING: {path}"); continue; }
            if (Convert.ToHexStringLower(SHA256.HashData(content)) != f.GetProperty("sha256").GetString()) { failed.Add(path); messages.Add($"FAILED: {path} (hash differs)"); }
            else ok++;
        }
        foreach (var e in zip.Entries.Where(e => !e.FullName.EndsWith('/') && !Envelope.Contains(e.FullName) && !listed.Contains(e.FullName)))
        {
            failed.Add(e.FullName);
            messages.Add($"UNLISTED: {e.FullName}");
        }
        messages.Add($"{ok} file(s) OK" + (failed.Count > 0 ? $", {failed.Count} failed" : ""));

        // 3. Anchor reference (and, if given, the downloaded anchor object).
        string? anchorDate = null, anchorHash = null;
        bool? anchorMatches = null;
        if (manifest.RootElement.TryGetProperty("anchor", out var a) && a.ValueKind == JsonValueKind.Object)
        {
            anchorDate = a.GetProperty("date").GetString();
            anchorHash = a.GetProperty("hash").GetString();
            messages.Add($"Anchor reference present ({anchorDate}, {anchorHash})");
        }
        else messages.Add("No anchor reference in the manifest");
        if (anchorPath is not null)
        {
            using var anchor = JsonDocument.Parse(File.ReadAllBytes(anchorPath));
            var body = AnchorBody(anchor.RootElement);
            var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(body)));
            anchorMatches = anchorHash is not null && hash == anchorHash;
            var sigOk = false;
            if (anchor.RootElement.TryGetProperty("signature", out var s) && s.GetString() is { } b64)
                try
                {
                    var cms = new SignedCms(new ContentInfo(Encoding.UTF8.GetBytes(body)), detached: true);
                    cms.Decode(Convert.FromBase64String(b64));
                    cms.CheckSignature(verifySignatureOnly: true);
                    sigOk = true;
                }
                catch (Exception e) when (e is CryptographicException or FormatException) { }
            messages.Add(anchorMatches == true && sigOk ? "Anchor matches the manifest and its signature is valid" : "Anchor does NOT match the manifest or its signature is invalid");
            anchorMatches &= sigOk;
        }

        var allOk = signatureValid && failed.Count == 0 && anchorMatches != false;
        return new VerifyResult(allOk, signatureValid, ok, failed, signer?.Subject, fingerprint, anchorDate, anchorHash, anchorMatches, messages);
    }

    /// <summary>
    /// Rejects absolute names, backslashes, "." or ".." segments, a leading "./", empty segments, and names that collide once normalised
    /// (case-insensitive). Returns every offending name with the reason.
    /// </summary>
    public static IReadOnlyList<(string Name, string Reason)> CheckEntryNames(IEnumerable<string> names)
    {
        var problems = new List<(string, string)>();
        var seen = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in names)
        {
            if (name.EndsWith('/')) continue; // directory entries
            if (name.Contains('\\')) problems.Add((name, "backslash"));
            var normalised = name.Replace('\\', '/');
            while (normalised.StartsWith("./", StringComparison.Ordinal)) normalised = normalised[2..];
            if (name.StartsWith("./", StringComparison.Ordinal)) problems.Add((name, "relative prefix"));
            if (normalised.StartsWith('/') || (normalised.Length > 1 && normalised[1] == ':')) problems.Add((name, "absolute path"));
            var segments = normalised.Split('/');
            if (segments.Any(x => x is ".." or "." or "")) problems.Add((name, "dot or empty segment"));
            if (!seen.TryAdd(normalised, name)) problems.Add((name, $"duplicate of {seen[normalised]}"));
        }
        return problems;
    }

    /// <summary>The canonical anchor body: keys sorted, no whitespace, the signature fields left out (same rule as the server).</summary>
    public static string AnchorBody(JsonElement anchor)
    {
        static string Str(JsonElement e) => e.ValueKind == JsonValueKind.Null ? "null" : JsonSerializer.Serialize(e.GetString());
        return "{\"date\":" + Str(anchor.GetProperty("date")) + ",\"hash\":" + Str(anchor.GetProperty("hash")) + ",\"prevAnchorHash\":" + Str(anchor.GetProperty("prevAnchorHash"))
               + ",\"seq\":" + anchor.GetProperty("seq").GetInt64().ToString(System.Globalization.CultureInfo.InvariantCulture) + ",\"tenant\":" + Str(anchor.GetProperty("tenant")) + "}";
    }
}
