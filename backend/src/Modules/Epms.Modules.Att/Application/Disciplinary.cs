using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Epms.Kernel.Api;
using Epms.Kernel.Audit;
using Epms.Kernel.Data;
using Epms.Kernel.Events;
using Epms.Kernel.Files;
using Epms.Kernel.Security;
using Epms.Kernel.Tenancy;
using Epms.Kernel.Time;
using Epms.Modules.Att.Contracts;
using Epms.Modules.Att.Domain;
using Epms.Modules.Att.Infrastructure;
using Epms.Modules.Iam.Contracts;
using Epms.Modules.Lib.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Att.Application;

public sealed record DisciplinarySettingDto(string TypeCode, bool Enabled, int ThresholdDays, string Channel, string? WebhookUrl, bool HasSecret, long Version);
public sealed record DisciplinarySettingRequest(bool Enabled, int ThresholdDays, string Channel, string? WebhookUrl, string? WebhookSecret, long? Version);

/// <summary>
/// ATT-13, off by default per document type: a decline, or a request overdue by the threshold, opens one disciplinary case and sends it through the
/// configured channel (a notification to compliance and the line manager, an HMAC-signed webhook with retries, or the M20 HR integration event).
/// </summary>
internal sealed class DisciplinaryService(AttDbContext db, IUnitOfWork uow, IPermissionService permissions, IClock clock, IOutbox outbox,
    IJobScheduler jobs, ITenantContext tenant, IAuditWriter audit, IUserDirectory users, AttNotifier notify, ITenantKeyring keyring)
{
    public const string Declined = "declined", Overdue = "overdue_threshold";

    public async Task<IReadOnlyList<DisciplinarySettingDto>> ListAsync(CancellationToken ct)
    {
        permissions.Require(AttPermissions.ConfigDocuments);
        return (await db.DisciplinarySettings.AsNoTracking().OrderBy(s => s.TypeCode).ToListAsync(ct)).Select(Dto).ToList();
    }

    public async Task<DisciplinarySettingDto> GetAsync(string typeCode, CancellationToken ct)
    {
        permissions.Require(AttPermissions.ConfigDocuments);
        var s = await db.DisciplinarySettings.AsNoTracking().FirstOrDefaultAsync(x => x.TypeCode == typeCode, ct);
        return s is null ? new DisciplinarySettingDto(typeCode, false, 30, DisciplinaryChannels.Notification, null, false, 0) : Dto(s);
    }

    public async Task<DisciplinarySettingDto> SaveAsync(string typeCode, DisciplinarySettingRequest body, CancellationToken ct)
    {
        permissions.Require(AttPermissions.ConfigDocuments);
        if (!DisciplinaryChannels.All.Contains(body.Channel)) throw new EpmsProblemException(422, "channel_invalid");
        if (body.ThresholdDays is < 1 or > 365) throw new EpmsProblemException(422, "threshold_invalid");
        if (body.Channel == DisciplinaryChannels.Webhook && body.Enabled
            && (!Uri.TryCreate(body.WebhookUrl, UriKind.Absolute, out var u) || u.Scheme != Uri.UriSchemeHttps))
            throw new EpmsProblemException(422, "webhook_url_invalid");
        return await uow.ExecuteAsync(async c =>
        {
            var s = await db.DisciplinarySettings.FirstOrDefaultAsync(x => x.TypeCode == typeCode, c);
            var before = s is null ? null : Dto(s);
            if (s is null) { s = new DisciplinarySetting { TypeCode = typeCode }; db.DisciplinarySettings.Add(s); }
            else if (body.Version is { } v && v != s.Version) throw new EpmsProblemException(409, "version_conflict");
            else s.Version++;
            s.Enabled = body.Enabled; s.ThresholdDays = body.ThresholdDays; s.Channel = body.Channel; s.WebhookUrl = body.WebhookUrl?.Trim();
            if (!string.IsNullOrWhiteSpace(body.WebhookSecret)) s.WebhookSecretEnc = await WebhookSecrets.EncryptAsync(keyring, body.WebhookSecret.Trim(), c);
            await db.SaveChangesAsync(c);
            audit.Record("att.disciplinary.saved", "adm.document_type", typeCode, before, Dto(s));
            return Dto(s);
        }, ct);
    }

    private static DisciplinarySettingDto Dto(DisciplinarySetting s) =>
        new(s.TypeCode, s.Enabled, s.ThresholdDays, s.Channel, s.WebhookUrl, s.WebhookSecretEnc is { Length: > 0 }, s.Version);

    public async Task<DisciplinarySetting?> SettingAsync(string typeCode, CancellationToken ct) =>
        await db.DisciplinarySettings.AsNoTracking().FirstOrDefaultAsync(x => x.TypeCode == typeCode && x.Enabled, ct);

    /// <summary>Opens the case once per (attestation, trigger) when the type has the link on. Runs in the caller's transaction.</summary>
    public async Task RaiseAsync(Attestation a, DocumentInfo d, string trigger, CancellationToken ct)
    {
        var s = await SettingAsync(d.TypeCode, ct);
        if (s is null) return;
        if (await db.DisciplinaryCases.AnyAsync(x => x.AttestationId == a.Id && x.Trigger == trigger, ct)) return;
        var c = new DisciplinaryCase { Id = Guid.CreateVersion7(), AttestationId = a.Id, Trigger = trigger, Channel = s.Channel, Status = "pending", CreatedAt = clock.UtcNow };
        db.DisciplinaryCases.Add(c);
        await db.SaveChangesAsync(ct);
        outbox.Publish(new AttDisciplinaryThresholdReached(c.Id, a.Id, a.UserId, a.DocumentId, trigger, s.Channel));
        audit.Record("att.disciplinary.case_opened", "att.attestation", a.Id.ToString(), null, new { trigger, channel = s.Channel, document = d.Code });
        switch (s.Channel)
        {
            case DisciplinaryChannels.Notification:
                var person = await users.GetAsync(a.UserId, ct);
                var recipients = (await users.ListByPermissionAsync(AttPermissions.ManageCampaigns, ct)).Select(u => u.Id).ToList();
                if (person?.ManagerId is { } m) recipients.Add(m);
                await notify.RaiseAsync("attestation.disciplinary", recipients, d.Code, $"att:case:{c.Id:N}",
                    lang => new Dictionary<string, string> { ["employee.name"] = person?.DisplayName(lang) ?? "" }, ct);
                c.Status = "sent"; c.SentAt = clock.UtcNow;
                await db.SaveChangesAsync(ct);
                break;
            case DisciplinaryChannels.Webhook:
                var tenantId = tenant.TenantId;
                uow.AfterCommit(() => jobs.EnqueueForTenant<DisciplinaryWebhookJob>(tenantId, $"att:case:{c.Id:N}:1", new DisciplinaryWebhookJob.Args(c.Id, 1)));
                break;
            // hr_integration: M20 consumes Att.DisciplinaryThresholdReached; the case stays pending until it acknowledges.
        }
    }
}

