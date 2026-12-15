using System.Formats.Asn1;
using System.Globalization;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.RegularExpressions;
using Epms.Kernel.Data;
using Epms.Kernel.Files;
using Epms.Kernel.Tenancy;
using Epms.Kernel.Time;
using Epms.Modules.Aud.Domain;
using Epms.Modules.Aud.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Aud.Application;

/// <summary>The tenant's evidence signer (SDC-17): a certificate and a CMS signing operation. Production swaps in a KMS/OpenBao-backed signer.</summary>
public interface IEvidenceSigner
{
    /// <summary>The current signing certificate (public part only).</summary>
    Task<X509Certificate2> CertificateAsync(CancellationToken ct);
    /// <summary>A detached CMS SignedData (DER) over <paramref name="content"/>, SHA-256, with the ESS signing-certificate-v2 attribute (CAdES-B-B).</summary>
    Task<byte[]> SignDetachedAsync(byte[] content, CancellationToken ct);
}

/// <summary>
/// Software signer for dev and on-prem: an ECDSA P-384 key per tenant, generated on first use, the private key wrapped with the tenant DEK
/// (kernel keyring) in aud.signing_key. The certificate is self-signed "EPMS Evidence Service — {tenant}" and published for offline checks.
/// </summary>
internal sealed class SoftwareEvidenceSigner(AudDbContext db, ITenantKeyring keyring, ITenantContext tenant, IClock clock, IUnitOfWork uow) : IEvidenceSigner
{
    private X509Certificate2? _withKey;

    public async Task<X509Certificate2> CertificateAsync(CancellationToken ct) =>
        X509CertificateLoader.LoadCertificate((await LoadAsync(ct)).RawData);

    public async Task<byte[]> SignDetachedAsync(byte[] content, CancellationToken ct) => Cms.SignDetached(content, await LoadAsync(ct));

    public static string SubjectFor(string tenantName) => $"EPMS Evidence Service — {tenantName}";

    private async Task<X509Certificate2> LoadAsync(CancellationToken ct)
    {
        if (_withKey is not null) return _withKey;
        var row = await db.Keys.AsNoTracking().FirstOrDefaultAsync(k => k.RetiredAt == null, ct);
        if (row is null)
        {
            var name = tenant.Tenant?.NameEn ?? tenant.TenantId.ToString();
            using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP384);
            var dn = new X500DistinguishedNameBuilder();
            dn.AddCommonName(SubjectFor(name));
            dn.AddOrganizationName("EPMS");
            var req = new CertificateRequest(dn.Build(), ecdsa, HashAlgorithmName.SHA384);
            req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.NonRepudiation, true));
            req.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
            var now = clock.UtcNow;
            using var cert = req.CreateSelfSigned(now.AddMinutes(-5), now.AddYears(10));
            var (keyId, dek) = await keyring.CurrentAsync(ct);
            row = new SigningKeyRow
            {
                Id = Guid.CreateVersion7(), Certificate = cert.RawData, WrappedKey = Crypto.Encrypt(dek, ecdsa.ExportPkcs8PrivateKey()), DekRef = keyId,
                Fingerprint = cert.GetCertHashString(HashAlgorithmName.SHA256).ToLowerInvariant(), CreatedAt = now,
            };
            var candidate = row;
            try
            {
                await uow.ExecuteAsync(c => { db.Keys.Add(candidate); return Task.CompletedTask; }, ct);
            }
            catch (DbUpdateException)
            {
                // Another worker created the key at the same time (unique current key per tenant): use theirs.
                db.ChangeTracker.Clear();
                row = await db.Keys.AsNoTracking().FirstAsync(k => k.RetiredAt == null, ct);
            }
        }
        var key = ECDsa.Create();
        key.ImportPkcs8PrivateKey(Crypto.Decrypt(await keyring.GetAsync(row.DekRef, ct), row.WrappedKey), out _);
        using var pub = X509CertificateLoader.LoadCertificate(row.Certificate);
        return _withKey = pub.CopyWithPrivateKey(key);
    }
}

/// <summary>CMS (CAdES-B-B) helpers shared by manifest.sig, anchors and the PDF signature.</summary>
public static class Cms
{
    public const string SigningCertificateV2Oid = "1.2.840.113549.1.9.16.2.47";

