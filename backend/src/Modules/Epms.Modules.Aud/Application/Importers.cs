using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Epms.Kernel.Audit;
using Epms.Kernel.Data;
using Epms.Kernel.Imports;
using Epms.Modules.Aud.Contracts;
using Epms.Modules.Aud.Domain;
using Epms.Modules.Aud.Infrastructure;
using Epms.Modules.Iam.Contracts;
using Epms.Modules.Lib.Contracts;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;

namespace Epms.Modules.Aud.Application;

/// <summary>
/// SDC-24 <c>aud.elevated_access</c>: elevated-access history from a previous system (expired / revoked / rejected grants) and pending requests.
/// Active grants are never imported: access is only ever given through the approval step (IAM-06, SDC-06).
/// </summary>
internal sealed class ElevatedAccessImporter(AudDbContext db, IUserDirectory users, IDocumentCatalogue documents, ImportContext context, IAuditWriter audit, IUnitOfWork uow)
    : IImporter
{
    public static readonly string[] Statuses = [ElevatedStatus.Pending, ElevatedStatus.Expired, ElevatedStatus.Revoked, ElevatedStatus.Rejected];

    public string Key => "aud.elevated_access";
    public string LabelEn => "Elevated access history";
    public string LabelAr => "سجل الوصول المرتفع";
    public string Permission => AudPermissions.ElevatedApprove;

    public ImportSchema Schema { get; } = new(
    [
        new ImportField("grantee_email", "Grantee e-mail", "البريد الإلكتروني للمستفيد", true, ImportFieldType.Email, "auditor@firm.example", 200),
        new ImportField("classification", "Classification ceiling", "أعلى تصنيف", true, ImportFieldType.Text, "restricted", 20),
        new ImportField("org_units", "Departments (codes; separated)", "الإدارات (رموز مفصولة بـ ;)", false, ImportFieldType.Text, "FIN", 500),
        new ImportField("documents", "Documents (codes; separated)", "الوثائق (رموز مفصولة بـ ;)", false, ImportFieldType.Text, "POL-FN-0009", 2000),
        new ImportField("days", "Duration (days)", "المدة (أيام)", true, ImportFieldType.Integer, "14"),
        new ImportField("starts_on", "Start date", "تاريخ البداية", false, ImportFieldType.Date, "2026-03-01"),
        new ImportField("status", "Status (pending, expired, revoked, rejected)", "الحالة (pending أو expired أو revoked أو rejected)", true, ImportFieldType.Text, "expired", 20),
        new ImportField("reason", "Reason", "السبب", true, ImportFieldType.Text, "External audit 2026", 1000),
    ]);

    public IReadOnlyList<RowError> Validate(ImportRow row)
    {
        var errors = new List<RowError>();
        if (!Classifications.All.Contains(row.Get("classification"))) errors.Add(new RowError("classification", "classification_invalid", "Use public, internal, confidential or restricted.", "استخدم public أو internal أو confidential أو restricted."));
        if (!Statuses.Contains(row.Get("status"))) errors.Add(new RowError("status", "status_invalid", "Use pending, expired, revoked or rejected (active grants need approval in EPMS).", "استخدم pending أو expired أو revoked أو rejected (المنح النشطة تحتاج اعتمادًا في EPMS)."));
        if (ImportValues.Int(row.Get("days")) is not (>= 1 and <= 366)) errors.Add(new RowError("days", "days_invalid", "Give 1 to 366 days.", "أدخل من 1 إلى 366 يومًا."));
        if (ImportValues.List(row.Get("org_units")).Count + ImportValues.List(row.Get("documents")).Count == 0)
            errors.Add(new RowError("org_units", "scope_required", "Give departments or documents.", "أدخل إدارات أو وثائق."));
        if (row.Get("status") != ElevatedStatus.Pending && ImportValues.Date(row.Get("starts_on")) is null)
            errors.Add(new RowError("starts_on", "start_required", "History rows need a start date.", "سجلات التاريخ تحتاج تاريخ بداية."));
        return errors;
    }

    public string NaturalKey(ImportRow row) =>
        $"{row.Get("grantee_email")?.ToLowerInvariant()}|{row.Get("starts_on")}|{Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(row.Get("reason") ?? "")))[..16]}";

    private static string Fingerprint(string reason) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(reason)))[..16];

    public async Task<IReadOnlyDictionary<string, RowOutcome>> ClassifyAsync(IReadOnlyList<ImportRow> rows, CancellationToken ct)
    {
        var result = new Dictionary<string, RowOutcome>();
        foreach (var r in rows) result[NaturalKey(r)] = await FindAsync(r, ct) is null ? RowOutcome.Create : RowOutcome.Unchanged;
        return result;
    }

    private async Task<ElevatedAccess?> FindAsync(ImportRow r, CancellationToken ct)
    {
        var grantee = await GranteeAsync(r.Get("grantee_email"), ct);
        if (grantee is null) return null;
        var start = ImportValues.Date(r.Get("starts_on")) is { } d ? new DateTimeOffset(d.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero) : (DateTimeOffset?)null;
        var fp = Fingerprint(r.Get("reason") ?? "");
        var candidates = await db.Grants.AsNoTracking().Where(g => g.GranteeId == grantee && g.StartsAt == start).ToListAsync(ct);
        return candidates.FirstOrDefault(g => Fingerprint(g.Reason) == fp);
    }

    private async Task<Guid?> GranteeAsync(string? email, CancellationToken ct) =>
        email is null ? null : (await users.FindAsync(email, 5, ct)).FirstOrDefault(u => u.Email.Equals(email, StringComparison.OrdinalIgnoreCase))?.Id;

    public Task<ImportApplyResult> ApplyAsync(IReadOnlyList<ImportRow> chunk, CancellationToken ct) => uow.ExecuteAsync(async c =>
    {
        int created = 0, unchanged = 0;
        foreach (var r in chunk)
        {
            if (await FindAsync(r, c) is not null) { unchanged++; continue; }
            var grantee = await GranteeAsync(r.Get("grantee_email"), c) ?? throw new Epms.Kernel.Api.EpmsProblemException(422, "grantee_not_found");
            var docs = new List<Guid>();
            foreach (var code in ImportValues.List(r.Get("documents")))
                if (await documents.GetByCodeAsync(code, c) is { } d) docs.Add(d.Id);
            var days = ImportValues.Int(r.Get("days"))!.Value;
            var status = r.Get("status")!;
            DateTimeOffset? start = ImportValues.Date(r.Get("starts_on")) is { } s ? new DateTimeOffset(s.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero) : null;
            db.Grants.Add(new ElevatedAccess
            {
                Id = Guid.CreateVersion7(), GranteeId = grantee, ClassificationCeiling = r.Get("classification")!, OrgUnits = [.. ImportValues.List(r.Get("org_units"))],
                DocumentIds = [.. docs], Reason = r.Get("reason")!,
                RequestedBy = Guid.TryParse(context.StartedBy, out var by) ? by : throw new Epms.Kernel.Api.EpmsProblemException(422, "importer_unknown"), Status = status, DurationDays = days,
                StartsAt = status == ElevatedStatus.Pending ? null : start, EndsAt = status == ElevatedStatus.Pending ? null : start?.AddDays(days),
                RequestedAt = start ?? DateTimeOffset.UtcNow,
            });
            created++;
        }
        await db.SaveChangesAsync(c);
        audit.Record("elevated.imported", "elevated_access", Key, after: new { created, unchanged, imported_by = context.StartedBy });
        return new ImportApplyResult(created, 0, unchanged);
    }, ct);
}

