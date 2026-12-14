using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Epms.Kernel.Api;
using Epms.Kernel.Audit;
using Epms.Kernel.Data;
using Epms.Kernel.Events;
using Epms.Kernel.Security;
using Epms.Kernel.Tenancy;
using Epms.Kernel.Time;
using Epms.Modules.Adm.Contracts;
using Epms.Modules.Iam.Contracts;
using Epms.Modules.Notifications.Contracts;
using Epms.Modules.Notifications.Domain;
using Epms.Modules.Notifications.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Epms.Modules.Notifications.Application;

public sealed record InboxItem(Guid Id, string EventKey, string Category, string TitleEn, string TitleAr, string Icon, string Tone, string DeepLink,
    DateTimeOffset CreatedAt, bool Read);
public sealed record InboxPage(IReadOnlyList<InboxItem> Items, string? NextCursor, int Unread, int All, int Mentions);

/// <summary>The in-app centre (NTF-01): own items only; anyone else's id is a 404.</summary>
internal sealed class InboxService(NtfDbContext db, IUnitOfWork uow, ICurrentUser me, IClock clock)
{
    private Guid Me => Guid.TryParse(me.UserId, out var id) ? id : throw new EpmsProblemException(401, "unauthenticated");

    private IQueryable<Notification> Mine() => db.Notifications.AsNoTracking().Where(n => n.UserId == Me && n.InApp);

    public async Task<InboxPage> ListAsync(string? filter, string? cursor, int limit, CancellationToken ct)
    {
        var q = Mine();
        if (filter == "unread") q = q.Where(n => n.ReadAt == null);
        else if (filter == "mentions") q = q.Where(n => n.Category == NotificationCategories.Mention);
        if (Cursor.TryParse(cursor, out var at, out var id)) q = q.Where(n => n.CreatedAt < at || (n.CreatedAt == at && n.Id.CompareTo(id) < 0));
        var take = Math.Clamp(limit, 1, 50);
        var rows = await q.OrderByDescending(n => n.CreatedAt).ThenByDescending(n => n.Id).Take(take + 1).ToListAsync(ct);
        var next = rows.Count > take ? Cursor.Of(rows[take - 1].CreatedAt, rows[take - 1].Id) : null;
        var counts = await CountsAsync(ct);
        return new InboxPage(rows.Take(take).Select(ToItem).ToList(), next, counts.Unread, counts.All, counts.Mentions);
    }

    public async Task<(int Unread, int All, int Mentions)> CountsAsync(CancellationToken ct)
    {
        var all = await Mine().CountAsync(ct);
        var unread = await Mine().CountAsync(n => n.ReadAt == null, ct);
        var mentions = await Mine().CountAsync(n => n.Category == NotificationCategories.Mention, ct);
        return (unread, all, mentions);
    }

    public Task<int> UnreadAsync(CancellationToken ct) => Mine().CountAsync(n => n.ReadAt == null, ct);

    public async Task<int> ReadAsync(Guid id, CancellationToken ct)
    {
        await uow.ExecuteAsync(async c =>
        {
            var n = await db.Notifications.FirstOrDefaultAsync(x => x.Id == id && x.UserId == Me, c) ?? throw new NotFoundException("notification_not_found");
            n.ReadAt ??= clock.UtcNow;
        }, ct);
        return await UnreadAsync(ct);
    }

    public async Task<int> ReadAllAsync(CancellationToken ct)
    {
        var now = clock.UtcNow;
        await uow.ExecuteAsync(c => db.Notifications.Where(n => n.UserId == Me && n.ReadAt == null).ExecuteUpdateAsync(s => s.SetProperty(n => n.ReadAt, now), c), ct);
        return 0;
    }

    private static InboxItem ToItem(Notification n) =>
        new(n.Id, n.EventKey, n.Category, n.TitleEn, n.TitleAr, n.Icon, n.Tone, n.DeepLink, n.CreatedAt, n.ReadAt is not null);

    private static class Cursor
    {
        public static string Of(DateTimeOffset at, Guid id) => Convert.ToBase64String(Encoding.UTF8.GetBytes($"{at.UtcTicks}:{id:N}"));

