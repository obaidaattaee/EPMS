using System.Text.Json.Nodes;
using Epms.Kernel.Api;
using Epms.Kernel.Data;
using Epms.Kernel.Security;
using Epms.Kernel.Time;
using Epms.Modules.Adm.Contracts;
using Epms.Modules.Adm.Domain;
using Epms.Modules.Adm.Infrastructure;
using Epms.Modules.Iam.Contracts;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Epms.Modules.Adm.Application;

/// <summary>Read side of the org structure for every module (docs/14), and the unit list IAM uses for its pickers.</summary>
public sealed class OrgDirectory(AdmDbContext db, IUserDirectory users) : IOrgDirectory, IOrgUnitSource
{
    private List<OrgUnit>? _units;

    private async Task<List<OrgUnit>> AllAsync(CancellationToken ct) =>
        _units ??= await db.OrgUnits.AsNoTracking().OrderBy(u => u.Sort).ThenBy(u => u.NameEn).ToListAsync(ct);

    private static OrgUnitInfo Info(OrgUnit u, IReadOnlyList<OrgUnit> all) => new(u.Id, u.Code, u.NameEn, u.NameAr, u.ParentId,
        u.ParentId is { } p ? all.FirstOrDefault(x => x.Id == p)?.Code : null, u.HeadUserId, u.HeadVacant, u.Active, u.Source);

    public async Task<IReadOnlyList<OrgUnitInfo>> UnitsAsync(CancellationToken ct)
    {
        var all = await AllAsync(ct);
        return all.Select(u => Info(u, all)).ToList();
    }

    public async Task<OrgUnitInfo?> GetUnitAsync(string code, CancellationToken ct)
    {
        var all = await AllAsync(ct);
        return all.FirstOrDefault(u => u.Code == code) is { } u ? Info(u, all) : null;
    }

    public async Task<IReadOnlyList<OrgUnitInfo>> AncestorsAsync(string code, CancellationToken ct)
    {
        var all = await AllAsync(ct);
        var byId = all.ToDictionary(u => u.Id);
        var result = new List<OrgUnitInfo>();
        var current = all.FirstOrDefault(u => u.Code == code);
        while (current?.ParentId is { } p && byId.TryGetValue(p, out var parent) && result.Count < all.Count)
        {
            result.Add(Info(parent, all));
            current = parent;
        }
        return result;
    }

    public async Task<IReadOnlyList<OrgUnitInfo>> DescendantsAsync(string code, CancellationToken ct)
    {
        var all = await AllAsync(ct);
        var root = all.FirstOrDefault(u => u.Code == code);
        if (root is null) return [];
        var result = new List<OrgUnitInfo>();
        var queue = new Queue<Guid>([root.Id]);
        var seen = new HashSet<Guid> { root.Id };
        while (queue.TryDequeue(out var id))
            foreach (var child in all.Where(u => u.ParentId == id && seen.Add(u.Id)))
            {
                result.Add(Info(child, all));
                queue.Enqueue(child.Id);
            }
        return result;
    }

    public async Task<Guid?> HeadOfUnitAsync(string code, CancellationToken ct)
    {
        var all = await AllAsync(ct);
        var unit = all.FirstOrDefault(u => u.Code == code);
        if (unit is null) return null;
        if (unit.HeadUserId is { } h && !unit.HeadVacant) return h;
        foreach (var a in await AncestorsAsync(code, ct))
            if (a.HeadUserId is { } ah && !a.HeadVacant) return ah;
        return null;
    }

    public async Task<IReadOnlyList<LocationInfo>> LocationsAsync(CancellationToken ct) =>
        (await db.Locations.AsNoTracking().OrderBy(l => l.NameEn).ToListAsync(ct))
        .Select(l => new LocationInfo(l.Id, l.NameEn, l.NameAr, l.City, l.Country, l.TimeZone, l.Active)).ToList();

