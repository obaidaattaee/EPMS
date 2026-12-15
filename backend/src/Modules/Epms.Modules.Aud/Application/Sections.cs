using System.Globalization;
using System.Net;
using System.Text;
using Epms.Modules.Att.Contracts;
using Epms.Modules.Aud.Contracts;
using Epms.Modules.Aud.Domain;
using Epms.Modules.Cmp.Contracts;
using Epms.Modules.Exc.Contracts;
using Epms.Modules.Iam.Contracts;
using Epms.Modules.Lib.Contracts;
using Epms.Modules.Rpt.Contracts;
using Epms.Modules.Versions.Contracts;
using Epms.Modules.Workflow.Contracts;
using Microsoft.Extensions.Configuration;
using Npgsql;
using NpgsqlTypes;

namespace Epms.Modules.Aud.Application;

// IEvidenceSectionProvider implementations over each module's published contracts (docs/14). They live here as adapters so the owning modules
// stay unchanged (D-M18-2); a module can register its own provider with the same key later and it wins (the last registration is used).

internal static class SectionText
{
    public static string T(string lang, string en, string ar) => lang == "ar" ? ar : en;
    public static IReadOnlyList<object?> Row(params object?[] cells) => cells;
}

/// <summary>Versions in force or created in the period, with change summaries and content hashes; rendered versions as PDFs under documents/.</summary>
internal sealed class VersionsSection(IVersionQueries versions, IDocumentCatalogue catalogue, IVersionContentSource content, IPdfRenderer pdf, IConfiguration config)
    : IEvidenceSectionProvider
{
    public string Key => EvidenceContents.Versions;

    public static bool Relevant(DocumentVersionInfo v, EvidencePeriod p) =>
        v.Status != "draft" && v.PurgedAt is null && v.CreatedAt <= p.End
        && (p.Contains(v.CreatedAt) || (v.PublishedAt is { } pub && pub <= p.End && (v.SupersededAt is not { } sup || sup >= p.Start) && (v.RetiredAt is not { } ret || ret >= p.Start)));

    public async Task<EvidenceSection> BuildAsync(EvidenceScope scope, EvidencePeriod period, string lang, CancellationToken ct)
    {
        string T(string en, string ar) => SectionText.T(lang, en, ar);
        var rows = new List<IReadOnlyList<object?>>();
        var attachments = new List<EvidenceAttachment>();
        var maxRendered = config.GetValue("Epms:Audit:MaxRenderedVersions", 25);
        foreach (var docId in scope.DocumentIds)
        {
            var d = await catalogue.GetAsync(docId, ct);
            if (d is null) continue;
            foreach (var v in (await versions.ListAsync(docId, ct)).Where(v => Relevant(v, period)))
            {
                rows.Add(SectionText.Row(d.Code, d.Title(lang), v.DisplayLabel, v.Status, v.ChangeClass, lang == "ar" ? v.ChangeSummaryAr ?? v.ChangeSummaryEn : v.ChangeSummaryEn ?? v.ChangeSummaryAr,
                    v.ApprovedAt, v.PublishedAt, v.ContentHash));
                if (attachments.Count < maxRendered)
                {
                    var clauses = await content.GetClausesAsync(v.Id, d.MasterLanguage, ct);
                    attachments.Add(new EvidenceAttachment($"documents/{d.Code}/{v.DisplayLabel}.pdf", await pdf.RenderAsync(Html(d, v, clauses, pdf.FontCss), "", ct), "application/pdf"));
                }
            }
        }
        var table = new ExportTable(T("Versions", "الإصدارات"),
            [T("Document", "الوثيقة"), T("Title", "العنوان"), T("Version", "الإصدار"), T("Status", "الحالة"), T("Change class", "نوع التغيير"), T("Change summary", "ملخص التغيير"),
                T("Approved", "اعتُمد"), T("Published", "نُشر"), T("Content hash", "بصمة المحتوى")], rows);
        return new EvidenceSection(Key, AudText.Get("sec.versions", lang),
            [T($"{rows.Count} version(s) across {scope.DocumentIds.Count} document(s).", $"{rows.Count} إصدار/إصدارات في {scope.DocumentIds.Count} وثيقة/وثائق.")],
            [table], [new EvidenceCsv("versions", table)], attachments);
    }

    /// <summary>A plain rendering of one version's clauses (all text HTML-encoded).</summary>
    internal static string Html(DocumentInfo d, DocumentVersionInfo v, IReadOnlyList<VersionClause> clauses, string fontCss)
    {
        static string E(string? s) => WebUtility.HtmlEncode(s ?? "");
        var ar = d.MasterLanguage == "ar";
        var sb = new StringBuilder("<!doctype html><html lang=\"").Append(ar ? "ar" : "en").Append("\" dir=\"").Append(ar ? "rtl" : "ltr").Append("\"><head><meta charset=\"utf-8\"><style>")
            .Append(fontCss).Append("body{font-family:Figtree,Almarai,sans-serif;font-size:11px;color:#001E2B}h1{font-size:18px}.n{color:#5C6C7A;margin-inline-end:6px}h3{font-size:12.5px;margin:12px 0 4px}</style></head><body>")
            .Append("<h1>").Append(E(d.Code)).Append(" · ").Append(E(d.Title(d.MasterLanguage))).Append(" · ").Append(E(v.DisplayLabel)).Append("</h1>");
        foreach (var c in clauses.OrderBy(c => c.Order))
            sb.Append(c.Heading ? "<h3>" : "<p>").Append("<span class=\"n\">").Append(E(c.Number)).Append("</span>").Append(E(c.Text)).Append(c.Heading ? "</h3>" : "</p>");
        return sb.Append("</body></html>").ToString();
    }
}

