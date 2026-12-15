using Epms.Kernel.Api;
using Epms.Kernel.Audit;
using Epms.Kernel.Time;
using Epms.Modules.Iam.Contracts;
using Epms.Modules.Vio.Contracts;
using Epms.Modules.Vio.Domain;
using Epms.Modules.Vio.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Vio.Application;

public sealed record SettingsDto(bool AnonymousEnabled, bool ExternalEnabled, bool ReporterSeesOutcome, IReadOnlyList<PersonRef> IntakeTeam,
    IReadOnlyList<string> ItsmFields, IReadOnlyList<string> AvailableItsmFields, bool ItsmConfigured);
public sealed record SettingsUpdate(bool? AnonymousEnabled, bool? ExternalEnabled, bool? ReporterSeesOutcome, IReadOnlyList<Guid>? IntakeUserIds, IReadOnlyList<string>? ItsmFields);
public sealed record CategoryUpsert(string? NameEn, string? NameAr, bool? Active, int? Sort);

/// <summary>Speak-up settings (VIO-01 config, M16-US-09): vio.configure.</summary>
internal sealed class SettingsService(VioDbContext db, VioScope scope, VioAccess access, IUserDirectory users, IAuditWriter audit, IClock clock, ICaseExportService export)
{
    public async Task<SettingsDto> GetAsync(CancellationToken ct)
    {
        access.RequireConfigure();
        var s = await scope.AsSystemAsync(c => db.Settings.AsNoTracking().FirstOrDefaultAsync(c), ct) ?? new VioSettings();
        var people = (await users.GetManyAsync(s.IntakeUserIds, ct)).Select(u => new PersonRef(u.Id, u.DisplayName(access.Language), u.Initials, u.AvatarColor)).ToList();
        return new SettingsDto(s.AnonymousEnabled, s.ExternalEnabled, s.ReporterSeesOutcome, people, s.ItsmFields, export.AvailableFields, false);
    }

    public async Task<SettingsDto> UpdateAsync(SettingsUpdate body, CancellationToken ct)
    {
        access.RequireConfigure();
        if (body.IntakeUserIds is { } intake)
        {
            var holders = await users.ScopesByPermissionAsync(VioPermissions.ManageCases, ct);
            if (intake.Any(id => !holders.ContainsKey(id))) throw new EpmsProblemException(422, "member_not_investigator");
        }
        if (body.ItsmFields is { } fields && fields.Any(f => !export.AvailableFields.Contains(f)))
            throw new ValidationFailedException(new Dictionary<string, string[]> { ["itsmFields"] = ["Unknown field."] });
        await scope.AsSystemAsync(async c =>
        {
            var s = await db.Settings.FirstOrDefaultAsync(c);
            if (s is null) db.Settings.Add(s = new VioSettings());
            var before = new { s.AnonymousEnabled, s.ExternalEnabled, s.ReporterSeesOutcome, intake = s.IntakeUserIds, itsm = s.ItsmFields };
            s.AnonymousEnabled = body.AnonymousEnabled ?? s.AnonymousEnabled;
            s.ExternalEnabled = body.ExternalEnabled ?? s.ExternalEnabled;
            s.ReporterSeesOutcome = body.ReporterSeesOutcome ?? s.ReporterSeesOutcome;
            s.IntakeUserIds = body.IntakeUserIds?.Distinct().ToArray() ?? s.IntakeUserIds;
            s.ItsmFields = body.ItsmFields?.Distinct().ToArray() ?? s.ItsmFields;
            s.UpdatedAt = clock.UtcNow;
            s.UpdatedBy = access.Me;
            audit.Record(AuditAction.Updated, "vio_settings", "settings", before, new { s.AnonymousEnabled, s.ExternalEnabled, s.ReporterSeesOutcome, intake = s.IntakeUserIds, itsm = s.ItsmFields });
            return true;
        }, ct);
        return await GetAsync(ct);
    }

