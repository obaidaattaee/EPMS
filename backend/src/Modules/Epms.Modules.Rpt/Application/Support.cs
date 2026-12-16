using Epms.Kernel.Api;
using Epms.Kernel.Data;
using Epms.Kernel.Flags;
using Epms.Kernel.Security;
using Epms.Kernel.Tenancy;
using Epms.Kernel.Time;
using Epms.Modules.Adm.Contracts;
using Epms.Modules.Iam.Contracts;
using Epms.Modules.Lib.Contracts;
using Epms.Modules.Rpt.Contracts;
using Epms.Modules.Rpt.Domain;
using Epms.Modules.Rpt.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Epms.Modules.Rpt.Application;

/// <summary>
/// The scope a report is computed in (RPT-03, BR-11): org = the tenant; team = the manager's direct and indirect reports (attestations assigned to
/// them, documents owned by them); own = documents I own; self = my own attestations; cases = violation counts only.
/// </summary>
internal sealed record ReportScope(string Kind, Guid UserId, Guid[] Team, string Language, string? UnitCode = null)
{
    public bool IsOrg => Kind == ReportScopes.Org;
}

/// <summary>Who may do what in reporting (SDC-23: permissions and scopes, never role names).</summary>
internal sealed class RptAccess(ICurrentUser me, IPermissionService permissions, Microsoft.AspNetCore.Http.IHttpContextAccessor? http = null)
{
    public Guid Me => Guid.TryParse(me.UserId, out var id) ? id : throw new EpmsProblemException(401, "unauthenticated");
    /// <summary>
    /// The language of report labels (department, person and framework names): the UI language of the request when it sends one
    /// (FS-M17-10: switching the UI to Arabic must not leave data-driven names in English), else the saved preference (jobs, e-mail).
    /// </summary>
    public string Language => http?.HttpContext is { } c && !string.IsNullOrEmpty(c.Request.Headers.AcceptLanguage.ToString())
        ? RequestLanguage.Of(c) : me.PreferredLanguage == "ar" ? "ar" : "en";

    /// <summary>The reporting scopes the user holds, broadest first.</summary>
    public IReadOnlyList<string> Scopes
    {
        get
        {
            var list = new List<string>();
            if (permissions.HasAnyScope(RptPermissions.View, Scope.All)) list.Add(ReportScopes.Org);
            if (permissions.HasAnyScope(RptPermissions.View, Scope.Team)) list.Add(ReportScopes.Team);
            if (permissions.HasAnyScope(RptPermissions.View, Scope.OwnDocs)) list.Add(ReportScopes.Own);
            if (permissions.HasAnyScope(RptPermissions.View, Scope.Own)) list.Add(ReportScopes.Self);
            if (permissions.HasAnyScope(RptPermissions.View, Scope.Cases)) list.Add(ReportScopes.Cases);
            return list;
        }
    }

    public static readonly string[] DashboardScopes = [ReportScopes.Org, ReportScopes.Team, ReportScopes.Own];
    public static readonly string[] DatasetScopes = [ReportScopes.Org, ReportScopes.Team, ReportScopes.Own, ReportScopes.Self];

    public bool CanDashboard => Scopes.Any(DashboardScopes.Contains);
    /// <summary>Analytics and the saved-report list: tenant-wide reporting (Policy Admin, Compliance, Auditor templates).</summary>
    public bool CanAnalytics => permissions.HasAnyScope(RptPermissions.View, Scope.All);
    public bool CanBuild => permissions.Has(RptPermissions.Build);
    public bool CanSchedule => permissions.Has(RptPermissions.Schedule);
    public bool CanRemind => permissions.HasAnyScope(RptPermissions.ReviewRemind, Scope.All) || permissions.HasAnyScope(RptPermissions.AttManageCampaigns, Scope.All);
    public bool CanConfigureWeights => permissions.Has(RptPermissions.ConfigDocuments);
    public bool SeesExceptions => permissions.HasAnyScope(RptPermissions.ExceptionsView, Scope.All);
    public bool SeesFrameworks => permissions.Has(RptPermissions.FrameworksView);

    public void RequireAnalytics() { if (!CanAnalytics) throw new ForbiddenException(); }
    public void RequireDashboard() { if (!CanDashboard) throw new ForbiddenException(); }
}