/// <summary>Approval records per version: step, approver, decision, time, the version's content hash and the hash of the audit record of the decision.</summary>
internal sealed class ApprovalsSection(IVersionQueries versions, IDocumentCatalogue catalogue, IApprovalReader approvals, IUserDirectory users, AuditSql sql)
    : IEvidenceSectionProvider
{
    public string Key => EvidenceContents.Approvals;

    public async Task<EvidenceSection> BuildAsync(EvidenceScope scope, EvidencePeriod period, string lang, CancellationToken ct)
    {
        string T(string en, string ar) => SectionText.T(lang, en, ar);
        var raw = new List<(DocumentInfo Doc, DocumentVersionInfo Ver, ApprovalTaskInfo Task)>();
        foreach (var docId in scope.DocumentIds)
        {
            var d = await catalogue.GetAsync(docId, ct);
            if (d is null) continue;
            foreach (var v in (await versions.ListAsync(docId, ct)).Where(v => VersionsSection.Relevant(v, period)))
                if (await approvals.LatestForSubjectAsync(SubjectKinds.DocumentVersion, v.Id, ct) is { } inst)
                    foreach (var t in inst.Tasks.Where(t => t.DecidedAt is not null))
                        raw.Add((d, v, t));
        }
        var people = raw.Count == 0 ? new Dictionary<Guid, UserSummary>()
            : (await users.GetManyAsync(raw.Select(r => r.Task.AssigneeId).Distinct().ToList(), ct)).ToDictionary(u => u.Id);
        var hashes = await DecisionHashesAsync(raw.Select(r => r.Task.TaskId.ToString()).ToArray(), ct);
        var rows = raw.Select(r => SectionText.Row(r.Doc.Code, r.Ver.DisplayLabel, lang == "ar" ? r.Task.StepNameAr : r.Task.StepNameEn,
            people.TryGetValue(r.Task.AssigneeId, out var u) ? u.DisplayName(lang) : r.Task.AssigneeId.ToString(), r.Task.Decision, r.Task.DecidedAt, r.Ver.ContentHash,
            hashes.GetValueOrDefault(r.Task.TaskId.ToString()))).ToList();
        var table = new ExportTable(T("Approval records", "سجلات الاعتماد"),
            [T("Document", "الوثيقة"), T("Version", "الإصدار"), T("Step", "الخطوة"), T("Approver", "المعتمِد"), T("Decision", "القرار"), T("Decided at", "وقت القرار"),
                T("Content hash", "بصمة المحتوى"), T("Audit record hash", "بصمة سجل التدقيق")], rows);
        return new EvidenceSection(Key, AudText.Get("sec.approvals", lang), [T($"{rows.Count} decision(s).", $"{rows.Count} قرار/قرارات.")], [table],
            [new EvidenceCsv("approvals", table)], []);
    }

    private async Task<Dictionary<string, string>> DecisionHashesAsync(string[] taskIds, CancellationToken ct)
    {
        var map = new Dictionary<string, string>();
        if (taskIds.Length == 0) return map;
        await using var cmd = await sql.CommandAsync("""
            SELECT DISTINCT ON (object_id) object_id, hash FROM kernel.audit_event
            WHERE tenant_id = kernel.current_tenant() AND object_id = ANY($1) AND action LIKE 'wf.%' ORDER BY object_id, seq DESC
            """, [new NpgsqlParameter { Value = taskIds, NpgsqlDbType = NpgsqlDbType.Array | NpgsqlDbType.Text }], ct);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct)) map[r.GetString(0)] = Hex.Of((byte[])r[1]);
        return map;
    }
}