        public static bool TryParse(string? s, out DateTimeOffset at, out Guid id)
        {
            at = default; id = default;
            if (string.IsNullOrEmpty(s)) return false;
            try
            {
                var parts = Encoding.UTF8.GetString(Convert.FromBase64String(s)).Split(':');
                at = new DateTimeOffset(long.Parse(parts[0], CultureInfo.InvariantCulture), TimeSpan.Zero);
                return Guid.TryParseExact(parts[1], "N", out id);
            }
            catch (FormatException) { return false; }
        }
    }
}

public sealed record PreferenceCell(string Channel, bool Enabled, bool Locked);
public sealed record PreferenceRow(string Category, bool Mandatory, string Frequency, IReadOnlyList<PreferenceCell> Channels);
public sealed record PreferenceMatrix(IReadOnlyList<string> Channels, IReadOnlyList<PreferenceRow> Rows, string Language);
public sealed record PreferenceUpdate(string Category, string Frequency, Dictionary<string, bool> Channels);
public sealed record PreferencesRequest(List<PreferenceUpdate> Rows);

/// <summary>NTF-03: category × channel switches and a frequency per category. Mandatory rows are locked on and immediate.</summary>
internal sealed class PreferenceService(NtfDbContext db, IUnitOfWork uow, ICurrentUser me, ChannelRegistry channels, ITenantContext tenant, IUserDirectory users,
    IClock clock)
{
    private Guid Me => Guid.TryParse(me.UserId, out var id) ? id : throw new EpmsProblemException(401, "unauthenticated");

    public async Task<PreferenceMatrix> GetAsync(CancellationToken ct)
    {
        var enabled = await channels.EnabledAsync(tenant.TenantId, ct);
        var shown = enabled.Where(c => c != NotificationChannels.Sms).ToList();
        var stored = await db.Preferences.AsNoTracking().Where(p => p.UserId == Me).ToListAsync(ct);
        var rows = NotificationCategories.Configurable.Select(category =>
        {
            var defaults = NotificationEventCatalog.All.Where(e => e.Category == category).SelectMany(e => e.DefaultChannels).Distinct().ToList();
            var mandatory = NotificationCategories.IsMandatory(category);
            var cells = shown.Select(ch => new PreferenceCell(ch, PreferenceRules.Effective(category, ch, stored, defaults).Enabled,
                mandatory && ch is NotificationChannels.Email or NotificationChannels.InApp)).ToList();
            var frequency = mandatory ? Frequencies.Immediate : PreferenceRules.Effective(category, NotificationChannels.Email, stored, defaults).Frequency;
            return new PreferenceRow(category, mandatory, frequency, cells);
        }).ToList();
        var user = await users.GetAsync(Me, ct);
        return new PreferenceMatrix(shown, rows, RecipientLanguage.Resolve(user?.PreferredLanguage, tenant.Tenant?.DefaultLanguage));
    }

    public async Task<PreferenceMatrix> SaveAsync(PreferencesRequest body, CancellationToken ct)
    {
        var enabled = await channels.EnabledAsync(tenant.TenantId, ct);
        var flat = (body.Rows ?? []).SelectMany(r => (r.Channels ?? []).Select(c => (r.Category, Channel: c.Key, Enabled: c.Value, r.Frequency))).ToList();
        var errors = PreferenceRules.Validate(flat, enabled);
        if (errors.Count > 0)
        {
            var codes = errors.Values.SelectMany(v => v).ToHashSet();
            if (codes.Contains("mandatory_category")) throw new EpmsProblemException(422, "mandatory_category", errors);
            if (codes.Contains("channel_disabled")) throw new EpmsProblemException(422, "channel_disabled", errors);
            throw new ValidationFailedException(errors);
        }
        var now = clock.UtcNow;
        await uow.ExecuteAsync(async c =>
        {
            var existing = await db.Preferences.Where(p => p.UserId == Me).ToListAsync(c);
            foreach (var (category, channel, on, frequency) in flat)
            {
                var row = existing.FirstOrDefault(p => p.Category == category && p.Channel == channel);
                if (row is null) db.Preferences.Add(new Preference { UserId = Me, Category = category, Channel = channel, Enabled = on, Frequency = frequency, UpdatedAt = now });
                else { row.Enabled = on; row.Frequency = frequency; row.UpdatedAt = now; }
            }
        }, ct);
        return await GetAsync(ct);
    }
}

public sealed record TemplateListItem(string EventKey, string Category, bool Mandatory, IReadOnlyList<string> Channels, IReadOnlyList<string> Languages,
    int? DeliveryRate, int Sent30d);
