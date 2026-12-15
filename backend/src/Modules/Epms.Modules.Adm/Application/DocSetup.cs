using System.Text.Json;
using System.Text.RegularExpressions;
using Epms.Kernel.Api;
using Epms.Kernel.Audit;
using Epms.Kernel.Data;
using Epms.Kernel.Events;
using Epms.Kernel.Security;
using Epms.Kernel.Time;
using Epms.Modules.Adm.Contracts;
using Epms.Modules.Adm.Domain;
using Epms.Modules.Adm.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Adm.Application;

public sealed record DocumentTypeDto(string Code, string NameEn, string NameAr, string Icon, string IdPattern, IReadOnlyList<string> ParentTypeCodes,
    string? ContentTemplateId, string? WorkflowTemplateId, string? WorkflowTemplateMinorId, int ReviewMonths, int RetentionYears, string PublishRule,
    bool PriorVersionsVisible, bool HrDisciplinaryLink, bool AttestationDefault, IReadOnlyList<string> MetadataFieldKeys, bool Active, int InUse, long Version);
public sealed record SaveDocumentTypeRequest(string Code, string NameEn, string NameAr, string? Icon, string IdPattern, IReadOnlyList<string>? ParentTypeCodes,
    string? ContentTemplateId, string? WorkflowTemplateId, string? WorkflowTemplateMinorId, int ReviewMonths, int RetentionYears, string PublishRule,
    bool PriorVersionsVisible, bool HrDisciplinaryLink, bool AttestationDefault, IReadOnlyList<string>? MetadataFieldKeys);
public sealed record PreviewIdDto(string Code, string Pattern);
public sealed record TemplateOptionsDto(IReadOnlyList<TemplateOption> Workflow, IReadOnlyList<TemplateOption> Content);

public sealed record MetadataFieldDto(Guid Id, string Key, string LabelEn, string LabelAr, string? HelpEn, string? HelpAr, string Type,
    IReadOnlyList<MetadataOption> Options, bool Required, IReadOnlyList<string> AppliesToTypeCodes, int Sort, bool Active, int InUse, long Version);
public sealed record SaveMetadataFieldRequest(string? Key, string LabelEn, string LabelAr, string? HelpEn, string? HelpAr, string Type,
    IReadOnlyList<MetadataOption>? Options, bool Required, IReadOnlyList<string>? AppliesToTypeCodes, int? Sort = null);

public sealed record CategoryDto(Guid Id, string Key, string NameEn, string NameAr, string Icon, string Tone, int Sort, bool Active, int Documents, long Version);
public sealed record SaveCategoryRequest(string? Key, string NameEn, string NameAr, string? Icon, string? Tone, int? Sort = null);
public sealed record TagDto(Guid Id, string Value);
public sealed record CreateTagRequest(string Value);
public sealed record ClassificationDto(string Key, string LabelEn, string LabelAr, string DescriptionEn, string DescriptionAr, bool PublicUrlAllowed,
    bool Watermark, bool ReadLogged, bool NoEmailContent, bool ExplicitAssignment, IReadOnlyList<string> LockedFlags, int Documents, long Version);
public sealed record SaveClassificationRequest(string LabelEn, string LabelAr, string DescriptionEn, string DescriptionAr, bool PublicUrlAllowed,
    bool Watermark, bool ReadLogged, bool NoEmailContent, bool ExplicitAssignment);

internal sealed record TypeSnapshot(string Code, string NameEn, string NameAr, string Icon, string IdPattern, IReadOnlyList<string> ParentTypeCodes,
    string? ContentTemplateId, string? WorkflowTemplateId, string? WorkflowTemplateMinorId, int ReviewMonths, int RetentionYears, string PublishRule,
    bool PriorVersionsVisible, bool HrDisciplinaryLink, bool AttestationDefault, bool Active);
internal sealed record FieldSnapshot(string Key, string LabelEn, string LabelAr, string? HelpEn, string? HelpAr, string Type, IReadOnlyList<MetadataOption> Options,
    bool Required, IReadOnlyList<string> AppliesToTypeCodes, int Sort, bool Active);
internal sealed record CategorySnapshot(string Key, string NameEn, string NameAr, string Icon, string Tone, int Sort, bool Active);
internal sealed record ClassificationSnapshot(string Key, string LabelEn, string LabelAr, string DescriptionEn, string DescriptionAr, bool PublicUrlAllowed,
    bool Watermark, bool ReadLogged, bool NoEmailContent, bool ExplicitAssignment);
internal sealed record TagsSnapshot(IReadOnlyList<string> Values);

