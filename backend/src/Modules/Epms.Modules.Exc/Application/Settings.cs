using Epms.Kernel.Api;
using Epms.Kernel.Audit;
using Epms.Kernel.Data;
using Epms.Kernel.Time;
using Epms.Modules.Adm.Contracts;
using Epms.Modules.Exc.Domain;
using Epms.Modules.Exc.Infrastructure;
using Epms.Modules.Iam.Contracts;
using Epms.Modules.Lib.Contracts;
using Epms.Modules.Versions.Contracts;
using Epms.Modules.Workflow.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Exc.Application;

public sealed record SettingsView(int MaxMonths, IReadOnlyList<int> ExpiryReminderDays, bool AllowRenewal, IReadOnlyList<int> DurationChoices, bool SodPolicyOn,
    DateTimeOffset? UpdatedAt, bool CanEdit);
public sealed record SettingsRequest(int? MaxMonths, List<int>? ExpiryReminderDays, bool? AllowRenewal);
public sealed record RuleView(Guid Id, string? DocumentTypeCode, string RiskLevel, Guid TemplateId, string? TemplateNameEn, string? TemplateNameAr,
    IReadOnlyList<TemplateStepLabel> Steps, int Priority);
public sealed record RulesView(IReadOnlyList<RuleView> Rules, IReadOnlyList<ApprovalTemplateOption> Templates, IReadOnlyList<TypeOption> Types, bool CanEdit);
public sealed record TypeOption(string Code, string NameEn, string NameAr);
public sealed record RuleRequest(string? DocumentTypeCode, string? RiskLevel, Guid? TemplateId);
public sealed record RulesRequest(List<RuleRequest>? Rules);

