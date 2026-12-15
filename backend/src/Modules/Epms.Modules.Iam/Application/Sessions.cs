using System.Net;
using System.Text.Json;
using Epms.Kernel.Api;
using Epms.Kernel.Audit;
using Epms.Kernel.Data;
using Epms.Kernel.Events;
using Epms.Kernel.Notifications;
using Epms.Kernel.Security;
using Epms.Kernel.Tenancy;
using Epms.Kernel.Time;
using Epms.Modules.Iam.Contracts;
using Epms.Modules.Iam.Domain;
using Epms.Modules.Iam.Infrastructure;
using Microsoft.EntityFrameworkCore;
using StackExchange.Redis;

namespace Epms.Modules.Iam.Application;

/// <summary>
/// The live BFF session (Valkey, keyed by the opaque cookie value). It carries the tenant so the session can be read
/// before tenant resolution; the tenant middleware then checks it against the subdomain (TEN-03).
/// </summary>
public sealed record BffSession(Guid Id, Guid TenantId, string TenantSlug, Guid UserId, string AuthMethod, string? IdpAlias,
    DateTimeOffset CreatedAt, DateTimeOffset LastSeenAt, int IdleMinutes, string CsrfToken, string? IdToken = null, string? RefreshToken = null);

public sealed record SessionDto(Guid Id, string AuthMethod, string? DeviceLabel, string? UserAgent, string? Ip, string? City,
    DateTimeOffset CreatedAt, DateTimeOffset LastSeenAt, bool Current);

