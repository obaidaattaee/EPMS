using System.IO.Compression;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Epms.Modules.Aud.Application;
using Epms.Modules.Aud.Domain;

namespace Epms.Modules.Aud.Tests;

/// <summary>M18 pure rules: visibility per scope, action families, cursor, anchor chaining, manifest, elevated windows, retention math, signatures and epms-verify.</summary>
public sealed class AuditRuleTests
{
    private static IReadOnlySet<string> S(params string[] x) => x.ToHashSet();

    [Fact]
    public void Visibility_follows_the_audit_view_scope_and_the_cases_grant()
    {
        var all = AuditVisibility.For(S("all"), hasCasesGrant: false);
        Assert.True(all.Permits("document.read_restricted", "user", "document"));
        Assert.False(all.Permits("case.note_added", "user", "violation_case"));
        Assert.True(AuditVisibility.For(S("all"), true).Permits("case.note_added", "user", "violation_case"));

        var admin = AuditVisibility.For(S("config_events"), hasCasesGrant: true);
        Assert.True(admin.Permits("iam.role.updated", "user", "iam.role"));
        Assert.True(admin.Permits("adm.branding.changed", "user", "adm.branding"));
        Assert.True(admin.Permits("security.policy_changed", "user", "security"));
        Assert.True(admin.Permits("lib.document.viewed", "operator", "document")); // TEN-09: any operator action
        Assert.False(admin.Permits("document.read_restricted", "user", "document"));
        Assert.False(admin.Permits("att.attestation.completed", "user", "attestation"));
        Assert.False(admin.Permits("case.read", "user", "violation_case")); // never, whatever grant

        Assert.False(AuditVisibility.For(S(), false).Allowed);
        Assert.False(AuditVisibility.For(S("own"), false).Allowed);
    }

    [Theory]
    [InlineData("case.note_added", "violation_case", true)]
    [InlineData("legacy.case.note_added", "legacy.violation_case", true)]
    [InlineData("legacy.document.published", "legacy.violation_case", true)]
    [InlineData("LEGACY.CASE.read", "legacy.document", true)]
    [InlineData("legacy.violation.reported", "legacy.report", true)]
    [InlineData("legacy.document.published", "legacy.document", false)]
    [InlineData("document.read_restricted", "document", false)]
    public void Case_events_are_recognised_in_live_and_legacy_form(string action, string objectType, bool isCase)
    {
        Assert.Equal(isCase, CaseEvents.Is(action, objectType));
        Assert.Equal(!isCase, AuditVisibility.For(S("all"), hasCasesGrant: false).Permits(action, "system", objectType));
        Assert.True(AuditVisibility.For(S("all"), hasCasesGrant: true).Permits(action, "system", objectType));
    }

    [Theory]
    [InlineData("config.update", "config")]
    [InlineData("adm.calendar.changed", "config")]
    [InlineData("iam.role.created", "role")]
    [InlineData("iam.user.invited", "user")]
    [InlineData("iam.idp.disabled", "sso")]
    [InlineData("operator.access_approve", "operator")]
    [InlineData("export.evidence_pack", "export")]
    [InlineData("document.read_restricted", "document")]
    [InlineData("lib.document.published", "document")]
    [InlineData("attestation.complete", "attestation")]
    [InlineData("wf.decision.recorded", "workflow")]
    [InlineData("audit.viewed", "audit")]
    [InlineData("mapping.added", "other")]
    [InlineData("legacy.document.published", "legacy")]
    public void Actions_fall_into_families(string action, string family) => Assert.Equal(family, ActionFamily.Of(action));

    [Fact]
    public void Config_prefixes_cover_exactly_the_tenant_admin_families()
    {
        var prefixes = ActionFamily.PrefixesOf(ActionFamily.ConfigFamilies);
        Assert.Contains("iam.role.", prefixes);
        Assert.DoesNotContain("lib.", prefixes);
        Assert.DoesNotContain("case.", prefixes);
        Assert.All(prefixes, p => Assert.Contains(ActionFamily.Of(p + "x"), ActionFamily.ConfigFamilies));
    }

    [Fact]
    public void Cursor_round_trips_and_rejects_garbage()
    {
        var at = new DateTimeOffset(2026, 12, 3, 11, 40, 0, TimeSpan.Zero);
        Assert.Equal((at, 90412L), AuditCursor.Decode(AuditCursor.Encode(at, 90412)));
        Assert.Null(AuditCursor.Decode("not a cursor"));
        Assert.Null(AuditCursor.Decode(""));
        Assert.Null(AuditCursor.Decode(new string('A', 200)));
    }

