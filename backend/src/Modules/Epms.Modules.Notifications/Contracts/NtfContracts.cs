using Epms.Kernel.Events;
using Epms.Kernel.Notifications;

namespace Epms.Modules.Notifications.Contracts;

/// <summary>Preference categories (rows of the preferences matrix).</summary>
public static class NotificationCategories
{
    public const string Attestation = "attestation", Approval = "approval", Publication = "publication", Exception = "exception",
        Mention = "mention", Review = "review", System = "system";

    /// <summary>Rows of the preferences screen, in order. "system" isn't user-configurable (always in-app and e-mail, immediate).</summary>
    public static readonly string[] Configurable = [Attestation, Approval, Publication, Exception, Mention, Review];

    /// <summary>NTF-03: these can't be silenced (e-mail and in-app forced on, always immediate).</summary>
    public static readonly string[] Mandatory = [Attestation, Approval];

    public static bool IsMandatory(string category) => Mandatory.Contains(category) || category == System;
}

public static class NotificationChannels
{
    public const string Email = "email", InApp = "inapp", Teams = "teams", Slack = "slack", Push = "push", Sms = "sms";
    public static readonly string[] All = [Email, InApp, Teams, Slack, Push, Sms];
}

/// <summary>One catalogue event (code-registered, not tenant-editable). <see cref="Placeholders"/> lists what templates may use.</summary>
public sealed record NotificationEventDefinition(string Key, string Category, string[] DefaultChannels, string[] Placeholders, string Icon, string Tone,
    string OwnerModule, string Sensitivity = "title_only")
{
    public bool Mandatory => NotificationCategories.IsMandatory(Category);
}

/// <summary>
/// The event catalogue (M07 §11). Placeholders every event gets: <c>user.first_name</c>, <c>user.name</c>, <c>tenant.name</c>, <c>deep_link</c>.
/// Object placeholders (<c>document.title</c>, <c>document.id</c>) come from the object source and are redacted per recipient (NTF-04).
/// </summary>
public static class NotificationEventCatalog
{
    public static readonly string[] Common = ["user.first_name", "user.name", "tenant.name", "deep_link"];
    private static readonly string[] Doc = ["document.title", "document.id"];

    private static readonly Dictionary<string, NotificationEventDefinition> Events = new(StringComparer.Ordinal);