/// <summary>Resolves the requested scope against the user's grants; the default is the broadest one held. 403 scope_not_allowed otherwise.</summary>
internal sealed class ScopeResolver(RptAccess access, IUserDirectory users)
{
    public async Task<ReportScope> ResolveAsync(string? requested, IReadOnlyCollection<string> allowedKinds, CancellationToken ct)
    {
        var held = access.Scopes.Where(allowedKinds.Contains).ToList();
        if (held.Count == 0) throw new ForbiddenException();
        var kind = string.IsNullOrWhiteSpace(requested) ? held[0] : requested;
        if (!held.Contains(kind)) throw new ForbiddenException("scope_not_allowed");
        var me = access.Me;
        Guid[] team = [];
        string? unit = null;
        if (kind == ReportScopes.Team)
        {
            team = [.. await users.ReportsOfAsync(me, ct)];
            unit = (await users.GetAsync(me, ct))?.OrgUnitCode;
        }
        return new ReportScope(kind, me, team, access.Language, unit);
    }
}

/// <summary>Raw SQL over the rpt schema on the scope's connection (RLS binds the tenant). Only rpt tables are named here (SDC-02).</summary>
internal sealed class RptSql(DbSession session)
{
    public async Task<List<T>> ListAsync<T>(string sql, Func<NpgsqlDataReader, T> map, CancellationToken ct, params (string Name, object? Value)[] ps)
    {
        var conn = await session.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand(sql, conn, session.Transaction);
        foreach (var (n, v) in ps)
        {
            // timestamptz takes UTC only; a null needs its type from the SQL cast.
            var value = v is DateTimeOffset dto ? dto.ToUniversalTime() : v;
            cmd.Parameters.AddWithValue(n, value ?? DBNull.Value);
        }
        await using var r = await cmd.ExecuteReaderAsync(ct);
        var list = new List<T>();
        while (await r.ReadAsync(ct)) list.Add(map(r));
        return list;
    }

    public async Task<T> OneAsync<T>(string sql, Func<NpgsqlDataReader, T> map, CancellationToken ct, params (string Name, object? Value)[] ps) =>
        (await ListAsync(sql, map, ct, ps)).First();

    public static (string, object?)[] Params(ReportScope s, ReportPeriod p, DateTimeOffset now) =>
        [("me", s.UserId), ("team", s.Team), ("from", p.From), ("to", p.To), ("now", now)];

    // Scope predicates (aliases: d = fact_document, a = fact_attestation, w = fact_workflow_step / instance, f = activity_feed).
    public static string Doc(ReportScope s, string d = "d") => s.Kind switch
    {
        ReportScopes.Org => "true",
        ReportScopes.Team => $"{d}.owner_id = ANY(@team)",
        ReportScopes.Own => $"{d}.owner_id = @me",
        _ => "false",
    };

    public static string Att(ReportScope s, string a = "a") => s.Kind switch
    {
        ReportScopes.Org => "true",
        ReportScopes.Team => $"{a}.user_id = ANY(@team)",
        ReportScopes.Own => $"EXISTS (SELECT 1 FROM rpt.fact_document od WHERE od.document_id = {a}.document_id AND od.owner_id = @me)",
        ReportScopes.Self => $"{a}.user_id = @me",
        _ => "false",
    };

    public static string Step(ReportScope s, string w = "w") => s.Kind switch
    {
        ReportScopes.Org => "true",
        ReportScopes.Team => $"{w}.assignee_id = ANY(@team)",
        ReportScopes.Own => $"{w}.owner_id = @me",
        _ => "false",
    };

    public static string Instance(ReportScope s, string w = "w") => s.Kind switch
    {
        ReportScopes.Org => "true",
        ReportScopes.Team => $"{w}.owner_id = ANY(@team)",
        ReportScopes.Own => $"{w}.owner_id = @me",
        _ => "false",
    };

    public static string Feed(ReportScope s, string f = "f") => s.Kind switch
    {
        ReportScopes.Org => "true",
        ReportScopes.Team => $"({f}.actor_id = ANY(@team) OR {f}.scope_owner_id = ANY(@team))",
        ReportScopes.Own => $"{f}.scope_owner_id = @me",
        _ => "false",
    };

    /// <summary>Open (not completed, declined or cancelled) attestation statuses.</summary>
    public const string Open = "('assigned', 'in_progress', 'overdue')";
    /// <summary>Current assignments: open or completed (declined and cancelled are out of the rate).</summary>
    public const string Current = "('assigned', 'in_progress', 'overdue', 'completed')";

    public static decimal Dec(NpgsqlDataReader r, int i) => r.IsDBNull(i) ? 0 : Convert.ToDecimal(r.GetValue(i), System.Globalization.CultureInfo.InvariantCulture);
    public static int Int(NpgsqlDataReader r, int i) => r.IsDBNull(i) ? 0 : Convert.ToInt32(r.GetValue(i), System.Globalization.CultureInfo.InvariantCulture);
    public static string? Str(NpgsqlDataReader r, int i) => r.IsDBNull(i) ? null : r.GetString(i);
    public static Guid? Id(NpgsqlDataReader r, int i) => r.IsDBNull(i) ? null : r.GetGuid(i);
}