/// <summary>ATT-10: per-person records (user, document, version, language, time, IP, statement hash, quiz score, method) and statistics by department.</summary>
internal sealed class AttestationsSection(IAttestationEvidence evidence, IDocumentCatalogue catalogue) : IEvidenceSectionProvider
{
    public string Key => EvidenceContents.Attestations;

    public async Task<EvidenceSection> BuildAsync(EvidenceScope scope, EvidencePeriod period, string lang, CancellationToken ct)
    {
        string T(string en, string ar) => SectionText.T(lang, en, ar);
        var source = new List<EvidenceRow>();
        if (scope.CampaignId is { } c) source.AddRange(await evidence.RowsAsync(EvidenceScopes.Campaign, c.ToString(), ct));
        else if (scope.OrgUnit is { } unit) source.AddRange(await evidence.RowsAsync(EvidenceScopes.OrgUnit, unit, ct));
        else if (scope.UserIds.Count > 0) foreach (var u in scope.UserIds) source.AddRange(await evidence.RowsAsync(EvidenceScopes.User, u.ToString(), ct));
        else foreach (var d in scope.DocumentIds) source.AddRange(await evidence.RowsAsync(EvidenceScopes.Document, d.ToString(), ct));

        // Only documents the requester may see (the resolver already filtered scope.DocumentIds) and only activity in the period.
        var visible = (await catalogue.GetManyAsync(scope.DocumentIds, ct)).Select(d => d.Code).ToHashSet(StringComparer.Ordinal);
        var rows = source.Where(r => visible.Contains(r.DocumentCode) && (period.Contains(r.AssignedAt) || r.CompletedAt is { } done && period.Contains(done)))
            .OrderBy(r => r.DocumentCode).ThenBy(r => r.UserName).ToList();
        var records = new ExportTable(T("Attestation records", "سجلات الإقرار"),
            [T("Person", "الشخص"), T("Email", "البريد"), T("Department", "الإدارة"), T("Document", "الوثيقة"), T("Version", "الإصدار"), T("Language", "اللغة"),
                T("Status", "الحالة"), T("Assigned", "أُسند"), T("Acknowledged at", "وقت الإقرار"), "IP", T("Statement hash", "بصمة الإقرار"), T("Quiz score", "درجة الاختبار"),
                T("Method", "الطريقة")],
            rows.Select(r => SectionText.Row(r.UserName, r.Email, r.OrgUnit, r.DocumentCode, r.Version, r.Language, r.Status, r.AssignedAt, r.CompletedAt, r.Ip, r.StatementHash,
                r.QuizScore, r.Offline ? T("Offline", "دون اتصال") : T("Online", "عبر الإنترنت"))).ToList());
        var byDept = rows.GroupBy(r => r.OrgUnit ?? "—").OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g =>
            {
                var assigned = g.Count();
                var completed = g.Count(r => r.CompletedAt is not null && r.Status == "completed");
                return SectionText.Row(g.Key, assigned, completed, assigned == 0 ? 0 : (int)Math.Round(100.0 * completed / assigned));
            }).ToList();
        var stats = new ExportTable(T("Statistics by department", "إحصاءات حسب الإدارة"), [T("Department", "الإدارة"), T("Assigned", "المسندة"), T("Completed", "المكتملة"), "%"], byDept);
        var completedAll = rows.Count(r => r.CompletedAt is not null && r.Status == "completed");
        var pct = rows.Count == 0 ? 0 : (int)Math.Round(100.0 * completedAll / rows.Count);
        return new EvidenceSection(Key, AudText.Get("sec.attestations", lang),
            [T($"{rows.Count} request(s), {completedAll} acknowledged ({pct}%).", $"{rows.Count} طلب/طلبات، أُقرّ {completedAll} ({pct}%).")],
            [stats, records], [new EvidenceCsv("attestations", records), new EvidenceCsv("attestations-by-department", stats)], []);
    }
}

