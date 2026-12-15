using System.Net;
using System.Text;
using Epms.Kernel.Notifications;
using Epms.Kernel.Tenancy;
using Epms.Modules.Lib.Contracts;
using Epms.Modules.Notifications.Contracts;
using Epms.Modules.Notifications.Domain;
using Microsoft.Extensions.Options;

namespace Epms.Modules.Notifications.Application;

/// <summary>Configuration section "Notifications".</summary>
public sealed class NtfOptions
{
    /// <summary>The web app on the tenant's host; <c>{tenant}</c> is the tenant slug.</summary>
    public string WebUrl { get; set; } = "https://{tenant}.epms.app";
    /// <summary>"smtp" (Mailpit locally, any relay) or "postmark" (HTTP API), chosen per region by configuration (INT-03).</summary>
    public string Provider { get; set; } = "smtp";
    public string SmtpHost { get; set; } = "localhost";
    public int SmtpPort { get; set; } = 1025;
    public bool SmtpStartTls { get; set; }
    public string? SmtpUser { get; set; }
    public string? SmtpPassword { get; set; }
    public string PostmarkUrl { get; set; } = "https://api.postmarkapp.com";
    public string? PostmarkToken { get; set; }
    /// <summary>The platform sender, used while a tenant's own domain isn't verified.</summary>
    public string PlatformSender { get; set; } = "no-reply@epms.app";
    public string SenderName { get; set; } = "EPMS";
    /// <summary>HMAC secrets of the delivery webhooks, per provider key.</summary>
    public Dictionary<string, string> WebhookSecrets { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Domains whose SPF and DKIM records the verification adapter accepts (substitute for a DNS check, see PROGRESS).</summary>
    public List<string> VerifiedDomains { get; set; } = [];
    public int MaxAttempts { get; set; } = 5;
}

internal sealed class DeepLinkBuilder(ITenantContext tenant, IOptions<NtfOptions> options, IEnumerable<INotificationObjectSource> sources) : IDeepLinkBuilder
{
    public string PathFor(NotificationObject obj)
    {
        var source = sources.FirstOrDefault(s => s.ObjectType == obj.Type);
        var path = source?.Path(obj.Id, obj.Action) ?? DefaultPath(obj);
        return path.StartsWith('/') ? path : "/" + path;
    }

    public string For(NotificationObject obj) => Base() + PathFor(obj);

    public string Base() => options.Value.WebUrl.Replace("{tenant}", tenant.Tenant?.Slug ?? "app", StringComparison.Ordinal).TrimEnd('/');

    /// <summary>Screens of objects whose module hasn't registered a source yet (M08+ add theirs).</summary>
    internal static string DefaultPath(NotificationObject obj) => obj.Type switch
    {
        "approval" or "workflow_task" => $"/approvals/{Uri.EscapeDataString(obj.Id)}",
        "attestation" => $"/acknowledgments?item={Uri.EscapeDataString(obj.Id)}",
        "campaign" => $"/campaigns/{Uri.EscapeDataString(obj.Id)}",
        "exception" => $"/exceptions/{Uri.EscapeDataString(obj.Id)}",
        "review" => $"/reviews?item={Uri.EscapeDataString(obj.Id)}",
        "violation_case" => $"/cases/{Uri.EscapeDataString(obj.Id)}",
        "violation_report" => "/requests?section=reports",
        "report_export" => $"/reports?export={Uri.EscapeDataString(obj.Id)}",
        _ => "/tasks",
    };
}

/// <summary>Documents (M03): title, screen and the NTF-04 visibility check through <see cref="IDocumentVisibility"/>.</summary>
internal sealed class DocumentObjectSource(IDocumentCatalogue catalogue, IDocumentVisibility visibility) : INotificationObjectSource
{
    public string ObjectType => "document";

    public async Task<NotificationObjectInfo?> GetAsync(string id, CancellationToken ct)
    {
        var d = await Find(id, ct);
        return d is null ? null : new NotificationObjectInfo(d.TitleEn ?? d.Code, d.TitleAr ?? d.TitleEn ?? d.Code,
            new Dictionary<string, string> { ["document.id"] = d.Code });
    }

    public async Task<bool> CanSeeTitleAsync(Guid userId, string id, CancellationToken ct)
    {
        var d = await Find(id, ct);
        return d is not null && await visibility.CanSeeAsync(userId, d.Id, ct);
    }

    public async Task<IReadOnlySet<Guid>> WhoCanSeeTitleAsync(IReadOnlyCollection<Guid> userIds, string id, CancellationToken ct)
    {
        var d = await Find(id, ct);
        return d is null ? new HashSet<Guid>() : await visibility.WhoCanSeeAsync(d.Id, userIds, ct);
    }

