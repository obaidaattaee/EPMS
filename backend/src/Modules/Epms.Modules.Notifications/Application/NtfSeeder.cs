using System.Text.Json;
using Epms.Kernel.Data;
using Epms.Kernel.Tenancy;
using Epms.Kernel.Time;
using Epms.Modules.Iam.Contracts;
using Epms.Modules.Notifications.Contracts;
using Epms.Modules.Notifications.Domain;
using Epms.Modules.Notifications.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Epms.Modules.Notifications.Application;

/// <summary>
/// Seed (M07 §11): the platform event catalogue, Sara's inbox from the mockup (6 items, 3 unread), her preferences from the mockup and a delivery
/// history for the log (30 days, one old bounce, so the 7-day rate starts under 2 %). Idempotent.
/// </summary>
internal static class NtfSeeder
{
    public static async Task SeedAsync(IServiceProvider services, TenantInfo tenant, CancellationToken ct)
    {
        var db = services.GetRequiredService<NtfDbContext>();
        var uow = services.GetRequiredService<IUnitOfWork>();
        await UpsertCatalogueAsync(db, ct);
        if (tenant.Slug != "nour") return;

        var users = services.GetRequiredService<IUserDirectory>();
        var clock = services.GetRequiredService<IClock>();
        var links = services.GetRequiredService<DeepLinkBuilder>();
        var sara = (await users.FindAsync("sara.alqahtani", 1, ct)).FirstOrDefault();
        if (sara is null || await db.Notifications.AnyAsync(n => n.UserId == sara.Id, ct)) return;
        var now = clock.UtcNow;
        var b = links.Base();

        (string Key, string Cat, string Icon, string Tone, string En, string Ar, TimeSpan Ago, bool Read, string Path, string? Obj)[] inbox =
        [
            ("attestation.reminder", NotificationCategories.Attestation, "alarm-clock", "t-red", "Acceptable Use Policy acknowledgment is 2 days overdue",
                "إقرار سياسة الاستخدام المقبول متأخر يومين", TimeSpan.FromHours(2), false, "/documents/POL-IT-0012", "POL-IT-0012"),
            ("campaign.launched", NotificationCategories.Attestation, "megaphone", "t-navy", "New campaign: Annual Code of Conduct 2026",
                "حملة جديدة: الإقرار السنوي بمدونة السلوك 2026", TimeSpan.FromDays(1), false, "/tasks", null),
            ("workflow.task.assigned", NotificationCategories.Approval, "stamp", "t-amber", "Approval needed: Acceptable Use Policy v4.0",
                "مطلوب اعتماد: سياسة الاستخدام المقبول الإصدار 4.0", TimeSpan.FromDays(5), false, "/approvals/WT-2291", null),
            ("mention.created", NotificationCategories.Mention, "message-circle", "t-violet", "Noura replied to your question on clause 3.3",
                "ردّت نورة على سؤالك حول البند 3.3", TimeSpan.FromDays(6), true, "/documents/POL-IT-0012", "POL-IT-0012"),
            ("exception.decided", NotificationCategories.Exception, "file-check-2", "t-green", "Your exception EXC-0044 was approved",
                "تم اعتماد طلب الاستثناء EXC-0044", TimeSpan.FromDays(7), true, "/requests", null),
            ("document.published", NotificationCategories.Publication, "refresh-cw", "t-sky", "Information Security Policy updated to v4.2",
                "تحديث سياسة أمن المعلومات إلى الإصدار 4.2", TimeSpan.FromDays(14), true, "/documents/POL-IS-0001", "POL-IS-0001"),
        ];

        var everyone = await users.ListByPermissionAsync("doc.view_published", ct);
        await uow.ExecuteAsync(c =>
        {
            foreach (var (i, item) in inbox.Index())
            {
                var at = now - item.Ago;
                var n = new Notification
                {
                    Id = Guid.CreateVersion7(), UserId = sara.Id, EventKey = item.Key, Category = item.Cat, Icon = item.Icon, Tone = item.Tone, TitleEn = item.En,
                    TitleAr = item.Ar, CreatedAt = at, ReadAt = item.Read ? at.AddHours(1) : null, DeepLink = b + item.Path, DedupKey = $"seed:{i}",
                    ObjectType = item.Obj is null ? null : "document", ObjectId = item.Obj,
                };
                db.Notifications.Add(n);
                db.Deliveries.Add(Sent(n, "email", sara.PreferredLanguage ?? "en", at));
            }

            // Preferences from the mockup (email, in-app): publication on/on, exception on/on, mentions off/on, review on/on.
            (string Cat, bool Email, bool InApp)[] prefs =
                [(NotificationCategories.Publication, true, true), (NotificationCategories.Exception, true, true), (NotificationCategories.Mention, false, true),
                 (NotificationCategories.Review, true, true)];
            foreach (var (cat, email, inApp) in prefs)
            {
                db.Preferences.Add(new Preference { UserId = sara.Id, Category = cat, Channel = NotificationChannels.Email, Enabled = email, Frequency = Frequencies.Immediate, UpdatedAt = now });
                db.Preferences.Add(new Preference { UserId = sara.Id, Category = cat, Channel = NotificationChannels.InApp, Enabled = inApp, Frequency = Frequencies.Immediate, UpdatedAt = now });
            }

            // Delivery history for the log and the 30-day rates: e-mails to other staff over the last 30 days, one bounce 10 days ago.
            string[] keys = ["document.published", "attestation.assigned", "attestation.reminder", "workflow.task.assigned", "review.due", "exception.expiring"];
            var others = everyone.Where(u => u.Id != sara.Id).Take(14).ToList();
            for (var k = 0; k < 42 && others.Count > 0; k++)
            {
                var u = others[k % others.Count];
                var at = now.AddHours(-(k * 17 + 3));
                var key = keys[k % keys.Length];
                var def = NotificationEventCatalog.Get(key);
                var n = new Notification
                {
                    Id = Guid.CreateVersion7(), UserId = u.Id, EventKey = key, Category = def.Category, Icon = def.Icon, Tone = def.Tone,
                    TitleEn = "Information Security Policy", TitleAr = "سياسة أمن المعلومات", CreatedAt = at, ReadAt = at.AddHours(2),
                    DeepLink = b + "/documents/POL-IS-0001", DedupKey = $"seed:log:{k}", ObjectType = "document", ObjectId = "POL-IS-0001",
                };
                db.Notifications.Add(n);
                var d = Sent(n, "email", u.PreferredLanguage ?? "en", at);
                if (k == 14) { d.Status = DeliveryStatuses.Bounced; d.LastError = "550 5.1.1 mailbox unavailable"; }
                else if (k == 33) { d.Status = DeliveryStatuses.Failed; d.LastError = "SocketException"; d.Attempts = 5; }
                else if (k % 3 == 0) d.Status = DeliveryStatuses.Delivered;
                db.Deliveries.Add(d);
            }
            return Task.CompletedTask;
        }, ct);
    }

