using Epms.Kernel.Api;
using Epms.Kernel.Time;
using Epms.Kernel.Events;
using Epms.Kernel.Tenancy;
using Epms.Modules.Adm.Contracts;
using Epms.Modules.Authoring.Contracts;
using Epms.Modules.Lib.Contracts;
using Epms.Modules.Loc.Domain;
using Epms.Modules.Versions.Contracts;
using Microsoft.Extensions.DependencyInjection;

namespace Epms.Modules.Loc.Application;

/// <summary>
/// Master change detection (M06 §5 rule 2): a save or a structure change of a master variant, or a new version, schedules a sync of that
/// version. The key holds a 10-second window, so a burst of collab saves runs one sync per window (debounce); the sync is idempotent.
/// </summary>
internal sealed class MasterChangeHandler(IJobScheduler jobs, ITenantContext tenant, IClock clock, IDocumentCatalogue docs)
    : IIntegrationEventHandler<ContentSaved>, IIntegrationEventHandler<ClauseStructureChanged>, IIntegrationEventHandler<VersionCreated>
{
    internal static readonly TimeSpan Debounce = TimeSpan.FromSeconds(10);

    public async Task HandleAsync(ContentSaved evt, CancellationToken ct)
    {
        // Edits to a translation never flag anything (rule 4); only the master matters.
        if ((await docs.GetAsync(evt.DocumentId, ct))?.MasterLanguage != evt.Language) return;
        Schedule(evt.VersionId);
    }

    public Task HandleAsync(ClauseStructureChanged evt, CancellationToken ct)
    {
        Schedule(evt.VersionId);
        return Task.CompletedTask;
    }

    public Task HandleAsync(VersionCreated evt, CancellationToken ct)
    {
        Schedule(evt.VersionId);
        return Task.CompletedTask;
    }

    private void Schedule(Guid versionId)
    {
        var window = clock.UtcNow.ToUnixTimeSeconds() / (long)Debounce.TotalSeconds;
        jobs.ScheduleForTenant<LocSyncJob>(tenant.TenantId, $"loc.sync:{versionId}:{window}", Debounce, new LocSyncArgs(versionId));
    }
}

internal sealed record LocSyncArgs(Guid VersionId);

/// <summary>Runs one translation sync of a version (scheduled by <see cref="MasterChangeHandler"/>).</summary>
public sealed class LocSyncJob(IServiceProvider sp) : ITenantJob
{
    public async Task RunAsync(TenantJobContext context, CancellationToken ct)
    {
        if (context.ArgsAs<LocSyncArgs>() is not { } args) return;
        var svc = sp.GetRequiredService<TranslationService>();
        TranslationService.Ctx c;
        try { c = await svc.LoadAsync(args.VersionId, ct); }
        catch (NotFoundException) { return; } // the draft (or its document) was discarded before the sync ran
        await svc.SyncAsync(c, ct);
    }
}

/// <summary>
/// Editor submit checks (M06 §7.3): one line per required language. Flags don't block submit (approvers see them); a missing translation
/// blocks only when the type requires every translation to be current before publication.
/// </summary>
internal sealed class TranslationSubmitChecks(TranslationService svc, IServiceProvider sp) : ISubmitCheckProvider
{
    public async Task<IReadOnlyList<SubmitCheck>> GetChecksAsync(Guid versionId, CancellationToken ct)
    {
        var c = await svc.LoadAsync(versionId, ct);
        var statuses = await svc.ForVersionAsync(versionId, ct);
        var rule = (await sp.GetRequiredService<IDocumentTypeCatalogue>().GetAsync(c.D.TypeCode, ct))?.PublishRule;
        return [.. statuses.Where(s => s.Required).Select(s => s.Status switch
        {
            TranslationStatuses.Current => new SubmitCheck($"translation_current_{s.Language}", true),
            TranslationStatuses.Missing => new SubmitCheck($"translation_missing_{s.Language}", rule != PublishRules.AllTranslationsCurrent),
            _ => new SubmitCheck($"translation_flagged_{s.Language}", true),
        })];
    }
}