/// <summary>
/// SDC-24 <c>aud.legacy_events</c>: an audit trail exported from a previous system. Break-glass only: it needs <c>audit.import</c>, which no
/// template grants. Rows are appended at the end of this tenant's hash chain (never inserted before existing rows), with their original time,
/// the action and object type prefixed <c>legacy.</c>, actor type <c>system</c> and no EPMS user id: the legacy actor stays a label in the
/// payload, next to the importing user and the import job. Times later than now are refused.
/// </summary>
internal sealed class LegacyAuditImporter(IAuditBackfill backfill, AuditSql sql, IAuditWriter audit, IUnitOfWork uow, ImportContext context,
    Epms.Kernel.Time.IClock clock, Epms.Kernel.Security.ICurrentUser me, Epms.Kernel.Security.IPrincipalResolver principals) : IImporter
{
    public const string Prefix = "legacy.";
    public string Key => "aud.legacy_events";
    public string LabelEn => "Legacy audit trail";
    public string LabelAr => "سجل تدقيق من نظام سابق";
    public string Permission => AudPermissions.Import;

    public ImportSchema Schema { get; } = new(
    [
        new ImportField("at", "Time (ISO 8601, UTC)", "الوقت (ISO 8601، بتوقيت UTC)", true, ImportFieldType.Text, "2025-06-30T09:15:00Z", 40),
        new ImportField("actor", "Actor (as recorded by the previous system)", "المنفّذ (كما سجّله النظام السابق)", false, ImportFieldType.Text, "reem.aldosari@nour.example", 200),
        new ImportField("action", "Action", "الإجراء", true, ImportFieldType.Text, "document.published", 100),
        new ImportField("object_type", "Object type", "نوع العنصر", true, ImportFieldType.Text, "document", 60),
        new ImportField("object_id", "Object ID", "معرّف العنصر", true, ImportFieldType.Text, "POL-IT-0012", 200),
        new ImportField("label", "Object label", "اسم العنصر", false, ImportFieldType.Text, "POL-IT-0012 v2.0", 300),
        new ImportField("ip", "IP address", "عنوان IP", false, ImportFieldType.Text, "10.20.1.40", 45),
    ]);

    internal static DateTimeOffset? At(ImportRow r) =>
        DateTimeOffset.TryParse(r.Get("at"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var t) ? t : null;

    public IReadOnlyList<RowError> Validate(ImportRow row)
    {
        var errors = new List<RowError>();
        if (At(row) is not { } at || at > clock.UtcNow) errors.Add(new RowError("at", "at_invalid", "Give a past ISO 8601 time (not later than now).", "أدخل وقتًا سابقًا بصيغة ISO 8601 (ليس بعد الآن)."));
        foreach (var col in new[] { "action", "object_type" })
            if (row.Get(col) is { } a && !a.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '.' or '_' or '-'))
                errors.Add(new RowError(col, col + "_invalid", "Use letters, digits, dots, dashes and underscores.", "استخدم الحروف والأرقام والنقاط والشرطات."));
        if (row.Get("ip") is { } ip && !IPAddress.TryParse(ip, out _)) errors.Add(new RowError("ip", "ip_invalid", "Give a valid IP address.", "أدخل عنوان IP صالحًا."));
        // Violation-case events are only importable by someone who may see them (audit.cases); in the background commit (no user) ApplyAsync
        // re-checks against the importing user.
        if (IsCase(row) && me.IsAuthenticated && !me.Permissions.ContainsKey(AudPermissions.Cases))
            errors.Add(new RowError("object_type", "case_events_not_permitted", "Violation-case events need the audit.cases permission.",
                "أحداث قضايا المخالفات تحتاج صلاحية audit.cases."));
        return errors;
    }

    internal static bool IsCase(ImportRow r) => CaseEvents.Is(r.Get("action") ?? "", r.Get("object_type") ?? "");

    private async Task<bool> ImporterMayImportCasesAsync(CancellationToken ct)
    {
        if (context.StartedBy is not { Length: > 0 } by) return false;
        var p = await principals.ResolveAsync(new Epms.Kernel.Security.PrincipalRef(Epms.Kernel.Security.PrincipalRefKind.UserId, by), ct);
        return p is not null && p.Permissions.ContainsKey(AudPermissions.Cases);
    }

    internal static string Action(ImportRow r) => Prefix + r.Get("action");
    internal static string ObjectType(ImportRow r) => Prefix + r.Get("object_type");

    public string NaturalKey(ImportRow row) => $"{At(row)?.UtcTicks}|{Action(row)}|{ObjectType(row)}|{row.Get("object_id")}";

    public async Task<IReadOnlyDictionary<string, RowOutcome>> ClassifyAsync(IReadOnlyList<ImportRow> rows, CancellationToken ct)
    {
        var result = new Dictionary<string, RowOutcome>();
        foreach (var r in rows) result[NaturalKey(r)] = await ExistsAsync(r, ct) ? RowOutcome.Unchanged : RowOutcome.Create;
        return result;
    }

    private async Task<bool> ExistsAsync(ImportRow r, CancellationToken ct)
    {
        await using var cmd = await sql.CommandAsync("""
            SELECT 1 FROM kernel.audit_event WHERE tenant_id = kernel.current_tenant() AND action = $1 AND object_type = $2 AND object_id = $3 AND at = $4 LIMIT 1
            """, [new NpgsqlParameter { Value = Action(r) }, new NpgsqlParameter { Value = ObjectType(r) }, new NpgsqlParameter { Value = r.Get("object_id")! },
                new NpgsqlParameter { Value = Truncate(At(r)!.Value), NpgsqlDbType = NpgsqlDbType.TimestampTz }], ct);
        return await cmd.ExecuteScalarAsync(ct) is not null;
    }

    private static DateTimeOffset Truncate(DateTimeOffset t) => new(t.UtcTicks - t.UtcTicks % 10, TimeSpan.Zero);

    public Task<ImportApplyResult> ApplyAsync(IReadOnlyList<ImportRow> chunk, CancellationToken ct) => uow.ExecuteAsync(async c =>
    {
        int created = 0, unchanged = 0;
        var seen = new HashSet<string>();
        var importer = context.StartedBy;
        var now = clock.UtcNow;
        if (chunk.Any(IsCase) && !(me.IsAuthenticated ? me.Permissions.ContainsKey(AudPermissions.Cases) : await ImporterMayImportCasesAsync(c)))
            throw new Epms.Kernel.Api.ForbiddenException("case_events_not_permitted");
        foreach (var r in chunk)
        {
            // Re-checked at commit: the clock moves between dry run and commit.
            if (At(r) is not { } at || at > now) throw new Epms.Kernel.Api.EpmsProblemException(422, "at_invalid");
            if (!seen.Add(NaturalKey(r)) || await ExistsAsync(r, c)) { unchanged++; continue; }
            backfill.RecordAt(at, null, "system", Action(r), ObjectType(r), r.Get("object_id")!, null,
                new { legacy = true, source = "legacy_import", legacy_actor = r.Get("actor"), code = r.Get("label"), imported_by = importer, imported_at = now },
                r.Get("ip"), null);
            created++;
        }
        audit.Record("audit.legacy_imported", "audit_log", Key, after: new { created, unchanged, imported_by = importer });
        return new ImportApplyResult(created, 0, unchanged);
    }, ct);
}