/// <summary>Starts, reads, touches and revokes sessions (IAM-07). The DB row is the audit and UI mirror.</summary>
public sealed class SessionService(IamDbContext db, IConnectionMultiplexer redis, IUnitOfWork uow, IAuditWriter audit, IOutbox outbox,
    IClock clock, ITenantContext tenant, ICurrentUser me, INotifier notifier)
{
    /// <summary>
    /// IAM-02 new-device notice: a sign-in from a device (browser + OS label, or the raw user agent when it has no label) the person never
    /// signed in from before. The very first sign-in is not a "new device".
    /// </summary>
    internal static bool IsNewDevice(IReadOnlyCollection<(string? Label, string? UserAgent)> earlier, string? label, string? userAgent) =>
        earlier.Count > 0 && !earlier.Any(e => label is not null ? e.Label == label : e.UserAgent == userAgent);

    internal static string Key(Guid id) => $"bff:sess:{id:N}";
    /// <summary>Why a session ended (kept a day so the device can say "signed out elsewhere").</summary>
    internal static string GoneKey(Guid id) => $"bff:gone:{id:N}";

    public static async Task<BffSession?> ReadAsync(IConnectionMultiplexer redis, Guid id)
    {
        var v = await redis.GetDatabase().StringGetAsync(Key(id));
        return v.IsNullOrEmpty ? null : JsonSerializer.Deserialize<BffSession>(v.ToString());
    }

    /// <summary>Starts a session, evicting the oldest ones over the tenant's limit. Returns the session and the evicted ids.</summary>
    public async Task<(BffSession Session, IReadOnlyList<Guid> Evicted)> StartAsync(Guid userId, string authMethod, string? idpAlias,
        IPAddress? ip, string? userAgent, string? idToken, CancellationToken ct, string? refreshToken = null)
    {
        var policy = await db.SecurityPolicies.AsNoTracking().FirstOrDefaultAsync(ct) ?? new SecurityPolicy();
        var now = clock.UtcNow;
        var s = new BffSession(Guid.CreateVersion7(), tenant.TenantId, tenant.Tenant!.Slug, userId, authMethod, idpAlias, now, now,
            policy.SessionTimeoutMin, Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16)), idToken, refreshToken);
        IReadOnlyList<Guid> evicted = [];
        await uow.ExecuteAsync(async c =>
        {
            var label = DeviceLabel(userAgent);
            var ua = Truncate(userAgent, 400);
            var earlier = (await db.Sessions.AsNoTracking().Where(x => x.UserId == userId).OrderByDescending(x => x.CreatedAt).Take(200)
                .Select(x => new { x.DeviceLabel, x.UserAgent }).ToListAsync(c)).Select(x => (x.DeviceLabel, x.UserAgent)).ToList();
            if (IsNewDevice(earlier, label, ua))
            {
                audit.Record("auth.new_device", "iam.session", s.Id.ToString(), after: new { userId, device = label, ip = ip?.ToString() });
                await notifier.RaiseAsync(new NotificationRequest("auth.new_device", [userId], Placeholders: new Dictionary<string, string>
                {
                    ["device"] = label ?? Truncate(userAgent, 120) ?? "?", ["ip"] = ip?.ToString() ?? "?",
                    ["signed_in_at"] = now.ToString("yyyy-MM-dd HH:mm 'UTC'", System.Globalization.CultureInfo.InvariantCulture),
                }, DedupKey: $"new-device:{s.Id}"), c);
            }
            db.Sessions.Add(new UserSession
            {
                Id = s.Id, UserId = userId, AuthMethod = authMethod, IdpAlias = idpAlias, CreatedAt = now, LastSeenAt = now, Ip = ip,
                UserAgent = Truncate(userAgent, 400), DeviceLabel = DeviceLabel(userAgent),
            });
            var active = await db.Sessions.Where(x => x.UserId == userId && x.RevokedAt == null).Select(x => new { x.Id, x.CreatedAt }).ToListAsync(c);
            evicted = SessionLimit.ToEvict(active.Select(a => (a.Id, a.CreatedAt)).Append((s.Id, now)), policy.MaxConcurrentSessions);
            foreach (var row in await db.Sessions.Where(x => evicted.Contains(x.Id)).ToListAsync(c))
            {
                (row.RevokedAt, row.RevokedBy, row.RevokeReason) = (now, "system", "signed_in_elsewhere");
                outbox.Publish(new SessionRevoked(userId, row.Id, "signed_in_elsewhere"));
            }
            var user = await db.Users.FirstAsync(u => u.Id == userId, c);
            user.Seen(now);
            audit.Record("auth.login", "iam.session", s.Id.ToString(), after: new { userId, authMethod, idpAlias, ip = ip?.ToString(), userAgent = Truncate(userAgent, 200) });
            outbox.Publish(new SessionStarted(userId, s.Id, authMethod));
        }, ct);
        var dbr = redis.GetDatabase();
        await dbr.StringSetAsync(Key(s.Id), JsonSerializer.Serialize(s), TimeSpan.FromMinutes(s.IdleMinutes));
        foreach (var e in evicted)
        {
            await dbr.KeyDeleteAsync(Key(e));
            await dbr.StringSetAsync(GoneKey(e), "signed_in_elsewhere", TimeSpan.FromDays(1));
        }
        return (s, evicted);
    }

    /// <summary>Sliding idle timeout: each request extends the session (at most once a minute in the mirror).</summary>
    public static async Task TouchAsync(IConnectionMultiplexer redis, BffSession s, DateTimeOffset now)
    {
        if (now - s.LastSeenAt < TimeSpan.FromSeconds(30)) return;
        await redis.GetDatabase().StringSetAsync(Key(s.Id), JsonSerializer.Serialize(s with { LastSeenAt = now }), TimeSpan.FromMinutes(s.IdleMinutes));
    }

    public async Task<IReadOnlyList<SessionDto>> ListMineAsync(CancellationToken ct)
    {
        var uid = Guid.Parse(me.UserId!);
        var rows = await db.Sessions.AsNoTracking().Where(s => s.UserId == uid && s.RevokedAt == null).OrderByDescending(s => s.CreatedAt).ToListAsync(ct);
        var live = new List<SessionDto>();
        foreach (var r in rows)
        {
            if (await ReadAsync(redis, r.Id) is not { } bs) continue; // expired: idle timeout
            live.Add(new SessionDto(r.Id, r.AuthMethod, r.DeviceLabel, r.UserAgent, r.Ip?.ToString(), r.City, r.CreatedAt, bs.LastSeenAt,
                me.SessionId == r.Id.ToString()));
        }
        return live;
    }

    public async Task RevokeMineAsync(Guid sessionId, CancellationToken ct)
    {
        var uid = Guid.Parse(me.UserId!);
        if (!await db.Sessions.AnyAsync(s => s.Id == sessionId && s.UserId == uid, ct)) throw new NotFoundException();
        await RevokeAsync([sessionId], "user", ct);
    }

    public async Task RevokeAllForUserAsync(Guid userId, string reason, CancellationToken ct)
    {
        var ids = await db.Sessions.Where(s => s.UserId == userId && s.RevokedAt == null).Select(s => s.Id).ToListAsync(ct);
        if (ids.Count > 0) await RevokeAsync(ids, reason, ct);
    }

    public async Task RevokeAsync(IReadOnlyCollection<Guid> ids, string reason, CancellationToken ct)
    {
        var now = clock.UtcNow;
        await uow.ExecuteAsync(async c =>
        {
            foreach (var row in await db.Sessions.Where(s => ids.Contains(s.Id) && s.RevokedAt == null).ToListAsync(c))
            {
                (row.RevokedAt, row.RevokedBy, row.RevokeReason) = (now, me.UserId ?? "system", reason);
                audit.Record("auth.session_revoked", "iam.session", row.Id.ToString(), after: new { row.UserId, reason });
                outbox.Publish(new SessionRevoked(row.UserId, row.Id, reason));
            }
        }, ct);
        var dbr = redis.GetDatabase();
        foreach (var id in ids)
        {
            await dbr.KeyDeleteAsync(Key(id));
            await dbr.StringSetAsync(GoneKey(id), reason, TimeSpan.FromDays(1));
        }
    }

    public async Task EndAsync(Guid sessionId, CancellationToken ct)
    {
        // The Valkey key is what authenticates the cookie: drop it first, so a failure recording the sign-out below
        // still leaves the browser signed out.
        await redis.GetDatabase().KeyDeleteAsync(Key(sessionId));
        var now = clock.UtcNow;
        await uow.ExecuteAsync(async c =>
        {
            var row = await db.Sessions.FirstOrDefaultAsync(s => s.Id == sessionId, c);
            if (row is null || row.RevokedAt is not null) return;
            (row.RevokedAt, row.RevokedBy, row.RevokeReason) = (now, row.UserId.ToString(), "logout");
            audit.Record("auth.logout", "iam.session", row.Id.ToString(), after: new { row.UserId });
        }, ct);
    }

    private static string? Truncate(string? s, int max) => s is null ? null : s.Length <= max ? s : s[..max];

    internal static string? DeviceLabel(string? ua)
    {
        if (string.IsNullOrWhiteSpace(ua)) return null;
        var browser = ua.Contains("Edg/") ? "Edge" : ua.Contains("Firefox/") ? "Firefox" : ua.Contains("Chrome/") ? "Chrome" : ua.Contains("Safari/") ? "Safari" : "Browser";
        var os = ua.Contains("Windows") ? "Windows" : ua.Contains("iPhone") || ua.Contains("iPad") ? "iOS" : ua.Contains("Android") ? "Android"
            : ua.Contains("Mac OS") ? "macOS" : ua.Contains("Linux") ? "Linux" : "Unknown";
        return $"{browser} · {os}";
    }
}
