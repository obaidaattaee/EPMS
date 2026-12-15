using System.Net.Http.Headers;
using System.Text;
using Epms.Kernel.Api;
using Epms.Kernel.Notifications;
using Epms.Kernel.Security;
using Epms.Kernel.Tenancy;
using Epms.Modules.Adm.Contracts;
using Epms.Modules.Att.Contracts;
using Epms.Modules.Att.Domain;
using Epms.Modules.Att.Infrastructure;
using Epms.Modules.Iam.Contracts;
using Epms.Modules.Lib.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace Epms.Modules.Att.Application;

internal static class Me
{
    public static Guid Id(this ICurrentUser me) => Guid.TryParse(me.UserId, out var id) ? id : throw new EpmsProblemException(401, "unauthenticated");
}

/// <summary>
/// Raises the attestation notifications (M07). Recipients are grouped by preferred language so dates and names arrive in each person's language.
/// Titles and links only (NTF-04); the document is the object.
/// </summary>
internal sealed class AttNotifier(INotifier notifier, IUserDirectory users, ITenantCalendar calendar, ITenantContext tenant)
{
    public async Task RaiseAsync(string eventKey, IReadOnlyCollection<Guid> recipients, string? documentCode, string dedupKey,
        Func<string, Dictionary<string, string>> placeholders, CancellationToken ct, string? objectType = null, string? objectId = null)
    {
        var ids = recipients.Distinct().ToList();
        if (ids.Count == 0) return;
        var obj = documentCode is null ? new NotificationObject(objectType ?? "campaign", objectId ?? "", null) : new NotificationObject("document", documentCode, null);
        var fallback = tenant.Tenant?.DefaultLanguage == "ar" ? "ar" : "en";
        var langs = ids.Count > 500
            ? ids.ToDictionary(id => id, _ => fallback)
            : (await users.GetManyAsync(ids, ct)).ToDictionary(p => p.Id, p => p.PreferredLanguage is "ar" or "en" ? p.PreferredLanguage! : fallback);
        foreach (var group in ids.GroupBy(id => langs.GetValueOrDefault(id, fallback)))
            await notifier.RaiseAsync(new NotificationRequest(eventKey, group.ToList(), obj, placeholders(group.Key), $"{dedupKey}:{group.Key}"), ct);
    }

    public async Task<string> DateAsync(DateTimeOffset at, string lang, CancellationToken ct)
    {
        await calendar.GetAsync(ct);
        return calendar.Format(AttDates.LocalDay(at, calendar.TimeZone), lang);
    }
}

/// <summary>Statement texts per document type (tenant-editable rows, built-in defaults otherwise).</summary>
internal sealed class Statements(AttDbContext db)
{
    public async Task<(string En, string Ar)> TemplateAsync(string typeCode, CancellationToken ct)
    {
        var row = await db.Statements.AsNoTracking().FirstOrDefaultAsync(s => s.TypeCode == typeCode, ct);
        return row is null ? (AttStatement.DefaultEn, AttStatement.DefaultAr) : (row.TextEn, row.TextAr);
    }

    public async Task<string> RenderAsync(DocumentInfo d, string versionLabel, string language, CancellationToken ct)
    {
        var (en, ar) = await TemplateAsync(d.TypeCode, ct);
        return language == "ar" ? AttStatement.Render(ar, d.Title("ar"), versionLabel) : AttStatement.Render(en, d.Title("en"), versionLabel);
    }
}

/// <summary>No quizzes: the fallback until M11 registers its gate (nothing is ever passed, and nothing is required).</summary>
internal sealed class NoQuizGate : IQuizGate
{
    public Task<QuizStatus> StatusAsync(Guid userId, Guid versionId, CancellationToken ct) => Task.FromResult(new QuizStatus(false, null, 80, null));
}

/// <summary>HTML → PDF through Gotenberg (Chromium shapes Arabic correctly, NFR-LOC-01), with the brand fonts inlined.</summary>
internal sealed class EvidencePdf(HttpClient http, IConfiguration config) : Contracts.IPdfRenderer
{
    private static readonly Lazy<string> Fonts = new(BuildFonts);