public sealed record TemplateDetail(string EventKey, string Channel, string Category, int Version, bool IsDefault, string SubjectEn, string SubjectAr,
    string BodyEn, string BodyAr, IReadOnlyList<string> Placeholders, DateTimeOffset? UpdatedAt, string? UpdatedByName);
public sealed record SaveTemplateRequest(string SubjectEn, string SubjectAr, string BodyEn, string BodyAr);
public sealed record PreviewRequest(string Lang, string? SubjectEn, string? SubjectAr, string? BodyEn, string? BodyAr);
public sealed record PreviewResult(string Lang, string Dir, string Subject, string Html);

/// <summary>ADM-08: bilingual templates per event and channel, versioned, validated against the event's placeholders.</summary>
internal sealed class TemplateService(NtfDbContext db, IUnitOfWork uow, IPermissionService permissions, ICurrentUser me, IAuditWriter audit, RenderContext render,
    IUserDirectory users, ChannelRegistry channels, IClock clock)
{
    private Guid Me => Guid.TryParse(me.UserId, out var id) ? id : throw new EpmsProblemException(401, "unauthenticated");

    private void Require() => permissions.Require(AdmPermissions.ConfigDocuments);

    public async Task<IReadOnlyList<TemplateListItem>> ListAsync(CancellationToken ct)
    {
        Require();
        var since = clock.UtcNow.AddDays(-30);
        var stats = await db.Deliveries.AsNoTracking().Where(d => d.CreatedAt >= since && d.Status != DeliveryStatuses.Queued)
            .GroupBy(d => d.EventKey).Select(g => new { g.Key, Total = g.Count(), Ok = g.Count(d => d.Status == DeliveryStatuses.Sent || d.Status == DeliveryStatuses.Delivered) })
            .ToListAsync(ct);
        return NotificationEventCatalog.All.Select(e =>
        {
            var s = stats.FirstOrDefault(x => x.Key == e.Key);
            return new TemplateListItem(e.Key, e.Category, e.Mandatory, e.DefaultChannels, ["en", "ar"], s is null || s.Total == 0 ? null : (int)Math.Round(100.0 * s.Ok / s.Total),
                s?.Total ?? 0);
        }).ToList();
    }

    public async Task<TemplateDetail> GetAsync(string eventKey, string channel, CancellationToken ct)
    {
        Require();
        var def = Definition(eventKey, channel);
        var t = await db.Templates.AsNoTracking().Where(x => x.EventKey == eventKey && x.Channel == channel).OrderByDescending(x => x.Version).FirstOrDefaultAsync(ct);
        if (t is null)
        {
            var d = DefaultTemplates.For(eventKey, channel);
            return new TemplateDetail(eventKey, channel, def.Category, 0, true, d.SubjectEn, d.SubjectAr, d.BodyEn, d.BodyAr, def.Placeholders, null, null);
        }
        var by = t.UpdatedBy is { } u ? await users.GetAsync(u, ct) : null;
        return new TemplateDetail(eventKey, channel, def.Category, t.Version, t.IsDefault, t.SubjectEn, t.SubjectAr, t.BodyEn, t.BodyAr, def.Placeholders, t.UpdatedAt, by?.NameEn);
    }

    public async Task<TemplateDetail> SaveAsync(string eventKey, string channel, SaveTemplateRequest body, CancellationToken ct)
    {
        Require();
        var def = Definition(eventKey, channel);
        Validate(def, body.SubjectEn, body.SubjectAr, body.BodyEn, body.BodyAr);
        var before = await GetAsync(eventKey, channel, ct);
        await uow.ExecuteAsync(async c =>
        {
            var version = await db.Templates.Where(x => x.EventKey == eventKey && x.Channel == channel).MaxAsync(x => (int?)x.Version, c) ?? 0;
            var now = clock.UtcNow;
            if (version == 0)
            {
                // First edit: the platform default becomes version 1, so the history shows where the tenant started.
                var d = DefaultTemplates.For(eventKey, channel);
                db.Templates.Add(new Template { Id = Guid.CreateVersion7(), EventKey = eventKey, Channel = channel, Version = 1, SubjectEn = d.SubjectEn,
                    SubjectAr = d.SubjectAr, BodyEn = d.BodyEn, BodyAr = d.BodyAr, IsDefault = true, UpdatedAt = now });
                version = 1;
            }
            db.Templates.Add(new Template { Id = Guid.CreateVersion7(), EventKey = eventKey, Channel = channel, Version = version + 1, SubjectEn = body.SubjectEn.Trim(),
                SubjectAr = body.SubjectAr.Trim(), BodyEn = body.BodyEn, BodyAr = body.BodyAr, UpdatedBy = Me, UpdatedAt = now });
            audit.Record("ntf.template.updated", "ntf.template", $"{eventKey}/{channel}",
                new { before.Version, before.SubjectEn, before.SubjectAr, before.BodyEn, before.BodyAr },
                new { Version = version + 1, body.SubjectEn, body.SubjectAr, body.BodyEn, body.BodyAr });
        }, ct);
        return await GetAsync(eventKey, channel, ct);
    }

    public async Task<PreviewResult> PreviewAsync(string eventKey, string channel, PreviewRequest body, CancellationToken ct)
    {
        Require();
        var def = Definition(eventKey, channel);
        var current = await GetAsync(eventKey, channel, ct);
        var template = new TemplateText(body.SubjectEn ?? current.SubjectEn, body.SubjectAr ?? current.SubjectAr, body.BodyEn ?? current.BodyEn, body.BodyAr ?? current.BodyAr);
        var lang = body.Lang == "ar" ? "ar" : "en";
        var look = await render.LookAsync(ct);
        var values = Sample(def, lang, look, render.InboxLink());
        var m = MessageRenderer.Render(def, template, lang, values, look);
        return new PreviewResult(lang, lang == "ar" ? "rtl" : "ltr", m.Subject, m.Html);
    }

    /// <summary>"Send test to me": the saved template, rendered with sample data, to the caller's own address only, subject prefixed [TEST].</summary>
    public async Task SendTestAsync(string eventKey, string channel, string? lang, CancellationToken ct)
    {
        Require();
        var def = Definition(eventKey, channel);
        var user = await users.GetAsync(Me, ct) ?? throw new NotFoundException("user_not_found");
        var language = lang is "ar" or "en" ? lang : RecipientLanguage.Resolve(user.PreferredLanguage, render.DefaultLanguage);
        var look = await render.LookAsync(ct);
        var current = await GetAsync(eventKey, NotificationChannels.Email, ct);
        var values = Sample(def, language, look, render.InboxLink());
        values["user.first_name"] = (language == "ar" ? user.NameAr ?? user.NameEn : user.NameEn).Split(' ')[0];
        var m = MessageRenderer.Render(def, new TemplateText(current.SubjectEn, current.SubjectAr, current.BodyEn, current.BodyAr), language, values, look, isTest: true);
        var email = channels.Get(NotificationChannels.Email)!;
        var result = await email.SendAsync(Guid.CreateVersion7(), m, new NotificationRecipient(user.Id, user.NameEn, user.Email, language), ct);
        if (!result.Success) throw new EpmsProblemException(502, "send_failed");
        await uow.ExecuteAsync(_ =>
        {
            audit.Record("ntf.template.test_sent", "ntf.template", $"{eventKey}/{channel}", after: new { language });
            return Task.CompletedTask;
        }, ct);
    }

    private static NotificationEventDefinition Definition(string eventKey, string channel)
    {
        var def = NotificationEventCatalog.Find(eventKey) ?? throw new NotFoundException("event_not_found");
        if (!DefaultTemplates.Channels.Contains(channel)) throw new NotFoundException("template_not_found");
        return def;
    }

    internal static void Validate(NotificationEventDefinition def, string? subjectEn, string? subjectAr, string? bodyEn, string? bodyAr)
    {
        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(subjectEn) || string.IsNullOrWhiteSpace(subjectAr)) errors["subject"] = ["both_languages_required"];
        var unknown = Placeholders.Unknown([subjectEn, subjectAr, bodyEn, bodyAr], def.Placeholders);
        if (unknown.Count > 0) errors["placeholders"] = [.. unknown];
        if (unknown.Count > 0) throw new EpmsProblemException(422, "unknown_placeholder", errors);
        if (errors.Count > 0) throw new EpmsProblemException(422, "both_languages_required", errors);
        if ((subjectEn?.Length ?? 0) > 200 || (subjectAr?.Length ?? 0) > 200 || (bodyEn?.Length ?? 0) > 8000 || (bodyAr?.Length ?? 0) > 8000)
            throw new ValidationFailedException(new Dictionary<string, string[]> { ["text"] = ["too_long"] });
    }

    /// <summary>Sample values for the preview and the test send (no real document is touched).</summary>
    internal static Dictionary<string, string> Sample(NotificationEventDefinition def, string lang, TenantLook look, string link)
    {
        var ar = lang == "ar";
        var v = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["user.first_name"] = ar ? "سارة" : "Sara", ["user.name"] = ar ? "سارة القحطاني" : "Sara Al-Qahtani", ["tenant.name"] = ar ? look.NameAr : look.NameEn,
            ["deep_link"] = link, ["document.title"] = ar ? "سياسة الاستخدام المقبول" : "Acceptable Use Policy", ["document.id"] = "POL-IT-0012",
            ["due_date"] = ar ? "15 ديسمبر 2026" : "15 Dec 2026", ["days_left"] = "3", ["days_overdue"] = "2", ["version"] = "v4.0",
            ["step"] = ar ? "مراجعة الامتثال" : "Compliance review", ["decision"] = ar ? "معتمد" : "Approved", ["actor.name"] = ar ? "نورة الحربي" : "Noura Al-Harbi",
            ["assignee.name"] = ar ? "عمر الزهراني" : "Omar Al-Zahrani", ["employee.name"] = ar ? "فهد العتيبي" : "Fahad Al-Otaibi",
            ["exception.id"] = "EXC-0044", ["requester.name"] = ar ? "فهد العتيبي" : "Fahad Al-Otaibi", ["expires_on"] = ar ? "31 ديسمبر 2026" : "31 Dec 2026",
            ["clause.number"] = "3.3", ["campaign.name"] = ar ? "الإقرار السنوي بمدونة السلوك 2026" : "Annual Code of Conduct 2026", ["document_count"] = "3",
            ["previous_owner.name"] = ar ? "سعد القرني" : "Saad Al-Qarni",
            ["framework.name"] = ar ? "إطار ضوابط الأمن السيبراني" : "Cybersecurity Controls Framework", ["framework.version"] = "v2.0", ["change_count"] = "3",
        };
        return v.Where(kv => def.Placeholders.Contains(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value);
    }
}

