using Epms.Kernel.Api;
using Epms.Kernel.Security;
using Epms.Kernel.Tasks;
using Epms.Kernel.Time;
using Epms.Modules.Adm.Contracts;
using Epms.Modules.Att.Contracts;
using Epms.Modules.Iam.Contracts;
using Epms.Modules.Prt.Contracts;
using Epms.Modules.Prt.Domain;
using Epms.Modules.Versions.Contracts;

namespace Epms.Modules.Prt.Application;

internal static class PrtUser
{
    public static Guid Id(this ICurrentUser me) => Guid.TryParse(me.UserId, out var id) ? id : throw new EpmsProblemException(401, "unauthenticated");

    public static TaskRequest TaskRequest(this ICurrentUser me, IClock clock) =>
        new(me.Id(), me.Permissions, me.PreferredLanguage == "ar" ? "ar" : "en", clock.UtcNow);
}

public sealed record TaskTab(string Type, int Count);
public sealed record TasksResult(IReadOnlyList<TaskItem> Items, IReadOnlyList<TaskTab> Tabs, IReadOnlyList<string> Partial);

public sealed record HeroStat(string Key, int Value, bool Percent, string Href, string Tone);
public sealed record HomeRing(int Pct, int Done, int Total);
public sealed record HomeResult(DateOnly Today, string Calendar, string Greeting, string NameEn, string? NameAr, int Attention, int Overdue,
    IReadOnlyList<HeroStat> Stats, HomeRing Ring, IReadOnlyList<UserCampaignProgress> Campaigns, IReadOnlyList<string> Partial);

public sealed record AckState(Guid DocumentId, string State, DateTimeOffset DueAt, DateTimeOffset? CompletedAt);

/// <summary>My Tasks feed and the personal hero (M12 §6, §7.1). Everything is for the caller only: sources get the caller's id and permissions.</summary>
internal sealed class HomeService(ICurrentUser me, IClock clock, CachedTaskFeed feed, ITenantCalendar calendar, IUserDirectory users, IAttestationReader attestations,
    IVersionQueries versions)
{
    public async Task<TasksResult> TasksAsync(string? type, CancellationToken ct)
    {
        var result = await feed.CollectAsync(me.TaskRequest(clock), ct);
        var sorted = PortalRules.Sort(result.Items);
        var shown = string.IsNullOrEmpty(type) || type == "all" ? sorted : [.. sorted.Where(i => i.Type == type)];
        return new TasksResult(shown, [.. PortalRules.Tabs(sorted).Select(t => new TaskTab(t.Type, t.Count))], result.Partial);
    }

    public async Task<HomeResult> HomeAsync(CancellationToken ct)
    {
        var id = me.Id();
        var request = me.TaskRequest(clock);
        var tasks = await feed.CollectAsync(request, ct);
        var now = clock.UtcNow;
        var local = calendar.ToTenantTime(now);
        var info = await calendar.GetAsync(ct);
        var user = await users.GetAsync(id, ct);
        var nameEn = PortalRules.GreetingName(user?.NameEn ?? me.DisplayName ?? "");
        var nameAr = user?.NameAr is { Length: > 0 } ar ? PortalRules.GreetingName(ar) : null;

        int Count(string type) => tasks.Items.Count(i => i.Type == type);
        var overdue = tasks.Items.Count(i => i.Status == TaskStatuses.Overdue);
        var latest = await attestations.LatestPerDocumentForUserAsync(id, ct);
        var done = latest.Count(a => a.Status == "completed");
        var ring = new HomeRing(PortalRules.Pct(done, latest.Count), done, latest.Count);

        var candidates = new List<StatCandidate>
        {
            new("attest", request.Has(PrtPermissions.Attest) || Count(TaskTypes.Attest) > 0, Count(TaskTypes.Attest), "/tasks?type=attest", "t-navy"),
            new("approve", request.Has(PrtPermissions.ReviewApprove) || Count(TaskTypes.Approve) > 0, Count(TaskTypes.Approve), "/approvals", "t-amber"),
            new("publish", request.Has(PrtPermissions.PublishRetire), Count(TaskTypes.Publish), "/tasks?type=publish", "t-green"),
        };
        if (request.Has(PrtPermissions.Edit))
        {
            var drafts = (await versions.ListByStatusAsync("draft", ct)).Count(v => v.CanBeEditedBy(id));
            candidates.Add(new("drafts", true, drafts, "/documents?scope=mine&status=draft", "t-violet"));
        }
        candidates.Add(new("overdue", true, overdue, "/tasks", overdue > 0 ? "t-red" : "t-slate"));
        if (request.HasScope(PrtPermissions.ViewStatus, "team"))
        {
            var team = await users.ReportsOfAsync(id, ct);
            if (team.Count > 0)
                candidates.Add(new("team", true, (await attestations.RollupForUsersAsync(team, ct)).CompletionPct, "/team", "t-teal", Percent: true));
        }
        if (request.Has(PrtPermissions.ManageCampaigns))
            candidates.Add(new("campaigns", true, (await attestations.CampaignsAsync(ct)).Count(c => c.Status == "active"), "/campaigns", "t-sky"));
        var yearStart = new DateTimeOffset(local.Year, 1, 1, 0, 0, 0, local.Offset).ToUniversalTime();
        candidates.Add(new("done_year", true, await attestations.CompletedSinceAsync(id, yearStart, ct), "/acknowledgments", "t-green"));

        var stats = PortalRules.SelectStats(candidates).Select(c => new HeroStat(c.Key, c.Value, c.Percent, c.Href, c.Tone)).ToList();
        return new HomeResult(DateOnly.FromDateTime(local.DateTime), info.Display, PortalRules.Greeting(local.Hour), nameEn, nameAr, tasks.Items.Count, overdue,
            stats, ring, await attestations.CampaignsForUserAsync(id, ct), tasks.Partial);
    }

    /// <summary>My acknowledgment per document for the Library column: done, to do, overdue or declined (latest request per document).</summary>
    public async Task<IReadOnlyList<AckState>> AckStatesAsync(CancellationToken ct)
    {
        var now = clock.UtcNow;
        return [.. (await attestations.LatestPerDocumentForUserAsync(me.Id(), ct)).Select(a => new AckState(a.DocumentId,
            a.Status switch
            {
                "completed" => "done",
                "declined" => "declined",
                _ when a.DueAt < now => "overdue",
                _ => "todo",
            }, a.DueAt, a.CompletedAt))];
    }
}