    [Fact]
    public void Like_patterns_escape_wildcards()
    {
        Assert.Equal("ntf.sender\\_domain.", AuditSql.EscapeLike("ntf.sender_domain."));
        Assert.Equal("100\\%", AuditSql.EscapeLike("100%"));
    }

    [Fact]
    public void Anchors_are_canonical_and_chain_through_the_previous_hash()
    {
        var t = Guid.Parse("11111111-2222-3333-4444-555555555555");
        var d1 = AnchorDocument.Body(t, new DateOnly(2026, 12, 1), 10, [1, 2], null);
        Assert.Equal("{\"date\":\"2026-12-01\",\"hash\":\"0102\",\"prevAnchorHash\":null,\"seq\":10,\"tenant\":\"11111111-2222-3333-4444-555555555555\"}", d1);
        var h1 = AnchorDocument.Hash(d1);
        var d2 = AnchorDocument.Body(t, new DateOnly(2026, 12, 2), 12, [3], h1);
        Assert.Contains(Convert.ToHexStringLower(h1), d2);
        Assert.NotEqual(h1, AnchorDocument.Hash(d2));
        Assert.Equal($"{t}/anchors/2026/2026-12-02.json", AnchorDocument.ObjectKey(t, new DateOnly(2026, 12, 2)));
        // The offline tool recomputes the same body from the stored (signed) object.
        var signed = AnchorDocument.Signed(d2, "c2ln", "CN=x", "ab");
        using var doc = System.Text.Json.JsonDocument.Parse(signed);
        Assert.Equal(d2, EpmsVerify.Verifier.AnchorBody(doc.RootElement));
    }

    [Fact]
    public void Manifest_lists_files_sorted_with_hashes_and_paths_are_sanitised()
    {
        var m = PackManifest.Build(new Dictionary<string, object?> { ["name"] = "CSCF", ["contents"] = new[] { "versions" }, ["excluded"] = 0 },
            [new ManifestFile("csv/b.csv", "bb", 2), new ManifestFile("a.pdf", "aa", 1)], 42, "ff", "2026-12-01", "ee");
        Assert.True(m.IndexOf("a.pdf", StringComparison.Ordinal) < m.IndexOf("csv/b.csv", StringComparison.Ordinal));
        Assert.Contains("\"headSeq\":42", m);
        Assert.Contains("\"format\":\"epms-evidence-pack/1\"", m);
        Assert.Equal("etc-passwd", PackManifest.SafeSegment("../../etc/passwd"));
        Assert.Equal("POL-IT-0012", PackManifest.SafeSegment("POL-IT-0012"));
        Assert.Equal("item", PackManifest.SafeSegment(".."));
        Assert.DoesNotContain("..", PackManifest.SafeSegment("a..b...c"));
    }

