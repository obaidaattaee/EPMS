using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Epms.Kernel;
using Epms.Kernel.Api;
using Epms.Kernel.Audit;
using Epms.Kernel.Events;
using Epms.Kernel.Security;
using Epms.Kernel.Tenancy;
using Epms.Kernel.Time;
using Epms.Modules.Vio.Contracts;
using Epms.Modules.Vio.Domain;
using Epms.Modules.Vio.Infrastructure;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StackExchange.Redis;

namespace Epms.Modules.Vio.Application;

public sealed record KeyBody(string? Key);
public sealed record ReporterMessageDto(Guid Id, string Side, string Body, DateTimeOffset At);
public sealed record ReporterEvidenceDto(Guid Id, string Name, DateTimeOffset At);
/// <summary>What the reporter sees: no names, no notes, no history reasons, no outcome unless the tenant opts in.</summary>
public sealed record ReporterCase(string KeyHint, string CategoryEn, string CategoryAr, string? DocumentCode, string Status, IReadOnlyList<string> Steps,
    DateTimeOffset OpenedAt, IReadOnlyList<ReporterMessageDto> Messages, IReadOnlyList<ReporterEvidenceDto> Evidence);
public sealed record SpeakUpInfo(string TenantEn, string TenantAr, bool AnonymousEnabled);

/// <summary>
/// The reporter's follow-up session (VIO-02): a signed, case-scoped cookie that expires after 30 minutes idle. It is not a user session —
/// it only binds <c>app.vio_case</c>. Mutations need the double-submit CSRF token that the session carries.
/// </summary>
internal sealed class SpeakUpSession(IOptions<KernelOptions> options, IClock clock)
{
    public const string Cookie = "epms_speakup", CsrfCookie = "epms_speakup_csrf", CsrfHeader = "X-SpeakUp-CSRF";
    public static readonly TimeSpan Idle = TimeSpan.FromMinutes(30);
    private const string ApiPath = "/api/v1/public/speak-up";

    private byte[] Secret => HMACSHA256.HashData(options.Value.Crypto.UrlSigningKey is { Length: > 0 } k ? Convert.FromBase64String(k) : "epms-dev-speakup"u8.ToArray(),
        "epms.vio.speakup-session"u8);

    private sealed record Payload(Guid T, Guid C, string X, long E);

    public void Issue(HttpContext ctx, Guid tenantId, Guid caseId, string? csrf = null)
    {
        csrf ??= Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        var body = Base64Url(JsonSerializer.SerializeToUtf8Bytes(new Payload(tenantId, caseId, csrf, clock.UtcNow.Add(Idle).ToUnixTimeSeconds())));
        var token = $"{body}.{Base64Url(HMACSHA256.HashData(Secret, Encoding.ASCII.GetBytes(body)))}";
        var secure = ctx.Request.IsHttps;
        ctx.Response.Cookies.Append(Cookie, token, new CookieOptions { HttpOnly = true, Secure = secure, SameSite = SameSiteMode.Strict, Path = ApiPath, MaxAge = Idle });
        ctx.Response.Cookies.Append(CsrfCookie, csrf, new CookieOptions { HttpOnly = false, Secure = secure, SameSite = SameSiteMode.Strict, Path = "/", MaxAge = Idle });
    }

    public void End(HttpContext ctx)
    {
        ctx.Response.Cookies.Delete(Cookie, new CookieOptions { Path = ApiPath });
        ctx.Response.Cookies.Delete(CsrfCookie, new CookieOptions { Path = "/" });
    }

    /// <summary>The bound case, renewing the idle timer; 401 <c>speakup_session_expired</c> otherwise. Mutations also check the CSRF header.</summary>
    public Guid Require(HttpContext ctx, Guid tenantId, bool mutation)
    {
        var token = ctx.Request.Cookies[Cookie];
        var dot = token?.IndexOf('.') ?? -1;
        if (token is null || dot <= 0) throw new EpmsProblemException(401, "speakup_session_expired");
        var body = token[..dot];
        var sig = FromBase64Url(token[(dot + 1)..]);
        if (sig is null || !CryptographicOperations.FixedTimeEquals(sig, HMACSHA256.HashData(Secret, Encoding.ASCII.GetBytes(body))))
            throw new EpmsProblemException(401, "speakup_session_expired");
        var p = JsonSerializer.Deserialize<Payload>(FromBase64Url(body)!);
        if (p is null || p.T != tenantId || p.E < clock.UtcNow.ToUnixTimeSeconds()) throw new EpmsProblemException(401, "speakup_session_expired");
        if (mutation)
        {
            var sent = ctx.Request.Headers[CsrfHeader].ToString();
            if (sent.Length == 0 || !CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(sent), Encoding.ASCII.GetBytes(p.X)))
                throw new EpmsProblemException(403, "csrf_failed");
        }
        Issue(ctx, tenantId, p.C, p.X);
        return p.C;
    }

    private static string Base64Url(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static byte[]? FromBase64Url(string s)
    {
        try { return Convert.FromBase64String(s.Replace('-', '+').Replace('_', '/').PadRight(s.Length + (4 - s.Length % 4) % 4, '=')); }
        catch (FormatException) { return null; }
    }
}

