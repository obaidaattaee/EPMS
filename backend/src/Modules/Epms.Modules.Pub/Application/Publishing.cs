using Epms.Kernel.Api;
using Epms.Kernel.Audit;
using Epms.Kernel.Data;
using Epms.Kernel.Events;
using Epms.Kernel.Notifications;
using Epms.Kernel.Security;
using Epms.Kernel.Tenancy;
using Epms.Kernel.Time;
using Epms.Modules.Adm.Contracts;
using Epms.Modules.Iam.Contracts;
using Epms.Modules.Lib.Contracts;
using Epms.Modules.Loc.Contracts;
using Epms.Modules.Pub.Contracts;
using Epms.Modules.Pub.Domain;
using Epms.Modules.Pub.Infrastructure;
using Epms.Modules.Versions.Contracts;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;

namespace Epms.Modules.Pub.Application;

public sealed record AudienceInput(IReadOnlyList<AudienceLine> Rules, bool Dynamic = true);
public sealed record AttestationInput(bool Required, int? DueDays = null, string? Frequency = null, int? FrequencyMonths = null, ReadProof? ReadProof = null,
    bool QuizRequired = false, Guid? CampaignId = null);
/// <summary>
/// Publish or schedule (M09 §6). <see cref="EffectiveDate"/> and <see cref="EffectiveTime"/> ("08:00") are in the tenant time zone;
/// <see cref="MassConfirm"/> must repeat the audience count when it is over 500 (BR-24).
/// </summary>
public sealed record PublishRequest(Guid VersionId, string When, DateOnly? EffectiveDate, string? EffectiveTime, bool Silent, AudienceInput Audience,
    AttestationInput Attestation, int? MassConfirm = null);
public sealed record WithdrawRequest(string Reason, string ToStatus);

public sealed record ValidationResult(IReadOnlyList<string> Blockers, int AudienceCount, bool MassConfirmRequired, bool MasterOnlyBanner,
    IReadOnlyList<string> BannerLanguages, DateTimeOffset EffectiveAt, DateOnly AcknowledgeBy);

public sealed record PublishResponse(Guid PublicationId, string Status, int AudienceCount, DateTimeOffset EffectiveAt, Guid? SupersededVersionId,
    string? SupersededLabel, bool Materialising);

