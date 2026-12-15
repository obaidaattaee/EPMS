using System.Text.Json;
using Epms.Kernel.Audit;
using Epms.Kernel.Data;
using Epms.Kernel.Imports;
using Epms.Kernel.Time;
using Epms.Modules.Adm.Contracts;
using Epms.Modules.Iam.Contracts;
using Epms.Modules.Workflow.Contracts;
using Epms.Modules.Workflow.Domain;
using Epms.Modules.Workflow.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Workflow.Application;

internal static class WfImport
{
    public static async Task<Dictionary<string, Guid>> UsersByEmailAsync(IUserDirectory users, IEnumerable<string?> emails, CancellationToken ct)
    {
        var result = new Dictionary<string, Guid>(StringComparer.OrdinalIgnoreCase);
        foreach (var email in emails.Where(e => !string.IsNullOrWhiteSpace(e)).Select(e => e!.Trim().ToLowerInvariant()).Distinct())
        {
            var match = (await users.FindAsync(email, 5, ct)).FirstOrDefault(u => u.Email.Equals(email, StringComparison.OrdinalIgnoreCase) && u.Status == "active");
            if (match is not null) result[email] = match.Id;
        }
        return result;
    }
}

/// <summary>
/// Standing delegations (IAM-08, SDC-24, <c>wf.delegations</c>): who delegates to whom, for which dates, optionally only some workflow templates (by
/// key). Same rules as the admin screen: the delegate must be eligible and not the delegator, the range not in the past, no overlap with another
/// delegation of the same person. Natural key: delegator + first day; a re-run with the same row is unchanged, a changed row replaces it.
/// </summary>
internal sealed class DelegationImporter(WfDbContext db, IUserDirectory users, AssigneeResolver resolver, ITenantCalendarAccessor today, IAuditWriter audit,
    IClock clock, IUnitOfWork uow) : IImporter, IImportBatchRules
{
    public string Key => "wf.delegations";
    public string LabelEn => "Approval delegations";
    public string LabelAr => "تفويضات الاعتماد";
    public string Permission => WfPermissions.ConfigOrg;

    public ImportSchema Schema { get; } = new(
    [
        new ImportField("from_email", "Delegator e-mail", "بريد المفوِّض", true, ImportFieldType.Email, "omar.alharbi@nour.example", 254),
        new ImportField("to_email", "Delegate e-mail", "بريد المفوَّض إليه", true, ImportFieldType.Email, "lina.alsaud@nour.example", 254),
        new ImportField("starts_on", "First day", "اليوم الأول", true, ImportFieldType.Date, "2027-01-10"),
        new ImportField("ends_on", "Last day", "اليوم الأخير", true, ImportFieldType.Date, "2027-01-24"),
        new ImportField("templates", "Only these workflow keys (; separated)", "مفاتيح سير العمل فقط (مفصولة بـ ;)", false, ImportFieldType.Text, "policy-approval", 1000),
        new ImportField("note", "Note", "ملاحظة", false, ImportFieldType.Text, "Annual leave", 500),
    ]);

    private static DateOnly Start(ImportRow r) => ImportValues.Date(r.Get("starts_on"))!.Value;
    private static DateOnly End(ImportRow r) => ImportValues.Date(r.Get("ends_on"))!.Value;

    public IReadOnlyList<RowError> Validate(ImportRow row)
    {
        var errors = new List<RowError>();
        if (ImportValues.Date(row.Get("starts_on")) is { } s && ImportValues.Date(row.Get("ends_on")) is { } e && e < s)
            errors.Add(new RowError("ends_on", "invalid_range", "The last day is before the first day.", "اليوم الأخير قبل اليوم الأول."));
        if (string.Equals(row.Get("from_email"), row.Get("to_email"), StringComparison.OrdinalIgnoreCase))
            errors.Add(new RowError("to_email", "delegate_ineligible", "A person can't delegate to themselves.", "لا يمكن للشخص أن يفوّض نفسه."));
        return errors;
    }

    public string NaturalKey(ImportRow row) => $"{row.Get("from_email")?.ToLowerInvariant()}|{row.Get("starts_on")}";

    private async Task<Dictionary<string, Guid>> TemplateKeysAsync(CancellationToken ct) =>
        await db.Templates.AsNoTracking().ToDictionaryAsync(t => t.Key, t => t.Id, StringComparer.OrdinalIgnoreCase, ct);

    public async Task<IReadOnlyList<(int RowNo, RowError Error)>> ValidateBatchAsync(IReadOnlyList<ImportRow> rows, CancellationToken ct)
    {
        var errors = new List<(int, RowError)>();
        var people = await WfImport.UsersByEmailAsync(users, rows.SelectMany(r => new[] { r.Get("from_email"), r.Get("to_email") }), ct);
        var templates = await TemplateKeysAsync(ct);
        var day = await today.TodayAsync(ct);
        foreach (var r in rows)
        {
            if (!people.TryGetValue(r.Get("from_email")!, out var from))
                errors.Add((r.RowNo, new RowError("from_email", "user_not_found", "No active user has this e-mail.", "لا يوجد مستخدم نشط بهذا البريد.")));
            if (!people.TryGetValue(r.Get("to_email")!, out var to))
                errors.Add((r.RowNo, new RowError("to_email", "user_not_found", "No active user has this e-mail.", "لا يوجد مستخدم نشط بهذا البريد.")));
            else if (!await resolver.EligibleAsync(to, [], ct))
                errors.Add((r.RowNo, new RowError("to_email", "delegate_ineligible", "This person can't approve, so they can't be a delegate.", "هذا الشخص لا يملك صلاحية الاعتماد، فلا يمكن التفويض إليه.")));
            if (End(r) < day)
                errors.Add((r.RowNo, new RowError("ends_on", "range_in_past", "The delegation has already ended.", "انتهى التفويض بالفعل.")));
            var unknown = ImportValues.List(r.Get("templates")).Where(k => !templates.ContainsKey(k)).ToList();
            if (unknown.Count > 0)
                errors.Add((r.RowNo, new RowError("templates", "template_not_found", $"Unknown workflow keys: {string.Join(", ", unknown.Take(5))}",
                    $"مفاتيح سير عمل غير معروفة: {string.Join("، ", unknown.Take(5))}")));
            if (from == Guid.Empty) continue;
            var key = NaturalKey(r);
            var overlapInDb = await db.Delegations.AsNoTracking()
                .AnyAsync(d => d.FromUser == from && d.StartsOn != Start(r) && d.StartsOn <= End(r) && d.EndsOn >= Start(r), ct);
            // In the file, a row overlapping an earlier row of the same person is refused (the earlier one wins, as on the screen).
            var overlapInFile = rows.TakeWhile(o => o != r).Any(o => string.Equals(o.Get("from_email"), r.Get("from_email"), StringComparison.OrdinalIgnoreCase)
                && NaturalKey(o) != key && Start(o) <= End(r) && End(o) >= Start(r));
            if (overlapInDb || overlapInFile)
                errors.Add((r.RowNo, new RowError("starts_on", "delegation_overlap", "This person already has a delegation for some of these days.",
                    "لدى هذا الشخص تفويض في بعض هذه الأيام.")));
        }
        return errors;
    }

    private static Guid[]? Ids(ImportRow r, IReadOnlyDictionary<string, Guid> templates) =>
        ImportValues.List(r.Get("templates")).Select(k => templates[k]).Distinct().ToArray() is { Length: > 0 } ids ? ids : null;

    private static bool Same(Delegation d, ImportRow r, Guid to, Guid[]? templateIds) =>
        d.ToUser == to && d.EndsOn == End(r) && d.Note == r.Get("note") && (d.TemplateIds ?? []).Order().SequenceEqual((templateIds ?? []).Order());

    public async Task<IReadOnlyDictionary<string, RowOutcome>> ClassifyAsync(IReadOnlyList<ImportRow> rows, CancellationToken ct)
    {
        var people = await WfImport.UsersByEmailAsync(users, rows.SelectMany(r => new[] { r.Get("from_email"), r.Get("to_email") }), ct);
        var templates = await TemplateKeysAsync(ct);
        var result = new Dictionary<string, RowOutcome>();
        foreach (var r in rows)
        {
            var from = people.GetValueOrDefault(r.Get("from_email")!);
            var start = Start(r);
            var d = await db.Delegations.AsNoTracking().FirstOrDefaultAsync(x => x.FromUser == from && x.StartsOn == start, ct);
            result[NaturalKey(r)] = d is null ? RowOutcome.Create
                : Same(d, r, people.GetValueOrDefault(r.Get("to_email")!), ImportValues.List(r.Get("templates")).All(templates.ContainsKey) ? Ids(r, templates) : null)
                    ? RowOutcome.Unchanged : RowOutcome.Update;
        }
        return result;
    }

    public Task<ImportApplyResult> ApplyAsync(IReadOnlyList<ImportRow> chunk, CancellationToken ct) => uow.ExecuteAsync(async c =>
    {
        int created = 0, updated = 0, unchanged = 0;
        var people = await WfImport.UsersByEmailAsync(users, chunk.SelectMany(r => new[] { r.Get("from_email"), r.Get("to_email") }), c);
        var templates = await TemplateKeysAsync(c);
        foreach (var r in chunk)
        {
            var from = people[r.Get("from_email")!];
            var to = people[r.Get("to_email")!];
            var ids = Ids(r, templates);
            var start = Start(r);
            var d = await db.Delegations.FirstOrDefaultAsync(x => x.FromUser == from && x.StartsOn == start, c);
            if (d is not null && Same(d, r, to, ids)) { unchanged++; continue; }
            if (d is null)
            {
                d = new Delegation { Id = Guid.CreateVersion7(), FromUser = from, StartsOn = start, CreatedBy = Guid.Empty, CreatedAt = clock.UtcNow };
                db.Delegations.Add(d);
                created++;
            }
            else updated++;
            d.ToUser = to; d.EndsOn = End(r); d.TemplateIds = ids; d.Note = r.Get("note");
            audit.Record(db.Entry(d).State == EntityState.Added ? "wf.delegation.created" : "wf.delegation.updated", "wf.delegation", d.Id.ToString(), null,
                new { from, to, d.StartsOn, d.EndsOn, templates = d.TemplateIds?.Length, imported = true });
            await db.SaveChangesAsync(c);
        }
        return new ImportApplyResult(created, updated, unchanged);
    }, ct);
}