    public async Task<IReadOnlyList<JobTitleInfo>> JobTitlesAsync(CancellationToken ct) =>
        (await db.JobTitles.AsNoTracking().OrderBy(t => t.NameEn).ToListAsync(ct)).Select(t => new JobTitleInfo(t.Id, t.NameEn, t.NameAr, t.Active)).ToList();

    public async Task<IReadOnlyList<GroupInfo>> GroupsAsync(CancellationToken ct) =>
        (await db.Groups.AsNoTracking().OrderBy(g => g.NameEn).ToListAsync(ct)).Select(g => new GroupInfo(g.Id, g.NameEn, g.NameAr, g.Kind, g.Active)).ToList();

    public async Task<IReadOnlyList<Guid>> GroupMembersAsync(Guid groupId, CancellationToken ct)
    {
        var g = await db.Groups.AsNoTracking().FirstOrDefaultAsync(x => x.Id == groupId, ct);
        if (g is null || !g.Active) return [];
        return g.Kind == GroupKinds.Dynamic
            ? await users.MatchAsync(OrgHandlers.ToFilter(OrgHandlers.ReadRule(g.Rule)), ct)
            : await db.GroupMembers.AsNoTracking().Where(m => m.GroupId == groupId).Select(m => m.UserId).ToListAsync(ct);
    }

    public async Task<IReadOnlyList<GroupInfo>> GroupsOfUserAsync(Guid userId, CancellationToken ct)
    {
        var groups = await db.Groups.AsNoTracking().Where(g => g.Active).ToListAsync(ct);
        var staticIds = await db.GroupMembers.AsNoTracking().Where(m => m.UserId == userId).Select(m => m.GroupId).ToListAsync(ct);
        var result = new List<GroupInfo>();
        foreach (var g in groups)
        {
            var member = g.Kind == GroupKinds.Static
                ? staticIds.Contains(g.Id)
                : (await users.MatchAsync(OrgHandlers.ToFilter(OrgHandlers.ReadRule(g.Rule)), ct)).Contains(userId);
            if (member) result.Add(new GroupInfo(g.Id, g.NameEn, g.NameAr, g.Kind, g.Active));
        }
        return result;
    }

    public async Task<IReadOnlyDictionary<Guid, IReadOnlyList<Guid>>> GroupIdsOfUsersAsync(IReadOnlyCollection<Guid> userIds, CancellationToken ct)
    {
        var ids = userIds.Distinct().ToList();
        var map = ids.ToDictionary(id => id, _ => new List<Guid>());
        var groups = await db.Groups.AsNoTracking().Where(g => g.Active).ToListAsync(ct);
        foreach (var chunk in ids.Chunk(1000))
            foreach (var m in await db.GroupMembers.AsNoTracking().Where(m => chunk.Contains(m.UserId)).Select(m => new { m.UserId, m.GroupId }).ToListAsync(ct))
                if (groups.Any(g => g.Id == m.GroupId && g.Kind == GroupKinds.Static)) map[m.UserId].Add(m.GroupId);
        foreach (var g in groups.Where(g => g.Kind != GroupKinds.Static))
        {
            var members = (await users.MatchAsync(OrgHandlers.ToFilter(OrgHandlers.ReadRule(g.Rule)), ct)).ToHashSet();
            foreach (var id in ids) if (members.Contains(id)) map[id].Add(g.Id);
        }
        return map.ToDictionary(kv => kv.Key, kv => (IReadOnlyList<Guid>)kv.Value);
    }

    public async Task<IReadOnlyList<OrgUnitRef>> ListActiveAsync(CancellationToken ct) =>
        (await AllAsync(ct)).Where(u => u.Active).Select(u => new OrgUnitRef(u.Id, u.Code, u.NameEn, u.NameAr)).ToList();
}