    public static byte[] SignDetached(byte[] content, X509Certificate2 certWithKey)
    {
        var cms = new SignedCms(new ContentInfo(content), detached: true);
        var signer = new CmsSigner(SubjectIdentifierType.IssuerAndSerialNumber, certWithKey)
        {
            DigestAlgorithm = new Oid("2.16.840.1.101.3.4.2.1"), // SHA-256
            IncludeOption = X509IncludeOption.EndCertOnly,
        };
        // content-type and message-digest are added by the platform once any signed attribute exists; no signing-time (PAdES uses /M).
        signer.SignedAttributes.Add(new AsnEncodedData(new Oid(SigningCertificateV2Oid), SigningCertificateV2(certWithKey)));
        cms.ComputeSignature(signer, silent: true);
        return cms.Encode();
    }

    /// <summary>ESS SigningCertificateV2 ::= SEQUENCE { certs SEQUENCE OF ESSCertIDv2 } with ESSCertIDv2 { certHash (SHA-256, default algorithm) }.</summary>
    public static byte[] SigningCertificateV2(X509Certificate2 cert)
    {
        var w = new AsnWriter(AsnEncodingRules.DER);
        using (w.PushSequence())
        using (w.PushSequence())
        using (w.PushSequence())
            w.WriteOctetString(SHA256.HashData(cert.RawData));
        return w.Encode();
    }

    /// <summary>Verifies a detached CMS signature; returns the signer certificate when valid (signature only: the trust decision is the caller's).</summary>
    public static X509Certificate2? VerifyDetached(byte[] content, byte[] signature)
    {
        try
        {
            var cms = new SignedCms(new ContentInfo(content), detached: true);
            cms.Decode(signature);
            cms.CheckSignature(verifySignatureOnly: true);
            return cms.SignerInfos.Count == 1 ? cms.SignerInfos[0].Certificate : null;
        }
        catch (CryptographicException) { return null; }
    }
}

/// <summary>
/// PAdES-B-B signing of a finished PDF by incremental update (ISO 32000 §12.8, ETSI EN 319 142-1): a signature dictionary with
/// SubFilter ETSI.CAdES.detached, an invisible signature field in a new AcroForm on the catalog, and a CMS signature over the byte range.
/// The visible signature block is part of the rendered last page.
/// </summary>
public static partial class PdfSigner
{
    private const int ContentsHexLength = 16384; // 8 KB of DER: an ECDSA P-384 signature with one certificate needs ~1 KB

    public static async Task<byte[]> SignAsync(byte[] pdf, string signerName, DateTimeOffset at, Func<byte[], Task<byte[]>> signDetached)
    {
        var text = Encoding.Latin1.GetString(pdf);
        var startXref = LastMatch(StartXrefRe(), text) ?? throw new InvalidOperationException("pdf_no_startxref");
        var prevXref = long.Parse(startXref.Groups[1].Value, CultureInfo.InvariantCulture);
        var trailerText = TrailerText(text, (int)prevXref);
        var rootMatch = RootRe().Match(trailerText);
        if (!rootMatch.Success) throw new InvalidOperationException("pdf_no_root");
        var rootNum = int.Parse(rootMatch.Groups[1].Value, CultureInfo.InvariantCulture);
        var rootGen = int.Parse(rootMatch.Groups[2].Value, CultureInfo.InvariantCulture);
        var size = int.Parse(SizeRe().Match(trailerText).Groups[1].Value, CultureInfo.InvariantCulture);
        var id = IdRe().Match(trailerText);
        var info = InfoRe().Match(trailerText);

        var catalog = CatalogDict(text, rootNum, rootGen);
        if (catalog.Contains("/AcroForm", StringComparison.Ordinal)) throw new InvalidOperationException("pdf_already_has_form");

        var sigNum = size;
        var fieldNum = size + 1;
        var newSize = size + 2;
        var nameHex = Utf16Hex(signerName);
        var m = at.UtcDateTime.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);
        const string byteRangePlaceholder = "/ByteRange [0 0000000000 0000000000 0000000000]";

