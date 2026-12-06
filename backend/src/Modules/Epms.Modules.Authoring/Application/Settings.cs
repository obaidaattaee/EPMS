using Epms.Kernel.Api;
using Epms.Kernel.Audit;
using Epms.Kernel.Data;
using Epms.Kernel.Security;
using Epms.Modules.Authoring.Domain;
using Epms.Modules.Authoring.Infrastructure;
using Epms.Modules.Lib.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Authoring.Application;

public sealed record AutSettingsDto(int MaxAttachmentMb, int AutosaveCeilingS, bool AllowDocxConvert, long Version);
public sealed record AutSettingsRequest(int? MaxAttachmentMb, bool? AllowDocxConvert);

/// <summary>Attachment size limit and Word conversion (templates screen, config.documents). The autosave ceiling is read-only.</summary>
internal sealed class SettingsService(AutDbContext db, IUnitOfWork uow, IPermissionService permissions, IAuditWriter audit)
{
    public async Task<AutSettingsDto> CurrentAsync(CancellationToken ct)
    {
        var s = await db.Settings.AsNoTracking().FirstOrDefaultAsync(ct) ?? new AutSettings();
        return new AutSettingsDto(s.MaxAttachmentMb, s.AutosaveCeilingS, s.AllowDocxConvert, s.Version);
    }

    public async Task<AutSettingsDto> GetAsync(CancellationToken ct)
    {
        permissions.Require(LibPermissions.ConfigDocuments);
        return await CurrentAsync(ct);
    }

    public async Task<AutSettingsDto> UpdateAsync(AutSettingsRequest r, string? ifMatch, CancellationToken ct)
    {
        permissions.Require(LibPermissions.ConfigDocuments);
        if (r.MaxAttachmentMb is < 1 or > 500) throw new ValidationFailedException(new Dictionary<string, string[]> { ["maxAttachmentMb"] = ["1–500"] });
        await uow.ExecuteAsync(async c =>
        {
            var s = await db.Settings.FirstOrDefaultAsync(c);
            if (s is null) { s = new AutSettings(); db.Settings.Add(s); }
            else Preconditions.Check(ifMatch, s.Version);
            var before = new { s.MaxAttachmentMb, s.AllowDocxConvert };
            s.MaxAttachmentMb = r.MaxAttachmentMb ?? s.MaxAttachmentMb;
            s.AllowDocxConvert = r.AllowDocxConvert ?? s.AllowDocxConvert;
            s.Version++;
            audit.Record("aut.settings.changed", "aut.settings", "settings", before, new { s.MaxAttachmentMb, s.AllowDocxConvert });
        }, ct);
        return await CurrentAsync(ct);
    }
}