public sealed record DeliveryRow(Guid Id, DateTimeOffset CreatedAt, string EventKey, string RecipientName, string RecipientEmail, string Channel, string Language,
    string Status, string? Error, int Attempts);
public sealed record DeliveryLog(IReadOnlyList<DeliveryRow> Items, int Total, double BounceRate7d, bool BounceAlert);

/// <summary>NTF-06: the delivery log with filters, the 7-day bounce rate (banner above 2 %) and CSV export.</summary>
internal sealed class DeliveryLogService(NtfDbContext db, IPermissionService permissions, IUserDirectory users, IClock clock)
{
    public async Task<DeliveryLog> ListAsync(string? status, string? eventKey, string? channel, DateTimeOffset? from, DateTimeOffset? to, int limit, CancellationToken ct)
    {
        if (!permissions.Has(AdmPermissions.ConfigDocuments) && !permissions.Has(AdmPermissions.ConfigOrg)) throw new EpmsProblemException(403, "forbidden");
        var q = db.Deliveries.AsNoTracking().AsQueryable();
        if (!string.IsNullOrEmpty(status)) q = q.Where(d => d.Status == status);
        if (!string.IsNullOrEmpty(eventKey)) q = q.Where(d => d.EventKey == eventKey);
        if (!string.IsNullOrEmpty(channel)) q = q.Where(d => d.Channel == channel);
        if (from is not null) q = q.Where(d => d.CreatedAt >= from);
        if (to is not null) q = q.Where(d => d.CreatedAt < to);
        var total = await q.CountAsync(ct);
        var rows = await q.OrderByDescending(d => d.CreatedAt).Take(Math.Clamp(limit, 1, 1000)).ToListAsync(ct);
        var people = (await users.GetManyAsync(rows.Select(r => r.UserId).Distinct().ToList(), ct)).ToDictionary(u => u.Id);
        var since = clock.UtcNow.AddDays(-7);
        var week = await db.Deliveries.AsNoTracking().Where(d => d.CreatedAt >= since && d.Channel == NotificationChannels.Email && d.Status != DeliveryStatuses.Queued)
            .GroupBy(_ => 1).Select(g => new { Total = g.Count(), Bounced = g.Count(d => d.Status == DeliveryStatuses.Bounced) }).FirstOrDefaultAsync(ct);
        var rate = week is null || week.Total == 0 ? 0 : Math.Round(100.0 * week.Bounced / week.Total, 1);
        return new DeliveryLog(rows.Select(d =>
        {
            var u = people.GetValueOrDefault(d.UserId);
            return new DeliveryRow(d.Id, d.CreatedAt, d.EventKey, u?.NameEn ?? "—", EmailMask.Of(u?.Email), d.Channel, d.Language, d.Status, d.LastError, d.Attempts);
        }).ToList(), total, rate, rate > 2);
    }

