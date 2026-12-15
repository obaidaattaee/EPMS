using Epms.Kernel.Api;
using Epms.Kernel.Audit;
using Epms.Kernel.Data;
using Epms.Kernel.Events;
using Epms.Kernel.Files;
using Epms.Kernel.Security;
using Epms.Kernel.Tenancy;
using Epms.Kernel.Time;
using Epms.Modules.Adm.Contracts;
using Epms.Modules.Adm.Domain;
using Epms.Modules.Adm.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Adm.Application;

public sealed record BrandingDto(Guid? LogoFileId, string? LogoUrl, string? LogoStatus, string PrimaryColor, string PrimaryColorDark, string FontLatin,
    string FontArabic, string? WatermarkTextEn, string? WatermarkTextAr, string? ExportFooterEn, string? ExportFooterAr, long Version,
    IReadOnlyList<string> Palette, IReadOnlyList<string> LatinFonts, IReadOnlyList<string> ArabicFonts, string Subdomain,
    Guid? ExternalLogoFileId = null, string? ExternalLogoUrl = null, string? ExternalLogoStatus = null, string? ExternalPrimaryColor = null,
    string? ExternalPrimaryColorDark = null);
/// <summary>The sign-in page and shell look; the External* values (G-M09-2) replace logo and colour for external users when set.</summary>
public sealed record PublicBrandingDto(string? LogoUrl, string PrimaryColor, string PrimaryColorDark, string FontLatin, string FontArabic,
    string? ExternalLogoUrl = null, string? ExternalPrimaryColor = null, string? ExternalPrimaryColorDark = null);
public sealed record SaveBrandingRequest(Guid? LogoFileId, string PrimaryColor, string FontLatin, string FontArabic, string? WatermarkTextEn,
    string? WatermarkTextAr, string? ExportFooterEn, string? ExportFooterAr, Guid? ExternalLogoFileId = null, string? ExternalPrimaryColor = null);

internal sealed record BrandingSnapshot(Guid? LogoFileId, string PrimaryColor, string FontLatin, string FontArabic, string? WatermarkTextEn,
    string? WatermarkTextAr, string? ExportFooterEn, string? ExportFooterAr, Guid? ExternalLogoFileId = null, string? ExternalPrimaryColor = null);