/// <summary>
/// Write side for HR sync (M20) and the org importers. Joins the caller's transaction when there is one; every change is
/// audited and snapshotted by the same code the screens use. Saves after each call so later rows in a chunk can refer to
/// units created by earlier ones.
/// </summary>
public sealed class OrgDirectoryWriter(AdmDbContext db, IUnitOfWork uow, OrgHandlers org) : IOrgDirectoryWriter
{
    public Task<UpsertResult> UpsertUnitAsync(OrgUnitUpsert unit, CancellationToken ct) => uow.ExecuteAsync(async c =>
    {
        var code = unit.Code.Trim().ToUpperInvariant();
        var existing = await db.OrgUnits.AsNoTracking().FirstOrDefaultAsync(u => u.Code == code, c);
        Guid? parentId = null;
        if (unit.ParentCode is { Length: > 0 } pc)
            parentId = (await db.OrgUnits.AsNoTracking().FirstOrDefaultAsync(u => u.Code == pc.Trim().ToUpperInvariant(), c))?.Id
                ?? throw new ValidationFailedException(new Dictionary<string, string[]> { ["parentCode"] = ["unknown_parent"] });
        var head = unit.HeadUserId ?? existing?.HeadUserId;
        var saved = await org.SaveUnitAsync(existing?.Id, new SaveOrgUnitRequest(code, unit.NameEn, unit.NameAr, parentId, head), unit.Source, IfMatch.Any, c);
        var changed = existing is null || saved.Version != existing.Version;
        if (existing is not null && !existing.Active)
        {
            await org.SetUnitActiveCoreAsync(saved, await db.OrgUnits.ToListAsync(c), true, c);
            changed = true;
        }
        await db.SaveChangesAsync(c);
        return new UpsertResult(saved.Id, existing is null, changed);
    }, ct);

    public Task DeactivateUnitAsync(string code, CancellationToken ct) => uow.ExecuteAsync(async c =>
    {
        var all = await db.OrgUnits.ToListAsync(c);
        var unit = all.FirstOrDefault(u => u.Code == code) ?? throw new NotFoundException();
        await org.SetUnitActiveCoreAsync(unit, all, false, c);
        await db.SaveChangesAsync(c);
    }, ct);

    public Task<UpsertResult> UpsertLocationAsync(NamedUpsert location, CancellationToken ct) => uow.ExecuteAsync(async c =>
    {
        var name = location.NameEn.Trim().ToLower();
        var existing = await db.Locations.AsNoTracking().FirstOrDefaultAsync(l => l.NameEn.ToLower() == name, c);
        var saved = await org.SaveLocationCoreAsync(existing?.Id,
            new SaveLocationRequest(location.NameEn, location.NameAr, existing?.City, existing?.Country, existing?.TimeZone), location.Source, IfMatch.Any, c);
        await db.SaveChangesAsync(c);
        return new UpsertResult(saved.Id, existing is null, existing is null || saved.Version != existing.Version);
    }, ct);

    public Task<UpsertResult> UpsertJobTitleAsync(NamedUpsert title, CancellationToken ct) => uow.ExecuteAsync(async c =>
    {
        var name = title.NameEn.Trim().ToLower();
        var existing = await db.JobTitles.AsNoTracking().FirstOrDefaultAsync(t => t.NameEn.ToLower() == name, c);
        var saved = await org.SaveJobTitleCoreAsync(existing?.Id, new SaveJobTitleRequest(title.NameEn, title.NameAr), title.Source, IfMatch.Any, c);
        await db.SaveChangesAsync(c);
        return new UpsertResult(saved.Id, existing is null, existing is null || saved.Version != existing.Version);
    }, ct);

