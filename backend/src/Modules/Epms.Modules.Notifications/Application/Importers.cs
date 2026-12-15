using Epms.Kernel.Api;
using Epms.Kernel.Audit;
using Epms.Kernel.Data;
using Epms.Kernel.Imports;
using Epms.Kernel.Tenancy;
using Epms.Kernel.Time;
using Epms.Modules.Adm.Contracts;
using Epms.Modules.Iam.Contracts;
using Epms.Modules.Notifications.Contracts;
using Epms.Modules.Notifications.Domain;
using Epms.Modules.Notifications.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Notifications.Application;

/// <summary>
/// Notification templates (ADM-08, SDC-24, <c>ntf.templates</c>): bilingual subject and body per catalogue event and channel. A row that differs from
/// the current text adds the next template version (the first edit keeps the platform default as version 1, like the editor); placeholders are
/// checked against the event's list.
/// </summary>
internal sealed class TemplateImporter(NtfDbContext db, IUnitOfWork uow, IAuditWriter audit, IClock clock) : IImporter
{
    public string Key => "ntf.templates";
    public string LabelEn => "Notification templates";
    public string LabelAr => "قوالب الإشعارات";
    public string Permission => AdmPermissions.ConfigDocuments;

    public ImportSchema Schema { get; } = new(
    [
        new ImportField("event_key", "Event", "الحدث", true, ImportFieldType.Text, "attestation.assigned", 100),
        new ImportField("channel", "Channel", "القناة", true, ImportFieldType.Text, NotificationChannels.Email, 20),
        new ImportField("subject_en", "Subject (English)", "الموضوع (إنجليزي)", true, ImportFieldType.Text, "Please acknowledge {{document.title}}", 200),
        new ImportField("subject_ar", "Subject (Arabic)", "الموضوع (عربي)", true, ImportFieldType.Text, "يرجى الإقرار بـ {{document.title}}", 200),
        new ImportField("body_en", "Body (English)", "النص (إنجليزي)", true, ImportFieldType.Text, null, 8000),
        new ImportField("body_ar", "Body (Arabic)", "النص (عربي)", true, ImportFieldType.Text, null, 8000),
    ]);

    public IReadOnlyList<RowError> Validate(ImportRow row)
    {
        var def = NotificationEventCatalog.Find(row.Get("event_key") ?? "");
        if (def is null) return [new RowError("event_key", "event_not_found", "Unknown notification event.", "حدث إشعار غير معروف.")];
        if (!DefaultTemplates.Channels.Contains(row.Get("channel") ?? ""))
            return [new RowError("channel", "template_not_found", $"Channel must be one of: {string.Join(", ", DefaultTemplates.Channels)}.",
                $"يجب أن تكون القناة إحدى: {string.Join("، ", DefaultTemplates.Channels)}.")];
        var unknown = Placeholders.Unknown([row.Get("subject_en"), row.Get("subject_ar"), row.Get("body_en"), row.Get("body_ar")], def.Placeholders);
        return unknown.Count > 0
            ? [new RowError("body_en", "unknown_placeholder", $"Placeholders this event doesn't have: {string.Join(", ", unknown)}",
                $"عناصر نائبة غير متاحة لهذا الحدث: {string.Join("، ", unknown)}")]
            : [];
    }

    public string NaturalKey(ImportRow row) => $"{row.Get("event_key")}|{row.Get("channel")}";

    private async Task<TemplateText> CurrentAsync(string eventKey, string channel, CancellationToken ct)
    {
        var t = await db.Templates.AsNoTracking().Where(x => x.EventKey == eventKey && x.Channel == channel).OrderByDescending(x => x.Version).FirstOrDefaultAsync(ct);
        if (t is not null) return new TemplateText(t.SubjectEn, t.SubjectAr, t.BodyEn, t.BodyAr);
        var d = DefaultTemplates.For(eventKey, channel);
        return new TemplateText(d.SubjectEn, d.SubjectAr, d.BodyEn, d.BodyAr);
    }

    private static TemplateText Text(ImportRow r) => new(r.Get("subject_en")!, r.Get("subject_ar")!, r.Get("body_en")!, r.Get("body_ar")!);