    public string Path(string id, string? action)
    {
        var code = Uri.EscapeDataString(id);
        if (action is null) return $"/documents/{code}";
        if (action.StartsWith("thread:", StringComparison.Ordinal)) return $"/documents/{code}/edit#thread-{Uri.EscapeDataString(action[7..])}";
        // Approval tasks (M08): the document is the object (title redaction), the link opens the task.
        if (action.StartsWith("approval:", StringComparison.Ordinal)) return $"/approvals/{Uri.EscapeDataString(action[9..])}";
        // Review cycles (M13): the link opens the outcome dialog of that cycle.
        if (action.StartsWith("review:", StringComparison.Ordinal)) return $"/reviews?modal=outcome&cycle={Uri.EscapeDataString(action[7..])}";
        return action switch
        {
            "edit" => $"/documents/{code}/edit",
            "versions" => $"/documents/{code}/versions",
            "translate" => $"/documents/{code}/translate",
            // M12: the owner's questions inbox and the asker's My questions.
            "questions" => $"/documents/questions?document={code}",
            "my-questions" => "/requests?section=questions",
            _ => $"/documents/{code}",
        };
    }

    private Task<DocumentInfo?> Find(string id, CancellationToken ct) =>
        Guid.TryParse(id, out var g) ? catalogue.GetAsync(g, ct) : catalogue.GetByCodeAsync(id, ct);
}

/// <summary>What the layout needs about the tenant.</summary>
public sealed record TenantLook(string NameEn, string NameAr, string PrimaryColor, string? LogoUrl);

/// <summary>
/// Renders one message for one recipient (NTF-02, NTF-04, SDC-13). Values come from three places, in this order of precedence:
/// the recipient (<c>user.*</c>), the object source (<c>document.*</c>, redacted when the recipient can't see it) and the link builder
/// (<c>deep_link</c>); the caller's placeholders fill only the event's other placeholders.
/// </summary>
public static class MessageRenderer
{
    /// <summary>Values the platform always fills itself; a caller's value for these is dropped (never stored, never rendered).</summary>
    public static readonly IReadOnlySet<string> Reserved = new HashSet<string>(StringComparer.Ordinal)
        { "user.first_name", "user.name", "tenant.name", "deep_link", "document.title", "document.id" };

    /// <summary>
    /// The title of an object no module registered a source for (an exception, a campaign…), given by the module that raised the event
    /// (FS-M07-2). Used only for such objects: a document's title always comes from its source and is redacted per recipient (NTF-04).
    /// </summary>
    public const string SubjectTitleEn = "subject.title_en", SubjectTitleAr = "subject.title_ar";

    /// <summary>The caller's values that the event allows and the platform doesn't fill itself (plus the subject title, see above).</summary>
    public static Dictionary<string, string> CallerValues(NotificationEventDefinition def, IReadOnlyDictionary<string, string>? values) =>
        (values ?? new Dictionary<string, string>())
            .Where(kv => (def.Placeholders.Contains(kv.Key) && !Reserved.Contains(kv.Key)) || kv.Key is SubjectTitleEn or SubjectTitleAr)
            .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);

    /// <summary>The caller's subject title as object info, for an object type without a source; null when the caller gave none.</summary>
    public static NotificationObjectInfo? CallerSubject(IReadOnlyDictionary<string, string>? values)
    {
        if (values is null || !values.TryGetValue(SubjectTitleEn, out var en) || string.IsNullOrWhiteSpace(en)) return null;
        var ar = values.TryGetValue(SubjectTitleAr, out var a) && !string.IsNullOrWhiteSpace(a) ? a : en;
        return new NotificationObjectInfo(en.Trim(), ar.Trim(), new Dictionary<string, string>());
    }