/// <summary>Tenant branding (ADM-06): logo, contrast-checked colour, allow-listed fonts, export watermark and footer.</summary>
public sealed class BrandingHandlers(
    AdmDbContext db, IUnitOfWork uow, IAuditWriter audit, IOutbox outbox, IPermissionService permissions, ICurrentUser me, IClock clock,
    ConfigHistory history, IFileService files, ITenantContext tenant) : IConfigRestorer, IBranding
{
    public static readonly string[] LatinFonts = ["Figtree", "Inter", "Roboto"];
    public static readonly string[] ArabicFonts = ["Almarai", "IBM Plex Sans Arabic", "Tajawal", "Noto Kufi Arabic"];
    private static readonly string[] LogoTypes = ["image/png", "image/svg+xml"];
    private const long MaxLogoBytes = 1024 * 1024;

    public IReadOnlyList<string> Areas => [ConfigAreas.Branding];

    private async Task<BrandingSettings> RowAsync(CancellationToken ct) =>
        await db.Brandings.AsNoTracking().FirstOrDefaultAsync(ct) ?? new BrandingSettings();

    public async Task<BrandingInfo> GetAsync(CancellationToken ct)
    {
        var b = await RowAsync(ct);
        return new BrandingInfo(b.LogoFileId, b.PrimaryColor, Contrast.DarkVariant(b.PrimaryColor), b.FontLatin, b.FontArabic, b.WatermarkTextEn,
            b.WatermarkTextAr, b.ExportFooterEn, b.ExportFooterAr, b.Version);
    }

    public async Task<BrandingDto> GetForAdminAsync(CancellationToken ct)
    {
        permissions.Require(AdmPermissions.ConfigOrg);
        var b = await RowAsync(ct);
        var logo = b.LogoFileId is { } id ? await files.GetAsync(id, ct) : null;
        var ext = b.ExternalLogoFileId is { } eid ? await files.GetAsync(eid, ct) : null;
        return new BrandingDto(b.LogoFileId, logo?.Status == FileStatus.Clean ? logo.DownloadUrl : null, logo?.Status, b.PrimaryColor, Contrast.DarkVariant(b.PrimaryColor),
            b.FontLatin, b.FontArabic, b.WatermarkTextEn, b.WatermarkTextAr, b.ExportFooterEn, b.ExportFooterAr, b.Version, Contrast.Palette, LatinFonts, ArabicFonts,
            $"{tenant.Tenant?.Slug}.epms.example", b.ExternalLogoFileId, ext?.Status == FileStatus.Clean ? ext.DownloadUrl : null, ext?.Status,
            b.ExternalPrimaryColor, b.ExternalPrimaryColor is { } ec ? Contrast.DarkVariant(ec) : null);
    }

    /// <summary>The subset the sign-in page needs; no authentication. A logo shows only once it has been scanned clean.</summary>
    public async Task<PublicBrandingDto> GetPublicAsync(CancellationToken ct)
    {
        var b = await RowAsync(ct);
        var logo = b.LogoFileId is { } id ? await files.GetAsync(id, ct) : null;
        var ext = b.ExternalLogoFileId is { } eid ? await files.GetAsync(eid, ct) : null;
        return new PublicBrandingDto(logo?.Status == FileStatus.Clean ? logo.DownloadUrl : null, b.PrimaryColor, Contrast.DarkVariant(b.PrimaryColor), b.FontLatin, b.FontArabic,
            ext?.Status == FileStatus.Clean ? ext.DownloadUrl : null, b.ExternalPrimaryColor, b.ExternalPrimaryColor is { } ec ? Contrast.DarkVariant(ec) : null);
    }

    public async Task<BrandingDto> SaveAsync(SaveBrandingRequest req, IfMatch ifMatch, CancellationToken ct)
    {
        permissions.Require(AdmPermissions.ConfigOrg);
        var color = (req.PrimaryColor ?? "").Trim().ToUpperInvariant();
        if (!Contrast.IsHex(color)) throw new ValidationFailedException(new Dictionary<string, string[]> { ["primaryColor"] = ["#RRGGBB"] });
        if (Contrast.Ratio(color, Contrast.White) < Contrast.TextAa)
            throw new EpmsProblemException(422, "contrast", new Dictionary<string, string[]>
            {
                ["primaryColor"] = [$"{Contrast.Ratio(color, Contrast.White):0.0}:1 < 4.5:1"],
            });
        var extColor = string.IsNullOrWhiteSpace(req.ExternalPrimaryColor) ? null : req.ExternalPrimaryColor.Trim().ToUpperInvariant();
        if (extColor is not null && !Contrast.IsHex(extColor)) throw new ValidationFailedException(new Dictionary<string, string[]> { ["externalPrimaryColor"] = ["#RRGGBB"] });
        if (extColor is not null && Contrast.Ratio(extColor, Contrast.White) < Contrast.TextAa)
            throw new EpmsProblemException(422, "contrast", new Dictionary<string, string[]>
            {
                ["externalPrimaryColor"] = [$"{Contrast.Ratio(extColor, Contrast.White):0.0}:1 < 4.5:1"],
            });
        if (!LatinFonts.Contains(req.FontLatin)) throw new EpmsProblemException(422, "font_not_allowed", new Dictionary<string, string[]> { ["fontLatin"] = ["not_allowed"] });
        if (!ArabicFonts.Contains(req.FontArabic)) throw new EpmsProblemException(422, "font_not_allowed", new Dictionary<string, string[]> { ["fontArabic"] = ["not_allowed"] });
        foreach (var (k, v) in new[] { ("watermarkTextEn", req.WatermarkTextEn), ("watermarkTextAr", req.WatermarkTextAr), ("exportFooterEn", req.ExportFooterEn), ("exportFooterAr", req.ExportFooterAr) })
            if (v is { Length: > 120 }) throw new ValidationFailedException(new Dictionary<string, string[]> { [k] = ["max 120"] });
        var current = await RowAsync(ct);
        // A logo is checked when it changes (an unchanged one was checked when it was saved).
        if (req.LogoFileId is { } logoId && logoId != current.LogoFileId) await CheckLogoAsync(logoId, ct);
        if (req.ExternalLogoFileId is { } extLogoId && extLogoId != current.ExternalLogoFileId) await CheckLogoAsync(extLogoId, ct);
        await uow.ExecuteAsync(async c =>
        {
            var row = await db.Brandings.FirstOrDefaultAsync(c);
            if (row is null) { row = new BrandingSettings(); db.Brandings.Add(row); }
            ifMatch.Check(row.Version);
            var before = Snapshot(row);
            row.LogoFileId = req.LogoFileId; row.PrimaryColor = color; row.FontLatin = req.FontLatin; row.FontArabic = req.FontArabic;
            row.WatermarkTextEn = Check.Trim(req.WatermarkTextEn); row.WatermarkTextAr = Check.Trim(req.WatermarkTextAr);
            row.ExportFooterEn = Check.Trim(req.ExportFooterEn); row.ExportFooterAr = Check.Trim(req.ExportFooterAr);
            row.ExternalLogoFileId = req.ExternalLogoFileId; row.ExternalPrimaryColor = extColor;
            var after = Snapshot(row);
            if (before == after) return;
            row.Version++;
            (row.UpdatedBy, row.UpdatedAt) = (me.UserId, clock.UtcNow);
            audit.Record("adm.branding.changed", "adm.branding", "branding", before, after);
            outbox.Publish(new BrandingChanged(row.Version));
            await history.RecordAsync(ConfigAreas.Branding, "branding", after, "Branding updated", "عُدّلت الهوية البصرية", c);
        }, ct);
        return await GetForAdminAsync(ct);
    }

    public async Task RestoreAsync(string area, string objectKey, string? snapshot, CancellationToken ct)
    {
        var s = Snap.Read<BrandingSnapshot>(snapshot) ?? throw new EpmsProblemException(409, "rollback_not_supported");
        var row = await db.Brandings.FirstOrDefaultAsync(ct);
        if (row is null) { row = new BrandingSettings(); db.Brandings.Add(row); }
        var before = Snapshot(row);
        row.LogoFileId = s.LogoFileId; row.PrimaryColor = s.PrimaryColor; row.FontLatin = s.FontLatin; row.FontArabic = s.FontArabic;
        row.WatermarkTextEn = s.WatermarkTextEn; row.WatermarkTextAr = s.WatermarkTextAr; row.ExportFooterEn = s.ExportFooterEn; row.ExportFooterAr = s.ExportFooterAr;
        row.ExternalLogoFileId = s.ExternalLogoFileId; row.ExternalPrimaryColor = s.ExternalPrimaryColor;
        row.Version++;
        (row.UpdatedBy, row.UpdatedAt) = (me.UserId, clock.UtcNow);
        audit.Record("adm.branding.restored", "adm.branding", "branding", before, s);
        outbox.Publish(new BrandingChanged(row.Version));
    }

    private static BrandingSnapshot Snapshot(BrandingSettings b) => new(b.LogoFileId, b.PrimaryColor, b.FontLatin, b.FontArabic, b.WatermarkTextEn,
        b.WatermarkTextAr, b.ExportFooterEn, b.ExportFooterAr, b.ExternalLogoFileId, b.ExternalPrimaryColor);

    /// <summary>A logo must be a clean PNG or SVG of at most 1 MB whose bytes match its type.</summary>
    private async Task CheckLogoAsync(Guid logoId, CancellationToken ct)
    {
        var f = await files.GetAsync(logoId, ct) ?? throw new EpmsProblemException(422, "invalid_logo");
        if (!LogoTypes.Contains(f.ContentType) || f.Size > MaxLogoBytes) throw new EpmsProblemException(422, "invalid_logo");
        if (f.Status != FileStatus.Clean) throw new EpmsProblemException(422, "logo_not_clean");
        var (content, _, _) = await files.OpenReadAsync(logoId, ct);
        await using (content)
        {
            using var buffer = new MemoryStream();
            await content.CopyToAsync(buffer, ct);
            if (!LogoSniffer.Matches(buffer.ToArray(), f.ContentType)) throw new EpmsProblemException(422, "invalid_logo");
        }
    }
}

/// <summary>Checks a logo's bytes, not its name: a PNG signature, or SVG markup without scripts or event handlers.</summary>
public static class LogoSniffer
{
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    public static bool Matches(byte[] bytes, string contentType)
    {
        if (contentType == "image/png") return bytes.Length > Png.Length && bytes.AsSpan(0, Png.Length).SequenceEqual(Png);
        if (contentType != "image/svg+xml") return false;
        string text;
        try { text = new System.Text.UTF8Encoding(false, true).GetString(bytes); }
        catch (System.Text.DecoderFallbackException) { return false; }
        var head = text.TrimStart('\uFEFF', '\t', '\r', '\n', ' ');
        if (!(head.StartsWith("<svg", StringComparison.OrdinalIgnoreCase) || head.StartsWith("<?xml", StringComparison.OrdinalIgnoreCase))) return false;
        if (!text.Contains("<svg", StringComparison.OrdinalIgnoreCase)) return false;
        return !System.Text.RegularExpressions.Regex.IsMatch(text, @"<script|<foreignObject|javascript:|\son[a-z]+\s*=", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    }
}