/// <summary>
/// Workflow templates (WF-01, SDC-24, <c>wf.templates</c>): one row per template with its graph and selector as JSON (the same shape the designer
/// saves). Rows land as drafts: a new key creates a draft template, an existing key replaces its draft. Nothing is published by an import; an
/// administrator reviews, simulates and publishes, so in-flight approvals never change under an import (WF-11).
/// </summary>
internal sealed class WorkflowTemplateImporter(WfDbContext db, IMetadataSchema metadata, IDocumentTypeCatalogue types, IAuditWriter audit, IClock clock, IUnitOfWork uow)
    : IImporter, IImportBatchRules
{
    public string Key => "wf.templates";
    public string LabelEn => "Workflow templates (as drafts)";
    public string LabelAr => "قوالب سير العمل (كمسودات)";
    public string Permission => WfPermissions.ConfigDocuments;

    public ImportSchema Schema { get; } = new(
    [
        new ImportField("key", "Key", "المفتاح", true, ImportFieldType.Text, "policy-approval", 80),
        new ImportField("name_en", "Name (English)", "الاسم (إنجليزي)", true, ImportFieldType.Text, "Policy approval", 200),
        new ImportField("name_ar", "Name (Arabic)", "الاسم (عربي)", true, ImportFieldType.Text, "اعتماد السياسات", 200),
        new ImportField("subject_kind", "Subject", "الموضوع", false, ImportFieldType.Text, SubjectKinds.DocumentVersion, 40),
        new ImportField("priority", "Priority", "الأولوية", false, ImportFieldType.Integer, "100", 4),
        new ImportField("graph", "Graph (JSON)", "المخطط (JSON)", true, ImportFieldType.Text, "{\"nodes\":[…]}", 200_000),
        new ImportField("selector", "Selector (JSON)", "المحدِّد (JSON)", false, ImportFieldType.Text, "{\"docTypes\":[\"POL\"]}", 10_000),
        new ImportField("restart_from", "Restart after changes", "إعادة البدء بعد التعديل", false, ImportFieldType.Text, RestartFrom.First, 20),
    ]);

    private static string TplKey(ImportRow r) => (r.Get("key") ?? "").ToLowerInvariant();

    private static WfGraph? Graph(ImportRow r)
    {
        try { return WfGraph.Parse(r.Get("graph") ?? ""); } catch (JsonException) { return null; }
    }

    private static Selector? Sel(ImportRow r)
    {
        try { return r.Get("selector") is { } s ? Selector.Parse(s) : new Selector(); } catch (JsonException) { return null; }
    }

    public IReadOnlyList<RowError> Validate(ImportRow row)
    {
        var errors = new List<RowError>();
        if (!System.Text.RegularExpressions.Regex.IsMatch(TplKey(row), "^[a-z0-9][a-z0-9-]{1,79}$"))
            errors.Add(new RowError("key", "invalid_key", "Key: lowercase letters, digits and -.", "المفتاح: أحرف لاتينية صغيرة وأرقام و -."));
        if (row.Get("subject_kind") is { } k && !SubjectKinds.All.Contains(k))
            errors.Add(new RowError("subject_kind", "unknown_subject_kind", $"Subject must be one of: {string.Join(", ", SubjectKinds.All)}.",
                $"يجب أن يكون الموضوع أحد: {string.Join("، ", SubjectKinds.All)}."));
        if (row.Get("restart_from") is { } rf && rf is not (RestartFrom.First or RestartFrom.ReturningStep))
            errors.Add(new RowError("restart_from", "restart_from_invalid", "Use first or returning_step.", "استخدم first أو returning_step."));
        if (ImportValues.Int(row.Get("priority")) is { } p && p is < 1 or > 1000)
            errors.Add(new RowError("priority", "out_of_range", "Priority is 1–1000.", "الأولوية من 1 إلى 1000."));
        var g = Graph(row);
        if (g is null) errors.Add(new RowError("graph", "invalid_json", "The graph isn't valid JSON.", "المخطط ليس JSON صحيحًا."));
        else if (g.All().Count() > 60) errors.Add(new RowError("graph", "graph_too_large", "A workflow has at most 60 nodes.", "سير العمل 60 عقدة على الأكثر."));
        if (Sel(row) is null) errors.Add(new RowError("selector", "invalid_json", "The selector isn't valid JSON.", "المحدِّد ليس JSON صحيحًا."));
        return errors;
    }

    public string NaturalKey(ImportRow row) => TplKey(row);

    public async Task<IReadOnlyList<(int RowNo, RowError Error)>> ValidateBatchAsync(IReadOnlyList<ImportRow> rows, CancellationToken ct)
    {
        var keys = new List<string>();
        foreach (var ty in await types.ListAsync(false, ct)) foreach (var f in await metadata.FieldsForAsync(ty.Code, ct)) if (!keys.Contains(f.Key)) keys.Add(f.Key);
        var errors = new List<(int, RowError)>();
        foreach (var r in rows)
            if (Graph(r) is { } g)
                foreach (var e in GraphRules.Validate(g, keys).Select(e => e.Code).Distinct())
                    errors.Add((r.RowNo, new RowError("graph", e, $"The graph has a problem: {e}.", $"في المخطط مشكلة: {e}.")));
        return errors;
    }

    private static bool Same(WfTemplate t, ImportRow r) =>
        t.NameEn == r.Get("name_en") && t.NameAr == r.Get("name_ar") && t.SubjectKind == (r.Get("subject_kind") ?? t.SubjectKind)
        && t.Priority == (ImportValues.Int(r.Get("priority")) ?? t.Priority)
        // jsonb re-orders keys on the way back: compare both sides in the same serialization.
        && WfGraph.Parse(t.DraftGraph).ToJson() == Graph(r)!.ToJson() && Selector.Parse(t.DraftSelector).ToJson() == Sel(r)!.ToJson()
        && t.DraftRestartFrom == (r.Get("restart_from") ?? t.DraftRestartFrom);

    public async Task<IReadOnlyDictionary<string, RowOutcome>> ClassifyAsync(IReadOnlyList<ImportRow> rows, CancellationToken ct)
    {
        var all = await db.Templates.AsNoTracking().ToDictionaryAsync(t => t.Key, ct);
        return rows.ToDictionary(NaturalKey, r => !all.TryGetValue(TplKey(r), out var t) ? RowOutcome.Create : Same(t, r) ? RowOutcome.Unchanged : RowOutcome.Update);
    }

    public Task<ImportApplyResult> ApplyAsync(IReadOnlyList<ImportRow> chunk, CancellationToken ct) => uow.ExecuteAsync(async c =>
    {
        int created = 0, updated = 0, unchanged = 0;
        foreach (var r in chunk)
        {
            var key = TplKey(r);
            var t = await db.Templates.FirstOrDefaultAsync(x => x.Key == key, c);
            if (t is not null && Same(t, r)) { unchanged++; continue; }
            if (t is null)
            {
                t = new WfTemplate { Id = Guid.CreateVersion7(), Key = key, Status = TemplateStatuses.Draft, SubjectKind = r.Get("subject_kind") ?? SubjectKinds.DocumentVersion };
                db.Templates.Add(t);
                created++;
            }
            else updated++;
            t.NameEn = r.Get("name_en")!; t.NameAr = r.Get("name_ar")!;
            if (t.CurrentVersion == 0 && r.Get("subject_kind") is { } kind) t.SubjectKind = kind; // a published template keeps its subject
            if (ImportValues.Int(r.Get("priority")) is { } p) t.Priority = p;
            t.DraftGraph = Graph(r)!.ToJson();
            t.DraftSelector = Sel(r)!.ToJson();
            t.DraftRestartFrom = r.Get("restart_from") ?? t.DraftRestartFrom;
            t.DraftDirty = true;
            t.UpdatedAt = clock.UtcNow; t.UpdatedBy = null;
            audit.Record("wf.template.draft_imported", "wf.template", t.Key, null, new { nodes = Graph(r)!.All().Count(), created = db.Entry(t).State == EntityState.Added });
            await db.SaveChangesAsync(c);
        }
        return new ImportApplyResult(created, updated, unchanged);
    }, ct);
}