/// <summary>Names for codes and people in the caller's language (org units, users), cached per request.</summary>
internal sealed class Names(IOrgDirectory org, IUserDirectory users)
{
    private Dictionary<string, OrgUnitInfo>? _units;
    private readonly Dictionary<Guid, UserSummary?> _people = [];

    public async Task<string> UnitAsync(string? code, string lang, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(code)) return "—";
        _units ??= (await org.UnitsAsync(ct)).GroupBy(u => u.Code).ToDictionary(g => g.Key, g => g.First());
        return _units.TryGetValue(code, out var u) ? (lang == "ar" ? u.NameAr : u.NameEn) : code;
    }

    public async Task PreloadAsync(IEnumerable<Guid> ids, CancellationToken ct)
    {
        var missing = ids.Where(i => !_people.ContainsKey(i)).Distinct().ToList();
        if (missing.Count == 0) return;
        var found = (await users.GetManyAsync(missing, ct)).ToDictionary(u => u.Id);
        foreach (var id in missing) _people[id] = found.GetValueOrDefault(id);
    }

    public async Task<PersonRef?> PersonAsync(Guid? id, string lang, CancellationToken ct)
    {
        if (id is not { } g) return null;
        await PreloadAsync([g], ct);
        return _people[g] is { } u ? new PersonRef(u.Id, u.DisplayName(lang), u.Initials, u.AvatarColor) : null;
    }
}

public sealed record PersonRef(Guid Id, string Name, string Initials, string Color);

/// <summary>Tenant weights with the default 40/25/25/10 when unset.</summary>
internal sealed class WeightsReader(RptDbContext db)
{
    public async Task<IndexWeights> GetAsync(CancellationToken ct) =>
        await db.Weights.AsNoTracking().FirstOrDefaultAsync(ct) is { } w ? new IndexWeights(w.Attestation, w.Reviews, w.Coverage, w.Sla) : IndexWeights.Default;
}

/// <summary>Period parsing in the tenant's time zone (SDC-08).</summary>
internal sealed class Periods(ICalendar calendar, IClock clock)
{
    public DateTimeOffset Now => clock.UtcNow;
    public TimeZoneInfo Zone => calendar.TimeZone;

    public ReportPeriod Resolve(string? period, DateOnly? from, DateOnly? to)
    {
        if (period is not null && !ReportPeriod.Keys.Contains(period)) throw new EpmsProblemException(400, "period_invalid");
        if (period == "custom" && (from is null || to is null || to < from)) throw new EpmsProblemException(400, "period_invalid");
        return ReportPeriod.Resolve(period, from, to, calendar.TimeZone, clock.UtcNow);
    }

    public IReadOnlyList<DateOnly> Months(int count = 12) => ReportPeriod.LastMonths(clock.UtcNow, calendar.TimeZone, count);

    public DateTimeOffset StartOf(DateOnly month)
    {
        var wall = month.ToDateTime(TimeOnly.MinValue);
        return new DateTimeOffset(wall, calendar.TimeZone.GetUtcOffset(wall));
    }
}

/// <summary>The AI flag hides AI KPIs and charts everywhere (M17-US-04).</summary>
internal sealed class AiSwitch(IFeatureFlags flags)
{
    public Task<bool> OnAsync(CancellationToken ct) => flags.IsEnabledAsync(KernelFlags.AiAssistant, ct);
}

internal sealed class TenantName(ITenantContext tenant)
{
    public string For(string lang) => tenant.Tenant is { } t ? (lang == "ar" ? t.NameAr : t.NameEn) : "";
}

/// <summary>
/// Per-document visibility for everything rpt shows by name (SDC-05, SDC-13, BR-11): Confidential and Restricted documents are shown by code
/// and title only to people IDocumentVisibility lets see them; others get a redacted label. Counts are unaffected. Results are cached per request.
/// </summary>
internal sealed class DocGuard(IDocumentVisibility visibility)
{
    private readonly Dictionary<(Guid, Guid), bool> _seen = [];

    public async Task<bool> CanSeeAsync(Guid userId, Guid? documentId, string? classification, CancellationToken ct)
    {
        if (classification is not null && !Classifications.ReadAudited(classification)) return true;
        if (documentId is not { } id) return false; // fail closed: an audited item we can't tie to a document is never shown
        if (_seen.TryGetValue((userId, id), out var ok)) return ok;
        return _seen[(userId, id)] = await visibility.CanSeeAsync(userId, id, ct);
    }

    public static string Redacted(string lang) => lang == "ar" ? "وثيقة مقيّدة" : "Restricted document";
}
