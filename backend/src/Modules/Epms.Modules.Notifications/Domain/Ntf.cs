using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Epms.Kernel.Data;
using Epms.Modules.Notifications.Contracts;

namespace Epms.Modules.Notifications.Domain;

public sealed class EventTypeRow
{
    public string Key { get; set; } = "";
    public string Category { get; set; } = "";
    public string[] DefaultChannels { get; set; } = [];
    public bool Mandatory { get; set; }
    public string Placeholders { get; set; } = "[]";
    public string Sensitivity { get; set; } = "title_only";
    public string OwnerModule { get; set; } = "";
}

public sealed class Template : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public string EventKey { get; set; } = "";
    public string Channel { get; set; } = NotificationChannels.Email;
    public int Version { get; set; }
    public string SubjectEn { get; set; } = "";
    public string SubjectAr { get; set; } = "";
    public string BodyEn { get; set; } = "";
    public string BodyAr { get; set; } = "";
    public bool IsDefault { get; set; }
    public Guid? UpdatedBy { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class Preference : ITenantOwned
{
    public Guid TenantId { get; set; }
    public Guid UserId { get; set; }
    public string Category { get; set; } = "";
    public string Channel { get; set; } = "";
    public bool Enabled { get; set; }
    public string Frequency { get; set; } = Frequencies.Immediate;
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class Notification : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid UserId { get; set; }
    public string EventKey { get; set; } = "";
    public string Category { get; set; } = "";
    public string? ObjectType { get; set; }
    public string? ObjectId { get; set; }
    public string TitleEn { get; set; } = "";
    public string TitleAr { get; set; } = "";
    public string Icon { get; set; } = "bell";
    public string Tone { get; set; } = "t-navy";
    public string DeepLink { get; set; } = "";
    public DateTimeOffset? ReadAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public string DedupKey { get; set; } = "";
    /// <summary>False when the user turned in-app off for the category: the item exists for its deliveries but isn't listed.</summary>
    public bool InApp { get; set; } = true;
    /// <summary>The caller's placeholder values (JSON object), limited to the event's allowed keys.</summary>
    public string Data { get; set; } = "{}";
}

public sealed class Delivery : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid NotificationId { get; set; }
    public Guid UserId { get; set; }
    public string EventKey { get; set; } = "";
    public string Channel { get; set; } = "";
    public string Language { get; set; } = "en";
    public string Status { get; set; } = DeliveryStatuses.Queued;
    public string Frequency { get; set; } = Frequencies.Immediate;
    public string? ProviderMessageId { get; set; }
    public int Attempts { get; set; }
    public string? LastError { get; set; }
    public Guid? DigestBatchId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class DigestBatch : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid UserId { get; set; }
    public DateOnly ScheduledFor { get; set; }
    public DateTimeOffset? SentAt { get; set; }
}

public sealed class SenderDomain : ITenantOwned
{
    public Guid TenantId { get; set; }
    public string Domain { get; set; } = "";
    public bool SpfOk { get; set; }
    public bool DkimOk { get; set; }
    public DateTimeOffset? VerifiedAt { get; set; }
    public DateTimeOffset? CheckedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public static class Frequencies
{
    public const string Immediate = "immediate", Digest = "digest";
}

public static class DeliveryStatuses
{
    public const string Queued = "queued", Sent = "sent", Delivered = "delivered", Bounced = "bounced", Failed = "failed", Suppressed = "suppressed";
}

/// <summary>Recipient language (NTF-02): the user's preference, else the tenant default, else English.</summary>
public static class RecipientLanguage
{
    public static string Resolve(string? preferred, string? tenantDefault) =>
        preferred is "en" or "ar" ? preferred : tenantDefault is "en" or "ar" ? tenantDefault : "en";
}

/// <summary>One cell of the preferences matrix as the router sees it.</summary>
public sealed record ChannelChoice(bool Enabled, string Frequency);

/// <summary>NTF-03 rules: defaults, mandatory categories and which channels a tenant has.</summary>
public static class PreferenceRules
{
    /// <summary>What applies to a category and channel, given the user's stored rows (none = the event's defaults, immediate).</summary>
    public static ChannelChoice Effective(string category, string channel, IEnumerable<Preference> stored, IReadOnlyCollection<string> defaultChannels)
    {
        if (NotificationCategories.IsMandatory(category) && channel is NotificationChannels.Email or NotificationChannels.InApp)
            return new ChannelChoice(true, Frequencies.Immediate);
        var row = stored.FirstOrDefault(p => p.Category == category && p.Channel == channel);
        if (row is not null) return new ChannelChoice(row.Enabled, row.Frequency);
        return new ChannelChoice(defaultChannels.Contains(channel), Frequencies.Immediate);
    }