    public static string FontCss => Fonts.Value;

    string Contracts.IPdfRenderer.FontCss => Fonts.Value;

    public async Task<byte[]> RenderAsync(string html, string footer, CancellationToken ct)
    {
        var url = (config["Epms:Aut:GotenbergUrl"] ?? "http://localhost:3002").TrimEnd('/') + "/forms/chromium/convert/html";
        using var form = new MultipartFormDataContent();
        Add(form, "index.html", html);
        Add(form, "footer.html", footer);
        foreach (var (k, v) in new[] { ("paperWidth", "8.27"), ("paperHeight", "11.7"), ("marginTop", "0.6"), ("marginBottom", "0.7"), ("marginLeft", "0.5"),
                     ("marginRight", "0.5"), ("printBackground", "true") })
            form.Add(new StringContent(v), k);
        try
        {
            using var response = await http.PostAsync(url, form, ct);
            if (!response.IsSuccessStatusCode) throw new EpmsProblemException(503, "pdf_unavailable");
            return await response.Content.ReadAsByteArrayAsync(ct);
        }
        // Converter unreachable (DNS, refused) or too slow: fail fast with a clear code instead of letting the job retry for minutes (FS-M17-2).
        catch (HttpRequestException) { throw new EpmsProblemException(503, "pdf_unavailable"); }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested) { throw new EpmsProblemException(503, "pdf_unavailable"); }
    }

    private static void Add(MultipartFormDataContent form, string name, string content)
    {
        var part = new StringContent(content, Encoding.UTF8);
        part.Headers.ContentType = new MediaTypeHeaderValue("text/html") { CharSet = "utf-8" };
        form.Add(part, "files", name);
    }

    private static string BuildFonts()
    {
        var asm = typeof(EvidencePdf).Assembly;
        var sb = new StringBuilder();
        foreach (var (family, file, weight) in new[] { ("Figtree", "figtree-latin-400.woff2", 400), ("Figtree", "figtree-latin-700.woff2", 700),
                     ("Almarai", "almarai-arabic-400.woff2", 400), ("Almarai", "almarai-arabic-700.woff2", 700) })
        {
            var name = asm.GetManifestResourceNames().FirstOrDefault(n => n.EndsWith(file, StringComparison.OrdinalIgnoreCase));
            if (name is null) continue;
            using var s = asm.GetManifestResourceStream(name)!;
            using var ms = new MemoryStream();
            s.CopyTo(ms);
            sb.Append("@font-face{font-family:'").Append(family).Append("';font-weight:").Append(weight)
              .Append(";src:url(data:font/woff2;base64,").Append(Convert.ToBase64String(ms.ToArray())).Append(") format('woff2');}");
        }
        return sb.ToString();
    }
}

/// <summary>Who may see whose attestations (SDC-05): own, team (reporting line), own documents, or all.</summary>
internal sealed class AttScope(IPermissionService permissions, ICurrentUser me, IUserDirectory users)
{
    private IReadOnlySet<Guid>? _team;

    public bool All => permissions.HasAnyScope(AttPermissions.ViewStatus, "all");
    public bool Team => permissions.HasAnyScope(AttPermissions.ViewStatus, "team");

    public async Task<IReadOnlySet<Guid>> TeamAsync(CancellationToken ct) =>
        _team ??= (await users.ReportsOfAsync(me.Id(), ct)).ToHashSet();

    /// <summary>The people the caller may see, or null for everyone. 403 without any scope of att.view_status.</summary>
    public async Task<IReadOnlySet<Guid>?> VisibleUsersAsync(CancellationToken ct)
    {
        if (All) return null;
        if (Team) return await TeamAsync(ct);
        if (permissions.HasAnyScope(AttPermissions.ViewStatus, "own", "own_docs")) return new HashSet<Guid> { me.Id() };
        throw new ForbiddenException();
    }
}
