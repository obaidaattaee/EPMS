using System.Globalization;
using Epms.Kernel.Api;
using Epms.Kernel.Audit;
using Epms.Kernel.Data;
using Epms.Kernel.Events;
using Epms.Kernel.Notifications;
using Epms.Kernel.Security;
using Epms.Kernel.Time;
using Epms.Modules.Aud.Contracts;
using Epms.Modules.Aud.Domain;
using Epms.Modules.Aud.Infrastructure;
using Epms.Modules.Cmp.Contracts;
using Epms.Modules.Iam.Contracts;
using Epms.Modules.Lib.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Aud.Application;

public sealed record ElevatedRequestBody(Guid? GranteeId, string? Classification, IReadOnlyList<string>? OrgUnits, IReadOnlyList<Guid>? DocumentIds,
    IReadOnlyList<Guid>? Frameworks, int Days, string? Reason);
public sealed record ElevatedDecisionBody(string? Note);
public sealed record PersonDto(Guid Id, string Name, string Initials, string Color, bool External);
public sealed record ElevatedDto(Guid Id, PersonDto? Grantee, PersonDto? RequestedBy, PersonDto? Approver, string Classification, IReadOnlyList<string> OrgUnits,
    IReadOnlyList<Guid> DocumentIds, IReadOnlyList<Guid> Frameworks, string Reason, string Status, int Days, DateTimeOffset? StartsAt, DateTimeOffset? EndsAt,
    DateTimeOffset RequestedAt, DateTimeOffset? DecidedAt, string? DecisionNote, bool CanApprove, bool CanRevoke);
public sealed record ElevatedListDto(IReadOnlyList<ElevatedDto> Items, int MaxDays, bool CanRequest, bool CanApprove);
public sealed record ActiveElevationDto(bool Active, DateTimeOffset? EndsAt, int Grants);