    public async Task<IReadOnlyDictionary<string, RowOutcome>> ClassifyAsync(IReadOnlyList<ImportRow> rows, CancellationToken ct)
    {
        var result = new Dictionary<string, RowOutcome>();
        foreach (var r in rows)
        {
            var stored = await db.Templates.AsNoTracking().AnyAsync(x => x.EventKey == r.Get("event_key") && x.Channel == r.Get("channel"), ct);
            var same = await CurrentAsync(r.Get("event_key")!, r.Get("channel")!, ct) == Text(r);
            result[NaturalKey(r)] = same ? RowOutcome.Unchanged : stored ? RowOutcome.Update : RowOutcome.Create;
        }
        return result;
    }

    public Task<ImportApplyResult> ApplyAsync(IReadOnlyList<ImportRow> chunk, CancellationToken ct) => uow.ExecuteAsync(async c =>
    {
        int created = 0, updated = 0, unchanged = 0;
        foreach (var r in chunk)
        {
            var (eventKey, channel, text) = (r.Get("event_key")!, r.Get("channel")!, Text(r));
            var current = await CurrentAsync(eventKey, channel, c);
            if (current == text) { unchanged++; continue; }
            var version = await db.Templates.Where(x => x.EventKey == eventKey && x.Channel == channel).MaxAsync(x => (int?)x.Version, c) ?? 0;
            var now = clock.UtcNow;
            if (version == 0)
            {
                var d = DefaultTemplates.For(eventKey, channel);
                db.Templates.Add(new Template { Id = Guid.CreateVersion7(), EventKey = eventKey, Channel = channel, Version = 1, SubjectEn = d.SubjectEn,
                    SubjectAr = d.SubjectAr, BodyEn = d.BodyEn, BodyAr = d.BodyAr, IsDefault = true, UpdatedAt = now });
                version = 1;
                created++;
            }
            else updated++;
            db.Templates.Add(new Template { Id = Guid.CreateVersion7(), EventKey = eventKey, Channel = channel, Version = version + 1, SubjectEn = text.SubjectEn.Trim(),
                SubjectAr = text.SubjectAr.Trim(), BodyEn = text.BodyEn, BodyAr = text.BodyAr, UpdatedAt = now });
            audit.Record("ntf.template.updated", "ntf.template", $"{eventKey}/{channel}", new { current.SubjectEn, current.SubjectAr },
                new { Version = version + 1, text.SubjectEn, text.SubjectAr, imported = true });
            await db.SaveChangesAsync(c);
        }
        return new ImportApplyResult(created, updated, unchanged);
    }, ct);
}