    /// <summary>In-app always arrives immediately; the frequency only shapes e-mail (a digest is one e-mail a day).</summary>
    public static string FrequencyFor(string channel, ChannelChoice choice) => channel == NotificationChannels.InApp ? Frequencies.Immediate : choice.Frequency;

    /// <summary>Validates a matrix update. Returns error codes per "category.channel" key; empty = valid.</summary>
    public static Dictionary<string, string[]> Validate(IEnumerable<(string Category, string Channel, bool Enabled, string Frequency)> rows,
        IReadOnlyCollection<string> enabledChannels)
    {
        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        foreach (var r in rows)
        {
            var key = $"{r.Category}.{r.Channel}";
            if (!NotificationCategories.Configurable.Contains(r.Category)) errors[key] = ["unknown_category"];
            else if (!enabledChannels.Contains(r.Channel)) errors[key] = ["channel_disabled"];
            else if (r.Frequency is not (Frequencies.Immediate or Frequencies.Digest)) errors[key] = ["unknown_frequency"];
            else if (NotificationCategories.IsMandatory(r.Category) && r.Channel is NotificationChannels.Email or NotificationChannels.InApp
                     && (!r.Enabled || r.Frequency != Frequencies.Immediate)) errors[key] = ["mandatory_category"];
        }
        return errors;
    }
}

/// <summary><c>{{placeholder}}</c> parsing, validation and HTML-safe substitution.</summary>
public static partial class Placeholders
{
    [GeneratedRegex(@"\{\{\s*([a-zA-Z0-9_.]+)\s*\}\}")]
    private static partial Regex Token();

    public static IReadOnlyList<string> Find(string? text) =>
        text is null ? [] : Token().Matches(text).Select(m => m.Groups[1].Value).Distinct(StringComparer.Ordinal).ToList();

    /// <summary>Placeholders used in any of the texts that the event doesn't allow (save is blocked on any).</summary>
    public static IReadOnlyList<string> Unknown(IEnumerable<string?> texts, IReadOnlyCollection<string> allowed) =>
        texts.SelectMany(Find).Distinct(StringComparer.Ordinal).Where(p => !allowed.Contains(p)).ToList();

    /// <summary>Plain-text substitution (subjects, in-app titles, the text part). Missing values render empty.</summary>
    public static string RenderText(string text, IReadOnlyDictionary<string, string> values) =>
        Token().Replace(text, m => values.GetValueOrDefault(m.Groups[1].Value) ?? "");

    /// <summary>HTML substitution: every value is HTML-encoded, so a title can never inject markup.</summary>
    public static string RenderHtml(string html, IReadOnlyDictionary<string, string> values) =>
        Token().Replace(html, m => WebUtility.HtmlEncode(values.GetValueOrDefault(m.Groups[1].Value) ?? ""));
}

/// <summary>The body format of templates: paragraphs, <c>**bold**</c>, <c>[text](url)</c> and "- " lists. The source is encoded first.</summary>
public static partial class TemplateMarkdown
{
    [GeneratedRegex(@"\*\*(.+?)\*\*")]
    private static partial Regex Bold();