    public async Task<CategoryDto> CreateCategoryAsync(CategoryUpsert body, CancellationToken ct)
    {
        access.RequireConfigure();
        var (en, ar) = Names(body);
        return await scope.AsSystemAsync(async c =>
        {
            var key = Slug(en);
            var existing = await db.Categories.AsNoTracking().Select(x => x.Key).ToListAsync(c);
            var unique = key;
            for (var i = 2; existing.Contains(unique); i++) unique = $"{key}-{i}";
            var row = new Category
            {
                Id = Guid.CreateVersion7(), Key = unique, NameEn = en, NameAr = ar, Active = body.Active ?? true,
                Sort = body.Sort ?? (await db.Categories.AsNoTracking().MaxAsync(x => (int?)x.Sort, c) ?? 0) + 10,
            };
            db.Categories.Add(row);
            audit.Record(AuditAction.Created, "vio_category", row.Id.ToString(), after: new { row.Key, row.NameEn, row.NameAr, row.Active });
            return new CategoryDto(row.Id, row.Key, row.NameEn, row.NameAr, row.Name(access.Language), row.Active, row.Sort);
        }, ct);
    }

    public async Task<CategoryDto> UpdateCategoryAsync(Guid id, CategoryUpsert body, CancellationToken ct)
    {
        access.RequireConfigure();
        return await scope.AsSystemAsync(async c =>
        {
            var row = await db.Categories.FirstOrDefaultAsync(x => x.Id == id, c) ?? throw new NotFoundException();
            var before = new { row.NameEn, row.NameAr, row.Active, row.Sort };
            if (body.NameEn is not null || body.NameAr is not null)
            {
                var (en, ar) = Names(new CategoryUpsert(body.NameEn ?? row.NameEn, body.NameAr ?? row.NameAr, null, null));
                row.NameEn = en; row.NameAr = ar;
            }
            row.Active = body.Active ?? row.Active;
            row.Sort = body.Sort ?? row.Sort;
            audit.Record(AuditAction.Updated, "vio_category", row.Id.ToString(), before, new { row.NameEn, row.NameAr, row.Active, row.Sort });
            return new CategoryDto(row.Id, row.Key, row.NameEn, row.NameAr, row.Name(access.Language), row.Active, row.Sort);
        }, ct);
    }

    /// <summary>People who can handle cases (vio.manage_cases), for the intake and team pickers.</summary>
    public async Task<IReadOnlyList<PersonRef>> InvestigatorsAsync(CancellationToken ct)
    {
        if (!access.CanConfigure && !access.CanAssign) access.RequireConfigure();
        var holders = await users.ScopesByPermissionAsync(VioPermissions.ManageCases, ct);
        return (await users.GetManyAsync(holders.Keys.ToList(), ct)).Where(u => u.Status == "active")
            .OrderBy(u => u.NameEn, StringComparer.Ordinal).Select(u => new PersonRef(u.Id, u.DisplayName(access.Language), u.Initials, u.AvatarColor)).ToList();
    }

    private static (string En, string Ar) Names(CategoryUpsert b)
    {
        var en = b.NameEn?.Trim() ?? ""; var ar = b.NameAr?.Trim() ?? "";
        var errors = new Dictionary<string, string[]>();
        if (en.Length is 0 or > 100) errors["nameEn"] = ["Enter an English name (up to 100 characters)."];
        if (ar.Length is 0 or > 100) errors["nameAr"] = ["Enter an Arabic name (up to 100 characters)."];
        if (errors.Count > 0) throw new ValidationFailedException(errors);
        return (en, ar);
    }

    internal static string Slug(string s)
    {
        var chars = s.ToLowerInvariant().Select(ch => char.IsAsciiLetterOrDigit(ch) ? ch : '_').ToArray();
        var slug = string.Join('_', new string(chars).Split('_', StringSplitOptions.RemoveEmptyEntries));
        return slug.Length == 0 ? "category" : slug[..Math.Min(slug.Length, 40)];
    }
}
