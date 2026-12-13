using Epms.Kernel.Api;
using Epms.Kernel.Notifications;
using Epms.Kernel.Security;
using Epms.Kernel.Tenancy;
using Epms.Modules.Iam.Contracts;
using Epms.Modules.Lib.Contracts;
using Epms.Modules.Pub.Contracts;
using Epms.Modules.Versions.Contracts;

namespace Epms.Modules.Trn.Application;

internal static class TrnUser
{
    public static Guid Id(this ICurrentUser me) => Guid.TryParse(me.UserId, out var id) ? id : throw new EpmsProblemException(401, "unauthenticated");
}

/// <summary>
/// Who may do what (permissions only, SDC-23):
/// - build a quiz, edit learning aids and LMS links: edit rights on the version (author, co-author, doc.edit all, or doc.edit on an owned document);
/// - quiz statistics: the document owner, or rpt.view across the organisation;
/// - grant an extra attempt: the document owner, or pub.publish_retire across the organisation (policy administration);
/// - read learning aids: anyone who can see the version.
/// A version the caller can't see answers 404.
/// </summary>
internal sealed class TrnAccess(ICurrentUser me, IPermissionService permissions, IVersionQueries versions, IVersionAccess access, IDocumentCatalogue docs)
{
    public const string PublishRetire = "pub.publish_retire";
    /// <summary>Statuses whose quiz may still change: before the version goes live (B5 freezes it at publish).</summary>
    public static readonly IReadOnlySet<string> Editable = new HashSet<string> { "draft", "in_review", "approved" };

    public Guid Me => me.Id();
    /// <summary>The signed-in user, or null in a background job (an import commit, authorised when it was requested).</summary>
    public Guid? MeOrNull => me.IsAuthenticated ? me.Id() : null;

    /// <summary>The version and its document without access checks, for work authorised earlier (import commits).</summary>
    public async Task<(DocumentVersionInfo Version, DocumentInfo Document)> TrustedAsync(Guid versionId, CancellationToken ct)
    {
        var v = await versions.GetAsync(versionId, ct) ?? throw new NotFoundException("version_not_found");
        var d = await docs.GetAsync(v.DocumentId, ct) ?? throw new NotFoundException("version_not_found");
        return (v, d);
    }

    public async Task<(DocumentVersionInfo Version, DocumentInfo Document)> VisibleAsync(Guid versionId, CancellationToken ct)
    {
        var v = await versions.GetAsync(versionId, ct);
        if (v is null || !await access.CanSeeAsync(versionId, ct)) throw new NotFoundException("version_not_found");
        var d = await docs.GetAsync(v.DocumentId, ct) ?? throw new NotFoundException("version_not_found");
        return (v, d);
    }

    /// <summary>The version for an editor; 404 when hidden, 403 without edit rights.</summary>
    public async Task<(DocumentVersionInfo Version, DocumentInfo Document)> EditorAsync(Guid versionId, CancellationToken ct)
    {
        var (v, d) = await VisibleAsync(versionId, ct);
        if (!await access.CanEditAsync(versionId, ct)) throw new ForbiddenException();
        return (v, d);
    }

    public Task<bool> CanEditAsync(Guid versionId, CancellationToken ct) => access.CanEditAsync(versionId, ct);

    public bool SeesStats(DocumentInfo d) => d.OwnerId == Me || permissions.HasAnyScope("rpt.view", "all");

    public bool GrantsAttempts(DocumentInfo d) => d.OwnerId == Me || permissions.HasAnyScope(PublishRetire, "all");

    /// <summary>Arabic text is required when the document is maintained in Arabic too (M06 languages).</summary>
    public static bool RequiresArabic(DocumentInfo d) => d.MasterLanguage == "ar" || d.Languages.Contains("ar");
}

/// <summary>Final failure notice to the owner and policy administrators, in each recipient's language.</summary>
internal sealed class TrnNotifier(INotifier notifier, IUserDirectory users, ITenantContext tenant)
{
    public async Task FailedFinalAsync(DocumentInfo d, Guid userId, int score, int attempts, CancellationToken ct)
    {
        var admins = await users.ScopesByPermissionAsync(TrnAccess.PublishRetire, ct);
        var ids = admins.Where(kv => kv.Value.Contains("all")).Select(kv => kv.Key).Append(d.OwnerId).Where(id => id != Guid.Empty && id != userId).Distinct().ToList();
        if (ids.Count == 0) return;
        var people = (await users.GetManyAsync([.. ids, userId], ct)).ToDictionary(p => p.Id);
        var fallback = tenant.Tenant?.DefaultLanguage == "ar" ? "ar" : "en";
        string Lang(Guid id) => people.TryGetValue(id, out var p) && p.PreferredLanguage is "ar" or "en" ? p.PreferredLanguage! : fallback;
        foreach (var group in ids.GroupBy(Lang))
        {
            var lang = group.Key;
            var name = people.TryGetValue(userId, out var who) ? who.DisplayName(lang) : "";
            await notifier.RaiseAsync(new NotificationRequest("quiz.failed_max_attempts", group.ToList(), new NotificationObject("document", d.Code, null),
                new Dictionary<string, string>
                {
                    ["document.title"] = d.Title(lang), ["document.id"] = d.Code, ["employee.name"] = name,
                    ["score"] = $"{score}%", ["attempts"] = attempts.ToString(),
                }, $"quiz-final:{d.Id}:{userId}:{attempts}:{lang}"), ct);
        }
    }
}