    public Task<UpsertResult> UpsertGroupAsync(NamedUpsert group, CancellationToken ct) => uow.ExecuteAsync(async c =>
    {
        var name = group.NameEn.Trim().ToLower();
        var existing = await db.Groups.AsNoTracking().FirstOrDefaultAsync(g => g.NameEn.ToLower() == name, c);
        var saved = await org.SaveGroupCoreAsync(existing?.Id, new SaveGroupRequest(group.NameEn, group.NameAr, existing?.Kind ?? GroupKinds.Static,
            OrgHandlers.ReadRule(existing?.Rule)), group.Source, IfMatch.Any, c);
        await db.SaveChangesAsync(c);
        return new UpsertResult(saved.Id, existing is null, existing is null || saved.Version != existing.Version);
    }, ct);

    public Task SetGroupMembersAsync(Guid groupId, IReadOnlyCollection<Guid> userIds, CancellationToken ct) => uow.ExecuteAsync(async c =>
    {
        await org.SetMembersCoreAsync(groupId, userIds, c);
        await db.SaveChangesAsync(c);
    }, ct);
}

/// <summary>Document types as M03–M14 read them.</summary>
public sealed class DocumentTypeCatalogue(AdmDbContext db) : IDocumentTypeCatalogue
{
    public async Task<IReadOnlyList<DocumentTypeInfo>> ListAsync(bool includeInactive, CancellationToken ct)
    {
        var types = await db.DocumentTypes.AsNoTracking().Where(t => includeInactive || t.Active).OrderBy(t => t.Sort).ThenBy(t => t.Code).ToListAsync(ct);
        var fields = await db.MetadataFields.AsNoTracking().ToListAsync(ct);
        return types.Select(t => Info(t, fields)).ToList();
    }

    public async Task<DocumentTypeInfo?> GetAsync(string code, CancellationToken ct)
    {
        var t = await db.DocumentTypes.AsNoTracking().FirstOrDefaultAsync(x => x.Code == code, ct);
        return t is null ? null : Info(t, await db.MetadataFields.AsNoTracking().ToListAsync(ct));
    }

    private static DocumentTypeInfo Info(DocumentType t, IReadOnlyList<MetadataField> fields)
    {
        var d = DocSetupHandlers.ToDto(t, fields, 0);
        return new DocumentTypeInfo(d.Code, d.NameEn, d.NameAr, d.Icon, d.IdPattern, d.ParentTypeCodes, d.ContentTemplateId, d.WorkflowTemplateId,
            d.WorkflowTemplateMinorId, d.ReviewMonths, d.RetentionYears, d.PublishRule, d.PriorVersionsVisible, d.HrDisciplinaryLink, d.AttestationDefault,
            d.MetadataFieldKeys, d.Active, d.Version);
    }
}

/// <summary>
/// LIB-03 / BR-15. The counter is bumped in one statement on its own connection and committed at once, so concurrent
/// creators never get the same number and a rolled-back document creation leaves a gap instead of a reused code.
/// Every issued code is also recorded in adm.id_allocation (append-only, unique per tenant).
/// </summary>
public sealed class DocumentCodeGenerator(AdmDbContext db, TenantConnections connections, ITenantCalendar calendar, ICurrentUser me) : IDocumentCodeGenerator
{
    public async Task<string> NextAsync(string typeCode, string deptCode, CancellationToken ct)
    {
        var (pattern, dept, scope, year) = await ResolveAsync(typeCode, deptCode, ct);
        await using var conn = await connections.OpenAsync(ct);
        // A code can already exist when the pattern changed (e.g. a year was added then removed): skip such numbers.
        for (var attempt = 0; attempt < 1000; attempt++)
        {
            await using var tx = await conn.BeginTransactionAsync(ct);
            await using var bump = new NpgsqlCommand("""
                INSERT INTO adm.id_counter (tenant_id, type_code, scope_key, last_value) VALUES (kernel.current_tenant(), @t, @s, 1)
                ON CONFLICT (tenant_id, type_code, scope_key) DO UPDATE SET last_value = adm.id_counter.last_value + 1
                RETURNING last_value
                """, conn, tx);
            bump.Parameters.AddWithValue("t", typeCode);
            bump.Parameters.AddWithValue("s", scope);
            var number = (long)(await bump.ExecuteScalarAsync(ct))!;
            var code = IdPattern.Format(pattern, typeCode, dept, year, number);
            await using var record = new NpgsqlCommand("""
                INSERT INTO adm.id_allocation (tenant_id, code, type_code, scope_key, number, allocated_by)
                VALUES (kernel.current_tenant(), @c, @t, @s, @n, @by) ON CONFLICT DO NOTHING
                """, conn, tx);
            record.Parameters.AddWithValue("c", code);
            record.Parameters.AddWithValue("t", typeCode);
            record.Parameters.AddWithValue("s", scope);
            record.Parameters.AddWithValue("n", number);
            record.Parameters.AddWithValue("by", (object?)me.UserId ?? DBNull.Value);
            var inserted = await record.ExecuteNonQueryAsync(ct);
            await tx.CommitAsync(ct);
            if (inserted == 1) return code;
        }
        throw new EpmsProblemException(409, "id_exhausted");
    }