        var sb = new StringBuilder();
        var offsets = new SortedDictionary<int, long>();
        var basePos = (long)pdf.Length;
        void Obj(int num, int gen, string body)
        {
            offsets[num] = basePos + Encoding.Latin1.GetByteCount(sb.ToString());
            sb.Append(num.ToString(CultureInfo.InvariantCulture)).Append(' ').Append(gen.ToString(CultureInfo.InvariantCulture)).Append(" obj\n").Append(body).Append("\nendobj\n");
        }
        sb.Append('\n');
        var catalogUpdated = catalog[..catalog.LastIndexOf(">>", StringComparison.Ordinal)] + $" /AcroForm << /Fields [{fieldNum} 0 R] /SigFlags 3 >> >>";
        Obj(rootNum, rootGen, catalogUpdated);
        Obj(sigNum, 0, $"<< /Type /Sig /Filter /Adobe.PPKLite /SubFilter /ETSI.CAdES.detached {byteRangePlaceholder} /Contents <{new string('0', ContentsHexLength)}> /M (D:{m}Z) /Name <{nameHex}> /Reason <{Utf16Hex("Evidence pack")}> >>");
        Obj(fieldNum, 0, $"<< /Type /Annot /Subtype /Widget /FT /Sig /T (EvidenceSignature) /V {sigNum} 0 R /F 132 /Rect [0 0 0 0] >>");
        var xrefPos = basePos + Encoding.Latin1.GetByteCount(sb.ToString());
        sb.Append("xref\n");
        foreach (var (num, off) in offsets)
            sb.Append(num.ToString(CultureInfo.InvariantCulture)).Append(" 1\n").Append(off.ToString("D10", CultureInfo.InvariantCulture))
              .Append(' ').Append((num == rootNum ? rootGen : 0).ToString("D5", CultureInfo.InvariantCulture)).Append(" n\r\n");
        sb.Append("trailer\n<< /Size ").Append(newSize.ToString(CultureInfo.InvariantCulture)).Append(" /Root ").Append(rootNum.ToString(CultureInfo.InvariantCulture)).Append(' ')
          .Append(rootGen.ToString(CultureInfo.InvariantCulture)).Append(" R");
        if (info.Success) sb.Append(' ').Append(info.Value);
        if (id.Success) sb.Append(' ').Append(id.Value);
        sb.Append(" /Prev ").Append(prevXref.ToString(CultureInfo.InvariantCulture)).Append(" >>\nstartxref\n").Append(xrefPos.ToString(CultureInfo.InvariantCulture)).Append("\n%%EOF\n");

        var update = Encoding.Latin1.GetBytes(sb.ToString());
        var full = new byte[pdf.Length + update.Length];
        pdf.CopyTo(full, 0);
        update.CopyTo(full, pdf.Length);

        // Byte range around the Contents hex string (the angle brackets are excluded from the signed bytes, as the spec requires).
        var all = Encoding.Latin1.GetString(full);
        var brPos = all.IndexOf(byteRangePlaceholder, pdf.Length, StringComparison.Ordinal);
        var contentsLt = all.IndexOf("/Contents <", brPos, StringComparison.Ordinal) + "/Contents ".Length;
        var contentsGt = contentsLt + 1 + ContentsHexLength;
        var range = new long[] { 0, contentsLt, contentsGt + 1, full.Length - (contentsGt + 1) };
        var br = $"/ByteRange [{range[0]} {range[1]} {range[2]} {range[3]}]";
        br = br.PadRight(byteRangePlaceholder.Length);
        if (br.Length != byteRangePlaceholder.Length) throw new InvalidOperationException("pdf_too_large");
        Encoding.Latin1.GetBytes(br).CopyTo(full, brPos);