    static NotificationEventCatalog()
    {
        string[] both = [NotificationChannels.Email, NotificationChannels.InApp];
        void Add(string key, string category, string icon, string tone, string owner, params string[] extra) =>
            Register(new NotificationEventDefinition(key, category, both, [.. Common, .. extra], icon, tone, owner));

        // M01 IAM-02: a sign-in from a device not seen before (device label, IP and time only).
        Add("auth.new_device", NotificationCategories.System, "monitor-smartphone", "t-amber", "M01", ["device", "ip", "signed_in_at"]);
        // M05 WF-06 (G-M05-3): the nightly hash check found frozen content that no longer matches its stored hash.
        Add("version.hash_mismatch", NotificationCategories.System, "shield-alert", "t-red", "M05", [.. Doc, "version"]);
        // M02 BR-12 (G-M02-3): a unit head left; organisation administrators name a new one (approvals go to the next head up meanwhile).
        Add("org.head_vacant", NotificationCategories.System, "user-round-x", "t-amber", "M02", ["unit.code", "unit.name", "unit.name_ar", "head.name", "head.name_ar"]);
        Add("attestation.assigned", NotificationCategories.Attestation, "pen-line", "t-navy", "M10", [.. Doc, "due_date"]);
        Add("attestation.reminder", NotificationCategories.Attestation, "alarm-clock", "t-amber", "M10", [.. Doc, "due_date", "days_left"]);
        Add("attestation.overdue_escalation", NotificationCategories.Attestation, "alarm-clock", "t-red", "M10", [.. Doc, "employee.name", "days_overdue"]);
        Add("attestation.team_reminder", NotificationCategories.Attestation, "bell-ring", "t-amber", "M10", [.. Doc, "due_date", "note", "open_count"]);
        Add("attestation.declined", NotificationCategories.Attestation, "circle-x", "t-red", "M10", [.. Doc, "employee.name", "reason"]);
        Add("quiz.failed_max_attempts", NotificationCategories.Attestation, "list-checks", "t-red", "M11", [.. Doc, "employee.name", "score", "attempts"]);
        Add("attestation.disciplinary", NotificationCategories.Attestation, "shield-alert", "t-red", "M10", [.. Doc, "employee.name"]);
        Add("workflow.task.assigned", NotificationCategories.Approval, "stamp", "t-amber", "M08", [.. Doc, "version", "step", "due_date"]);
        Add("workflow.task.reminder", NotificationCategories.Approval, "alarm-clock", "t-amber", "M08", [.. Doc, "version", "step", "due_date"]);
        Add("workflow.task.escalated", NotificationCategories.Approval, "alarm-clock", "t-red", "M08", [.. Doc, "version", "step", "assignee.name"]);
        Add("workflow.decision_recorded", NotificationCategories.Approval, "stamp", "t-green", "M08", [.. Doc, "version", "decision", "actor.name"]);
        Add("workflow.info_requested", NotificationCategories.Approval, "message-circle", "t-violet", "M08", [.. Doc, "version", "actor.name"]);
        Add("workflow.returned", NotificationCategories.Approval, "undo-2", "t-amber", "M08", [.. Doc, "version", "actor.name"]);
        Add("workflow.approved", NotificationCategories.Approval, "circle-check", "t-green", "M08", [.. Doc, "version"]);
        Add("workflow.unassignable", NotificationCategories.Approval, "user-round-x", "t-red", "M08", [.. Doc, "version", "step"]);
        Add("document.published", NotificationCategories.Publication, "refresh-cw", "t-sky", "M09", [.. Doc, "version"]);
        Add("document.retired", NotificationCategories.Publication, "archive", "t-slate", "M09", [.. Doc, "version"]);
        Add("review.due", NotificationCategories.Review, "calendar-clock", "t-amber", "M13", [.. Doc, "due_date"]);
        Add("review.overdue", NotificationCategories.Review, "calendar-clock", "t-red", "M13", [.. Doc, "days_overdue"]);
        Add("review.escalated", NotificationCategories.Review, "flag", "t-red", "M13", [.. Doc, "owner.name", "days_overdue"]);
        Add("review.owner_assigned", NotificationCategories.Review, "user-round-check", "t-teal", "M13", [.. Doc, "previous_owner.name", "due_date"]);
        Add("review.owner_released", NotificationCategories.Review, "user-round-check", "t-slate", "M13", [.. Doc, "new_owner.name"]);
        Add("review.owner_unresolved", NotificationCategories.Review, "user-round-x", "t-red", "M13", [.. Doc, "previous_owner.name"]);
        Add("exception.submitted", NotificationCategories.Exception, "file-warning", "t-amber", "M14", [.. Doc, "exception.id", "requester.name"]);
        Add("exception.decided", NotificationCategories.Exception, "file-check-2", "t-green", "M14", [.. Doc, "exception.id", "decision"]);
        Add("exception.expiring", NotificationCategories.Exception, "hourglass", "t-amber", "M14", [.. Doc, "exception.id", "expires_on"]);
        Add("exception.expired", NotificationCategories.Exception, "hourglass", "t-red", "M14", [.. Doc, "exception.id"]);
        Add("framework.version_imported", NotificationCategories.Review, "landmark", "t-violet", "M15", [.. Doc, "framework.name", "framework.version", "change_count"]);
        Add("mention.created", NotificationCategories.Mention, "message-circle", "t-violet", "M04", [.. Doc, "actor.name", "clause.number"]);
        Add("campaign.launched", NotificationCategories.Attestation, "megaphone", "t-navy", "M11", ["campaign.name", "due_date", "document_count"]);
        Add("campaign.escalation", NotificationCategories.Attestation, "circle-arrow-up", "t-red", "M10", ["campaign.name", "people_count", "names"]);
        Add("question.asked", NotificationCategories.Mention, "message-circle-question", "t-violet", "M12", [.. Doc, "employee.name", "clause.number", "question"]);
        Add("question.answered", NotificationCategories.Mention, "message-circle-reply", "t-green", "M12", [.. Doc, "actor.name"]);
        // M16 speak-up: content-free by design (SDC-13) — a case reference only, never the category, description, document or reporter.
        Add("violation.received", NotificationCategories.System, "siren", "t-red", "M16", ["case.ref", "case.hint"]);
        Add("violation.assigned", NotificationCategories.System, "siren", "t-violet", "M16", ["case.ref"]);
        Add("violation.reporter_message", NotificationCategories.System, "message-circle", "t-violet", "M16", ["case.ref"]);
        Add("violation.status_changed", NotificationCategories.System, "siren", "t-slate", "M16", ["case.key"]);
        // M17 scheduled reports: the report name and period only, never rows or titles (SDC-13); the file is behind the link.
        Add("report.delivered", NotificationCategories.System, "file-bar-chart", "t-sky", "M17", ["report.name", "period"]);
        Add("report.export_ready", NotificationCategories.System, "download", "t-green", "M17", ["report.name"]);
        Add("report.attention_reminder", NotificationCategories.Review, "bell-ring", "t-amber", "M17", ["count"]);
        Add("owner.transferred", NotificationCategories.System, "user-round-check", "t-teal", "M03", [.. Doc, "previous_owner.name"]);
        // M19 platform: TEN-09 operator access requests and TEN-05 quota thresholds (tenant admins; no content).
        Add("operator.access_requested", NotificationCategories.System, "headset", "t-violet", "M19", ["operator.name", "reason", "window_hours"]);
        Add("quota.threshold", NotificationCategories.System, "gauge", "t-amber", "M19", ["quota.kind", "pct"]);
        // M18 audit and evidence: no document content; the pack name and dates only (the files are behind the signed link).
        Add("audit.chain_broken", NotificationCategories.System, "link-2-off", "t-red", "M18", ["seq"]);
        Add("evidence.pack_ready", NotificationCategories.System, "package-check", "t-green", "M18", ["pack.name"]);
        Add("elevated.requested", NotificationCategories.System, "key-square", "t-violet", "M18", ["grantee.name", "requester.name", "days"]);
        Add("elevated.granted", NotificationCategories.System, "key-square", "t-violet", "M18", ["ends_on"]);
    }

