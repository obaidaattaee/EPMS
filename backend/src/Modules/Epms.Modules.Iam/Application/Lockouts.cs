using Epms.Kernel.Api;
using Epms.Kernel.Audit;
using Epms.Kernel.Data;
using Epms.Kernel.Events;
using Epms.Kernel.Time;
using Epms.Modules.Iam.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Iam.Application;

/// <summary>A brute-force lockout reported by the identity provider (Keycloak event USER_DISABLED_BY_*_LOCKOUT).</summary>
public sealed record LockoutEvent(string Subject, DateTimeOffset At, string? Ip, bool Permanent);

/// <summary>Sign-in events EPMS can't see itself: failed passwords and lockouts happen on the Keycloak login page (IAM-02).</summary>
public interface IIdentityEvents
{
    Task<IReadOnlyList<LockoutEvent>> LockoutsSinceAsync(DateTimeOffset since, CancellationToken ct);
}

internal sealed class NoIdentityEvents : IIdentityEvents
{
    public Task<IReadOnlyList<LockoutEvent>> LockoutsSinceAsync(DateTimeOffset since, CancellationToken ct) => Task.FromResult<IReadOnlyList<LockoutEvent>>([]);
}

/// <summary>
/// Every 5 minutes per tenant (G-M01-3): Keycloak lockouts of this tenant's users become <c>auth.lockout</c> audit records. The realm is
/// shared, so each tenant keeps only its own users (by Keycloak subject). A cursor in the tenant cache, with a 10-minute overlap, and a
/// per-event marker keep it to one record per lockout even when runs overlap or the cache is lost.
/// </summary>
public sealed class LockoutSyncJob(IamDbContext db, IIdentityEvents events, ITenantCache cache, IAuditWriter audit, IUnitOfWork uow, IClock clock) : ITenantJob
{
    public const string CursorKey = "iam:lockout:cursor";
    public static readonly TimeSpan Overlap = TimeSpan.FromMinutes(10), FirstLookBack = TimeSpan.FromDays(1), MarkerTtl = TimeSpan.FromDays(2);

    public async Task RunAsync(TenantJobContext context, CancellationToken ct)
    {
        var now = clock.UtcNow;
        var cursor = long.TryParse(await cache.GetAsync(CursorKey, ct), out var ms) ? DateTimeOffset.FromUnixTimeMilliseconds(ms) : now - FirstLookBack;
        var found = await events.LockoutsSinceAsync(cursor - Overlap, ct);
        if (found.Count > 0)
        {
            var subjects = found.Select(e => e.Subject).Distinct().ToList();
            var users = await db.Users.AsNoTracking().Where(u => u.KeycloakSub != null && subjects.Contains(u.KeycloakSub))
                .Select(u => new { u.Id, u.KeycloakSub }).ToListAsync(ct);
            var bySub = users.ToDictionary(u => u.KeycloakSub!, u => u.Id);
            foreach (var e in found.OrderBy(e => e.At))
            {
                if (!bySub.TryGetValue(e.Subject, out var userId)) continue; // another tenant's user
                var marker = $"iam:lockout:{e.Subject}:{e.At.ToUnixTimeMilliseconds()}";
                if (await cache.GetAsync(marker, ct) is not null) continue;
                await uow.ExecuteAsync(_ =>
                {
                    audit.Record("auth.lockout", "iam.user", userId.ToString(), after: new { at = e.At, ip = e.Ip, permanent = e.Permanent, source = "keycloak" });
                    return Task.CompletedTask;
                }, ct);
                await cache.SetAsync(marker, "1", MarkerTtl, ct);
            }
        }
        await cache.SetAsync(CursorKey, now.ToUnixTimeMilliseconds().ToString(System.Globalization.CultureInfo.InvariantCulture), TimeSpan.FromDays(30), ct);
    }
}