/// <summary>Exceptions on the scoped documents that overlap the period, from the requester's exception register scope.</summary>
internal sealed class ExceptionsSection(IExceptionQuery exceptions) : IEvidenceSectionProvider
{
    public string Key => EvidenceContents.Exceptions;

    public async Task<EvidenceSection> BuildAsync(EvidenceScope scope, EvidencePeriod period, string lang, CancellationToken ct)
    {
        string T(string en, string ar) => SectionText.T(lang, en, ar);
        var docs = scope.DocumentIds.ToHashSet();
        var list = (await exceptions.ListAsync(new ExceptionFilter(), ct))
            .Where(e => docs.Contains(e.DocumentId) && (e.StartDate <= period.To && e.ExpiryDate >= period.From || period.Contains(e.CreatedAt)))
            .OrderBy(e => e.Code).ToList();
        var table = new ExportTable(T("Exceptions", "الاستثناءات"),
            [T("Exception", "الاستثناء"), T("Title", "العنوان"), T("Document", "الوثيقة"), T("Clauses", "البنود"), T("Department", "الإدارة"), T("Risk", "الخطورة"),
                T("Score", "الدرجة"), T("Status", "الحالة"), T("Start", "البداية"), T("Expiry", "الانتهاء")],
            list.Select(e => SectionText.Row(e.Code, lang == "ar" ? e.TitleAr ?? e.TitleEn : e.TitleEn, e.DocumentCode, string.Join(", ", e.ClauseNumbers), e.Department, e.RiskLevel,
                e.RiskScore, e.Status, e.StartDate, e.ExpiryDate)).ToList());
        return new EvidenceSection(Key, AudText.Get("sec.exceptions", lang), [T($"{list.Count} exception(s) in the period.", $"{list.Count} استثناء/استثناءات خلال الفترة.")],
            [table], [new EvidenceCsv("exceptions", table)], []);
    }
}

/// <summary>Control mappings of the scoped documents, plus control-level evidence (CMP-09) when the scope names controls.</summary>
internal sealed class MappingsSection(IMappingQuery mappings, IControlEvidenceProvider controlEvidence, IDocumentCatalogue catalogue) : IEvidenceSectionProvider
{
    public string Key => EvidenceContents.Mappings;