    public static Dictionary<string, string> Values(NotificationEventDefinition def, NotificationRecipient recipient, string lang, TenantLook tenant,
        string deepLink, NotificationObjectInfo? obj, bool canSeeTitle, IReadOnlyDictionary<string, string>? callerValues)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (k, v) in CallerValues(def, callerValues)) values[k] = v;
        var name = recipient.Name.Trim();
        values["user.name"] = name;
        values["user.first_name"] = name.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? name;
        values["tenant.name"] = lang == "ar" ? tenant.NameAr : tenant.NameEn;
        values["deep_link"] = deepLink;
        var (titleEn, titleAr) = TitleRule.For(obj, canSeeTitle);
        values["document.title"] = lang == "ar" ? titleAr : titleEn;
        values["document.id"] = canSeeTitle && obj?.Placeholders.TryGetValue("document.id", out var id) == true ? id : "";
        return values;
    }

    public static RenderedMessage Render(NotificationEventDefinition def, TemplateText template, string lang, IReadOnlyDictionary<string, string> values,
        TenantLook tenant, bool isTest = false)
    {
        var subjectSource = lang == "ar" ? template.SubjectAr : template.SubjectEn;
        var bodySource = lang == "ar" ? template.BodyAr : template.BodyEn;
        var subject = Placeholders.RenderText(subjectSource, values).Trim();
        if (isTest) subject = "[TEST] " + subject;
        var bodyHtml = Placeholders.RenderHtml(TemplateMarkdown.ToHtml(bodySource, $"color:{tenant.PrimaryColor}"), values);
        var html = Layout(lang, tenant, subject, bodyHtml, values["deep_link"]);
        var text = Placeholders.RenderText(TemplateMarkdown.ToText(bodySource), values) + "\n\n" + Strings(lang).Open + ": " + values["deep_link"]
                   + "\n\n" + Strings(lang).Footer;
        var title = Placeholders.RenderText(subjectSource, values).Trim();
        return new RenderedMessage(def.Key, lang, subject, html, text, title, values["deep_link"], def.Icon, def.Tone, isTest);
    }

    /// <summary>The daily digest: one e-mail listing every item (titles and links only).</summary>
    public static RenderedMessage RenderDigest(string lang, TenantLook tenant, string userName, IReadOnlyList<(string Title, string Link)> items, string inboxLink)
    {
        var s = Strings(lang);
        var subject = string.Format(s.DigestSubject, items.Count);
        var sb = new StringBuilder();
        sb.Append("<p>").Append(WebUtility.HtmlEncode(string.Format(s.DigestHello, userName.Split(' ')[0]))).Append("</p><ul>");
        foreach (var (title, link) in items)
            sb.Append("<li style=\"margin:0 0 8px\"><a href=\"").Append(WebUtility.HtmlEncode(link)).Append("\" style=\"color:").Append(tenant.PrimaryColor)
              .Append("\">").Append(WebUtility.HtmlEncode(title)).Append("</a></li>");
        sb.Append("</ul>");
        var text = string.Format(s.DigestHello, userName) + "\n\n" + string.Join("\n", items.Select(i => $"- {i.Title} ({i.Link})")) + "\n\n" + s.Footer;
        return new RenderedMessage("digest", lang, subject, Layout(lang, tenant, subject, sb.ToString(), inboxLink), text, subject, inboxLink, "bell", "t-navy");
    }

    private sealed record Copy(string Open, string Footer, string DigestSubject, string DigestHello);

    private static Copy Strings(string lang) => lang == "ar"
        ? new Copy("افتح في EPMS", "لا تتضمن الرسائل أي محتوى سري، بل العناوين والروابط الآمنة فقط.", "ملخصك اليومي: {0} إشعارات", "مرحبًا {0}، هذه إشعارات اليوم:")
        : new Copy("Open in EPMS", "Confidential content is never included in emails — only titles and secure links.", "Your daily digest: {0} notifications",
            "Hello {0}, here is what happened:");

    /// <summary>Header band with the tenant, the body, an "Open in EPMS" button and the confidentiality footer. Arabic is RTL in Almarai.</summary>
    public static string Layout(string lang, TenantLook tenant, string subject, string bodyHtml, string link)
    {
        var s = Strings(lang);
        var rtl = lang == "ar";
        var dir = rtl ? "rtl" : "ltr";
        var align = rtl ? "right" : "left";
        var font = rtl ? "Almarai, Tahoma, Arial, sans-serif" : "Inter, 'Segoe UI', Arial, sans-serif";
        var name = WebUtility.HtmlEncode(rtl ? tenant.NameAr : tenant.NameEn);
        var initial = WebUtility.HtmlEncode((rtl ? tenant.NameAr : tenant.NameEn).Trim().FirstOrDefault().ToString());
        var logo = tenant.LogoUrl is { Length: > 0 } url
            ? $"<img src=\"{WebUtility.HtmlEncode(url)}\" alt=\"\" width=\"32\" height=\"32\" style=\"border-radius:8px;vertical-align:middle\">"
            : $"<span style=\"display:inline-block;width:32px;height:32px;line-height:32px;border-radius:8px;background:#ffffff22;color:#fff;text-align:center;font-weight:700\">{initial}</span>";
        return $"""
            <!DOCTYPE html>
            <html lang="{lang}" dir="{dir}"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width">
            <title>{WebUtility.HtmlEncode(subject)}</title>
            {(rtl ? "<link href=\"https://fonts.googleapis.com/css2?family=Almarai:wght@400;700&display=swap\" rel=\"stylesheet\">" : "")}
            </head>
            <body style="margin:0;background:#F4F6F8;font-family:{font};color:#1B2733">
            <table role="presentation" width="100%" cellpadding="0" cellspacing="0" style="background:#F4F6F8;padding:24px 0"><tr><td align="center">
            <table role="presentation" width="600" cellpadding="0" cellspacing="0" dir="{dir}" style="max-width:600px;width:100%;background:#ffffff;border-radius:12px;overflow:hidden;text-align:{align}">
            <tr><td style="background:#0B3B4F;padding:16px 24px;color:#ffffff;font-weight:700;font-size:15px">{logo}<span style="padding-inline-start:10px;vertical-align:middle">{name}</span></td></tr>
            <tr><td style="padding:24px;font-size:14px;line-height:1.6">{bodyHtml}
            <p style="margin:24px 0 8px"><a href="{WebUtility.HtmlEncode(link)}" style="display:inline-block;background:{tenant.PrimaryColor};color:#ffffff;text-decoration:none;font-weight:700;padding:10px 18px;border-radius:8px">{s.Open}</a></p>
            </td></tr>
            <tr><td style="padding:16px 24px;border-top:1px solid #E5E9EE;color:#5B6B79;font-size:12px">{s.Footer}</td></tr>
            </table></td></tr></table></body></html>
            """;
    }
}