    public static string Csv(DeliveryLog log)
    {
        var sb = new StringBuilder("time,event,recipient,email,channel,language,status,error\n");
        static string Cell(string? s) => s is null ? "" : s.IndexOfAny([',', '"', '\n']) >= 0 ? $"\"{s.Replace("\"", "\"\"")}\"" : s;
        foreach (var r in log.Items)
            sb.Append(Cell(r.CreatedAt.ToString("u", CultureInfo.InvariantCulture))).Append(',').Append(Cell(r.EventKey)).Append(',').Append(Cell(r.RecipientName)).Append(',')
              .Append(Cell(r.RecipientEmail)).Append(',').Append(r.Channel).Append(',').Append(r.Language).Append(',').Append(r.Status).Append(',').Append(Cell(r.Error)).Append('\n');
        return sb.ToString();
    }
}

public sealed record DnsRecord(string Type, string Host, string Value);
public sealed record SenderDomainDto(string? Domain, bool SpfOk, bool DkimOk, DateTimeOffset? VerifiedAt, DateTimeOffset? CheckedAt, string FromAddress,
    IReadOnlyList<DnsRecord> Records);
public sealed record SenderDomainRequest(string Domain);

/// <summary>Checks a domain's SPF and DKIM records. The shipped adapter accepts the configured domains (substitute for a DNS lookup).</summary>
public interface IDomainVerifier
{
    Task<(bool Spf, bool Dkim)> CheckAsync(string domain, CancellationToken ct);
}