/// <summary>Posts the case to the tenant webhook, signed with HMAC-SHA256 (header X-Epms-Signature: sha256=...). Retries 5 times with backoff.</summary>
internal sealed class DisciplinaryWebhookJob(AttDbContext db, IUnitOfWork uow, IHttpClientFactory http, IClock clock, IJobScheduler jobs, ITenantContext tenant,
    IDocumentCatalogue docs, ITenantKeyring keyring)
    : ITenantJob
{
    public sealed record Args(Guid CaseId, int Attempt);
    public const int MaxAttempts = 5;

    public async Task RunAsync(TenantJobContext context, CancellationToken ct)
    {
        var args = context.ArgsAs<Args>()!;
        var c = await db.DisciplinaryCases.AsNoTracking().FirstOrDefaultAsync(x => x.Id == args.CaseId, ct);
        if (c is null || c.Status == "sent") return;
        var a = await db.Attestations.AsNoTracking().FirstAsync(x => x.Id == c.AttestationId, ct);
        var typeCode = (await docs.GetAsync(a.DocumentId, ct))?.TypeCode;
        var setting = await db.DisciplinarySettings.AsNoTracking()
            .FirstOrDefaultAsync(s => s.TypeCode == typeCode && s.Enabled && s.Channel == DisciplinaryChannels.Webhook, ct);
        string? error = null;
        if (setting?.WebhookUrl is null) error = "webhook_not_configured";
        else
        {
            var body = JsonSerializer.Serialize(new
            {
                @event = "attestation.disciplinary", caseId = c.Id, trigger = c.Trigger, attestationId = a.Id, userId = a.UserId, documentId = a.DocumentId,
                version = a.VersionLabel, dueAt = a.DueAt, status = a.Status, createdAt = c.CreatedAt,
            });
            var secret = setting.WebhookSecretEnc is { Length: > 0 } enc ? await WebhookSecrets.DecryptAsync(keyring, enc, ct) : "";
            var signature = Sign(secret, body);
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Post, setting.WebhookUrl) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
                req.Headers.Add("X-Epms-Signature", $"sha256={signature}");
                req.Headers.Add("X-Epms-Delivery", $"{c.Id:N}-{args.Attempt}");
                using var res = await http.CreateClient("att-webhook").SendAsync(req, ct);
                if (!res.IsSuccessStatusCode) error = $"http_{(int)res.StatusCode}";
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { error = e.GetType().Name; }
        }
        await uow.ExecuteAsync(async t =>
        {
            var row = await db.DisciplinaryCases.FirstAsync(x => x.Id == c.Id, t);
            row.Attempts = args.Attempt;
            row.LastError = error;
            row.Status = error is null ? "sent" : args.Attempt >= MaxAttempts ? "failed" : "pending";
            if (error is null) row.SentAt = clock.UtcNow;
            await db.SaveChangesAsync(t);
        }, ct);
        if (error is not null && args.Attempt < MaxAttempts)
            jobs.ScheduleForTenant<DisciplinaryWebhookJob>(tenant.TenantId, $"att:case:{c.Id:N}:{args.Attempt + 1}",
                TimeSpan.FromSeconds(Math.Pow(4, args.Attempt) * 15), new Args(c.Id, args.Attempt + 1));
    }

    public static string Sign(string secret, string body) =>
        Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(body)));
}

/// <summary>The webhook secret at rest: AES-GCM with the tenant DEK, key id in front so key rotation never strands it (NFR-SEC-03).</summary>
internal static class WebhookSecrets
{
    public static async Task<byte[]> EncryptAsync(ITenantKeyring keyring, string secret, CancellationToken ct)
    {
        var (id, key) = await keyring.CurrentAsync(ct);
        return [.. id.ToByteArray(), .. Crypto.Encrypt(key, Encoding.UTF8.GetBytes(secret))];
    }

    public static async Task<string> DecryptAsync(ITenantKeyring keyring, byte[] blob, CancellationToken ct)
    {
        var key = await keyring.GetAsync(new Guid(blob.AsSpan(0, 16)), ct);
        return Encoding.UTF8.GetString(Crypto.Decrypt(key, blob[16..]));
    }
}