    public async Task<EvidenceSection> BuildAsync(EvidenceScope scope, EvidencePeriod period, string lang, CancellationToken ct)
    {
        string T(string en, string ar) => SectionText.T(lang, en, ar);
        var docs = (await catalogue.GetManyAsync(scope.DocumentIds, ct)).ToDictionary(d => d.Id);
        var rows = new List<IReadOnlyList<object?>>();
        foreach (var d in docs.Values.OrderBy(d => d.Code, StringComparer.Ordinal))
            foreach (var m in (await mappings.ForDocumentAsync(d.Id, ct)).Where(m => scope.ControlIds.Count == 0 || scope.ControlIds.Contains(m.ControlId)))
                rows.Add(SectionText.Row(m.FrameworkShort, m.ControlCode, lang == "ar" ? m.ControlTitleAr ?? m.ControlTitleEn : m.ControlTitleEn, d.Code, m.ClauseNumber, m.Coverage,
                    m.MappedAt, string.Join(", ", m.ExternalRefs)));
        var tables = new List<ExportTable>
        {
            new(T("Control mappings", "ربط الضوابط"), [T("Framework", "الإطار"), T("Control", "الضابط"), T("Control title", "عنوان الضابط"), T("Document", "الوثيقة"),
                T("Clause", "البند"), T("Coverage", "التغطية"), T("Mapped at", "تاريخ الربط"), T("External refs", "مراجع خارجية")], rows),
        };
        if (scope.ControlIds.Count > 0 && scope.Type == EvidenceScopeTypes.Control)
        {
            var ev = new List<IReadOnlyList<object?>>();
            foreach (var cid in scope.ControlIds)
                if (await controlEvidence.BuildAsync(cid, period.To, ct) is { } c)
                    foreach (var d in c.Documents.Where(x => docs.ContainsKey(x.DocumentId)))
                        ev.Add(SectionText.Row(c.Control.Code, c.FrameworkName, c.DomainName, d.Code, d.Version, d.Status, d.ApprovedOn, d.AttestationPct, d.Coverage, d.ClauseNumber));
            tables.Add(new ExportTable(T("Control evidence", "أدلة الضوابط"), [T("Control", "الضابط"), T("Framework", "الإطار"), T("Domain", "المجال"), T("Document", "الوثيقة"),
                T("Version", "الإصدار"), T("Status", "الحالة"), T("Approved on", "تاريخ الاعتماد"), T("Attestation %", "نسبة الإقرار"), T("Coverage", "التغطية"), T("Clause", "البند")], ev));
        }
        return new EvidenceSection(Key, AudText.Get("sec.mappings", lang), [T($"{rows.Count} mapping(s).", $"{rows.Count} ربط/روابط.")], tables,
            tables.Select((t, i) => new EvidenceCsv(i == 0 ? "mappings" : "control-evidence", t)).ToList(), []);
    }
}

/// <summary>Audit events on the scoped documents and their versions in the period, under the requester's own audit visibility (needs audit.view).</summary>
internal sealed class AuditExtractSection(AuditSql sql, AudAccess access, IDocumentCatalogue catalogue, IVersionQueries versions) : IEvidenceSectionProvider
{
    public const int MaxRows = 100_000;
    public string Key => EvidenceContents.AuditExtract;

    public async Task<EvidenceSection> BuildAsync(EvidenceScope scope, EvidencePeriod period, string lang, CancellationToken ct)
    {
        var v = access.RequireView();
        var ids = new List<string>();
        foreach (var d in await catalogue.GetManyAsync(scope.DocumentIds, ct))
        {
            ids.Add(d.Id.ToString());
            ids.Add(d.Code);
            ids.AddRange((await versions.ListAsync(d.Id, ct)).Select(x => x.Id.ToString()));
        }
        var (where, ps) = AuditSql.Build(new AuditFilter(From: period.Start, To: period.End), v, null);
        ps.Add(new NpgsqlParameter { Value = ids.ToArray(), NpgsqlDbType = NpgsqlDbType.Array | NpgsqlDbType.Text });
        var rows = new List<IReadOnlyList<object?>>();
        await using (var cmd = await sql.CommandAsync($"""
            SELECT at, actor_id, action, object_type, object_id, host(ip), seq, hash FROM kernel.audit_event
            WHERE {where} AND object_id = ANY(${ps.Count.ToString(CultureInfo.InvariantCulture)}) ORDER BY seq LIMIT {MaxRows}
            """, ps, ct))
        await using (var r = await cmd.ExecuteReaderAsync(ct))
            while (await r.ReadAsync(ct))
                rows.Add(SectionText.Row(r.GetFieldValue<DateTimeOffset>(0), r.IsDBNull(1) ? null : r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4),
                    r.IsDBNull(5) ? null : r.GetString(5), r.GetInt64(6), Hex.Of((byte[])r[7])));
        string C(string k) => AudText.Get("col." + k, lang);
        var table = new ExportTable(AudText.Get("sec.audit_extract", lang), [C("time_utc"), C("actor"), C("action"), C("object_type"), C("object_id"), C("ip"), C("seq"), C("hash")], rows);
        return new EvidenceSection(Key, AudText.Get("sec.audit_extract", lang),
            [SectionText.T(lang, $"{rows.Count} audit event(s).", $"{rows.Count} حدث/أحداث تدقيق.")], [table], [new EvidenceCsv("audit-extract", table)], []);
    }
}