internal sealed class ConfiguredDomainVerifier(IOptions<NtfOptions> options) : IDomainVerifier
{
    public Task<(bool Spf, bool Dkim)> CheckAsync(string domain, CancellationToken ct)
    {
        var ok = options.Value.VerifiedDomains.Contains(domain, StringComparer.OrdinalIgnoreCase);
        return Task.FromResult((ok, ok));
    }
}

/// <summary>INT-03: the tenant's own sender domain. Unverified → the platform sender.</summary>
internal sealed class SenderDomainService(NtfDbContext db, IUnitOfWork uow, IPermissionService permissions, IDomainVerifier verifier, IAuditWriter audit,
    IOptions<NtfOptions> options, IClock clock)
{
    public async Task<SenderDomainDto> GetAsync(CancellationToken ct)
    {
        permissions.Require(AdmPermissions.ConfigOrg);
        var d = await db.SenderDomains.AsNoTracking().FirstOrDefaultAsync(ct);
        return ToDto(d);
    }

    public async Task<SenderDomainDto> SaveAsync(SenderDomainRequest body, CancellationToken ct)
    {
        permissions.Require(AdmPermissions.ConfigOrg);
        var domain = body.Domain.Trim().ToLowerInvariant();
        if (!System.Text.RegularExpressions.Regex.IsMatch(domain, @"^(?=.{4,253}$)([a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?\.)+[a-z]{2,63}$"))
            throw new ValidationFailedException(new Dictionary<string, string[]> { ["domain"] = ["invalid_domain"] });
        await uow.ExecuteAsync(async c =>
        {
            var d = await db.SenderDomains.FirstOrDefaultAsync(c);
            var before = d?.Domain;
            if (d is null) db.SenderDomains.Add(d = new SenderDomain());
            if (d.Domain != domain) { d.SpfOk = false; d.DkimOk = false; d.VerifiedAt = null; d.CheckedAt = null; }
            d.Domain = domain;
            d.UpdatedAt = clock.UtcNow;
            audit.Record("ntf.sender_domain.set", "ntf.sender_domain", domain, new { domain = before }, new { domain });
        }, ct);
        return await GetAsync(ct);
    }

    public async Task<SenderDomainDto> VerifyAsync(CancellationToken ct)
    {
        permissions.Require(AdmPermissions.ConfigOrg);
        await uow.ExecuteAsync(async c =>
        {
            var d = await db.SenderDomains.FirstOrDefaultAsync(c) ?? throw new NotFoundException("sender_domain_not_found");
            var (spf, dkim) = await verifier.CheckAsync(d.Domain, c);
            var now = clock.UtcNow;
            d.SpfOk = spf; d.DkimOk = dkim; d.CheckedAt = now;
            d.VerifiedAt = spf && dkim ? d.VerifiedAt ?? now : null;
            audit.Record("ntf.sender_domain.verified", "ntf.sender_domain", d.Domain, after: new { spf, dkim });
        }, ct);
        return await GetAsync(ct);
    }

    private SenderDomainDto ToDto(SenderDomain? d)
    {
        var o = options.Value;
        var verified = d is { VerifiedAt: not null, SpfOk: true, DkimOk: true };
        var records = d is null ? [] : new List<DnsRecord>
        {
            new("TXT", d.Domain, "v=spf1 include:spf.epms.app ~all"),
            new("CNAME", $"epms._domainkey.{d.Domain}", "epms.dkim.epms.app"),
        };
        return new SenderDomainDto(d?.Domain, d?.SpfOk ?? false, d?.DkimOk ?? false, d?.VerifiedAt, d?.CheckedAt,
            $"{o.SenderName} <{(verified ? $"no-reply@{d!.Domain}" : o.PlatformSender)}>", records);
    }
}