/// <summary>Max duration, reminder offsets, renewal and the routing table (EXC-02, EXC-04, ADM-07): config.documents edits, exc.view reads.</summary>
internal sealed class SettingsService(ExcDbContext db, IUnitOfWork uow, ExcAccess access, SettingsReader reader, IApprovalReader workflows,
    IDocumentTypeCatalogue types, ISeparationOfDuties sod, IClock clock, IAuditWriter audit, IEnumerable<IConfigHistoryRecorder> history)
{
    public const int MaxReminders = 5, MaxRules = 50;

    public async Task<SettingsView> GetAsync(CancellationToken ct)
    {
        if (!access.CanRequest && !access.CanSeeRules && !access.CanApprove) throw new ForbiddenException();
        var s = await reader.GetAsync(ct);
        return new SettingsView(s.MaxMonths, s.ExpiryReminderDays.Order().ToList(), s.AllowRenewal, ExceptionPeriod.Choices(s.MaxMonths),
            await sod.PolicyEnabledAsync(ct), s.TenantId == Guid.Empty ? null : s.UpdatedAt, access.CanConfigure);
    }

    public Task<SettingsView> PutAsync(SettingsRequest r, CancellationToken ct)
    {
        if (!access.CanConfigure) throw new ForbiddenException();
        var errors = new Dictionary<string, string[]>();
        if (r.MaxMonths is not (>= 1 and <= 36)) errors["maxMonths"] = ["1-36"];
        var days = (r.ExpiryReminderDays ?? []).Distinct().Order().ToList();
        if (days.Count is 0 or > MaxReminders || days.Any(d => d is < 1 or > 365)) errors["expiryReminderDays"] = ["1-365"];
        if (errors.Count > 0) throw new ValidationFailedException(errors);
        return uow.ExecuteAsync(async c =>
        {
            var row = await db.Settings.FirstOrDefaultAsync(c);
            var before = row is null ? null : new { row.MaxMonths, row.ExpiryReminderDays, row.AllowRenewal };
            if (row is null) db.Settings.Add(row = new ExcSettings());
            row.MaxMonths = r.MaxMonths!.Value; row.ExpiryReminderDays = [.. days]; row.AllowRenewal = r.AllowRenewal ?? true;
            row.UpdatedAt = clock.UtcNow; row.UpdatedBy = access.Me;
            await db.SaveChangesAsync(c);
            reader.Forget();
            audit.Record("exc.settings.updated", "exc.settings", "settings", before, new { row.MaxMonths, row.ExpiryReminderDays, row.AllowRenewal });
            // ADM-10 (G-M14-4): a read-only entry in the configuration history.
            if (history.LastOrDefault() is { } h)
                await h.RecordAsync(IConfigHistoryRecorder.ExceptionsArea, "settings", new { row.MaxMonths, row.ExpiryReminderDays, row.AllowRenewal },
                    "Exception settings updated", "عُدّلت إعدادات الاستثناءات", c);
            return await GetAsync(c);
        }, ct);
    }

    public async Task<RulesView> RulesAsync(CancellationToken ct)
    {
        if (!access.CanSeeRules) throw new ForbiddenException();
        var templates = await workflows.TemplatesAsync(SubjectKinds.Exception, ct);
        var rules = await db.RoutingRules.AsNoTracking().OrderBy(r => r.Priority).ToListAsync(ct);
        var typeList = (await types.ListAsync(false, ct)).Select(t => new TypeOption(t.Code, t.NameEn, t.NameAr)).ToList();
        return new RulesView(rules.Select(r =>
        {
            var t = templates.FirstOrDefault(x => x.Id == r.WorkflowTemplateId);
            return new RuleView(r.Id, r.DocumentTypeCode, r.RiskLevel, r.WorkflowTemplateId, t?.NameEn, t?.NameAr, t?.Steps ?? [], r.Priority);
        }).ToList(), templates, typeList, access.CanConfigure);
    }

    /// <summary>Replaces the table (row order = priority; the most specific rule still wins). In-flight exceptions keep their template (WF-11).</summary>
    public Task<RulesView> PutRulesAsync(RulesRequest r, CancellationToken ct)
    {
        if (!access.CanConfigure) throw new ForbiddenException();
        var list = r.Rules ?? [];
        return uow.ExecuteAsync(async c =>
        {
            var templates = (await workflows.TemplatesAsync(SubjectKinds.Exception, c)).Select(t => t.Id).ToHashSet();
            var typeCodes = (await types.ListAsync(true, c)).Select(t => t.Code).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var errors = new Dictionary<string, string[]>();
            if (list.Count > MaxRules) errors["rules"] = [$"max {MaxRules}"];
            for (var i = 0; i < list.Count; i++)
            {
                var x = list[i];
                if (x.RiskLevel is null || !RiskLevels.All.Contains(x.RiskLevel)) errors[$"rules[{i}].riskLevel"] = ["invalid"];
                if (x.TemplateId is not { } tid || !templates.Contains(tid)) errors[$"rules[{i}].templateId"] = ["invalid"];
                if (!string.IsNullOrWhiteSpace(x.DocumentTypeCode) && !typeCodes.Contains(x.DocumentTypeCode.Trim())) errors[$"rules[{i}].documentTypeCode"] = ["unknown"];
            }
            var dupes = list.GroupBy(x => ($"{x.DocumentTypeCode?.Trim().ToUpperInvariant()}", x.RiskLevel)).Where(g => g.Count() > 1).ToList();
            if (dupes.Count > 0) errors["rules"] = ["duplicate"];
            if (errors.Count > 0) throw new ValidationFailedException(errors);
            var before = await db.RoutingRules.AsNoTracking().OrderBy(x => x.Priority)
                .Select(x => new { x.DocumentTypeCode, x.RiskLevel, x.WorkflowTemplateId }).ToListAsync(c);
            db.RoutingRules.RemoveRange(await db.RoutingRules.ToListAsync(c));
            await db.SaveChangesAsync(c);
            var now = clock.UtcNow;
            for (var i = 0; i < list.Count; i++)
                db.RoutingRules.Add(new RoutingRule
                {
                    Id = Guid.CreateVersion7(), DocumentTypeCode = string.IsNullOrWhiteSpace(list[i].DocumentTypeCode) ? null : list[i].DocumentTypeCode!.Trim().ToUpperInvariant(),
                    RiskLevel = list[i].RiskLevel!, WorkflowTemplateId = list[i].TemplateId!.Value, Priority = i, UpdatedAt = now,
                });
            await db.SaveChangesAsync(c);
            var after = list.Select(x => new { x.DocumentTypeCode, x.RiskLevel, x.TemplateId }).ToList();
            audit.Record("exc.routing.updated", "exc.routing", "rules", before, after);
            if (history.LastOrDefault() is { } h)
                await h.RecordAsync(IConfigHistoryRecorder.ExceptionsArea, "routing", new { rules = after }, "Exception routing updated", "عُدّل توجيه الاستثناءات", c);
            return await RulesAsync(c);
        }, ct);
    }
}

public sealed record ClauseOption(string StableKey, string Number, string Text, bool Heading);

/// <summary>The clause picker (EXC-01): clauses of the document's published version, for documents the user can see.</summary>
internal sealed class ClauseOptions(IDocumentCatalogue docs, IVersionQueries versions, IClauseReader clauses, ExcAccess access)
{
    public async Task<IReadOnlyList<ClauseOption>> ListAsync(string code, string? lang, CancellationToken ct)
    {
        if (!access.CanRequest) throw new ForbiddenException();
        var brief = await docs.GetByCodeAsync(code.Trim().ToUpperInvariant(), ct);
        var d = brief is null ? null : await docs.GetForUserAsync(brief.Id, ct);
        if (d is null) throw new NotFoundException("document_not_found");
        if (d.Status != DocumentStatuses.Published) throw new EpmsProblemException(422, "document_not_published");
        var published = await versions.GetPublishedAsync(d.Id, ct);
        if (published is null) return [];
        var want = lang is "ar" or "en" ? lang : access.Language;
        var language = d.Languages.Contains(want) ? want : d.MasterLanguage;
        return (await clauses.GetClausesAsync(published.Id, language, ct)).Where(c => !string.IsNullOrWhiteSpace(c.Number))
            .Select(c => new ClauseOption(c.StableKey, c.Number, c.Text.Length > 140 ? c.Text[..140] + "…" : c.Text, c.Heading)).ToList();
    }
}