    public async Task<string> PreviewAsync(string typeCode, string deptCode, CancellationToken ct)
    {
        var (pattern, dept, scope, year) = await ResolveAsync(typeCode, deptCode, ct);
        await using var conn = await connections.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand("SELECT last_value FROM adm.id_counter WHERE type_code = @t AND scope_key = @s", conn);
        cmd.Parameters.AddWithValue("t", typeCode);
        cmd.Parameters.AddWithValue("s", scope);
        var last = await cmd.ExecuteScalarAsync(ct) is long l ? l : 0;
        return IdPattern.Format(pattern, typeCode, dept, year, last + 1);
    }

    private async Task<(string Pattern, string Dept, string Scope, int Year)> ResolveAsync(string typeCode, string deptCode, CancellationToken ct)
    {
        var type = await db.DocumentTypes.AsNoTracking().FirstOrDefaultAsync(t => t.Code == typeCode, ct) ?? throw new NotFoundException("unknown_document_type");
        var dept = deptCode.Trim().ToUpperInvariant();
        if (!System.Text.RegularExpressions.Regex.IsMatch(dept, "^[A-Z0-9]{2,10}$"))
            throw new ValidationFailedException(new Dictionary<string, string[]> { ["dept"] = ["2–10 letters or digits"] });
        var year = calendar.Today.Year;
        return (type.IdPattern, dept, IdPattern.ScopeKey(type.IdPattern, dept, year), year);
    }
}

/// <summary>Custom metadata for M03/M04: the fields of a type and validation of a values bag, including that people and units exist.</summary>
public sealed class MetadataSchema(AdmDbContext db, IUserDirectory users) : IMetadataSchema
{
    public async Task<IReadOnlyList<MetadataFieldInfo>> FieldsForAsync(string typeCode, CancellationToken ct) =>
        (await db.MetadataFields.AsNoTracking().Where(f => f.Active).OrderBy(f => f.Sort).ThenBy(f => f.LabelEn).ToListAsync(ct))
        .Where(f => f.AppliesToTypeCodes.Count == 0 || f.AppliesToTypeCodes.Contains(typeCode))
        .Select(f => new MetadataFieldInfo(f.Id, f.Key, f.LabelEn, f.LabelAr, f.HelpEn, f.HelpAr, f.Type, DocSetupHandlers.Options(f), f.Required,
            f.AppliesToTypeCodes, f.Sort, f.Active)).ToList();