public sealed record WebhookPayload(string Type, string MessageId, string? Reason);

/// <summary>
/// Delivery and bounce webhooks (NTF-06). The body is signed with HMAC-SHA256 under the provider's secret (header <c>X-Epms-Signature: sha256=…</c>).
/// The message id names the delivery and the tenant (<c>{delivery}.{tenant}@epms</c>), so the hook needs no session.
/// </summary>
internal sealed class WebhookService(ITenantScopeFactory scopes, ITenantDirectoryReader tenants, IOptions<NtfOptions> options)
{
    public static string Sign(string secret, string body) =>
        "sha256=" + Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(body)));

    public bool Verify(string provider, string body, string? signature)
    {
        if (!options.Value.WebhookSecrets.TryGetValue(provider, out var secret) || string.IsNullOrEmpty(secret) || signature is null) return false;
        var expected = Encoding.UTF8.GetBytes(Sign(secret, body));
        var given = Encoding.UTF8.GetBytes(signature.Trim());
        return expected.Length == given.Length && CryptographicOperations.FixedTimeEquals(expected, given);
    }

    /// <summary>Applies a verified event. Returns false when the message id doesn't match any delivery (still 200 to the provider).</summary>
    public async Task<bool> ApplyAsync(WebhookPayload p, CancellationToken ct)
    {
        var id = p.MessageId.Trim('<', '>');
        var at = id.IndexOf('@');
        var parts = (at > 0 ? id[..at] : id).Split('.', 2);
        if (parts.Length != 2 || !Guid.TryParseExact(parts[0], "N", out var deliveryId)) return false;
        var tenant = await tenants.FindBySlugAsync(parts[1], ct);
        if (tenant is null) return false;
        await using var scope = await scopes.CreateAsync(tenant.Id, "ntf.webhook", ct);
        var sp = scope.ServiceProvider;
        var db = sp.GetRequiredService<NtfDbContext>();
        var uow = sp.GetRequiredService<IUnitOfWork>();
        var outbox = sp.GetRequiredService<IOutbox>();
        var clock = sp.GetRequiredService<IClock>();
        return await uow.ExecuteAsync(async c =>
        {
            var d = await db.Deliveries.FirstOrDefaultAsync(x => x.Id == deliveryId, c);
            if (d is null) return false;
            d.UpdatedAt = clock.UtcNow;
            switch (p.Type)
            {
                case "bounce" or "bounced" or "complaint":
                    d.Status = DeliveryStatuses.Bounced;
                    d.LastError = string.IsNullOrWhiteSpace(p.Reason) ? "bounced" : p.Reason[..Math.Min(p.Reason.Length, 300)];
                    outbox.Publish(new NotificationBounced(d.Id, d.NotificationId, d.Channel));
                    break;
                case "delivered" or "delivery":
                    if (d.Status != DeliveryStatuses.Bounced) d.Status = DeliveryStatuses.Delivered;
                    outbox.Publish(new NotificationDelivered(d.Id, d.NotificationId, d.Channel));
                    break;
                default:
                    return false;
            }
            return true;
        }, ct);
    }
}

internal static class JsonOpts
{
    public static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);
}