    /// <summary>Later modules add their own events at startup (idempotent by key).</summary>
    public static void Register(NotificationEventDefinition definition) => Events[definition.Key] = definition;

    public static NotificationEventDefinition? Find(string key) => Events.GetValueOrDefault(key);
    public static NotificationEventDefinition Get(string key) => Find(key) ?? throw new InvalidOperationException($"Unknown notification event '{key}'.");
    public static IReadOnlyCollection<NotificationEventDefinition> All => Events.Values.OrderBy(e => e.Key, StringComparer.Ordinal).ToList();
}

/// <summary>A message rendered for one recipient in one language. Never holds document content (SDC-13): titles and the link only.</summary>
public sealed record RenderedMessage(string EventKey, string Language, string Subject, string Html, string Text, string Title, string DeepLink,
    string Icon, string Tone, bool IsTest = false);

public sealed record NotificationRecipient(Guid UserId, string Name, string? Email, string Language);

public sealed record ChannelSendResult(bool Success, string? ProviderMessageId = null, string? Error = null, bool Permanent = false);

/// <summary>
/// Extension point for delivery channels (doc 14): e-mail and in-app here; Teams and Slack in M20; push in M21. Implementations must pass
/// the channel contract kit in <c>Epms.Modules.Notifications.Tests</c> (never send content beyond the rendered title and link; idempotent per
/// delivery id; report failures instead of throwing).
/// </summary>
public interface INotificationChannel
{
    string Key { get; }
    Task<bool> IsEnabledAsync(Guid tenantId, CancellationToken ct);
    Task<ChannelSendResult> SendAsync(Guid deliveryId, RenderedMessage message, NotificationRecipient recipient, CancellationToken ct);
}

/// <summary>Builds links that open the exact screen after sign-in (NTF-05).</summary>
public interface IDeepLinkBuilder
{
    /// <summary>Absolute link on the tenant's host, e.g. <c>https://nour.epms.app/approvals/123</c>.</summary>
    string For(NotificationObject obj);
    /// <summary>The path part only, e.g. <c>/approvals/123</c>.</summary>
    string PathFor(NotificationObject obj);
}

/// <summary>What a notification may say about its object to one recipient.</summary>
public sealed record NotificationObjectInfo(string TitleEn, string TitleAr, IReadOnlyDictionary<string, string> Placeholders);

/// <summary>
/// Per object type: its title, its screen and whether a recipient may see the title (NTF-04). Documents are built in; other modules
/// (approvals, attestations, exceptions…) register theirs.
/// </summary>
public interface INotificationObjectSource
{
    string ObjectType { get; }
    Task<NotificationObjectInfo?> GetAsync(string id, CancellationToken ct);
    Task<bool> CanSeeTitleAsync(Guid userId, string id, CancellationToken ct);

    /// <summary>Batch form of <see cref="CanSeeTitleAsync"/> for fan-out and sending; sources with a cheaper set query override it.</summary>
    async Task<IReadOnlySet<Guid>> WhoCanSeeTitleAsync(IReadOnlyCollection<Guid> userIds, string id, CancellationToken ct)
    {
        var visible = new HashSet<Guid>();
        foreach (var u in userIds.Distinct()) if (await CanSeeTitleAsync(u, id, ct)) visible.Add(u);
        return visible;
    }

    string Path(string id, string? action);
}

[IntegrationEvent("Ntf.Delivered")]
public sealed record NotificationDelivered(Guid DeliveryId, Guid NotificationId, string Channel) : IntegrationEvent;

[IntegrationEvent("Ntf.Bounced")]
public sealed record NotificationBounced(Guid DeliveryId, Guid NotificationId, string Channel) : IntegrationEvent;

[IntegrationEvent("Ntf.Failed")]
public sealed record NotificationFailed(Guid DeliveryId, Guid NotificationId, string Channel) : IntegrationEvent;

/// <summary>Raised in the caller's transaction by <see cref="INotifier"/>; the fan-out runs after commit.</summary>
[IntegrationEvent("Ntf.NotificationRaised")]
public sealed record NotificationRaised(string EventKey, IReadOnlyList<Guid> RecipientUserIds, string? ObjectType, string? ObjectId, string? ObjectAction,
    IReadOnlyDictionary<string, string> Placeholders, string? DedupKey, Guid? ActorId) : IntegrationEvent;