/// <summary>Publish wizard backend: defaults, validation, publish now or scheduled, cancel and withdraw (PUB-01..04, BR-01, BR-04, BR-14, BR-24).</summary>
internal sealed class PublishingService(PubDbContext db, IUnitOfWork uow, IPermissionService permissions, ICurrentUser me, IAuditWriter audit,
    IOutbox outbox, IJobScheduler jobs, ITenantContext tenant, IClock clock, ITenantCalendar calendar, IDocumentCatalogue docs,
    IDocumentTypeCatalogue types, IDocumentLifecycle docLifecycle, IVersionQueries versions, IVersionLifecycle lifecycle,
    IVersionContentSource content, ILocalizationGate locGate, AudienceService audience, PubNotifier notify, IUserDirectory users, IOrgDirectory org, IKnowledgeCheck knowledge)
{
    private Guid? Me => Guid.TryParse(me.UserId, out var id) ? id : null;

    // ── Wizard defaults ────────────────────────────────────────────────────────────────────────────────────────────────

    public async Task<object> DraftAsync(Guid documentId, CancellationToken ct)
    {
        permissions.Require(PubPermissions.PublishRetire);
        var d = await docs.GetAsync(documentId, ct) ?? throw new NotFoundException("document_not_found");
        var all = await versions.ListAsync(documentId, ct);
        var v = all.FirstOrDefault(x => x.Status == "approved") ?? throw new EpmsProblemException(409, "not_approved");
        var type = await types.GetAsync(d.TypeCode, ct);
        var gate = await locGate.CanPublishAsync(v.Id, ct);
        var current = all.FirstOrDefault(x => x.Status == "published");
        var previous = await db.Publications.AsNoTracking().Where(p => p.DocumentId == documentId && p.Status == PublicationStatuses.Published)
            .OrderByDescending(p => p.PublishedAt).FirstOrDefaultAsync(ct);
        var previousRule = previous is null ? null : await db.AudienceRules.AsNoTracking().FirstAsync(r => r.Id == previous.AudienceRuleId, ct);
        var scheduled = await db.Publications.AsNoTracking().FirstOrDefaultAsync(p => p.VersionId == v.Id && p.Status == PublicationStatuses.Scheduled, ct);
        var words = (await content.GetClausesAsync(v.Id, d.MasterLanguage, ct)).Sum(c => c.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length);
        var attachments = (await content.GetSnapshotAsync(v.Id, ct)).Attachments.Count;
        var cal = await calendar.GetAsync(ct);
        return new
        {
            document = new { d.Id, d.Code, d.TitleEn, d.TitleAr, d.TypeCode, d.Classification, d.Status, d.OwnerId, d.NextReviewDate, d.MasterLanguage, d.Languages },
            version = new { v.Id, label = v.DisplayLabel, v.ChangeClass, v.Status, v.EffectiveDate },
            current = current is null ? null : new { current.Id, label = current.DisplayLabel },
            previous = previous is null ? null : new { previous.Id, rules = AudienceJson.Read(previousRule!.Rules), previousRule.Dynamic },
            scheduled = scheduled is null ? null : new { scheduled.Id, scheduled.EffectiveAt },
            translation = new { gate.Rule, gate.Allowed, gate.BlockingLanguages, gate.BannerLanguages },
            defaults = new
            {
                attestationRequired = d.AttestationRequired || (type?.AttestationDefault ?? false),
                attestationMandatory = d.AttestationRequired,
                dueDays = PublishGate.DefaultDueDays, frequency = AttestationFrequencies.EachMajor, frequencyMonths = 12,
                readingSeconds = PublishGate.ReadingSeconds(words), words, attachments,
                silentAllowed = v.ChangeClass == "minor",
                rules = previous is null ? new List<AudienceLine> { new("include", AudienceAttributes.All, []) } : AudienceJson.Read(previousRule!.Rules),
            },
            timeZone = calendar.TimeZone.Id, today = calendar.Today, calendarDisplay = cal.Display,
            options = await OptionsAsync(ct),
            campaigns = Array.Empty<object>(), // M10 lists active campaigns here
            quiz = await knowledge.GetAsync(v.Id, ct) is { } kc ? new { kc.Ready, questions = kc.Questions, passMark = kc.PassMark, attempts = kc.Attempts } : null,
            channels = new[] { "email", "inapp" },
        };
    }

    public async Task<object> OptionsAsync(CancellationToken ct) => new
    {
        orgUnits = (await org.UnitsAsync(ct)).Where(u => u.Active).Select(u => new { u.Code, u.NameEn, u.NameAr, u.ParentCode }),
        roles = (await users.ListRolesAsync(ct)).Select(r => new { r.Id, r.NameEn, r.NameAr }),
        jobTitles = (await org.JobTitlesAsync(ct)).Where(t => t.Active).Select(t => new { t.NameEn, t.NameAr }),
        locations = (await org.LocationsAsync(ct)).Where(l => l.Active).Select(l => new { l.Id, l.NameEn, l.NameAr }),
        groups = (await org.GroupsAsync(ct)).Where(g => g.Active).Select(g => new { g.Id, g.NameEn, g.NameAr }),
        employmentTypes = UserEmploymentTypes.All,
    };

    public string DateLabel(DateOnly day, string lang) => calendar.Format(day, lang);

    // ── Validation ─────────────────────────────────────────────────────────────────────────────────────────────────────

    private sealed record Checked(DocumentVersionInfo Version, DocumentInfo Document, ValidationResult Result, AudienceResult Audience,
        IReadOnlyList<string> Languages);

    private async Task<Checked> CheckAsync(PublishRequest r, CancellationToken ct)
    {
        permissions.Require(PubPermissions.PublishRetire);
        var v = await versions.GetAsync(r.VersionId, ct) ?? throw new NotFoundException("version_not_found");
        var d = await docs.GetAsync(v.DocumentId, ct) ?? throw new NotFoundException("document_not_found");
        if (r.When is not ("now" or "scheduled")) throw new EpmsProblemException(422, "timing_invalid");
        var gate = await locGate.CanPublishAsync(v.Id, ct);
        var result = await audience.EvaluateAsync(r.Audience.Rules, d.Classification, ct);
        var now = clock.UtcNow;
        DateTimeOffset? effectiveAt = r.When == "now" ? now : r.EffectiveDate is { } day ? TenantTime(day, r.EffectiveTime) : null;
        var live = await db.Publications.AnyAsync(p => p.VersionId == v.Id && (p.Status == PublicationStatuses.Scheduled || p.Status == PublicationStatuses.Published), ct);
        var a = r.Attestation;
        var dueDays = a.DueDays ?? PublishGate.DefaultDueDays;
        var frequency = a.Frequency ?? AttestationFrequencies.EachMajor;
        var quizNotReady = a.Required && a.QuizRequired && (await knowledge.GetAsync(v.Id, ct))?.Ready != true;
        var blockers = PublishGate.Blockers(new PublishGate.Facts(v.Status, v.ApprovalRecordId is not null, d.OwnerId != Guid.Empty,
            !string.IsNullOrEmpty(d.Classification), d.NextReviewDate is not null || d.ReviewFrequencyMonths is > 0, r.When == "scheduled", effectiveAt, now, v.ChangeClass ?? "major", r.Silent,
            a.Required, d.AttestationRequired, result.Members.Count, gate.Allowed ? [] : gate.BlockingLanguages, dueDays is >= 1 and <= 365,
            AttestationFrequencies.All.Contains(frequency) && (frequency != AttestationFrequencies.EveryNMonths || a.FrequencyMonths is >= 1 and <= 60), live, quizNotReady));
        var at = effectiveAt ?? now;
        var languages = (await content.GetLanguagesAsync(v.Id, ct)).DefaultIfEmpty(d.MasterLanguage).Distinct().ToList();
        return new Checked(v, d, new ValidationResult(blockers, result.Members.Count, PublishGate.NeedsMassConfirm(result.Members.Count),
            gate.Allowed && gate.BannerLanguages.Count > 0, gate.BannerLanguages, at,
            PublishGate.AcknowledgeBy(DateOnly.FromDateTime(calendar.ToTenantTime(at).DateTime), dueDays)), result, languages);
    }

    public async Task<ValidationResult> ValidateAsync(PublishRequest r, CancellationToken ct)
    {
        var c = await CheckAsync(r, ct);
        if (c.Result.Blockers.Count > 0) throw Blocked(c.Result.Blockers);
        return c.Result;
    }

    private static EpmsProblemException Blocked(IReadOnlyList<string> blockers) =>
        blockers.Count == 1 && blockers[0] is "not_approved" or "silent_major_not_allowed" or "audience_required"
            ? new EpmsProblemException(422, blockers[0], new Dictionary<string, string[]> { ["blockers"] = [.. blockers] })
            : new EpmsProblemException(422, "publish_blocked", new Dictionary<string, string[]> { ["blockers"] = [.. blockers] });

    /// <summary>A local day and "HH:mm" in the tenant time zone, as an instant.</summary>
    private DateTimeOffset TenantTime(DateOnly day, string? time)
    {
        var t = TimeOnly.TryParse(time, out var parsed) ? parsed : new TimeOnly(8, 0);
        var local = day.ToDateTime(t, DateTimeKind.Unspecified);
        return new DateTimeOffset(local, calendar.TimeZone.GetUtcOffset(local)).ToUniversalTime();
    }

    // ── Publish now / schedule ─────────────────────────────────────────────────────────────────────────────────────────

    public async Task<PublishResponse> PublishAsync(PublishRequest r, CancellationToken ct)
    {
        var c = await CheckAsync(r, ct);
        if (c.Result.Blockers.Count > 0) throw Blocked(c.Result.Blockers);
        if (c.Result.MassConfirmRequired && r.MassConfirm != c.Result.AudienceCount)
            throw new EpmsProblemException(422, "mass_confirmation_required", new Dictionary<string, string[]> { ["count"] = [c.Result.AudienceCount.ToString()] });
        var a = r.Attestation;
        return await uow.ExecuteAsync(async ct2 =>
        {
            var now = clock.UtcNow;
            var rule = new AudienceRuleRow
            {
                Id = Guid.CreateVersion7(), Rules = AudienceJson.Write(r.Audience.Rules), Dynamic = r.Audience.Dynamic, CreatedBy = Me, CreatedAt = now,
            };
            db.AudienceRules.Add(rule);
            var p = new Publication
            {
                Id = Guid.CreateVersion7(), DocumentId = c.Document.Id, VersionId = c.Version.Id, VersionLabel = c.Version.DisplayLabel,
                ChangeClass = c.Version.ChangeClass ?? "major", Languages = [.. c.Languages],
                Status = r.When == "now" ? PublicationStatuses.Published : PublicationStatuses.Scheduled, EffectiveAt = c.Result.EffectiveAt,
                RequestedBy = Me, RequestedAt = now, AudienceRuleId = rule.Id, AudienceCountAtPublish = c.Result.AudienceCount, Silent = r.Silent,
                AttestationRequired = a.Required, AttestationDueDays = a.DueDays ?? PublishGate.DefaultDueDays, Frequency = a.Frequency ?? AttestationFrequencies.EachMajor,
                FrequencyMonths = (a.Frequency ?? AttestationFrequencies.EachMajor) == AttestationFrequencies.EveryNMonths ? a.FrequencyMonths : null,
                ReadProof = AudienceJson.Write(a.ReadProof ?? new ReadProof(false, null, false)), QuizRequired = a.QuizRequired, CampaignId = a.CampaignId,
                MasterOnlyBanner = c.Result.MasterOnlyBanner,
            };
            db.Publications.Add(p);
            try { await db.SaveChangesAsync(ct2); }
            catch (DbUpdateException e) when (e.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
            {
                throw new EpmsProblemException(409, "already_scheduled");
            }
            if (r.When == "now")
            {
                var (supersededId, supersededLabel) = await GoLiveAsync(p, c.Audience.Members, ct2);
                return new PublishResponse(p.Id, p.Status, c.Result.AudienceCount, p.EffectiveAt, supersededId, supersededLabel, p.Materialising);
            }
            outbox.Publish(new PublicationScheduled(p.Id, p.DocumentId, p.VersionId, p.EffectiveAt));
            audit.Record("pub.publication.scheduled", "lib.document", c.Document.Code, null,
                new { publication = p.Id, version = p.VersionLabel, p.EffectiveAt, audience = p.AudienceCountAtPublish, p.Silent });
            ScheduleGoLive(p);
            return new PublishResponse(p.Id, p.Status, c.Result.AudienceCount, p.EffectiveAt, null, null, false);
        }, ct);
    }

    private void ScheduleGoLive(Publication p)
    {
        var tenantId = tenant.TenantId;
        var delay = p.EffectiveAt - clock.UtcNow;
        uow.AfterCommit(() => jobs.ScheduleForTenant<GoLiveJob>(tenantId, $"pub:{p.Id:N}:go", delay < TimeSpan.Zero ? TimeSpan.Zero : delay,
            new GoLiveJob.Args(p.Id)));
    }

    /// <summary>
    /// The publish transaction (M09 §5): the version becomes Published and the one in force Superseded (M05), the languages take the BR-04 slots,
    /// the audience is written (inline up to 5,000 people, else by a resumable job), then the events, notifications and audit.
    /// Runs inside the caller's transaction.
    /// </summary>
    public async Task<(Guid? SupersededVersionId, string? SupersededLabel)> GoLiveAsync(Publication p, IReadOnlySet<Guid> members, CancellationToken ct)
    {
        var d = await docs.GetAsync(p.DocumentId, ct) ?? throw new NotFoundException("document_not_found");
        var now = clock.UtcNow;
        var effective = DateOnly.FromDateTime(calendar.ToTenantTime(p.EffectiveAt).DateTime);
        var result = await lifecycle.MarkPublishedAsync(p.VersionId, effective, ct);

        string? supersededLabel = null;
        var previous = await db.Publications.Where(x => x.DocumentId == p.DocumentId && x.Status == PublicationStatuses.Published && x.Id != p.Id).ToListAsync(ct);
        foreach (var old in previous)
        {
            old.Status = PublicationStatuses.Superseded; old.EndedAt = now; old.Version++;
            supersededLabel ??= old.VersionLabel;
            await db.PublicationLanguages.Where(l => l.PublicationId == old.Id).ExecuteUpdateAsync(s => s.SetProperty(l => l.Status, PublicationStatuses.Superseded), ct);
            outbox.Publish(new VersionSuperseded(old.Id, old.DocumentId, old.VersionId, p.Id));
        }
        if (supersededLabel is null && result.SupersededVersionId is { } sv) supersededLabel = (await versions.GetAsync(sv, ct))?.DisplayLabel;

        p.Status = PublicationStatuses.Published; p.PublishedAt = now; p.PublishedBy = p.RequestedBy; p.Version++;
        foreach (var lang in p.Languages)
            db.PublicationLanguages.Add(new PublicationLanguage { PublicationId = p.Id, DocumentId = p.DocumentId, Language = lang, Status = PublicationStatuses.Published });
        p.AudienceCountAtPublish = members.Count;
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException e) when (e.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            throw new EpmsProblemException(409, "already_published_concurrently");
        }

        audit.Record("pub.publication.published", "lib.document", d.Code,
            supersededLabel is null ? null : new { version = supersededLabel, status = PublicationStatuses.Published },
            new { publication = p.Id, version = p.VersionLabel, languages = p.Languages, audience = members.Count, p.Silent, p.AttestationRequired,
                p.AttestationDueDays, p.Frequency, superseded = result.SupersededVersionId });

        if (members.Count > PublishGate.InlineMaterialiseLimit)
        {
            p.Materialising = true;
            await db.SaveChangesAsync(ct);
            var tenantId = tenant.TenantId;
            uow.AfterCommit(() => jobs.EnqueueForTenant<MaterialiseJob>(tenantId, $"pub:{p.Id:N}:materialise", new MaterialiseJob.Args(p.Id)));
        }
        else
        {
            await InsertMembersAsync(p.Id, members.ToList(), "initial", now, ct);
            p.MaterialisedCount = members.Count;
            await AnnounceAsync(p, d, members, ct);
        }
        return (result.SupersededVersionId, supersededLabel);
    }

    /// <summary>After the audience is written: the frozen event for M10/M15/M20, the notifications (unless silent) and external access.</summary>
    public async Task AnnounceAsync(Publication p, DocumentInfo d, IReadOnlyCollection<Guid> members, CancellationToken ct)
    {
        outbox.Publish(new VersionPublished(p.Id, p.DocumentId, p.VersionId, p.Languages, p.ChangeClass, p.Silent, p.AttestationRequired) { ActorId = p.PublishedBy ?? p.RequestedBy });
        if (!p.Silent) await notify.PublishedAsync(d, p, members, ct);
        p.NotifiedAt = clock.UtcNow;
        var people = await audience.PeopleAsync(ct);
        var externals = people.Where(x => x.IsExternal && members.Contains(x.Id)).Select(x => x.Id).ToList();
        p.ExternalVisible = externals.Count > 0;
        await db.SaveChangesAsync(ct);
        await docLifecycle.SetExternalAudienceAsync(p.DocumentId, externals, ct);
    }

    /// <summary>Audience rows in batches of 1,000 (SDC §3.6). COPY is refused on row-level-secured tables, so each batch is one unnest insert.</summary>
    public async Task InsertMembersAsync(Guid publicationId, IReadOnlyList<Guid> userIds, string reason, DateTimeOffset at, CancellationToken ct)
    {
        var tenantId = tenant.TenantId;
        for (var i = 0; i < userIds.Count; i += 1000)
        {
            var batch = userIds.Skip(i).Take(1000).ToArray();
            await db.Database.ExecuteSqlRawAsync(
                """
                INSERT INTO pub.audience_member (tenant_id, publication_id, user_id, added_at, reason)
                SELECT @t, @p, u, @at, @reason FROM unnest(@ids) AS u
                WHERE NOT EXISTS (SELECT 1 FROM pub.audience_member m WHERE m.publication_id = @p AND m.user_id = u AND m.removed_at IS NULL)
                """,
                [new NpgsqlParameter("t", tenantId), new NpgsqlParameter("p", publicationId), new NpgsqlParameter("at", at),
                    new NpgsqlParameter("reason", reason), new NpgsqlParameter("ids", NpgsqlDbType.Array | NpgsqlDbType.Uuid) { Value = batch }], ct);
        }
    }

    // ── Cancel / withdraw ──────────────────────────────────────────────────────────────────────────────────────────────

    public async Task CancelAsync(Guid publicationId, CancellationToken ct)
    {
        permissions.Require(PubPermissions.PublishRetire);
        await uow.ExecuteAsync(async c =>
        {
            var p = await db.Publications.FirstOrDefaultAsync(x => x.Id == publicationId, c) ?? throw new NotFoundException("publication_not_found");
            if (p.Status != PublicationStatuses.Scheduled) throw new EpmsProblemException(409, "not_scheduled");
            p.Status = PublicationStatuses.Cancelled; p.EndedAt = clock.UtcNow; p.Version++;
            var d = await docs.GetAsync(p.DocumentId, c);
            audit.Record("pub.publication.cancelled", "lib.document", d?.Code ?? p.DocumentId.ToString(), new { status = PublicationStatuses.Scheduled },
                new { publication = p.Id, status = PublicationStatuses.Cancelled });
        }, ct);
    }

    /// <summary>
    /// Withdraw (PUB-05): a scheduled publication is called off, and the version goes back to Approved, or to Draft when it needs changes.
    /// An approved version without a schedule can only go back to Draft.
    /// </summary>
    public async Task WithdrawAsync(Guid documentId, WithdrawRequest r, CancellationToken ct)
    {
        permissions.Require(PubPermissions.PublishRetire);
        if (string.IsNullOrWhiteSpace(r.Reason)) throw new EpmsProblemException(422, "reason_missing");
        if (r.ToStatus is not ("approved" or "draft")) throw new EpmsProblemException(422, "to_status_invalid");
        await uow.ExecuteAsync(async c =>
        {
            var d = await docs.GetAsync(documentId, c) ?? throw new NotFoundException("document_not_found");
            var v = (await versions.ListAsync(documentId, c)).FirstOrDefault(x => x.Status == "approved") ?? throw new EpmsProblemException(409, "nothing_to_withdraw");
            var p = await db.Publications.FirstOrDefaultAsync(x => x.VersionId == v.Id && x.Status == PublicationStatuses.Scheduled, c);
            if (p is null && r.ToStatus == "approved") throw new EpmsProblemException(409, "nothing_to_withdraw");
            if (p is not null) { p.Status = PublicationStatuses.Withdrawn; p.EndedAt = clock.UtcNow; p.Version++; }
            if (r.ToStatus == "draft") await lifecycle.WithdrawAsync(v.Id, c);
            await db.SaveChangesAsync(c);
            outbox.Publish(new DocumentWithdrawn(documentId, v.Id, p?.Id, r.ToStatus, r.Reason.Trim()));
            audit.Record("pub.document.withdrawn", "lib.document", d.Code, new { status = p is null ? "approved" : PublicationStatuses.Scheduled },
                new { version = v.Id, publication = p?.Id, toStatus = r.ToStatus, reason = r.Reason.Trim() });
        }, ct);
    }
}