/// <summary>
/// The public follow-up (VIO-02). Wrong and unknown keys get the same answer after the same work (an Argon2 check either way); 5 failures from one
/// client in 15 minutes give 429; 10 on one key lock it, doubling. Everything here runs anonymously (no actor, IP or user agent anywhere).
/// </summary>
internal sealed class FollowUpService(VioDbContext db, VioScope scope, CaseCipher cipher, SettingsReader settings, ITenantContext tenant, IClock clock,
    IAuditWriter audit, IOutbox outbox, VioNotifier notify, SpeakUpSession session, ReportService reports, PrivacyScope privacy,
    IConnectionMultiplexer redis, ILogger<FollowUpService> logger)
{
    private const string Object = "violation_case";
    private static readonly string DummyHash = KeyHashing.Hash("VC-DUMMY-KEY");

    public async Task<SpeakUpInfo> InfoAsync(CancellationToken ct)
    {
        var s = await scope.AsSystemAsync(c => settings.GetAsync(c), ct);
        return new SpeakUpInfo(tenant.Tenant?.NameEn ?? "", tenant.Tenant?.NameAr ?? "", s.AnonymousEnabled);
    }

    public async Task OpenAsync(HttpContext ctx, KeyBody body, CancellationToken ct)
    {
        privacy.MakeAnonymous();
        var counter = $"t:{tenant.TenantId}:vio:fail:{ctx.Items[PrivatePaths.FingerprintItem] as string ?? "-"}";
        if (await FailuresAsync(counter) >= Lockout.IpAttempts) throw new EpmsProblemException(429, "case_key_attempts");

        var key = CaseKeys.Normalise(body.Key);
        var now = clock.UtcNow;
        var outcome = await scope.AsSystemAsync(async c =>
        {
            CaseKey? row = null;
            if (key.Length > 0)
            {
                var keyIds = await db.Keys.AsNoTracking().Select(k => k.LookupKeyId).Distinct().ToListAsync(c);
                var lookups = new List<byte[]>();
                foreach (var id in keyIds) lookups.Add(KeyHashing.Lookup(await cipher.KeyAsync(id, c), key));
                row = await db.Keys.Where(k => lookups.Contains(k.Lookup)).FirstOrDefaultAsync(c);
            }
            if (row?.LockedUntil is { } until && until > now) return "locked";
            var ok = KeyHashing.Verify(key.Length > 0 ? key : "-", row?.KeyHash ?? DummyHash) && row is not null;
            if (row is null) return "invalid";
            if (!ok)
            {
                row.FailedAttempts++;
                row.LockedUntil = Lockout.LockUntil(row.FailedAttempts, now);
                return "invalid";
            }
            row.FailedAttempts = 0;
            row.LockedUntil = null;
            row.LastUsedAt = Coarse.Hour(now);
            audit.Record("case.reporter_session", Object, row.CaseId.ToString());
            return row.CaseId.ToString();
        }, ct);

        if (outcome == "locked") throw new EpmsProblemException(429, "case_key_attempts");
        if (outcome == "invalid")
        {
            await FailedAsync(counter);
            throw new EpmsProblemException(404, "case_key_invalid");
        }
        session.Issue(ctx, tenant.TenantId, Guid.Parse(outcome));
    }

    public Task<ReporterCase> CaseAsync(HttpContext ctx, CancellationToken ct)
    {
        privacy.MakeAnonymous();
        var id = session.Require(ctx, tenant.TenantId, mutation: false);
        return scope.AsCaseAsync(id, async c =>
        {
            var x = await db.Cases.FirstOrDefaultAsync(k => k.Id == id, c) ?? throw new EpmsProblemException(401, "speakup_session_expired");
            var s = await settings.GetAsync(c);
            var cat = await db.Categories.AsNoTracking().FirstAsync(k => k.Id == x.CategoryId, c);
            var messages = await db.Messages.Where(m => m.CaseId == id).OrderBy(m => m.Id).ToListAsync(c);
            var now = clock.UtcNow;
            foreach (var m in messages.Where(m => m.Direction == MessageDirection.TeamToReporter && m.ReadAt is null)) m.ReadAt = now;
            var dtos = new List<ReporterMessageDto>();
            foreach (var m in messages)
                dtos.Add(new ReporterMessageDto(m.Id, m.Direction == MessageDirection.TeamToReporter ? "team" : "reporter", await cipher.DecryptAsync(m.Body, c), m.CreatedAt));
            // RLS returns only the reporter's own uploads here; names come from the kernel file record.
            var evidence = await db.Evidence.AsNoTracking().Where(e => e.CaseId == id).OrderBy(e => e.CreatedAt).ToListAsync(c);
            var ev = new List<ReporterEvidenceDto>();
            foreach (var e in evidence)
                if (await reports.UploadNameAsync(e.FileId, c) is { } name) ev.Add(new ReporterEvidenceDto(e.Id, name, e.CreatedAt));
            audit.Record("case.read", Object, id.ToString(), after: new { by = "reporter" });
            var status = CaseFlow.ReporterStatus(x.Status, s.ReporterSeesOutcome);
            IReadOnlyList<string> steps = s.ReporterSeesOutcome && CaseStatus.IsClosed(x.Status)
                ? [CaseStatus.New, CaseStatus.Triage, CaseStatus.Investigating, x.Status]
                : [CaseStatus.New, CaseStatus.Triage, CaseStatus.Investigating, "closed"];
            return new ReporterCase(x.KeyHint, cat.NameEn, cat.NameAr, x.DocumentCode, status, steps, x.OpenedAt, dtos, ev);
        }, ct);
    }

    public Task MessageAsync(HttpContext ctx, TextBody body, CancellationToken ct)
    {
        privacy.MakeAnonymous();
        var id = session.Require(ctx, tenant.TenantId, mutation: true);
        var text = body.Body?.Trim() ?? "";
        if (text.Length == 0 || text.Length > 5000)
            throw new ValidationFailedException(new Dictionary<string, string[]> { ["body"] = ["Write a message (up to 5,000 characters)."] });
        return scope.AsCaseAsync(id, async c =>
        {
            var x = await db.Cases.FirstOrDefaultAsync(k => k.Id == id, c) ?? throw new EpmsProblemException(401, "speakup_session_expired");
            var at = x.Anonymous ? Coarse.Hour(clock.UtcNow) : clock.UtcNow;
            db.Messages.Add(new Message { Id = Guid.CreateVersion7(), CaseId = id, Direction = MessageDirection.ReporterToTeam, AuthorUserId = null, Body = await cipher.EncryptAsync(text, c), CreatedAt = at });
            x.LastActivityAt = at;
            audit.Record("case.reporter_message", Object, id.ToString());
            outbox.Publish(new ReporterMessage(id));
            var team = await scope.AsSystemAsync(cc => db.Members.AsNoTracking().Where(m => m.CaseId == id).Select(m => m.UserId).ToListAsync(cc), c);
            await notify.CaseAsync("violation.reporter_message", team, x, $"vio:msg:{id}:{Guid.CreateVersion7():N}", c);
            return true;
        }, ct);
    }

    public async Task EvidenceAsync(HttpContext ctx, EvidenceAdd body, CancellationToken ct)
    {
        privacy.MakeAnonymous();
        var id = session.Require(ctx, tenant.TenantId, mutation: true);
        var ids = (body.FileIds ?? []).Distinct().ToList();
        if (ids.Count is 0 or > 10) throw new ValidationFailedException(new Dictionary<string, string[]> { ["fileIds"] = ["Attach 1 to 10 files."] });
        await reports.CheckUploadsAsync(ids, ct);
        await scope.AsCaseAsync(id, async c =>
        {
            var x = await db.Cases.FirstOrDefaultAsync(k => k.Id == id, c) ?? throw new EpmsProblemException(401, "speakup_session_expired");
            var at = x.Anonymous ? Coarse.Hour(clock.UtcNow) : clock.UtcNow;
            foreach (var f in ids) db.Evidence.Add(new Evidence { Id = Guid.CreateVersion7(), CaseId = id, FileId = f, UploadedBySide = "reporter", CreatedAt = at });
            x.LastActivityAt = at;
            audit.Record("case.evidence_added", Object, id.ToString(), after: new { count = ids.Count, by = "reporter" });
            return true;
        }, ct);
    }

    private async Task<long> FailuresAsync(string key)
    {
        try { return (long?)await redis.GetDatabase().StringGetAsync(key) ?? 0; }
        catch (Exception e) when (e is RedisException or TimeoutException) { logger.LogWarning("Speak-up attempt counter unavailable"); return 0; }
    }

    private async Task FailedAsync(string key)
    {
        try
        {
            var db = redis.GetDatabase();
            if (await db.StringIncrementAsync(key) == 1) await db.KeyExpireAsync(key, Lockout.IpWindow);
        }
        catch (Exception e) when (e is RedisException or TimeoutException) { logger.LogWarning("Speak-up attempt counter unavailable"); }
    }
}