    public async Task<MetadataValidation> ValidateAsync(string typeCode, JsonObject values, CancellationToken ct)
    {
        if (!await db.DocumentTypes.AnyAsync(t => t.Code == typeCode, ct)) throw new NotFoundException("unknown_document_type");
        var fields = await FieldsForAsync(typeCode, ct);
        var rules = fields.Select(f => new FieldRule(f.Key, f.LabelEn, f.LabelAr, f.Type, f.Required, f.Options.Select(o => o.Value).ToList())).ToList();
        var errors = MetadataRules.Validate(rules, values).ToList();
        var failed = errors.Select(e => e.Key).ToHashSet();
        foreach (var f in rules.Where(f => !failed.Contains(f.Key) && values[f.Key] is JsonValue))
        {
            var raw = values[f.Key]!.GetValue<object>()?.ToString();
            if (string.IsNullOrWhiteSpace(raw)) continue;
            var exists = f.Type switch
            {
                MetadataFieldTypes.User => Guid.TryParse(raw, out var id) && await users.GetAsync(id, ct) is not null,
                MetadataFieldTypes.OrgUnit => await db.OrgUnits.AnyAsync(u => u.Code == raw && u.Active, ct),
                _ => true,
            };
            if (!exists)
                errors.Add(f.Type == MetadataFieldTypes.User
                    ? new FieldError(f.Key, "unknown_user", $"{f.LabelEn}: this person doesn't exist.", $"{f.LabelAr}: هذا الشخص غير موجود.")
                    : new FieldError(f.Key, "unknown_org_unit", $"{f.LabelEn}: this department doesn't exist.", $"{f.LabelAr}: هذه الإدارة غير موجودة."));
        }
        return new MetadataValidation(errors.Count == 0, errors.Select(e => new MetadataError(e.Key, e.Code, e.MessageEn, e.MessageAr)).ToList());
    }
}

/// <summary>Categories, tags and classifications for other modules.</summary>
public sealed class Taxonomy(AdmDbContext db) : ITaxonomy
{
    public async Task<IReadOnlyList<CategoryInfo>> CategoriesAsync(CancellationToken ct) =>
        (await db.Categories.AsNoTracking().OrderBy(c => c.Sort).ThenBy(c => c.NameEn).ToListAsync(ct))
        .Select(c => new CategoryInfo(c.Id, c.Key, c.NameEn, c.NameAr, c.Icon, c.Tone, c.Active)).ToList();

    public async Task<IReadOnlyList<TagInfo>> TagsAsync(string? query, CancellationToken ct)
    {
        var q = db.Tags.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(query)) { var s = query.Trim().ToLower(); q = q.Where(t => t.Value.ToLower().Contains(s)); }
        return (await q.OrderBy(t => t.Value).Take(200).ToListAsync(ct)).Select(t => new TagInfo(t.Id, t.Value)).ToList();
    }

    public async Task<IReadOnlyList<ClassificationInfo>> ClassificationsAsync(CancellationToken ct) =>
        (await db.Classifications.AsNoTracking().OrderBy(c => c.Sort).ToListAsync(ct)).Select(Info).ToList();

    public async Task<ClassificationInfo> ClassificationAsync(string key, CancellationToken ct) =>
        Info(await db.Classifications.AsNoTracking().FirstOrDefaultAsync(c => c.Key == key, ct) ?? throw new NotFoundException("unknown_classification"));

    private static ClassificationInfo Info(Classification c) => new(c.Key, c.LabelEn, c.LabelAr, c.DescriptionEn, c.DescriptionAr, c.PublicUrlAllowed,
        c.Watermark, c.ReadLogged, c.NoEmailContent, c.ExplicitAssignment);
}

/// <summary>Placeholder workflow templates (names from the mockup) until M08 registers the real catalogue.</summary>
public sealed class PlaceholderWorkflowTemplates : ILinkedTemplateSource
{
    public string Kind => "workflow";

    public Task<IReadOnlyList<TemplateOption>> ListAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<TemplateOption>>(
    [
        new("wf1", "Policy — major (4 steps)", "سياسة — رئيسي (4 خطوات)"),
        new("wf2", "Standard / procedure (3 steps)", "معيار / إجراء (3 خطوات)"),
        new("wf3", "Light (owner + manager)", "مبسّط (المالك + المدير)"),
    ]);
}