    private static Delivery Sent(Notification n, string channel, string lang, DateTimeOffset at) => new()
    {
        Id = Guid.CreateVersion7(), NotificationId = n.Id, UserId = n.UserId, EventKey = n.EventKey, Channel = channel, Language = lang is "ar" ? "ar" : "en",
        Status = DeliveryStatuses.Sent, Frequency = Frequencies.Immediate, Attempts = 1, CreatedAt = at, UpdatedAt = at.AddMinutes(1),
        ProviderMessageId = $"seed-{n.Id:N}",
    };

    /// <summary>The catalogue table mirrors the code registry (platform-wide; later modules' events appear on their next start).</summary>
    internal static async Task UpsertCatalogueAsync(NtfDbContext db, CancellationToken ct)
    {
        foreach (var e in NotificationEventCatalog.All)
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO ntf.event_type (key, category, default_channels, mandatory, placeholders, sensitivity, owner_module)
                VALUES ({e.Key}, {e.Category}, {e.DefaultChannels}, {e.Mandatory}, {JsonSerializer.Serialize(e.Placeholders)}::jsonb, {e.Sensitivity}, {e.OwnerModule})
                ON CONFLICT (key) DO UPDATE SET category = EXCLUDED.category, default_channels = EXCLUDED.default_channels, mandatory = EXCLUDED.mandatory,
                    placeholders = EXCLUDED.placeholders, sensitivity = EXCLUDED.sensitivity, owner_module = EXCLUDED.owner_module
                """, ct);
        }
    }
}
