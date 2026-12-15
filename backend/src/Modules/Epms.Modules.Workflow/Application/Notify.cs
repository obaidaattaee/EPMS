using Epms.Kernel.Notifications;
using Epms.Kernel.Tenancy;
using Epms.Modules.Adm.Contracts;
using Epms.Modules.Iam.Contracts;
using Epms.Modules.Workflow.Contracts;
using Epms.Modules.Workflow.Domain;

namespace Epms.Modules.Workflow.Application;

/// <summary>
/// Raises <c>workflow.*</c> notifications (M07) inside the engine's transaction. Recipients are grouped by language so dates, step names and
/// decision words arrive in each person's language (M07 follow-up O4). The document is the object (title redaction); the link opens the task.
/// </summary>
internal sealed class WfNotifier(INotifier notifier, IUserDirectory users, ITenantCalendar calendar, ITenantContext tenant)
{
    public async Task RaiseAsync(string eventKey, IEnumerable<Guid> recipients, SubjectFacts facts, string? taskCode,
        Func<string, Dictionary<string, string>> placeholders, string dedupKey, CancellationToken ct)
    {
        var ids = recipients.Distinct().ToList();
        if (ids.Count == 0) return;
        var obj = new NotificationObject(facts.NotificationObjectType, facts.NotificationObjectId, taskCode is null ? null : $"approval:{taskCode}");
        var people = (await users.GetManyAsync(ids, ct)).ToDictionary(p => p.Id);
        var fallback = tenant.Tenant?.DefaultLanguage == "ar" ? "ar" : "en";
        foreach (var group in ids.GroupBy(id => people.TryGetValue(id, out var p) && p.PreferredLanguage is "ar" or "en" ? p.PreferredLanguage! : fallback))
        {
            var values = placeholders(group.Key);
            values.TryAdd("version", facts.Label ?? "");
            // A subject that isn't a document (an exception) has no title source in M07: name it here, "EXC-0048 Business class…" (FS-M07-2).
            if (facts.NotificationObjectType != "document")
            {
                values["subject.title_en"] = $"{facts.DisplayId} {facts.TitleEn}".Trim();
                values["subject.title_ar"] = $"{facts.DisplayId} {(string.IsNullOrWhiteSpace(facts.TitleAr) ? facts.TitleEn : facts.TitleAr)}".Trim();
            }
            await notifier.RaiseAsync(new NotificationRequest(eventKey, group.ToList(), obj, values, dedupKey), ct);
        }
    }

    public string Date(DateTimeOffset? at, string lang) =>
        at is { } a ? calendar.Format(SlaMath.LocalDay(a, calendar.TimeZone), lang) : "";

    public static string Step(StepRun run, string lang) => lang == "ar" ? run.NameAr : run.NameEn;

    public static string DecisionWord(string decision, string lang) => (decision, lang) switch
    {
        (Decisions.Approve, "ar") => "اعتماد",
        (Decisions.Reject, "ar") => "رفض",
        (Decisions.Return, "ar") => "إعادة للتعديل",
        (Decisions.Info, "ar") => "طلب معلومات",
        (Decisions.Approve, _) => "Approved",
        (Decisions.Reject, _) => "Rejected",
        (Decisions.Return, _) => "Returned for changes",
        _ => "Information requested",
    };

    public async Task<string> NameAsync(Guid userId, string lang, CancellationToken ct) =>
        (await users.GetAsync(userId, ct))?.DisplayName(lang) ?? "";
}