    [GeneratedRegex(@"\[([^\]]+)\]\(([^)\s]+)\)")]
    private static partial Regex Link();

    public static string ToHtml(string source, string linkStyle = "")
    {
        var sb = new StringBuilder();
        var blocks = source.Replace("\r\n", "\n").Split("\n\n", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var block in blocks)
        {
            var lines = block.Split('\n', StringSplitOptions.TrimEntries);
            if (lines.All(l => l.StartsWith("- ", StringComparison.Ordinal)))
            {
                sb.Append("<ul>");
                foreach (var l in lines) sb.Append("<li>").Append(Inline(l[2..], linkStyle)).Append("</li>");
                sb.Append("</ul>");
            }
            else sb.Append("<p>").Append(string.Join("<br>", lines.Select(l => Inline(l, linkStyle)))).Append("</p>");
        }
        return sb.ToString();
    }

    private static string Inline(string text, string linkStyle)
    {
        var s = WebUtility.HtmlEncode(text);
        s = Bold().Replace(s, "<strong>$1</strong>");
        // Only http(s) links and placeholders: no javascript: URLs.
        s = Link().Replace(s, m =>
        {
            var url = m.Groups[2].Value;
            return url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                   || url.StartsWith("{{", StringComparison.Ordinal)
                ? $"<a href=\"{url}\"{(linkStyle.Length > 0 ? $" style=\"{linkStyle}\"" : "")}>{m.Groups[1].Value}</a>"
                : m.Groups[1].Value;
        });
        return s;
    }

    /// <summary>The text part of an e-mail: markup markers dropped, links as "text (url)".</summary>
    public static string ToText(string source) => Link().Replace(Bold().Replace(source, "$1"), "$1 ($2)");
}

/// <summary>NTF-04: a recipient who can't see the object gets a generic title instead.</summary>
public static class TitleRule
{
    public const string GenericEn = "A document requires your attention", GenericAr = "وثيقة تتطلب انتباهك";

    public static (string En, string Ar) For(NotificationObjectInfo? info, bool canSee) =>
        info is null || !canSee ? (GenericEn, GenericAr) : (info.TitleEn, string.IsNullOrWhiteSpace(info.TitleAr) ? info.TitleEn : info.TitleAr);
}

/// <summary>Digest timing (NTF-03): one e-mail at 08:00 tenant time on a working day.</summary>
public static class DigestClock
{
    public static readonly TimeOnly SendAt = new(8, 0);

    /// <summary>The day a digest item raised at <paramref name="localNow"/> goes out: today if it's a working day before 08:00, else the next working day.</summary>
    public static DateOnly SendDate(DateTimeOffset localNow, Func<DateOnly, bool> isWorkingDay)
    {
        var day = DateOnly.FromDateTime(localNow.DateTime);
        if (isWorkingDay(day) && TimeOnly.FromDateTime(localNow.DateTime) < SendAt) return day;
        do day = day.AddDays(1); while (!isWorkingDay(day));
        return day;
    }

    /// <summary>The digest job may send a batch due on <paramref name="scheduled"/> once it's that day at 08:00 or later.</summary>
    public static bool IsDue(DateOnly scheduled, DateTimeOffset localNow) =>
        DateOnly.FromDateTime(localNow.DateTime) > scheduled
        || (DateOnly.FromDateTime(localNow.DateTime) == scheduled && TimeOnly.FromDateTime(localNow.DateTime) >= SendAt);
}

public static class EmailMask
{
    /// <summary><c>sara.alqahtani@nour.sa</c> → <c>s***@nour.sa</c> (delivery log, SDC-22).</summary>
    public static string Of(string? email)
    {
        if (string.IsNullOrWhiteSpace(email)) return "";
        var at = email.IndexOf('@');
        return at <= 0 ? "***" : $"{email[0]}***{email[at..]}";
    }
}
