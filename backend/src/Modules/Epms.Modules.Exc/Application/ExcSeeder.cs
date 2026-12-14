using Epms.Kernel.Data;
using Epms.Kernel.Tenancy;
using Epms.Kernel.Time;
using Epms.Modules.Adm.Contracts;
using Epms.Modules.Exc.Domain;
using Epms.Modules.Exc.Infrastructure;
using Epms.Modules.Iam.Contracts;
using Epms.Modules.Lib.Contracts;
using Epms.Modules.Versions.Contracts;
using Epms.Modules.Workflow.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Epms.Modules.Exc.Application;

/// <summary>
/// M14 §11: settings (12 months, reminders [30]) and routing rules (low → owner, medium → owner + Compliance, high/critical → owner + Compliance
/// + CIO) for every tenant; for the demo tenant the 10 mockup exceptions, their timelines, workflows for the pending ones waiting at step 2
/// (Compliance), reminders already behind us marked as sent (no burst at the first sweep), and 11 months of KPI snapshots.
/// </summary>
internal static class ExcSeeder
{
    private sealed record Seed(string Code, string Doc, string Clause, string En, string Ar, string Requester, string Unit, short L, short I, string Status,
        string Start, string Expiry, string ControlsEn, string ControlsAr);

    private static readonly Seed[] Mock =
    [
        new("EXC-0041", "STD-IS-0004", "3.2", "Legacy SCADA console without MFA", "وحدة تحكم قديمة بدون مصادقة متعددة", "u20", "OPS", 4, 5, "approved", "2026-06-01", "2026-12-31", "Network isolation; jump host with session recording", "عزل الشبكة؛ خادم وسيط مع تسجيل الجلسات"),
        new("EXC-0044", "POL-IT-0012", "3.4", "Design team plugins for Adobe suite", "إضافات فريق التصميم لحزمة أدوبي", "u26", "MKT", 2, 2, "approved", "2026-03-01", "2027-02-28", "Allow-list of 6 plugins; quarterly review", "قائمة سماح لست إضافات؛ مراجعة ربع سنوية"),
        new("EXC-0047", "STD-IS-0002", "4.1", "Payment gateway uses TLS 1.1 until migration", "بوابة الدفع تستخدم TLS 1.1 حتى الترحيل", "u14", "IT", 3, 5, "pending", "2026-12-05", "2027-03-31", "WAF rules; monitoring; vendor migration plan", "قواعد جدار حماية التطبيقات؛ مراقبة؛ خطة ترحيل"),
        new("EXC-0039", "POL-PR-0002", "5.3", "Marketing data transfer to event vendor", "نقل بيانات التسويق لمورد الفعاليات", "u26", "MKT", 3, 3, "expired", "2025-11-01", "2026-11-01", "DPA signed; pseudonymized list", "اتفاقية معالجة بيانات؛ قائمة مستعارة"),
        new("EXC-0048", "POL-FN-0005", "6.2", "Business class for 14h+ flights for sales team", "درجة الأعمال لرحلات فريق المبيعات الطويلة", "u24", "SAL", 2, 1, "pending", "2027-01-01", "2027-12-31", "Director pre-approval per trip", "موافقة مسبقة من المدير لكل رحلة"),
        new("EXC-0036", "PRC-IT-0014", "2.4", "Shared admin account for backup appliance", "حساب إداري مشترك لجهاز النسخ الاحتياطي", "u34", "IT", 4, 4, "approved", "2026-02-01", "2026-12-20", "Password vault checkout; monthly rotation", "خزنة كلمات مرور؛ تدوير شهري"),
        new("EXC-0031", "POL-HR-0008", "3.1", "Remote work from abroad (3 months)", "العمل عن بعد من الخارج (3 أشهر)", "u13", "FIN", 2, 3, "closed", "2026-01-01", "2026-03-31", "VPN only; no confidential data", "شبكة خاصة فقط؛ بدون بيانات سرية"),
        new("EXC-0049", "STD-IS-0004", "3.5", "Service accounts password expiry 365 days", "انتهاء كلمة مرور حسابات الخدمة 365 يوماً", "u19", "IT", 3, 4, "pending", "2026-12-10", "2027-06-10", "32-char random secrets in vault", "أسرار عشوائية 32 حرفاً في الخزنة"),
        new("EXC-0029", "POL-IT-0012", "3.3", "Field auditors store files on encrypted USB", "المدققون الميدانيون يخزنون الملفات على ذاكرة مشفرة", "u07", "RSK", 3, 3, "rejected", "2026-05-01", "2026-10-31", "Hardware-encrypted drives", "أقراص مشفرة عتادياً"),
        new("EXC-0045", "PRC-FN-0011", "4.2", "Single-source supplier for ERP support", "مورد وحيد لدعم نظام تخطيط الموارد", "u22", "PRC", 2, 4, "approved", "2026-04-01", "2027-03-31", "CFO sign-off; annual benchmarking", "توقيع المدير المالي؛ مقارنة سنوية"),
    ];