/// <summary>
/// Notification preferences (NTF-03, <c>ntf.preferences</c>): one row per person, category and channel, for moving people's settings from a previous
/// system. Same rules as the preferences screen: mandatory categories stay on and immediate by e-mail and in-app, only enabled channels.
/// Needs users.manage (it changes other people's settings).
/// </summary>
internal sealed class PreferenceImporter(NtfDbContext db, IUnitOfWork uow, IUserDirectory users, ChannelRegistry channels, ITenantContext tenant, IClock clock,
    IAuditWriter audit) : IImporter, IImportBatchRules
{
    public string Key => "ntf.preferences";
    public string LabelEn => "Notification preferences";
    public string LabelAr => "تفضيلات الإشعارات";
    public string Permission => IamPermissions.UsersManage;

    public ImportSchema Schema { get; } = new(
    [
        new ImportField("email", "User e-mail", "بريد المستخدم", true, ImportFieldType.Email, "sara.alqahtani@nour.example", 254),
        new ImportField("category", "Category", "الفئة", true, ImportFieldType.Text, NotificationCategories.Publication, 40),
        new ImportField("channel", "Channel", "القناة", true, ImportFieldType.Text, NotificationChannels.Email, 20),
        new ImportField("enabled", "On", "مفعّل", true, ImportFieldType.Boolean, "yes", 5),
        new ImportField("frequency", "Frequency (immediate or digest)", "التكرار (immediate أو digest)", false, ImportFieldType.Text, Frequencies.Immediate, 20),
    ]);

    private static string Frequency(ImportRow r) => r.Get("frequency")?.ToLowerInvariant() ?? Frequencies.Immediate;
    private static string Lower(string? s) => (s ?? "").Trim().ToLowerInvariant();

    public IReadOnlyList<RowError> Validate(ImportRow row) => [];

    public string NaturalKey(ImportRow row) => $"{Lower(row.Get("email"))}|{Lower(row.Get("category"))}|{Lower(row.Get("channel"))}";

    private async Task<Dictionary<string, Guid>> PeopleAsync(IEnumerable<ImportRow> rows, CancellationToken ct)
    {
        var result = new Dictionary<string, Guid>(StringComparer.OrdinalIgnoreCase);
        foreach (var email in rows.Select(r => Lower(r.Get("email"))).Distinct())
            if ((await users.FindAsync(email, 5, ct)).FirstOrDefault(u => u.Email.Equals(email, StringComparison.OrdinalIgnoreCase)) is { } u) result[email] = u.Id;
        return result;
    }

    public async Task<IReadOnlyList<(int RowNo, RowError Error)>> ValidateBatchAsync(IReadOnlyList<ImportRow> rows, CancellationToken ct)
    {
        var errors = new List<(int, RowError)>();
        var people = await PeopleAsync(rows, ct);
        var enabled = await channels.EnabledAsync(tenant.TenantId, ct);
        foreach (var r in rows)
        {
            if (!people.ContainsKey(Lower(r.Get("email"))))
                errors.Add((r.RowNo, new RowError("email", "user_not_found", "No user has this e-mail.", "لا يوجد مستخدم بهذا البريد.")));
            var problems = PreferenceRules.Validate([(Lower(r.Get("category")), Lower(r.Get("channel")), ImportValues.Bool(r.Get("enabled")) ?? false, Frequency(r))], enabled);
            foreach (var code in problems.Values.SelectMany(v => v))
                errors.Add((r.RowNo, code switch
                {
                    "unknown_category" => new RowError("category", code, $"Category must be one of: {string.Join(", ", NotificationCategories.Configurable)}.",
                        $"يجب أن تكون الفئة إحدى: {string.Join("، ", NotificationCategories.Configurable)}."),
                    "channel_disabled" => new RowError("channel", code, "This channel isn't enabled for the organization.", "هذه القناة غير مفعّلة للمؤسسة."),
                    "unknown_frequency" => new RowError("frequency", code, "Use immediate or digest.", "استخدم immediate أو digest."),
                    _ => new RowError("enabled", code, "This category is mandatory: e-mail and in-app stay on and immediate.",
                        "هذه الفئة إلزامية: يبقى البريد والإشعار داخل التطبيق مفعّلين وفوريين."),
                }));
        }
        return errors;
    }

    public async Task<IReadOnlyDictionary<string, RowOutcome>> ClassifyAsync(IReadOnlyList<ImportRow> rows, CancellationToken ct)
    {
        var people = await PeopleAsync(rows, ct);
        var ids = people.Values.ToList();
        var stored = await db.Preferences.AsNoTracking().Where(p => ids.Contains(p.UserId)).ToListAsync(ct);
        return rows.ToDictionary(NaturalKey, r =>
        {
            var p = stored.FirstOrDefault(x => x.UserId == people.GetValueOrDefault(Lower(r.Get("email"))) && x.Category == Lower(r.Get("category")) && x.Channel == Lower(r.Get("channel")));
            return p is null ? RowOutcome.Create : p.Enabled == ImportValues.Bool(r.Get("enabled")) && p.Frequency == Frequency(r) ? RowOutcome.Unchanged : RowOutcome.Update;
        });
    }

    public Task<ImportApplyResult> ApplyAsync(IReadOnlyList<ImportRow> chunk, CancellationToken ct) => uow.ExecuteAsync(async c =>
    {
        int created = 0, updated = 0, unchanged = 0;
        var people = await PeopleAsync(chunk, c);
        var now = clock.UtcNow;
        foreach (var r in chunk)
        {
            var (user, category, channel, on) = (people[Lower(r.Get("email"))], Lower(r.Get("category")), Lower(r.Get("channel")), ImportValues.Bool(r.Get("enabled"))!.Value);
            var p = await db.Preferences.FirstOrDefaultAsync(x => x.UserId == user && x.Category == category && x.Channel == channel, c);
            if (p is null)
            {
                db.Preferences.Add(new Preference { UserId = user, Category = category, Channel = channel, Enabled = on, Frequency = Frequency(r), UpdatedAt = now });
                created++;
            }
            else if (p.Enabled == on && p.Frequency == Frequency(r)) { unchanged++; continue; }
            else { p.Enabled = on; p.Frequency = Frequency(r); p.UpdatedAt = now; updated++; }
            await db.SaveChangesAsync(c);
        }
        audit.Record("ntf.preferences.imported", "ntf.preference", "bulk", after: new { created, updated, unchanged });
        return new ImportApplyResult(created, updated, unchanged);
    }, ct);
}