        var signed = new byte[range[1] + range[3]];
        Array.Copy(full, 0, signed, 0, range[1]);
        Array.Copy(full, range[2], signed, range[1], range[3]);
        var cms = await signDetached(signed);
        var hex = Convert.ToHexString(cms);
        if (hex.Length > ContentsHexLength) throw new InvalidOperationException("pdf_signature_too_large");
        Encoding.Latin1.GetBytes(hex).CopyTo(full, contentsLt + 1);
        return full;
    }

    /// <summary>A found and checked PDF signature.</summary>
    public sealed record PdfSignatureInfo(bool Valid, string? SubFilter, string? Signer, bool CoversWholeFile, bool HasEssSigningCertificateV2);

    /// <summary>Validates the last signature of a PDF: byte range, CMS over the range, SubFilter and the ESS attribute (PAdES-B-B checks).</summary>
    public static PdfSignatureInfo? Verify(byte[] pdf)
    {
        var text = Encoding.Latin1.GetString(pdf);
        var br = LastMatch(ByteRangeRe(), text);
        if (br is null) return null;
        var r = Enumerable.Range(1, 4).Select(i => long.Parse(br.Groups[i].Value, CultureInfo.InvariantCulture)).ToArray();
        if (r[0] != 0 || r[1] <= 0 || r[2] <= r[1] || r[2] + r[3] > pdf.Length) return new PdfSignatureInfo(false, null, null, false, false);
        var hex = text.Substring((int)r[1] + 1, (int)(r[2] - r[1] - 2));
        byte[] der;
        try
        {
            // The placeholder is zero-padded: keep exactly the DER value at its start.
            var padded = Convert.FromHexString(hex);
            AsnDecoder.ReadEncodedValue(padded, AsnEncodingRules.BER, out _, out _, out var consumed);
            der = padded[..consumed];
        }
        catch (Exception e) when (e is FormatException or AsnContentException) { return new PdfSignatureInfo(false, null, null, false, false); }
        var data = new byte[r[1] + r[3]];
        Array.Copy(pdf, 0, data, 0, r[1]);
        Array.Copy(pdf, r[2], data, r[1], r[3]);
        var sub = SubFilterRe().Match(text, (int)Math.Max(0, r[1] - 4000));
        var cms = new SignedCms(new ContentInfo(data), detached: true);
        try
        {
            cms.Decode(der);
            cms.CheckSignature(verifySignatureOnly: true);
        }
        catch (CryptographicException) { return new PdfSignatureInfo(false, sub.Success ? sub.Groups[1].Value : null, null, false, false); }
        var si = cms.SignerInfos[0];
        var ess = si.SignedAttributes.Cast<CryptographicAttributeObject>().Any(a => a.Oid.Value == Cms.SigningCertificateV2Oid);
        return new PdfSignatureInfo(true, sub.Success ? sub.Groups[1].Value : null, si.Certificate?.GetNameInfo(X509NameType.SimpleName, false),
            r[2] + r[3] == pdf.Length, ess);
    }

    private static string Utf16Hex(string s) => "FEFF" + Convert.ToHexString(Encoding.BigEndianUnicode.GetBytes(s));

    private static Match? LastMatch(Regex re, string text)
    {
        Match? last = null;
        for (var m = re.Match(text); m.Success; m = m.NextMatch()) last = m;
        return last;
    }

    /// <summary>The trailer dictionary for the xref at the offset: a classic "trailer" after the table, or the dictionary of an xref stream.</summary>
    private static string TrailerText(string text, int xrefPos)
    {
        if (xrefPos >= 0 && xrefPos < text.Length && string.CompareOrdinal(text, xrefPos, "xref", 0, 4) == 0)
        {
            var t = text.IndexOf("trailer", xrefPos, StringComparison.Ordinal);
            if (t < 0) throw new InvalidOperationException("pdf_no_trailer");
            return Dict(text, text.IndexOf("<<", t, StringComparison.Ordinal));
        }
        // Cross-reference stream: the stream object's dictionary carries /Root, /Size, /ID and /Info.
        var d = text.IndexOf("<<", xrefPos, StringComparison.Ordinal);
        if (d < 0) throw new InvalidOperationException("pdf_no_trailer");
        return Dict(text, d);
    }

    private static string CatalogDict(string text, int num, int gen)
    {
        var re = new Regex($@"(?<![0-9]){num}\s+{gen}\s+obj\s*<<", RegexOptions.CultureInvariant);
        var m = LastMatch(re, text) ?? throw new InvalidOperationException("pdf_no_catalog");
        var start = m.Index + m.Length - 2;
        return Dict(text, start);
    }

    /// <summary>The balanced &lt;&lt; … &gt;&gt; dictionary starting at <paramref name="start"/> (strings and hex strings skipped).</summary>
    private static string Dict(string text, int start)
    {
        var depth = 0;
        for (var i = start; i < text.Length - 1; i++)
        {
            var c = text[i];
            if (c == '(')
            {
                var nest = 0;
                for (; i < text.Length; i++)
                {
                    if (text[i] == '\\') { i++; continue; }
                    if (text[i] == '(') nest++;
                    else if (text[i] == ')' && --nest == 0) break;
                }
                continue;
            }
            if (c == '<' && text[i + 1] == '<') { depth++; i++; continue; }
            if (c == '>' && text[i + 1] == '>') { depth--; i++; if (depth == 0) return text[start..(i + 1)]; continue; }
        }
        throw new InvalidOperationException("pdf_unbalanced_dict");
    }

    [GeneratedRegex(@"startxref\s+(\d+)")] private static partial Regex StartXrefRe();
    [GeneratedRegex(@"/Root\s+(\d+)\s+(\d+)\s+R")] private static partial Regex RootRe();
    [GeneratedRegex(@"/Size\s+(\d+)")] private static partial Regex SizeRe();
    [GeneratedRegex(@"/ID\s*\[\s*<[0-9A-Fa-f]*>\s*<[0-9A-Fa-f]*>\s*\]")] private static partial Regex IdRe();
    [GeneratedRegex(@"/Info\s+\d+\s+\d+\s+R")] private static partial Regex InfoRe();
    [GeneratedRegex(@"/ByteRange\s*\[\s*(\d+)\s+(\d+)\s+(\d+)\s+(\d+)\s*\]")] private static partial Regex ByteRangeRe();
    [GeneratedRegex(@"/SubFilter\s*/([A-Za-z0-9.]+)")] private static partial Regex SubFilterRe();
}