    [Fact]
    public void Elevated_windows_respect_the_maximum_and_end_exactly()
    {
        Assert.True(ElevatedWindow.DurationValid(14, 30));
        Assert.False(ElevatedWindow.DurationValid(31, 30));
        Assert.False(ElevatedWindow.DurationValid(0, 30));
        var now = new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);
        var (start, end) = ElevatedWindow.Open(now, 14);
        var g = new ElevatedAccess { Status = ElevatedStatus.Active, StartsAt = start, EndsAt = end };
        Assert.True(ElevatedWindow.IsLive(g, now.AddDays(13)));
        Assert.False(ElevatedWindow.IsLive(g, end));
        Assert.True(ElevatedWindow.Expired(g, end));
        Assert.False(ElevatedWindow.IsLive(new ElevatedAccess { Status = ElevatedStatus.Pending, StartsAt = start, EndsAt = end }, now));
    }

    [Fact]
    public void Retention_never_drops_young_or_held_months_and_marks_cold_after_13()
    {
        var now = new DateTimeOffset(2026, 12, 16, 0, 0, 0, TimeSpan.Zero);
        Assert.Equal("audit_event_y2026m12", RetentionPlan.PartitionName(new DateOnly(2026, 12, 1)));
        Assert.Equal(["audit_event_y2026m12", "audit_event_y2027m01", "audit_event_y2027m02"], RetentionPlan.Upcoming(now));
        Assert.True(RetentionPlan.IsCold(new DateOnly(2025, 11, 1), now));
        Assert.False(RetentionPlan.IsCold(new DateOnly(2025, 12, 1), now));
        Assert.False(RetentionPlan.MayDrop(new DateOnly(2020, 1, 1), now, 7, false)); // 6 years 11 months
        Assert.True(RetentionPlan.MayDrop(new DateOnly(2019, 11, 1), now, 7, false));
        Assert.False(RetentionPlan.MayDrop(new DateOnly(2019, 11, 1), now, 7, true)); // legal hold
        Assert.False(RetentionPlan.MayDrop(new DateOnly(2021, 6, 1), now, 3, false)); // a shorter setting still keeps 7 years
        Assert.False(RetentionPlan.MayDrop(new DateOnly(2019, 11, 1), now, 10, false));
    }

    [Theory]
    [InlineData("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0 Safari/537.36", "Chrome 131 · Windows")]
    [InlineData("Mozilla/5.0 (Macintosh; Intel Mac OS X 14_5) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/17.5 Safari/605.1.15", "Safari 17 · macOS")]
    [InlineData("Mozilla/5.0 (Windows NT 10.0) AppleWebKit/537.36 Chrome/130.0 Safari/537.36 Edg/130.0", "Edge 130 · Windows")]
    public void User_agents_are_summarised(string ua, string expected) => Assert.Equal(expected, UserAgentSummary.Of(ua));

    [Fact]
    public void Pack_names_use_invariant_dates()
    {
        var prev = Thread.CurrentThread.CurrentCulture;
        try
        {
            Thread.CurrentThread.CurrentCulture = new System.Globalization.CultureInfo("ar-SA");
            Assert.Equal("CSCF · 2026-01-01 → 2026-12-03", PackNaming.Name("CSCF", new DateOnly(2026, 1, 1), new DateOnly(2026, 12, 3)));
        }
        finally { Thread.CurrentThread.CurrentCulture = prev; }
    }

    [Fact]
    public void Pdf_colours_must_be_plain_hex()
    {
        Assert.Equal("#123ABC", PackPdf.SafeColor("#123ABC"));
        Assert.Equal("#00684A", PackPdf.SafeColor("red;}body{display:none"));
        Assert.Equal("#00684A", PackPdf.SafeColor(null));
    }

    // ── Signatures ──────────────────────────────────────────────────────────────────────────────────────────────────

    internal static X509Certificate2 TestCert(string cn = "EPMS Evidence Service — Test")
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        var req = new CertificateRequest($"CN={cn}", key, HashAlgorithmName.SHA384);
        using var cert = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddYears(1));
        return X509CertificateLoader.LoadPkcs12(cert.Export(X509ContentType.Pkcs12), null);
    }

    /// <summary>A minimal one-page PDF with a classic cross-reference table (as Chromium writes).</summary>
    internal static byte[] MinimalPdf()
    {
        var objs = new[]
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Contents 4 0 R /Resources << /Font << /F1 5 0 R >> >> >>",
            "<< /Length 44 >>\nstream\nBT /F1 18 Tf 72 720 Td (Evidence) Tj ET\nendstream",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
        };
        var sb = new StringBuilder("%PDF-1.7\n");
        var offsets = new List<int>();
        for (var i = 0; i < objs.Length; i++)
        {
            offsets.Add(Encoding.Latin1.GetByteCount(sb.ToString()));
            sb.Append($"{i + 1} 0 obj\n{objs[i]}\nendobj\n");
        }
        var xref = Encoding.Latin1.GetByteCount(sb.ToString());
        sb.Append($"xref\n0 {objs.Length + 1}\n0000000000 65535 f\r\n");
        foreach (var o in offsets) sb.Append($"{o:D10} 00000 n\r\n");
        sb.Append($"trailer\n<< /Size {objs.Length + 1} /Root 1 0 R /ID [<0011><0011>] >>\nstartxref\n{xref}\n%%EOF\n");
        return Encoding.Latin1.GetBytes(sb.ToString());
    }

    [Fact]
    public async Task Pades_signature_validates_and_any_change_breaks_it()
    {
        using var cert = TestCert();
        var signed = await PdfSigner.SignAsync(MinimalPdf(), "EPMS Evidence Service — Test", DateTimeOffset.UtcNow, c => Task.FromResult(Cms.SignDetached(c, cert)));
        var info = PdfSigner.Verify(signed);
        Assert.NotNull(info);
        Assert.True(info!.Valid);
        Assert.Equal("ETSI.CAdES.detached", info.SubFilter);
        Assert.True(info.HasEssSigningCertificateV2);
        Assert.True(info.CoversWholeFile);
        Assert.Contains("EPMS Evidence Service", info.Signer);
        Assert.Contains("/AcroForm", Encoding.Latin1.GetString(signed));

        var tampered = signed.ToArray();
        var i = Encoding.Latin1.GetString(tampered).IndexOf("(Evidence)", StringComparison.Ordinal);
        tampered[i + 1] = (byte)'X';
        Assert.False(PdfSigner.Verify(tampered)!.Valid);
        Assert.Null(PdfSigner.Verify(MinimalPdf()));
    }

    [Fact]
    public void Detached_cms_carries_the_ess_attribute_and_verifies()
    {
        using var cert = TestCert();
        var data = "manifest"u8.ToArray();
        var sig = Cms.SignDetached(data, cert);
        Assert.NotNull(Cms.VerifyDetached(data, sig));
        Assert.Null(Cms.VerifyDetached("manifesT"u8.ToArray(), sig));
        var cms = new System.Security.Cryptography.Pkcs.SignedCms(new System.Security.Cryptography.Pkcs.ContentInfo(data), true);
        cms.Decode(sig);
        var oids = cms.SignerInfos[0].SignedAttributes.Cast<CryptographicAttributeObject>().Select(a => a.Oid.Value).ToList();
        Assert.Contains("1.2.840.113549.1.9.3", oids);  // content-type
        Assert.Contains("1.2.840.113549.1.9.4", oids);  // message-digest
        Assert.Contains(Cms.SigningCertificateV2Oid, oids);
        Assert.DoesNotContain("1.2.840.113549.1.9.5", oids); // no signing-time (PAdES uses /M)
    }

    // ── epms-verify ─────────────────────────────────────────────────────────────────────────────────────────────────

    private static string Pack(X509Certificate2 cert, Action<Dictionary<string, byte[]>>? tamper = null, bool tamperManifest = false)
    {
        var files = new Dictionary<string, byte[]> { ["report.pdf"] = "%PDF-1.7 x"u8.ToArray(), ["csv/attestations.csv"] = Encoding.UTF8.GetBytes("﻿a,b\r\n1,2\r\n") };
        var manifest = PackManifest.Build(new Dictionary<string, object?> { ["name"] = "Test" },
            files.Select(f => new ManifestFile(f.Key, Hex.Sha256(f.Value), f.Value.Length)).ToList(), 7, "aa", "2026-12-01", "bb");
        var mBytes = Encoding.UTF8.GetBytes(manifest);
        var sig = Cms.SignDetached(mBytes, cert);
        if (tamperManifest) mBytes = Encoding.UTF8.GetBytes(manifest.Replace("\"Test\"", "\"Tset\"", StringComparison.Ordinal));
        tamper?.Invoke(files);
        var path = Path.Combine(Path.GetTempPath(), $"pack-{Guid.NewGuid():N}.zip");
        using (var z = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            void Add(string name, byte[] content) { using var s = z.CreateEntry(name).Open(); s.Write(content); }
            Add("manifest.json", mBytes);
            Add("manifest.sig", sig);
            Add("signer.pem", Encoding.ASCII.GetBytes(cert.ExportCertificatePem()));
            foreach (var (k, v) in files) Add(k, v);
        }
        return path;
    }

    [Fact]
    public void Epms_verify_accepts_a_valid_pack()
    {
        using var cert = TestCert();
        var r = EpmsVerify.Verifier.VerifyPack(Pack(cert), cert.ExportCertificatePem(), null);
        Assert.True(r.Ok, string.Join("; ", r.Messages));
        Assert.Equal(2, r.FilesOk);
        Assert.Equal("2026-12-01", r.AnchorDate);
        Assert.Contains(r.Messages, m => m.StartsWith("Signature valid", StringComparison.Ordinal));
        Assert.Contains(r.Messages, m => m.StartsWith("Anchor reference present", StringComparison.Ordinal));
    }

    [Fact]
    public void Epms_verify_names_a_tampered_file()
    {
        using var cert = TestCert();
        var r = EpmsVerify.Verifier.VerifyPack(Pack(cert, f => f["csv/attestations.csv"][4] ^= 1), null, null);
        Assert.False(r.Ok);
        Assert.True(r.SignatureValid);
        Assert.Equal(["csv/attestations.csv"], r.FailedFiles);
        Assert.Contains(r.Messages, m => m.Contains("FAILED: csv/attestations.csv", StringComparison.Ordinal));
    }

    [Fact]
    public void Epms_verify_rejects_a_tampered_manifest()
    {
        using var cert = TestCert();
        var r = EpmsVerify.Verifier.VerifyPack(Pack(cert, tamperManifest: true), null, null);
        Assert.False(r.Ok);
        Assert.False(r.SignatureValid);
    }

    [Fact]
    public void Epms_verify_rejects_the_wrong_key()
    {
        using var cert = TestCert();
        using var other = TestCert("Someone else");
        var r = EpmsVerify.Verifier.VerifyPack(Pack(cert), other.ExportCertificatePem(), null);
        Assert.False(r.Ok);
        Assert.Contains(r.Messages, m => m.Contains("different key", StringComparison.Ordinal));
    }

    [Fact]
    public void Epms_verify_flags_an_unlisted_file()
    {
        using var cert = TestCert();
        var r = EpmsVerify.Verifier.VerifyPack(Pack(cert, f => f["extra.txt"] = [1]), null, null);
        Assert.False(r.Ok);
        Assert.Contains("extra.txt", r.FailedFiles);
    }

    private static string CraftedZip(params (string Name, byte[] Content)[] entries)
    {
        var path = Path.Combine(Path.GetTempPath(), $"crafted-{Guid.NewGuid():N}.zip");
        using var z = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (name, content) in entries) { using var s = z.CreateEntry(name).Open(); s.Write(content); }
        return path;
    }

    [Fact]
    public void Epms_verify_rejects_duplicate_and_unsafe_entry_names()
    {
        using var cert = TestCert();
        // A valid pack plus a second manifest.json: refused before anything is trusted.
        var valid = Pack(cert);
        var entries = new List<(string, byte[])>();
        using (var z = ZipFile.OpenRead(valid))
            foreach (var e in z.Entries) { using var s = e.Open(); using var ms = new MemoryStream(); s.CopyTo(ms); entries.Add((e.FullName, ms.ToArray())); }
        var dup = EpmsVerify.Verifier.VerifyPack(CraftedZip([.. entries, ("manifest.json", "{}"u8.ToArray())]), null, null);
        Assert.False(dup.Ok);
        Assert.Contains("manifest.json", dup.FailedFiles);
        Assert.Contains(dup.Messages, m => m.Contains("duplicate", StringComparison.Ordinal));
        // Case-only and "./" variants collide too.
        Assert.False(EpmsVerify.Verifier.VerifyPack(CraftedZip([.. entries, ("CSV/attestations.csv", [1])]), null, null).Ok);
        Assert.False(EpmsVerify.Verifier.VerifyPack(CraftedZip([.. entries, ("./report.pdf", [1])]), null, null).Ok);

        var problems = EpmsVerify.Verifier.CheckEntryNames(["a.csv", "A.CSV", "./b.csv", "c\\d.csv", "/etc/passwd", "x/../y", "C:/w", "ok/fine.csv", "dir/"]);
        var bad = problems.Select(p => p.Name).ToHashSet();
        Assert.Equal(new HashSet<string> { "A.CSV", "./b.csv", "c\\d.csv", "/etc/passwd", "x/../y", "C:/w" }, bad);
        Assert.Empty(EpmsVerify.Verifier.CheckEntryNames(["manifest.json", "csv/a.csv", "documents/POL-IT-0012/v3.1.pdf"]));
    }

    [Fact]
    public async Task Worm_store_refuses_overwrite_and_early_delete()
    {
        var store = new InMemoryWormStore();
        await store.PutAsync("k", [1], DateTimeOffset.UtcNow.AddYears(7), default);
        await Assert.ThrowsAsync<WormViolationException>(() => store.PutAsync("k", [2], DateTimeOffset.UtcNow.AddYears(7), default));
        await Assert.ThrowsAsync<WormViolationException>(() => store.DeleteAsync("k", default));
        Assert.Equal([1], await store.GetAsync("k", default));
    }
}