/// <summary>
/// Time-boxed elevated access (IAM-06): requested by holders of elevated.request (for themselves or an external auditor), approved by holders of
/// elevated.approve who are neither the requester nor the grantee (SDC-06, 403 sod_violation), live only inside its window, expired by a job
/// every 5 minutes and — because reads check the window — enforced at the exact end time.
/// </summary>
internal sealed class ElevatedService(AudDbContext db, AudAccess access, AudSettingsReader settings, IUserDirectory users, IDocumentCatalogue documents,
    IFrameworkQuery frameworks, IMappingQuery mappings, IUnitOfWork uow, IAuditWriter audit, IOutbox outbox, INotifier notifier, IClock clock, ActiveGrantReader active)
{
    public async Task<ActiveElevationDto> MineActiveAsync(CancellationToken ct)
    {
        var grants = await active.ActiveGrantsAsync(access.Me, ct);
        return new ActiveElevationDto(grants.Count > 0, grants.Count > 0 ? grants.Max(g => g.EndsAt) : null, grants.Count);
    }

    public async Task<ElevatedListDto> ListAsync(CancellationToken ct)
    {
        var me = access.Me;
        var all = access.CanRequestElevated || access.CanApproveElevated;
        var q = db.Grants.AsNoTracking();
        if (!all) q = q.Where(g => g.GranteeId == me);
        var rows = await q.OrderByDescending(g => g.RequestedAt).Take(500).ToListAsync(ct);
        var people = await PeopleAsync(rows.SelectMany(r => new[] { r.GranteeId, r.RequestedBy, r.ApproverId ?? Guid.Empty }), ct);
        var max = (await settings.GetAsync(ct)).ElevatedMaxDays;
        return new ElevatedListDto(rows.Select(r => Dto(r, people)).ToList(), max, access.CanRequestElevated, access.CanApproveElevated);
    }

    public async Task<ElevatedDto> RequestAsync(ElevatedRequestBody b, CancellationToken ct)
    {
        if (!access.CanRequestElevated) throw new ForbiddenException();
        var errors = new Dictionary<string, string[]>();
        var max = (await settings.GetAsync(ct)).ElevatedMaxDays;
        if (!ElevatedWindow.DurationValid(b.Days, max)) throw new EpmsProblemException(400, "duration_too_long", new Dictionary<string, string[]> { ["days"] = [$"max:{max}"] });
        var reason = b.Reason?.Trim() ?? "";
        if (reason.Length is 0 or > 1000) errors["reason"] = ["required"];
        var ceiling = b.Classification ?? Classifications.Restricted;
        if (!Classifications.All.Contains(ceiling)) errors["classification"] = ["invalid"];
        var units = (b.OrgUnits ?? []).Select(u => u.Trim()).Where(u => u.Length is > 0 and <= 64).Distinct().ToArray();
        var docs = (b.DocumentIds ?? []).Distinct().ToArray();
        var fws = (b.Frameworks ?? []).Distinct().ToArray();
        if (units.Length + docs.Length + fws.Length == 0) errors["scope"] = ["required"];
        if (units.Length > 50 || docs.Length > 500 || fws.Length > 20) errors["scope"] = ["too_many"];
        foreach (var d in docs) if (!await documents.ExistsAsync(d, ct)) { errors["documentIds"] = ["not_found"]; break; }
        foreach (var f in fws) if (await frameworks.GetAsync(f, ct) is null) { errors["frameworks"] = ["not_found"]; break; }
        var grantee = b.GranteeId ?? access.Me;
        var granteeUser = await users.GetAsync(grantee, ct);
        if (granteeUser is null || granteeUser.Status != "active") errors["granteeId"] = ["not_found"];
        if (errors.Count > 0) throw new ValidationFailedException(errors);

        var row = new ElevatedAccess
        {
            Id = Guid.CreateVersion7(), GranteeId = grantee, ClassificationCeiling = ceiling, OrgUnits = units, DocumentIds = docs, Frameworks = fws, Reason = reason,
            RequestedBy = access.Me, Status = ElevatedStatus.Pending, DurationDays = b.Days, RequestedAt = clock.UtcNow,
        };
        var approvers = (await users.ListByPermissionAsync(AudPermissions.ElevatedApprove, ct)).Select(u => u.Id).Where(id => id != row.RequestedBy && id != grantee).ToList();
        await uow.ExecuteAsync(async c =>
        {
            db.Grants.Add(row);
            audit.Record("elevated.requested", "elevated_access", row.Id.ToString(), after: new { grantee, ceiling, units, documents = docs.Length, frameworks = fws.Length, days = b.Days });
            outbox.Publish(new ElevatedAccessRequested(row.Id, grantee, row.RequestedBy));
            if (approvers.Count > 0)
                await notifier.RaiseAsync(new NotificationRequest("elevated.requested", approvers, new NotificationObject("elevated_access", row.Id.ToString()),
                    new Dictionary<string, string>
                    {
                        ["grantee.name"] = granteeUser!.NameEn, ["requester.name"] = access.Name ?? "", ["days"] = b.Days.ToString(CultureInfo.InvariantCulture),
                    }, $"aud-elevated-req:{row.Id}"), c);
        }, ct);
        return Dto(row, await PeopleAsync([row.GranteeId, row.RequestedBy], ct));
    }

    public async Task<ElevatedDto> ApproveAsync(Guid id, ElevatedDecisionBody? b, CancellationToken ct)
    {
        if (!access.CanApproveElevated) throw new ForbiddenException();
        var me = access.Me;
        var row = await uow.ExecuteAsync(async c =>
        {
            var g = await db.Grants.FirstOrDefaultAsync(x => x.Id == id, c) ?? throw new NotFoundException("grant_not_found");
            if (g.RequestedBy == me || g.GranteeId == me) throw new ForbiddenException("sod_violation");
            if (g.Status != ElevatedStatus.Pending) throw new ConflictException("grant_not_pending");
            // Frameworks resolve to the documents mapped to their controls now (the grant then names documents, not a moving target).
            var docs = g.DocumentIds.ToHashSet();
            foreach (var fw in g.Frameworks)
                foreach (var control in await frameworks.ControlsAsync(fw, c))
                    foreach (var m in await mappings.ForControlAsync(control.Id, c)) docs.Add(m.DocumentId);
            var (start, end) = ElevatedWindow.Open(clock.UtcNow, g.DurationDays);
            (g.Status, g.ApproverId, g.StartsAt, g.EndsAt, g.DecidedAt, g.DecisionNote, g.DocumentIds) =
                (ElevatedStatus.Active, me, start, end, clock.UtcNow, Note(b?.Note), [.. docs]);
            audit.Record("elevated.approved", "elevated_access", g.Id.ToString(), after: new { grantee = g.GranteeId, endsAt = end, documents = g.DocumentIds.Length });
            outbox.Publish(new ElevatedAccessGranted(g.Id, g.GranteeId, end));
            await notifier.RaiseAsync(new NotificationRequest("elevated.granted", [g.GranteeId], new NotificationObject("elevated_access", g.Id.ToString()),
                new Dictionary<string, string> { ["ends_on"] = end.UtcDateTime.ToString("yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture) }, $"aud-elevated-ok:{g.Id}"), c);
            return g;
        }, ct);
        return Dto(row, await PeopleAsync([row.GranteeId, row.RequestedBy, me], ct));
    }

    public async Task<ElevatedDto> RejectAsync(Guid id, ElevatedDecisionBody? b, CancellationToken ct)
    {
        if (!access.CanApproveElevated) throw new ForbiddenException();
        var me = access.Me;
        var row = await uow.ExecuteAsync(async c =>
        {
            var g = await db.Grants.FirstOrDefaultAsync(x => x.Id == id, c) ?? throw new NotFoundException("grant_not_found");
            if (g.RequestedBy == me || g.GranteeId == me) throw new ForbiddenException("sod_violation");
            if (g.Status != ElevatedStatus.Pending) throw new ConflictException("grant_not_pending");
            (g.Status, g.ApproverId, g.DecidedAt, g.DecisionNote) = (ElevatedStatus.Rejected, me, clock.UtcNow, Note(b?.Note));
            audit.Record("elevated.rejected", "elevated_access", g.Id.ToString(), after: new { grantee = g.GranteeId, note = g.DecisionNote });
            return g;
        }, ct);
        return Dto(row, await PeopleAsync([row.GranteeId, row.RequestedBy, me], ct));
    }

    /// <summary>Ends an active grant now (approvers), or withdraws a pending one (its requester).</summary>
    public async Task<ElevatedDto> RevokeAsync(Guid id, CancellationToken ct)
    {
        var me = access.Me;
        var row = await uow.ExecuteAsync(async c =>
        {
            var g = await db.Grants.FirstOrDefaultAsync(x => x.Id == id, c) ?? throw new NotFoundException("grant_not_found");
            var allowed = (g.Status == ElevatedStatus.Active && access.CanApproveElevated) || (g.Status == ElevatedStatus.Pending && g.RequestedBy == me);
            if (!allowed) throw g.Status is ElevatedStatus.Active or ElevatedStatus.Pending ? new ForbiddenException() : new ConflictException("grant_not_active");
            var wasActive = g.Status == ElevatedStatus.Active;
            (g.Status, g.DecidedAt) = (ElevatedStatus.Revoked, clock.UtcNow);
            if (wasActive && g.EndsAt > clock.UtcNow) g.EndsAt = clock.UtcNow;
            audit.Record("elevated.revoked", "elevated_access", g.Id.ToString(), after: new { grantee = g.GranteeId, wasActive });
            return g;
        }, ct);
        return Dto(row, await PeopleAsync([row.GranteeId, row.RequestedBy, row.ApproverId ?? Guid.Empty], ct));
    }

    /// <summary>The 5-minute job: active grants past their end become expired (the audit log records it; no event, docs/14).</summary>
    public async Task<int> ExpireAsync(CancellationToken ct)
    {
        var now = clock.UtcNow;
        return await uow.ExecuteAsync(async c =>
        {
            var due = await db.Grants.Where(g => g.Status == ElevatedStatus.Active && g.EndsAt <= now).ToListAsync(c);
            foreach (var g in due)
            {
                g.Status = ElevatedStatus.Expired;
                audit.Record("elevated.expired", "elevated_access", g.Id.ToString(), after: new { grantee = g.GranteeId, endsAt = g.EndsAt });
            }
            return due.Count;
        }, ct);
    }

    private static string? Note(string? n) => string.IsNullOrWhiteSpace(n) ? null : n.Trim()[..Math.Min(n.Trim().Length, 1000)];

    private async Task<IReadOnlyDictionary<Guid, UserSummary>> PeopleAsync(IEnumerable<Guid> ids, CancellationToken ct)
    {
        var list = ids.Where(i => i != Guid.Empty).Distinct().ToList();
        return list.Count == 0 ? new Dictionary<Guid, UserSummary>() : (await users.GetManyAsync(list, ct)).ToDictionary(u => u.Id);
    }

    private ElevatedDto Dto(ElevatedAccess r, IReadOnlyDictionary<Guid, UserSummary> people)
    {
        var now = clock.UtcNow;
        PersonDto? P(Guid? id) => id is { } g && people.TryGetValue(g, out var u) ? new PersonDto(u.Id, u.DisplayName(access.Language), u.Initials, u.AvatarColor, u.IsExternal) : null;
        var status = ElevatedWindow.Expired(r, now) ? ElevatedStatus.Expired : r.Status;
        var me = access.Me;
        return new ElevatedDto(r.Id, P(r.GranteeId), P(r.RequestedBy), P(r.ApproverId), r.ClassificationCeiling, r.OrgUnits, r.DocumentIds, r.Frameworks, r.Reason, status,
            r.DurationDays, r.StartsAt, r.EndsAt, r.RequestedAt, r.DecidedAt, r.DecisionNote,
            status == ElevatedStatus.Pending && access.CanApproveElevated && r.RequestedBy != me && r.GranteeId != me,
            (status == ElevatedStatus.Active && access.CanApproveElevated) || (status == ElevatedStatus.Pending && r.RequestedBy == me));
    }
}

/// <summary>
/// docs/14 IElevatedAccessService for document visibility (M03): the caller's live grants. Deliberately small (database and clock only) so
/// the visibility rule can use it without depending back on the document modules.
/// </summary>
internal sealed class ActiveGrantReader(AudDbContext db, IClock clock) : IElevatedAccessService
{
    public async Task<IReadOnlyList<ElevatedGrant>> ActiveGrantsAsync(Guid userId, CancellationToken ct)
    {
        var now = clock.UtcNow;
        var rows = await db.Grants.AsNoTracking()
            .Where(g => g.GranteeId == userId && g.Status == ElevatedStatus.Active && g.StartsAt <= now && g.EndsAt > now).ToListAsync(ct);
        return rows.Select(g => new ElevatedGrant(g.Id, g.ClassificationCeiling, g.OrgUnits, g.DocumentIds, g.EndsAt!.Value)).ToList();
    }
}

internal sealed class ExpireElevatedJob(ElevatedService grants) : ITenantJob
{
    public Task RunAsync(TenantJobContext context, CancellationToken ct) => grants.ExpireAsync(ct);
}
