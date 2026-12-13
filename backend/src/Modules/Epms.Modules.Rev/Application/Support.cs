using Epms.Kernel.Api;
using Epms.Kernel.Notifications;
using Epms.Kernel.Security;
using Epms.Kernel.Tenancy;
using Epms.Kernel.Time;
using Epms.Modules.Adm.Contracts;
using Epms.Modules.Iam.Contracts;
using Epms.Modules.Lib.Contracts;
using Epms.Modules.Rev.Contracts;
using Epms.Modules.Rev.Domain;
using Epms.Modules.Rev.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Rev.Application;

/// <summary>
/// Who may do what (SDC-23: permissions and ownership, never role names). D-M13-2: a document's owner always sees and records the review of
/// that document; review.view with scope "all" sees every document, other holders see their own.
/// </summary>
internal sealed class RevAccess(ICurrentUser me, IPermissionService permissions)
{
    public Guid Me => Guid.TryParse(me.UserId, out var id) ? id : throw new EpmsProblemException(401, "unauthenticated");
    public string Language => me.PreferredLanguage == "ar" ? "ar" : "en";
    public bool SeesAll => permissions.HasAnyScope(RevPermissions.View, Scope.All);
    public bool CanSee(DocumentInfo d) => SeesAll || d.OwnerId == Me;
    public bool CanRecord(DocumentInfo d) => CanRecordFor(d.OwnerId);
    public bool CanRecordFor(Guid ownerId) => ownerId == Me || permissions.HasAnyScope(RevPermissions.RecordAny, Scope.All);
    public bool CanRemind => permissions.HasAnyScope(RevPermissions.Remind, Scope.All);
    public bool CanConfigureAll => permissions.HasAnyScope(RevPermissions.Configure, Scope.All);
    public bool CanConfigureOwn(DocumentInfo d) => d.OwnerId == Me && permissions.HasAnyScope(RevPermissions.Configure, Scope.OwnDocs);
    public bool CanHold => permissions.HasAnyScope(RevPermissions.LegalHold, Scope.All);
    public bool CanSeeRetention => CanHold || permissions.HasAnyScope(RevPermissions.RetentionView, Scope.All);
}

internal sealed class RevNotifier(INotifier notifier, IUserDirectory users, ITenantContext tenant)
{
    public async Task RaiseAsync(string eventKey, IReadOnlyCollection<Guid> recipients, string documentCode, string? action, string dedupKey,
        Func<string, Dictionary<string, string>> placeholders, CancellationToken ct)
    {
        var ids = recipients.Distinct().ToList();
        if (ids.Count == 0) return;
        var fallback = tenant.Tenant?.DefaultLanguage == "ar" ? "ar" : "en";
        var langs = (await users.GetManyAsync(ids, ct)).ToDictionary(p => p.Id, p => p.PreferredLanguage is "ar" or "en" ? p.PreferredLanguage! : fallback);
        foreach (var group in ids.GroupBy(id => langs.GetValueOrDefault(id, fallback)))
            await notifier.RaiseAsync(new NotificationRequest(eventKey, group.ToList(), new NotificationObject("document", documentCode, action),
                placeholders(group.Key), $"{dedupKey}:{group.Key}"), ct);
    }

    public static string Name(UserSummary? u, string lang) => u is null ? "" : lang == "ar" ? u.NameAr ?? u.NameEn : u.NameEn;
}

/// <summary>Archive period and owner-override rule per type (D-M13-3), purge period from M02 retention years.</summary>
internal sealed class TypeRules(RevDbContext db, IDocumentTypeCatalogue types)
{
    public async Task<(int ArchiveMonths, int PurgeMonths, bool OwnerOverride)> GetAsync(string typeCode, CancellationToken ct)
    {
        var rule = await db.TypeRules.AsNoTracking().FirstOrDefaultAsync(r => r.TypeCode == typeCode, ct);
        var type = await types.GetAsync(typeCode, ct);
        return (rule?.ArchiveAfterMonths ?? ReviewDefaults.ArchiveAfterMonths, (type?.RetentionYears ?? 0) * ReviewDefaults.MonthsPerYear,
            rule?.OwnerOverride ?? true);
    }
}

/// <summary>REV-01: the schedule row per document, mirrored on the document (M03 list, search).</summary>
internal sealed class ScheduleService(RevDbContext db, IDocumentCatalogue docs, IDocumentTypeCatalogue types, IDocumentLifecycle lifecycle, IClock clock)
{
    /// <summary>After a publish (or at seed): anchor on the effective date. An override keeps its frequency.</summary>
    public async Task<ReviewSchedule?> AnchorAsync(Guid documentId, DateOnly anchor, CancellationToken ct)
    {
        var d = await docs.GetAsync(documentId, ct);
        if (d is null) return null;
        var type = await types.GetAsync(d.TypeCode, ct);
        var s = await db.Schedules.FirstOrDefaultAsync(x => x.DocumentId == documentId, ct);
        if (s is null)
        {
            var typeMonths = type?.ReviewMonths ?? d.ReviewFrequencyMonths ?? ReviewDefaults.MonthsPerYear;
            var months = d.ReviewFrequencyMonths is > 0 and var m ? m : typeMonths;
            s = new ReviewSchedule { DocumentId = documentId, FrequencyMonths = months,
                FrequencySource = months == typeMonths ? FrequencySources.TypeDefault : FrequencySources.Override };
            db.Schedules.Add(s);
        }
        else if (s.FrequencySource == FrequencySources.TypeDefault && type is not null) s.FrequencyMonths = type.ReviewMonths;
        s.AnchorDate = anchor;
        s.NextReviewDate = ReviewRules.NextReviewDate(anchor, s.FrequencyMonths);
        s.UpdatedAt = clock.UtcNow;
        await db.SaveChangesAsync(ct);
        await lifecycle.SetReviewScheduleAsync(documentId, s.FrequencyMonths, s.NextReviewDate, ct);
        return s;
    }

    public async Task<ReviewSchedule> SetFrequencyAsync(ReviewSchedule s, int months, string source, string? reason, CancellationToken ct)
    {
        s.FrequencyMonths = months; s.FrequencySource = source; s.OverrideReason = reason;
        s.NextReviewDate = ReviewRules.NextReviewDate(s.AnchorDate, months);
        s.UpdatedAt = clock.UtcNow;
        await db.SaveChangesAsync(ct);
        await lifecycle.SetReviewScheduleAsync(s.DocumentId, s.FrequencyMonths, s.NextReviewDate, ct);
        return s;
    }
}