/// <summary>Document types, custom metadata fields and taxonomy (ADM-03..05, LIB-03). Writes need config.documents.</summary>
public sealed partial class DocSetupHandlers(
    AdmDbContext db, IUnitOfWork uow, IAuditWriter audit, IOutbox outbox, IPermissionService permissions, ICurrentUser me, IClock clock,
    ConfigHistory history, IEnumerable<IConfigUsageCounter> usage, IEnumerable<ILinkedTemplateSource> templates, IDocumentCodeGenerator codes) : IConfigRestorer
{
    internal static readonly string[] Tones = ["t-navy", "t-teal", "t-gold", "t-violet", "t-amber", "t-sky", "t-rose", "t-green", "t-red", "t-slate"];
    [GeneratedRegex("^[A-Z]{2,4}$")] private static partial Regex TypeCode();
    [GeneratedRegex("^[a-z0-9-]{1,40}$")] private static partial Regex IconName();
    [GeneratedRegex("^[a-z][a-z0-9_]{1,62}$")] private static partial Regex FieldKey();
    [GeneratedRegex("^[a-z][a-z0-9_-]{0,39}$")] private static partial Regex CategoryKey();

    public IReadOnlyList<string> Areas => [ConfigAreas.DocTypes, ConfigAreas.Metadata, ConfigAreas.Taxonomy];

    private async Task<ConfigUsage> UsageAsync(CancellationToken ct) => usage.FirstOrDefault() is { } u ? await u.CountAsync(ct) : ConfigUsage.None;

    // ── Document types ──

    public async Task<IReadOnlyList<DocumentTypeDto>> TypesAsync(bool includeInactive, CancellationToken ct)
    {
        var types = await db.DocumentTypes.AsNoTracking().Where(t => includeInactive || t.Active).OrderBy(t => t.Sort).ThenBy(t => t.Code).ToListAsync(ct);
        var fields = await db.MetadataFields.AsNoTracking().Where(f => f.Active).ToListAsync(ct);
        var inUse = (await UsageAsync(ct)).DocumentsByType;
        return types.Select(t => ToDto(t, fields, inUse.GetValueOrDefault(t.Code))).ToList();
    }

    public async Task<DocumentTypeDto> TypeAsync(string code, CancellationToken ct) =>
        (await TypesAsync(true, ct)).FirstOrDefault(t => t.Code == code) ?? throw new NotFoundException("unknown_document_type");

    public async Task<TemplateOptionsDto> TemplateOptionsAsync(CancellationToken ct)
    {
        Check.Any(permissions, AdmPermissions.ConfigDocuments, AdmPermissions.DocEdit);
        async Task<IReadOnlyList<TemplateOption>> Of(string kind) =>
            templates.LastOrDefault(t => t.Kind == kind) is { } s ? await s.ListAsync(ct) : [];
        return new TemplateOptionsDto(await Of("workflow"), await Of("content"));
    }

    public Task<DocumentTypeDto> SaveTypeAsync(string? code, SaveDocumentTypeRequest req, IfMatch ifMatch, CancellationToken ct)
    {
        permissions.Require(AdmPermissions.ConfigDocuments);
        return SaveTypeCoreAsync(code, req, ifMatch, ct);
    }

    /// <summary>Save without the permission check (the importer: the pipeline checked config.documents when the import started).</summary>
    internal async Task<DocumentTypeDto> SaveTypeCoreAsync(string? code, SaveDocumentTypeRequest req, IfMatch ifMatch, CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        var newCode = (req.Code ?? "").Trim();
        if (!TypeCode().IsMatch(newCode)) errors["code"] = ["2–4 uppercase letters"];
        Check.Names(req.NameEn, req.NameAr, errors);
        var pattern = (req.IdPattern ?? "").Trim();
        if (IdPattern.Validate(pattern) is { } perr) errors["idPattern"] = [perr];
        if (req.ReviewMonths is < 1 or > 60) errors["reviewMonths"] = ["1–60"];
        if (req.RetentionYears is < 0 or > 100) errors["retentionYears"] = ["0–100"];
        if (req.PublishRule is not (PublishRules.AllTranslationsCurrent or PublishRules.MasterOnlyWithBanner)) errors["publishRule"] = ["unknown"];
        if (Check.Trim(req.Icon) is { } icon && !IconName().IsMatch(icon)) errors["icon"] = ["unknown"];
        if (errors.Count > 0)
        {
            // Spec: a bad code or pattern is a 422 with its own code so the form can point at the field.
            var single = errors.Keys.SequenceEqual(["idPattern"]) && errors["idPattern"][0] == "pattern_needs_number" ? "pattern_needs_number"
                : errors.ContainsKey("idPattern") ? "invalid_pattern" : "validation_failed";
            throw new EpmsProblemException(422, single, errors);
        }

        var saved = await uow.ExecuteAsync(async c =>
        {
            var all = await db.DocumentTypes.ToListAsync(c);
            var row = code is null ? null : all.FirstOrDefault(t => t.Code == code) ?? throw new NotFoundException("unknown_document_type");
            if (row is not null)
            {
                ifMatch.Check(row.Version);
                if (row.Code != newCode) throw new EpmsProblemException(422, "code_immutable");
            }
            else if (all.Any(t => t.Code == newCode)) throw new EpmsProblemException(409, "code_taken");
            var parents = (req.ParentTypeCodes ?? []).Distinct().ToList();
            if (parents.Any(p => p == newCode || all.All(t => t.Code != p)))
                throw new EpmsProblemException(422, "validation_failed", new Dictionary<string, string[]> { ["parentTypeCodes"] = ["unknown"] });
            var fields = await db.MetadataFields.Where(f => f.Active).ToListAsync(c);
            var wanted = req.MetadataFieldKeys?.Distinct().ToList();
            if (wanted is not null && wanted.Any(k => fields.All(f => f.Key != k)))
                throw new EpmsProblemException(422, "validation_failed", new Dictionary<string, string[]> { ["metadataFieldKeys"] = ["unknown"] });

            var created = row is null;
            row ??= new DocumentType { Id = Guid.CreateVersion7(), Code = newCode, CreatedAt = clock.UtcNow, Sort = all.Count == 0 ? 10 : all.Max(t => t.Sort) + 10 };
            var before = created ? null : TypeSnap(row);
            row.NameEn = req.NameEn.Trim(); row.NameAr = req.NameAr.Trim(); row.Icon = Check.Trim(req.Icon) ?? row.Icon; row.IdPattern = pattern;
            row.ParentTypeCodes = parents; row.ContentTemplateId = Check.Trim(req.ContentTemplateId); row.WorkflowTemplateId = Check.Trim(req.WorkflowTemplateId);
            row.WorkflowTemplateMinorId = Check.Trim(req.WorkflowTemplateMinorId); row.ReviewMonths = req.ReviewMonths; row.RetentionYears = req.RetentionYears;
            row.PublishRule = req.PublishRule; row.PriorVersionsVisible = req.PriorVersionsVisible; row.HrDisciplinaryLink = req.HrDisciplinaryLink;
            row.AttestationDefault = req.AttestationDefault; row.UpdatedAt = clock.UtcNow;
            var fieldsChanged = wanted is not null && await ApplyTypeFieldsAsync(newCode, wanted, fields, all.Select(t => t.Code).Append(newCode).Distinct().ToList(), c);
            var after = TypeSnap(row);
            if (!created && before == after && !fieldsChanged) return row;
            if (created) db.DocumentTypes.Add(row); else if (before != after) row.Version++;
            if (created || before != after)
            {
                audit.Record(created ? "adm.document_type.created" : "adm.document_type.updated", "adm.document_type", row.Code, before, after);
                outbox.Publish(new DocumentTypeChanged(row.Code, created ? "created" : "updated"));
                await history.RecordAsync(ConfigAreas.DocTypes, row.Code, after, created ? $"Document type {row.Code} added" : $"Document type {row.Code} updated",
                    created ? $"أُضيف نوع الوثيقة {row.Code}" : $"عُدّل نوع الوثيقة {row.Code}", c);
            }
            await db.SaveChangesAsync(c); // visible to the read below when this joins an outer transaction (the importer)
            return row;
        }, ct);
        return await TypeAsync(saved.Code, ct);
    }

    /// <summary>The type ↔ field link lives on the field ("applies to"); the type editor edits the same relation.</summary>
    private async Task<bool> ApplyTypeFieldsAsync(string typeCode, IReadOnlyList<string> wanted, List<MetadataField> fields, IReadOnlyList<string> allTypeCodes, CancellationToken ct)
    {
        var changed = false;
        foreach (var f in fields)
        {
            var applies = f.AppliesToTypeCodes.Count == 0 || f.AppliesToTypeCodes.Contains(typeCode);
            var want = wanted.Contains(f.Key);
            if (applies == want) continue;
            var before = FieldSnap(f);
            if (want) f.AppliesToTypeCodes = [.. f.AppliesToTypeCodes, typeCode];
            else f.AppliesToTypeCodes = (f.AppliesToTypeCodes.Count == 0 ? allTypeCodes : f.AppliesToTypeCodes).Where(c => c != typeCode).ToList();
            f.Version++;
            f.UpdatedAt = clock.UtcNow;
            audit.Record("adm.metadata_field.updated", "adm.metadata_field", f.Key, before, FieldSnap(f));
            outbox.Publish(new MetadataSchemaChanged(f.Key, "applies_to"));
            await history.RecordAsync(ConfigAreas.Metadata, f.Key, FieldSnap(f), $"Field {f.LabelEn} applies to changed", $"تغيّر نطاق الحقل {f.LabelAr}", ct);
            changed = true;
        }
        return changed;
    }

    public Task<DocumentTypeDto> SetTypeActiveAsync(string code, bool active, IfMatch ifMatch, CancellationToken ct)
    {
        permissions.Require(AdmPermissions.ConfigDocuments);
        return SetTypeActiveCoreAsync(code, active, ifMatch, ct);
    }

    internal async Task<DocumentTypeDto> SetTypeActiveCoreAsync(string code, bool active, IfMatch ifMatch, CancellationToken ct)
    {
        await uow.ExecuteAsync(async c =>
        {
            var row = await db.DocumentTypes.FirstOrDefaultAsync(t => t.Code == code, c) ?? throw new NotFoundException("unknown_document_type");
            ifMatch.Check(row.Version);
            if (row.Active == active) return;
            var before = TypeSnap(row);
            (row.Active, row.UpdatedAt) = (active, clock.UtcNow);
            row.Version++;
            audit.Record(active ? "adm.document_type.activated" : "adm.document_type.deactivated", "adm.document_type", code, before, TypeSnap(row));
            outbox.Publish(new DocumentTypeChanged(code, active ? "activated" : "deactivated"));
            await history.RecordAsync(ConfigAreas.DocTypes, code, TypeSnap(row), active ? $"Document type {code} reactivated" : $"Document type {code} deactivated",
                active ? $"أُعيد تفعيل نوع الوثيقة {code}" : $"عُطّل نوع الوثيقة {code}", c);
            await db.SaveChangesAsync(c);
        }, ct);
        return await TypeAsync(code, ct);
    }

    public async Task DeleteTypeAsync(string code, IfMatch ifMatch, CancellationToken ct)
    {
        permissions.Require(AdmPermissions.ConfigDocuments);
        await uow.ExecuteAsync(async c =>
        {
            var row = await db.DocumentTypes.FirstOrDefaultAsync(t => t.Code == code, c) ?? throw new NotFoundException("unknown_document_type");
            ifMatch.Check(row.Version);
            await DeleteTypeCoreAsync(row, c);
        }, ct);
    }

    private async Task DeleteTypeCoreAsync(DocumentType row, CancellationToken ct)
    {
        Check.NotInUse(("documents", (await UsageAsync(ct)).DocumentsByType.GetValueOrDefault(row.Code)));
        var children = await db.DocumentTypes.Where(t => t.ParentTypeCodes.Contains(row.Code)).ToListAsync(ct);
        foreach (var child in children) { child.ParentTypeCodes = child.ParentTypeCodes.Where(p => p != row.Code).ToList(); child.Version++; }
        db.DocumentTypes.Remove(row);
        audit.Record("adm.document_type.deleted", "adm.document_type", row.Code, TypeSnap(row));
        outbox.Publish(new DocumentTypeChanged(row.Code, "deleted"));
        await history.RecordAsync(ConfigAreas.DocTypes, row.Code, null, $"Document type {row.Code} deleted", $"حُذف نوع الوثيقة {row.Code}", ct);
    }

    public async Task<PreviewIdDto> PreviewIdAsync(string code, string? dept, CancellationToken ct)
    {
        Check.Any(permissions, AdmPermissions.DocEdit, AdmPermissions.ConfigDocuments);
        var type = await db.DocumentTypes.AsNoTracking().FirstOrDefaultAsync(t => t.Code == code, ct) ?? throw new NotFoundException("unknown_document_type");
        var deptCode = string.IsNullOrWhiteSpace(dept) ? "IT" : dept.Trim().ToUpperInvariant();
        return new PreviewIdDto(await codes.PreviewAsync(code, deptCode, ct), type.IdPattern);
    }

    // ── Metadata fields ──

    public async Task<IReadOnlyList<MetadataFieldDto>> FieldsAsync(bool includeInactive, CancellationToken ct)
    {
        var rows = await db.MetadataFields.AsNoTracking().Where(f => includeInactive || f.Active).OrderBy(f => f.Sort).ThenBy(f => f.LabelEn).ToListAsync(ct);
        var inUse = (await UsageAsync(ct)).DocumentsByMetadataField;
        return rows.Select(f => new MetadataFieldDto(f.Id, f.Key, f.LabelEn, f.LabelAr, f.HelpEn, f.HelpAr, f.Type, Options(f), f.Required,
            f.AppliesToTypeCodes, f.Sort, f.Active, inUse.GetValueOrDefault(f.Key), f.Version)).ToList();
    }

    public Task<MetadataFieldDto> SaveFieldAsync(Guid? id, SaveMetadataFieldRequest req, IfMatch ifMatch, CancellationToken ct)
    {
        permissions.Require(AdmPermissions.ConfigDocuments);
        return SaveFieldCoreAsync(id, req, ifMatch, ct);
    }

    /// <summary>Save without the permission check (the importer).</summary>
    internal async Task<MetadataFieldDto> SaveFieldCoreAsync(Guid? id, SaveMetadataFieldRequest req, IfMatch ifMatch, CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        Check.Names(req.LabelEn, req.LabelAr, errors, "labelEn", "labelAr");
        if (!MetadataFieldTypes.All.Contains(req.Type)) errors["type"] = ["unknown"];
        var options = (req.Options ?? []).Select(o => new MetadataOption((o.Value ?? "").Trim(), (o.En ?? "").Trim(), (o.Ar ?? "").Trim())).ToList();
        if (req.Type is MetadataFieldTypes.SingleSelect or MetadataFieldTypes.MultiSelect)
        {
            if (options.Count == 0) errors["options"] = ["required"];
            else if (options.Any(o => o.Value.Length == 0 || o.En.Length == 0 || o.Ar.Length == 0)) errors["options"] = ["value, en and ar are required"];
            else if (options.Select(o => o.Value).Distinct().Count() != options.Count) errors["options"] = ["duplicate value"];
        }
        else options = [];
        Check.Throw(errors);

        var saved = await uow.ExecuteAsync(async c =>
        {
            var row = id is { } existing ? await db.MetadataFields.FirstOrDefaultAsync(f => f.Id == existing, c) ?? throw new NotFoundException() : null;
            var created = row is null;
            var types = await db.DocumentTypes.Select(t => t.Code).ToListAsync(c);
            var applies = (req.AppliesToTypeCodes ?? []).Distinct().ToList();
            if (applies.Any(a => !types.Contains(a)))
                throw new ValidationFailedException(new Dictionary<string, string[]> { ["appliesToTypeCodes"] = ["unknown"] });
            if (row is null)
            {
                var key = Check.Trim(req.Key) ?? KeyFrom(req.LabelEn);
                if (!FieldKey().IsMatch(key)) throw new ValidationFailedException(new Dictionary<string, string[]> { ["key"] = ["snake_case"] });
                if (await db.MetadataFields.AnyAsync(f => f.Key == key, c)) throw new EpmsProblemException(409, "code_taken");
                row = new MetadataField { Id = Guid.CreateVersion7(), Key = key, CreatedAt = clock.UtcNow, Sort = (await db.MetadataFields.MaxAsync(f => (int?)f.Sort, c) ?? 0) + 10 };
            }
            else
            {
                ifMatch.Check(row.Version);
                if (Check.Trim(req.Key) is { } k && k != row.Key) throw new EpmsProblemException(422, "code_immutable");
                if (row.Type != req.Type && (await UsageAsync(c)).DocumentsByMetadataField.GetValueOrDefault(row.Key) > 0)
                    throw new EpmsProblemException(409, "type_change_in_use");
            }
            // Two fields with the same label would be indistinguishable on the document form.
            var label = req.LabelEn.Trim().ToLower();
            var self = row.Id;
            if (await db.MetadataFields.AnyAsync(f => f.LabelEn.ToLower() == label && f.Id != self, c)) throw new EpmsProblemException(409, "name_taken");
            var before = created ? null : FieldSnap(row);
            row.LabelEn = req.LabelEn.Trim(); row.LabelAr = req.LabelAr.Trim(); row.HelpEn = Check.Trim(req.HelpEn); row.HelpAr = Check.Trim(req.HelpAr);
            row.Type = req.Type; row.Options = JsonSerializer.Serialize(options, ConfigHistory.Json); row.Required = req.Required;
            row.AppliesToTypeCodes = applies; row.UpdatedAt = clock.UtcNow;
            if (req.Sort is { } sort) row.Sort = sort;
            var after = FieldSnap(row);
            if (!created && JsonSerializer.Serialize(before) == JsonSerializer.Serialize(after)) return row;
            if (created) db.MetadataFields.Add(row); else row.Version++;
            audit.Record(created ? "adm.metadata_field.created" : "adm.metadata_field.updated", "adm.metadata_field", row.Key, before, after);
            outbox.Publish(new MetadataSchemaChanged(row.Key, created ? "created" : "updated"));
            await history.RecordAsync(ConfigAreas.Metadata, row.Key, after, created ? $"Field {row.LabelEn} added" : $"Field {row.LabelEn} updated",
                created ? $"أُضيف الحقل {row.LabelAr}" : $"عُدّل الحقل {row.LabelAr}", c);
            await db.SaveChangesAsync(c); // visible to the read below when this joins an outer transaction (the importer)
            return row;
        }, ct);
        return (await FieldsAsync(true, ct)).First(f => f.Id == saved.Id);
    }

    public Task<MetadataFieldDto> SetFieldActiveAsync(Guid id, bool active, IfMatch ifMatch, CancellationToken ct)
    {
        permissions.Require(AdmPermissions.ConfigDocuments);
        return SetFieldActiveCoreAsync(id, active, ifMatch, ct);
    }

    internal async Task<MetadataFieldDto> SetFieldActiveCoreAsync(Guid id, bool active, IfMatch ifMatch, CancellationToken ct)
    {
        await uow.ExecuteAsync(async c =>
        {
            var row = await db.MetadataFields.FirstOrDefaultAsync(f => f.Id == id, c) ?? throw new NotFoundException();
            ifMatch.Check(row.Version);
            if (row.Active == active) return;
            var before = FieldSnap(row);
            (row.Active, row.UpdatedAt) = (active, clock.UtcNow);
            row.Version++;
            audit.Record(active ? "adm.metadata_field.activated" : "adm.metadata_field.deactivated", "adm.metadata_field", row.Key, before, FieldSnap(row));
            outbox.Publish(new MetadataSchemaChanged(row.Key, active ? "activated" : "deactivated"));
            await history.RecordAsync(ConfigAreas.Metadata, row.Key, FieldSnap(row), active ? $"Field {row.LabelEn} reactivated" : $"Field {row.LabelEn} deactivated",
                active ? $"أُعيد تفعيل الحقل {row.LabelAr}" : $"عُطّل الحقل {row.LabelAr}", c);
            await db.SaveChangesAsync(c);
        }, ct);
        return (await FieldsAsync(true, ct)).First(f => f.Id == id);
    }

    public async Task DeleteFieldAsync(Guid id, IfMatch ifMatch, CancellationToken ct)
    {
        permissions.Require(AdmPermissions.ConfigDocuments);
        await uow.ExecuteAsync(async c =>
        {
            var row = await db.MetadataFields.FirstOrDefaultAsync(f => f.Id == id, c) ?? throw new NotFoundException();
            ifMatch.Check(row.Version);
            Check.NotInUse(("documents", (await UsageAsync(c)).DocumentsByMetadataField.GetValueOrDefault(row.Key)));
            db.MetadataFields.Remove(row);
            audit.Record("adm.metadata_field.deleted", "adm.metadata_field", row.Key, FieldSnap(row));
            outbox.Publish(new MetadataSchemaChanged(row.Key, "deleted"));
            await history.RecordAsync(ConfigAreas.Metadata, row.Key, null, $"Field {row.LabelEn} deleted", $"حُذف الحقل {row.LabelAr}", c);
        }, ct);
    }

    // ── Categories ──

    public async Task<IReadOnlyList<CategoryDto>> CategoriesAsync(CancellationToken ct)
    {
        var admin = permissions.Has(AdmPermissions.ConfigDocuments);
        var rows = await db.Categories.AsNoTracking().Where(c => admin || c.Active).OrderBy(c => c.Sort).ThenBy(c => c.NameEn).ToListAsync(ct);
        var docs = (await UsageAsync(ct)).DocumentsByCategory;
        return rows.Select(c => new CategoryDto(c.Id, c.Key, c.NameEn, c.NameAr, c.Icon, c.Tone, c.Sort, c.Active, docs.GetValueOrDefault(c.Key), c.Version)).ToList();
    }

    public async Task<CategoryDto> SaveCategoryAsync(Guid? id, SaveCategoryRequest req, IfMatch ifMatch, CancellationToken ct)
    {
        permissions.Require(AdmPermissions.ConfigDocuments);
        var saved = await SaveCategoryCoreAsync(id, req, ifMatch, ct);
        return (await CategoriesAsync(ct)).First(x => x.Id == saved.Id);
    }

    /// <summary>Saves a category without the permission check (the importer's background commit runs as the system).</summary>
    internal async Task<Category> SaveCategoryCoreAsync(Guid? id, SaveCategoryRequest req, IfMatch ifMatch, CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        Check.Names(req.NameEn, req.NameAr, errors);
        if (Check.Trim(req.Icon) is { } icon && !IconName().IsMatch(icon)) errors["icon"] = ["unknown"];
        if (Check.Trim(req.Tone) is { } tone && !Tones.Contains(tone)) errors["tone"] = ["unknown"];
        Check.Throw(errors);
        return await uow.ExecuteAsync(async c =>
        {
            var row = id is { } existing ? await db.Categories.FirstOrDefaultAsync(x => x.Id == existing, c) ?? throw new NotFoundException() : null;
            var created = row is null;
            if (row is null)
            {
                var key = Check.Trim(req.Key) ?? KeyFrom(req.NameEn).Replace('_', '-');
                if (!CategoryKey().IsMatch(key)) throw new ValidationFailedException(new Dictionary<string, string[]> { ["key"] = ["lowercase"] });
                if (await db.Categories.AnyAsync(x => x.Key == key, c)) throw new EpmsProblemException(409, "code_taken");
                row = new Category { Id = Guid.CreateVersion7(), Key = key, CreatedAt = clock.UtcNow, Sort = (await db.Categories.MaxAsync(x => (int?)x.Sort, c) ?? 0) + 10 };
            }
            else ifMatch.Check(row.Version);
            var before = created ? null : CategorySnap(row);
            (row.NameEn, row.NameAr, row.UpdatedAt) = (req.NameEn.Trim(), req.NameAr.Trim(), clock.UtcNow);
            row.Icon = Check.Trim(req.Icon) ?? row.Icon;
            row.Tone = Check.Trim(req.Tone) ?? row.Tone;
            if (req.Sort is { } sort) row.Sort = sort;
            var after = CategorySnap(row);
            if (!created && before == after) return row;
            if (created) db.Categories.Add(row); else row.Version++;
            audit.Record(created ? "adm.category.created" : "adm.category.updated", "adm.category", row.Key, before, after);
            outbox.Publish(new TaxonomyChanged("category", row.Key, created ? "created" : "updated"));
            await history.RecordAsync(ConfigAreas.Taxonomy, $"category:{row.Key}", after, created ? $"Category {row.NameEn} added" : $"Category {row.NameEn} updated",
                created ? $"أُضيفت الفئة {row.NameAr}" : $"عُدّلت الفئة {row.NameAr}", c);
            return row;
        }, ct);
    }

    public async Task DeleteCategoryAsync(Guid id, IfMatch ifMatch, CancellationToken ct)
    {
        permissions.Require(AdmPermissions.ConfigDocuments);
        await uow.ExecuteAsync(async c =>
        {
            var row = await db.Categories.FirstOrDefaultAsync(x => x.Id == id, c) ?? throw new NotFoundException();
            ifMatch.Check(row.Version);
            Check.NotInUse(("documents", (await UsageAsync(c)).DocumentsByCategory.GetValueOrDefault(row.Key)));
            db.Categories.Remove(row);
            audit.Record("adm.category.deleted", "adm.category", row.Key, CategorySnap(row));
            outbox.Publish(new TaxonomyChanged("category", row.Key, "deleted"));
            await history.RecordAsync(ConfigAreas.Taxonomy, $"category:{row.Key}", null, $"Category {row.NameEn} deleted", $"حُذفت الفئة {row.NameAr}", c);
        }, ct);
    }

    // ── Tags ──

    public async Task<IReadOnlyList<TagDto>> TagsAsync(string? q, CancellationToken ct)
    {
        Check.Any(permissions, AdmPermissions.DocEdit, AdmPermissions.ConfigDocuments);
        var query = db.Tags.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(q)) { var like = $"%{q.Trim().ToLowerInvariant()}%"; query = query.Where(t => EF.Functions.Like(t.Value, like)); }
        return await query.OrderBy(t => t.Value).Take(200).Select(t => new TagDto(t.Id, t.Value)).ToListAsync(ct);
    }

    /// <summary>Tags are deduplicated case-insensitively: "MFA" returns the existing "mfa".</summary>
    public async Task<(TagDto Tag, bool Created)> CreateTagAsync(CreateTagRequest req, CancellationToken ct)
    {
        Check.Any(permissions, AdmPermissions.DocEdit, AdmPermissions.ConfigDocuments);
        return await CreateTagCoreAsync(req, ct);
    }

    internal async Task<(TagDto Tag, bool Created)> CreateTagCoreAsync(CreateTagRequest req, CancellationToken ct)
    {
        var value = OrgTree.TagValue(req.Value ?? "");
        if (value.Length is 0 or > 40) throw new EpmsProblemException(422, "invalid_tag", new Dictionary<string, string[]> { ["value"] = ["invalid_tag"] });
        return await uow.ExecuteAsync(async c =>
        {
            if (await db.Tags.FirstOrDefaultAsync(t => t.Value == value, c) is { } existing) return (new TagDto(existing.Id, existing.Value), false);
            var tag = new Tag { Id = Guid.CreateVersion7(), Value = value, CreatedAt = clock.UtcNow, CreatedBy = me.UserId };
            db.Tags.Add(tag);
            audit.Record("adm.tag.created", "adm.tag", value, after: new { value });
            outbox.Publish(new TaxonomyChanged("tag", value, "created"));
            await RecordTagsAsync($"Tag {value} added", $"أُضيف الوسم {value}", c);
            return (new TagDto(tag.Id, tag.Value), true);
        }, ct);
    }

    public async Task DeleteTagAsync(Guid id, CancellationToken ct)
    {
        permissions.Require(AdmPermissions.ConfigDocuments);
        await uow.ExecuteAsync(async c =>
        {
            var tag = await db.Tags.FirstOrDefaultAsync(t => t.Id == id, c) ?? throw new NotFoundException();
            db.Tags.Remove(tag);
            audit.Record("adm.tag.deleted", "adm.tag", tag.Value, new { tag.Value });
            outbox.Publish(new TaxonomyChanged("tag", tag.Value, "deleted"));
            await RecordTagsAsync($"Tag {tag.Value} removed", $"أُزيل الوسم {tag.Value}", c);
        }, ct);
    }

    private async Task RecordTagsAsync(string en, string ar, CancellationToken ct)
    {
        var values = (await db.Tags.Select(t => t.Value).ToListAsync(ct))
            .Union(db.Tags.Local.Where(t => db.Entry(t).State == EntityState.Added).Select(t => t.Value))
            .Except(db.Tags.Local.Where(t => db.Entry(t).State == EntityState.Deleted).Select(t => t.Value)).OrderBy(v => v).ToList();
        await history.RecordAsync(ConfigAreas.Taxonomy, "tags", new TagsSnapshot(values), en, ar, ct);
    }

    // ── Classifications ──

    public async Task<IReadOnlyList<ClassificationDto>> ClassificationsAsync(CancellationToken ct)
    {
        var rows = await db.Classifications.AsNoTracking().OrderBy(c => c.Sort).ToListAsync(ct);
        var docs = (await UsageAsync(ct)).DocumentsByClassification;
        return rows.Select(c => new ClassificationDto(c.Key, c.LabelEn, c.LabelAr, c.DescriptionEn, c.DescriptionAr, c.PublicUrlAllowed, c.Watermark, c.ReadLogged,
            c.NoEmailContent, c.ExplicitAssignment, Classification.LockedFlags(c.Key), docs.GetValueOrDefault(c.Key), c.Version)).ToList();
    }

    public async Task<ClassificationDto> SaveClassificationAsync(string key, SaveClassificationRequest req, IfMatch ifMatch, CancellationToken ct)
    {
        permissions.Require(AdmPermissions.ConfigDocuments);
        var errors = new Dictionary<string, string[]>();
        Check.Names(req.LabelEn, req.LabelAr, errors, "labelEn", "labelAr", 60);
        Check.Names(req.DescriptionEn, req.DescriptionAr, errors, "descriptionEn", "descriptionAr", 300);
        Check.Throw(errors);
        if (key == Classification.Restricted && (!req.ExplicitAssignment || !req.NoEmailContent))
            throw new EpmsProblemException(422, "locked_flag", new Dictionary<string, string[]>
            {
                [!req.ExplicitAssignment ? "explicitAssignment" : "noEmailContent"] = ["locked"],
            });
        await uow.ExecuteAsync(async c =>
        {
            var row = await db.Classifications.FirstOrDefaultAsync(x => x.Key == key, c) ?? throw new NotFoundException();
            ifMatch.Check(row.Version);
            var before = ClassSnap(row);
            row.LabelEn = req.LabelEn.Trim(); row.LabelAr = req.LabelAr.Trim(); row.DescriptionEn = req.DescriptionEn.Trim(); row.DescriptionAr = req.DescriptionAr.Trim();
            row.PublicUrlAllowed = req.PublicUrlAllowed; row.Watermark = req.Watermark; row.ReadLogged = req.ReadLogged;
            row.NoEmailContent = req.NoEmailContent; row.ExplicitAssignment = req.ExplicitAssignment;
            var after = ClassSnap(row);
            if (before == after) return;
            row.Version++;
            audit.Record("adm.classification.updated", "adm.classification", key, before, after);
            outbox.Publish(new TaxonomyChanged("classification", key, "updated"));
            await history.RecordAsync(ConfigAreas.Taxonomy, $"classification:{key}", after, $"Classification {row.LabelEn} updated", $"عُدّل مستوى السرية {row.LabelAr}", c);
        }, ct);
        return (await ClassificationsAsync(ct)).First(x => x.Key == key);
    }

    // ── Rollback ──

    public async Task RestoreAsync(string area, string objectKey, string? snapshot, CancellationToken ct)
    {
        switch (area)
        {
            case ConfigAreas.DocTypes:
            {
                var row = await db.DocumentTypes.FirstOrDefaultAsync(t => t.Code == objectKey, ct);
                if (Snap.Read<TypeSnapshot>(snapshot) is not { } s) { if (row is not null) await DeleteTypeCoreAsync(row, ct); return; }
                var codesNow = await db.DocumentTypes.Select(t => t.Code).ToListAsync(ct);
                var target = row ?? new DocumentType { Id = Guid.CreateVersion7(), Code = s.Code, CreatedAt = clock.UtcNow };
                target.NameEn = s.NameEn; target.NameAr = s.NameAr; target.Icon = s.Icon; target.IdPattern = s.IdPattern;
                target.ParentTypeCodes = s.ParentTypeCodes.Where(codesNow.Contains).ToList(); target.ContentTemplateId = s.ContentTemplateId;
                target.WorkflowTemplateId = s.WorkflowTemplateId; target.WorkflowTemplateMinorId = s.WorkflowTemplateMinorId; target.ReviewMonths = s.ReviewMonths;
                target.RetentionYears = s.RetentionYears; target.PublishRule = s.PublishRule; target.PriorVersionsVisible = s.PriorVersionsVisible;
                target.HrDisciplinaryLink = s.HrDisciplinaryLink; target.AttestationDefault = s.AttestationDefault; target.Active = s.Active; target.UpdatedAt = clock.UtcNow;
                if (row is null) db.DocumentTypes.Add(target); else target.Version++;
                audit.Record("adm.document_type.restored", "adm.document_type", s.Code, null, s);
                outbox.Publish(new DocumentTypeChanged(s.Code, "restored"));
                return;
            }
            case ConfigAreas.Metadata:
            {
                var row = await db.MetadataFields.FirstOrDefaultAsync(f => f.Key == objectKey, ct);
                var inUse = (await UsageAsync(ct)).DocumentsByMetadataField.GetValueOrDefault(objectKey);
                if (Snap.Read<FieldSnapshot>(snapshot) is not { } s)
                {
                    if (row is null) return;
                    Check.NotInUse(("documents", inUse));
                    db.MetadataFields.Remove(row);
                    outbox.Publish(new MetadataSchemaChanged(objectKey, "deleted"));
                    return;
                }
                // Re-adding a key whose type changed incompatibly would orphan stored values (M02 §5.4).
                if (row is not null && row.Type != s.Type && inUse > 0) throw new EpmsProblemException(409, "type_change_in_use");
                var target = row ?? new MetadataField { Id = Guid.CreateVersion7(), Key = s.Key, CreatedAt = clock.UtcNow };
                target.LabelEn = s.LabelEn; target.LabelAr = s.LabelAr; target.HelpEn = s.HelpEn; target.HelpAr = s.HelpAr; target.Type = s.Type;
                target.Options = JsonSerializer.Serialize(s.Options, ConfigHistory.Json); target.Required = s.Required;
                target.AppliesToTypeCodes = s.AppliesToTypeCodes.ToList(); target.Sort = s.Sort; target.Active = s.Active; target.UpdatedAt = clock.UtcNow;
                if (row is null) db.MetadataFields.Add(target); else target.Version++;
                audit.Record("adm.metadata_field.restored", "adm.metadata_field", s.Key, null, s);
                outbox.Publish(new MetadataSchemaChanged(s.Key, "restored"));
                return;
            }
            case ConfigAreas.Taxonomy when objectKey.StartsWith("category:", StringComparison.Ordinal):
            {
                var key = objectKey["category:".Length..];
                var row = await db.Categories.FirstOrDefaultAsync(c => c.Key == key, ct);
                var s = Snap.Read<CategorySnapshot>(snapshot);
                if (s is null)
                {
                    if (row is null) return;
                    Check.NotInUse(("documents", (await UsageAsync(ct)).DocumentsByCategory.GetValueOrDefault(key)));
                    db.Categories.Remove(row);
                }
                else
                {
                    var target = row ?? new Category { Id = Guid.CreateVersion7(), Key = s.Key, CreatedAt = clock.UtcNow };
                    (target.NameEn, target.NameAr, target.Icon, target.Tone, target.Sort, target.Active, target.UpdatedAt) =
                        (s.NameEn, s.NameAr, s.Icon, s.Tone, s.Sort, s.Active, clock.UtcNow);
                    if (row is null) db.Categories.Add(target); else target.Version++;
                }
                audit.Record("adm.category.restored", "adm.category", key, null, (object?)s);
                outbox.Publish(new TaxonomyChanged("category", key, "restored"));
                return;
            }
            case ConfigAreas.Taxonomy when objectKey.StartsWith("classification:", StringComparison.Ordinal):
            {
                var key = objectKey["classification:".Length..];
                var s = Snap.Read<ClassificationSnapshot>(snapshot) ?? throw new EpmsProblemException(409, "rollback_not_supported");
                var row = await db.Classifications.FirstAsync(c => c.Key == key, ct);
                row.LabelEn = s.LabelEn; row.LabelAr = s.LabelAr; row.DescriptionEn = s.DescriptionEn; row.DescriptionAr = s.DescriptionAr;
                row.PublicUrlAllowed = s.PublicUrlAllowed; row.Watermark = s.Watermark; row.ReadLogged = s.ReadLogged;
                row.NoEmailContent = key == Classification.Restricted || s.NoEmailContent; row.ExplicitAssignment = key == Classification.Restricted || s.ExplicitAssignment;
                row.Version++;
                audit.Record("adm.classification.restored", "adm.classification", key, null, s);
                outbox.Publish(new TaxonomyChanged("classification", key, "restored"));
                return;
            }
            case ConfigAreas.Taxonomy when objectKey == "tags":
            {
                var s = Snap.Read<TagsSnapshot>(snapshot) ?? new TagsSnapshot([]);
                var rows = await db.Tags.ToListAsync(ct);
                db.Tags.RemoveRange(rows.Where(r => !s.Values.Contains(r.Value)));
                foreach (var v in s.Values.Where(v => rows.All(r => r.Value != v)))
                    db.Tags.Add(new Tag { Id = Guid.CreateVersion7(), Value = v, CreatedAt = clock.UtcNow, CreatedBy = me.UserId });
                audit.Record("adm.tags.restored", "adm.tag", "tags", null, s);
                outbox.Publish(new TaxonomyChanged("tag", "*", "restored"));
                return;
            }
            default:
                throw new EpmsProblemException(409, "rollback_not_supported");
        }
    }

    // ── Helpers ──

    internal static IReadOnlyList<MetadataOption> Options(MetadataField f) =>
        JsonSerializer.Deserialize<List<MetadataOption>>(f.Options, ConfigHistory.Json) ?? [];

    private static string KeyFrom(string label)
    {
        var s = new string(label.Trim().ToLowerInvariant().Select(ch => char.IsAsciiLetterOrDigit(ch) ? ch : '_').ToArray());
        s = string.Join('_', s.Split('_', StringSplitOptions.RemoveEmptyEntries));
        if (s.Length == 0 || !char.IsAsciiLetter(s[0])) s = "field_" + s;
        return s.Length > 60 ? s[..60] : s;
    }

    internal static DocumentTypeDto ToDto(DocumentType t, IReadOnlyList<MetadataField> fields, int inUse) => new(t.Code, t.NameEn, t.NameAr, t.Icon, t.IdPattern,
        t.ParentTypeCodes, t.ContentTemplateId, t.WorkflowTemplateId, t.WorkflowTemplateMinorId, t.ReviewMonths, t.RetentionYears, t.PublishRule,
        t.PriorVersionsVisible, t.HrDisciplinaryLink, t.AttestationDefault,
        fields.Where(f => f.Active && (f.AppliesToTypeCodes.Count == 0 || f.AppliesToTypeCodes.Contains(t.Code))).OrderBy(f => f.Sort).Select(f => f.Key).ToList(),
        t.Active, inUse, t.Version);

    private static TypeSnapshot TypeSnap(DocumentType t) => new(t.Code, t.NameEn, t.NameAr, t.Icon, t.IdPattern, new EquatableList<string>(t.ParentTypeCodes),
        t.ContentTemplateId, t.WorkflowTemplateId, t.WorkflowTemplateMinorId, t.ReviewMonths, t.RetentionYears, t.PublishRule, t.PriorVersionsVisible,
        t.HrDisciplinaryLink, t.AttestationDefault, t.Active);

    private static FieldSnapshot FieldSnap(MetadataField f) => new(f.Key, f.LabelEn, f.LabelAr, f.HelpEn, f.HelpAr, f.Type, Options(f), f.Required,
        f.AppliesToTypeCodes.ToList(), f.Sort, f.Active);

    private static CategorySnapshot CategorySnap(Category c) => new(c.Key, c.NameEn, c.NameAr, c.Icon, c.Tone, c.Sort, c.Active);

    private static ClassificationSnapshot ClassSnap(Classification c) => new(c.Key, c.LabelEn, c.LabelAr, c.DescriptionEn, c.DescriptionAr, c.PublicUrlAllowed,
        c.Watermark, c.ReadLogged, c.NoEmailContent, c.ExplicitAssignment);
}

/// <summary>A list with value equality, so snapshot records holding one compare by content.</summary>
internal sealed class EquatableList<T>(IEnumerable<T> items) : List<T>(items), IEquatable<EquatableList<T>>
{
    public bool Equals(EquatableList<T>? other) => other is not null && this.SequenceEqual(other);
    public override bool Equals(object? obj) => obj is EquatableList<T> l && Equals(l);
    public override int GetHashCode() => this.Aggregate(17, (h, x) => h * 31 + (x?.GetHashCode() ?? 0));
}