    private static readonly Dictionary<string, string> Emails = new()
    {
        ["u07"] = "lina.haddad@nour.example", ["u13"] = "mona.alshammari@nour.example", ["u14"] = "yousef.almalki@nour.example",
        ["u19"] = "saad.alqarni@nour.example", ["u20"] = "nawaf.albishi@nour.example", ["u22"] = "hamad.alyami@nour.example",
        ["u24"] = "rakan.alharthi@nour.example", ["u26"] = "waleed.alshahrani@nour.example", ["u34"] = "mishal.alenezi@nour.example",
        ["u06"] = "omar.alzahrani@nour.example", ["u30"] = "ibrahim.alnasser@nour.example",
    };

    /// <summary>Approved exceptions over the last 11 month ends (the shape of M.trends.exceptions, scaled to this register; the current month is live).</summary>
    private static readonly int[] ActiveHistory = [2, 3, 3, 3, 4, 3, 4, 5, 4, 5, 5];

    private const int CounterAfterSeed = 49;

    public static async Task SeedAsync(IServiceProvider sp, TenantInfo tenant, CancellationToken ct)
    {
        var db = sp.GetRequiredService<ExcDbContext>();
        var uow = sp.GetRequiredService<IUnitOfWork>();
        var now = sp.GetRequiredService<IClock>().UtcNow;
        var workflows = sp.GetRequiredService<IApprovalReader>();
        var templates = (await workflows.TemplatesAsync(SubjectKinds.Exception, ct)).ToDictionary(t => t.Key);
        if (!await db.Settings.AnyAsync(ct))
            await uow.ExecuteAsync(async c =>
            {
                db.Settings.Add(new ExcSettings { MaxMonths = ExceptionPeriod.DefaultMaxMonths, ExpiryReminderDays = [.. ExceptionPeriod.DefaultReminderDays], AllowRenewal = true, UpdatedAt = now });
                var i = 0;
                foreach (var (level, key) in new[] { (RiskLevels.Low, "exception-low"), (RiskLevels.Medium, "exception-medium"),
                             (RiskLevels.High, "exception-high-risk"), (RiskLevels.Critical, "exception-high-risk") })
                    if (templates.TryGetValue(key, out var t))
                        db.RoutingRules.Add(new RoutingRule { Id = Guid.CreateVersion7(), RiskLevel = level, WorkflowTemplateId = t.Id, Priority = i++, UpdatedAt = now });
                await db.SaveChangesAsync(c);
            }, ct);
        if (tenant.Slug != "nour" || await db.Exceptions.AnyAsync(ct)) return;

        var users = sp.GetRequiredService<IUserDirectory>();
        var docs = sp.GetRequiredService<IDocumentCatalogue>();
        var versions = sp.GetRequiredService<IVersionQueries>();
        var clauses = sp.GetRequiredService<IClauseReader>();
        var engine = sp.GetRequiredService<IApprovalEngine>();
        var seeding = sp.GetRequiredService<IApprovalSeeding>();
        var calendar = sp.GetRequiredService<ITenantCalendar>();
        await calendar.GetAsync(ct);
        var tz = calendar.TimeZone;
        var today = calendar.Today;
        var people = new Dictionary<string, Guid>();
        foreach (var (handle, email) in Emails)
            if ((await users.FindAsync(email, 5, ct)).FirstOrDefault(u => u.Email.Equals(email, StringComparison.OrdinalIgnoreCase)) is { } u) people[handle] = u.Id;
        DateTimeOffset At(DateOnly d, int hour) => new DateTimeOffset(d.ToDateTime(new TimeOnly(hour, 0)), tz.GetUtcOffset(d.ToDateTime(new TimeOnly(hour, 0)))).ToUniversalTime();

        foreach (var m in Mock.OrderBy(m => m.Code, StringComparer.Ordinal))
        {
            var d = await docs.GetByCodeAsync(m.Doc, ct);
            if (d is null || !people.TryGetValue(m.Requester, out var requester)) continue;
            var start = DateOnly.Parse(m.Start);
            var expiry = DateOnly.Parse(m.Expiry);
            // Requested 30 days before the start (the pending ones a few days ago), decided a week later.
            var requested = m.Status == "pending" ? At(today.AddDays(-6 + Array.IndexOf(Mock, m) % 3), 9) : At(start.AddDays(-30), 10);
            var decided = requested.AddDays(7);
            var published = await versions.GetPublishedAsync(d.Id, ct);
            var known = published is null ? [] : await clauses.GetClausesAsync(published.Id, d.MasterLanguage, ct);
            var clause = known.FirstOrDefault(c => c.Number == m.Clause);
            await uow.ExecuteAsync(async c =>
            {
                var e = new ExceptionRecord
                {
                    Id = Guid.CreateVersion7(), Code = m.Code, DocumentId = d.Id, DocumentCode = d.Code, DocumentTypeCode = d.TypeCode, DocumentOwnerId = d.OwnerId,
                    DocumentVersionId = published?.Id, TitleEn = m.En, TitleAr = m.Ar, Justification = Justification(m), Likelihood = m.L, Impact = m.I,
                    CompensatingControls = ExceptionCommands.Tags(m.ControlsEn.Split(';')), StartDate = start, ExpiryDate = expiry,
                    RequestedMonths = (short)Math.Clamp((expiry.Year - start.Year) * 12 + expiry.Month - start.Month, 1, 36),
                    Status = m.Status == "pending" ? ExceptionStatuses.Draft : m.Status, RequesterId = requester, RequesterUnitCode = m.Unit,
                    CreatedAt = requested, SubmittedAt = requested,
                    DecidedAt = m.Status is "approved" or "expired" or "closed" or "rejected" ? decided : null,
                    ClosedReason = m.Status == "closed" ? CloseReasons.Remediated : null,
                    CloseNote = m.Status == "closed" ? "Returned to the office; VPN access removed." : null,
                    EndedAt = m.Status == "closed" ? At(expiry.AddDays(1), 10) : m.Status == "rejected" ? decided : null,
                };
                db.Exceptions.Add(e);
                db.Clauses.Add(new ExceptionClause { ExceptionId = e.Id, StableKey = clause?.StableKey ?? $"legacy:{m.Clause}", ClauseNumber = m.Clause, Ord = 0 });
                Timeline.Add(db, e, EventTypes.Created, requester, requested);
                Timeline.Add(db, e, EventTypes.Submitted, requester, requested, new { riskLevel = e.Level, riskScore = e.Score });
                switch (m.Status)
                {
                    case "approved" or "expired" or "closed":
                        Timeline.Add(db, e, EventTypes.Approved, null, decided);
                        if (m.Status == "expired") Timeline.Add(db, e, EventTypes.Expired, null, At(expiry.AddDays(1), 8), new { expiry });
                        if (m.Status == "closed") Timeline.Add(db, e, EventTypes.Closed, people.GetValueOrDefault("u06"), e.EndedAt!.Value, new { reason = CloseReasons.Remediated, note = e.CloseNote });
                        break;
                    case "rejected":
                        Timeline.Add(db, e, EventTypes.Rejected, null, decided, new { outcome = "rejected" });
                        break;
                }
                // Reminder offsets already behind us count as sent (no burst at the first sweep).
                if (m.Status is "approved" or "expired" or "closed")
                    foreach (var o in ExceptionPeriod.DefaultReminderDays.Where(o => expiry.DayNumber - today.DayNumber <= o))
                        db.Reminders.Add(new ReminderLog { ExceptionId = e.Id, DaysBefore = o, SentAt = At(expiry.AddDays(-o), 8) });
                await db.SaveChangesAsync(c);

                if (m.Status != "pending") return;
                // Pending ones wait at step 2 (Compliance): routed by the rules (the low-risk 0048 by the medium route so it has a Compliance step).
                e.MoveTo(ExceptionStatuses.Pending, requested);
                var key = e.Level switch { RiskLevels.Low or RiskLevels.Medium => "exception-medium", _ => "exception-high-risk" };
                var template = templates.GetValueOrDefault(key)?.Id;
                await db.SaveChangesAsync(c);
                var started = await engine.StartAsync(SubjectKinds.Exception, e.Id, new StartOptions(TemplateId: template), c);
                e.WorkflowInstanceId = started.InstanceId;
                e.WorkflowTemplateId = template;
                Timeline.Add(db, e, EventTypes.Routed, null, requested, new { template = started.TemplateName, assignees = started.FirstAssignees });
                foreach (var a in started.FirstAssignees.Take(1)) await seeding.SeedApproveAsync(started.InstanceId, a, requested.AddDays(1), c);
                await db.SaveChangesAsync(c);
            }, ct);
        }

        await uow.ExecuteAsync(async c =>
        {
            await db.Database.ExecuteSqlRawAsync(
                "INSERT INTO exc.code_counter (tenant_id, last_value) VALUES (kernel.current_tenant(), {0}) ON CONFLICT (tenant_id) DO UPDATE SET last_value = GREATEST(exc.code_counter.last_value, {0})",
                [CounterAfterSeed], c);
            var month = new DateOnly(today.Year, today.Month, 1);
            for (var i = 0; i < ActiveHistory.Length; i++)
                db.Snapshots.Add(new MonthlySnapshot { Month = month.AddMonths(i - ActiveHistory.Length), Active = ActiveHistory[i], Pending = 2 + i % 3, Expired = i % 2 });
            await db.SaveChangesAsync(c);
        }, ct);
    }

    private static string Justification(Seed m) => m.Code switch
    {
        "EXC-0041" => "The plant's SCADA console runs a vendor build that cannot take MFA until the 2027 upgrade. Replacing it now would stop production lines.",
        "EXC-0044" => "The design team needs six Adobe plugins that are not on the approved software list to deliver the 2026 campaign assets.",
        "EXC-0047" => "The payment gateway vendor only supports TLS 1.1 until their migration completes in Q1 2027. Switching providers mid-season is not feasible.",
        "EXC-0039" => "The event vendor needs the attendee list to run registration for the annual customer event.",
        "EXC-0048" => "Long-haul trips of 14 hours or more leave the sales team unable to meet clients on arrival.",
        "EXC-0036" => "The backup appliance supports a single administrator account; named accounts arrive with the next firmware release.",
        "EXC-0031" => "An employee needs to work from abroad for three months for family reasons.",
        "EXC-0049" => "Several legacy services break when their passwords rotate every 90 days; a secrets manager integration is in progress.",
        "EXC-0029" => "Field auditors work at sites without network access and need to carry working papers.",
        _ => "Only one supplier is certified to support our ERP version; a tender would delay critical support.",
    };
}
