using System.Net;
using Epms.Kernel.Api;
using Epms.Kernel.Audit;
using Epms.Kernel.Data;
using Epms.Kernel.Events;
using Epms.Kernel.Security;
using Epms.Kernel.Time;
using Epms.Modules.Adm.Contracts;
using Epms.Modules.Att.Contracts;
using Epms.Modules.Att.Domain;
using Epms.Modules.Att.Infrastructure;
using Epms.Modules.Iam.Contracts;
using Epms.Modules.Lib.Contracts;
using Epms.Modules.Pub.Contracts;
using Epms.Modules.Versions.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Att.Application;

public sealed record ProgressRequest(int? ScrollPct, int? ActiveSecondsDelta, Guid? AttachmentOpened);
public sealed record AcknowledgeRequest(string Language, string StatementHash, bool Agree);
public sealed record DeclineRequest(string? Reason);

public sealed record PanelAttachment(Guid Id, string Name, bool Opened);
public sealed record PanelRequirements(bool Scroll, int? MinSeconds, bool Attachments, IReadOnlyList<PanelAttachment> AttachmentList);
public sealed record PanelProgress(int ScrollPct, int ActiveSeconds, int AttachmentsOpened, int AttachmentsTotal);
/// <summary>A heartbeat's answer: only what changes while reading (the panel merges it), so a beat stays cheap under thousands of readers.</summary>
public sealed record ProgressResult(string Status, PanelProgress Progress, IReadOnlyList<string> Missing, bool CanAcknowledge, IReadOnlyList<Guid> AttachmentsOpened);
public sealed record PanelQuiz(bool Required, bool Passed, int? Score, int PassMark, int? AttemptsLeft = null, int AttemptsUsed = 0);
public sealed record PanelStatement(string Language, string Text, string Hash);
public sealed record AttestationPanel(Guid Id, string Status, string VersionLabel, DateTimeOffset AssignedAt, DateTimeOffset DueAt, int DaysLeft, bool Overdue,
    PanelRequirements Requirements, PanelProgress Progress, PanelQuiz Quiz, IReadOnlyList<string> Missing, bool CanAcknowledge,
    IReadOnlyList<PanelStatement> Statements, DateTimeOffset? CompletedAt, string? Language, Guid VersionId = default);

public sealed record MyItem(Guid Id, string DocumentCode, string? TitleEn, string? TitleAr, string VersionLabel, string Status, DateTimeOffset AssignedAt,
    DateTimeOffset DueAt, int DaysLeft, DateTimeOffset? CompletedAt, string? Language, int? QuizScore, bool Offline, Guid? CampaignId, bool Late);
public sealed record MySummary(int Completed, int Pending, int Overdue, int CompletionPct, IReadOnlyList<MonthCount> PerMonth);
public sealed record MonthCount(string Month, int Count);

/// <summary>My acknowledgments and the acknowledge panel actions (ATT-02..05, PRT-07). Every query is limited to the caller's own rows.</summary>
internal sealed class AttestationService(AttDbContext db, IUnitOfWork uow, ICurrentUser me, IPermissionService permissions, IClock clock,
    ITenantCalendar calendar, IAuditWriter audit, IOutbox outbox, IDocumentCatalogue docs, IVersionQueries versions, IPublicationReader publications,
    IPublishedContentProvider content, IQuizGate quiz, ITrainingGate training, Statements statements, IUserDirectory users, AttNotifier notify, DisciplinaryService disciplinary,
    IDocumentTypeCatalogue types)
{
    public const int MinDeclineReason = 10, MaxDeclineReason = 2000;

    private async Task<Attestation> MineAsync(Guid id, CancellationToken ct, bool track = false)
    {
        var uid = me.Id();
        var q = track ? db.Attestations : db.Attestations.AsNoTracking();
        return await q.FirstOrDefaultAsync(a => a.Id == id && a.UserId == uid, ct) ?? throw new NotFoundException("attestation_not_found");
    }

    private async Task<int> DaysLeftAsync(DateTimeOffset due, CancellationToken ct)
    {
        await calendar.GetAsync(ct);
        return AttDates.LocalDay(due, calendar.TimeZone).DayNumber - calendar.Today.DayNumber;
    }

    // ── Panel ────────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>My latest request for the document (open first, else the last completed) with requirements, progress, quiz and statements.</summary>
    public async Task<AttestationPanel?> PanelAsync(Guid documentId, CancellationToken ct)
    {
        var uid = me.Id();
        var rows = await db.Attestations.AsNoTracking().Where(a => a.UserId == uid && a.DocumentId == documentId
            && (AttStatuses.Open.Contains(a.Status) || a.Status == AttStatuses.Completed)).ToListAsync(ct);
        var a = rows.Where(r => r.IsOpen).OrderBy(r => r.DueAt).FirstOrDefault() ?? rows.Where(r => r.Status == AttStatuses.Completed).MaxBy(r => r.CompletedAt);
        return a is null ? null : await BuildPanelAsync(a, ct);
    }

    /// <summary>The panel of one of my requests (M20 chat cards); null when it isn't mine.</summary>
    internal async Task<AttestationPanel?> PanelForAsync(Guid attestationId, CancellationToken ct)
    {
        var uid = me.Id();
        var a = await db.Attestations.AsNoTracking().FirstOrDefaultAsync(x => x.Id == attestationId && x.UserId == uid, ct);
        return a is null ? null : await BuildPanelAsync(a, ct);
    }

    private async Task<AttestationPanel> BuildPanelAsync(Attestation a, CancellationToken ct)
    {
        var d = await docs.GetAsync(a.DocumentId, ct) ?? throw new NotFoundException("document_not_found");
        var (proof, quizRequired) = await SettingsAsync(a, ct);
        var progress = await db.Progress.AsNoTracking().FirstOrDefaultAsync(p => p.AttestationId == a.Id, ct);
        var attachments = proof?.OpenAttachments == true ? await AttachmentsAsync(a.DocumentId, ct) : [];
        var q = quizRequired ? await quiz.StatusAsync(a.UserId, a.VersionId, ct) : new QuizStatus(false, null, 80, null);
        var gate = AttGate.Evaluate(proof, progress, attachments.Select(x => x.FileId).ToList(), quizRequired, q.Passed);
        var trainingOpen = a.IsOpen && await training.OutstandingAsync(a.UserId, a.DocumentId, ct) > 0;
        var langs = d.Languages.Count > 0 ? d.Languages : [d.MasterLanguage];
        var texts = new List<PanelStatement>();
        foreach (var l in langs.Where(l => l is "en" or "ar").Distinct())
        {
            var text = await statements.RenderAsync(d, a.VersionLabel, l, ct);
            texts.Add(new PanelStatement(l, text, AttStatement.Hash(text)));
        }
        var opened = progress?.AttachmentsOpened ?? [];
        return new AttestationPanel(a.Id, a.Status, a.VersionLabel, a.AssignedAt, a.DueAt, await DaysLeftAsync(a.DueAt, ct),
            a.IsOpen && clock.UtcNow > a.DueAt,
            new PanelRequirements(proof?.ScrollToEnd == true, proof?.MinReadingSeconds is > 0 ? proof.MinReadingSeconds : null,
                proof?.OpenAttachments == true && attachments.Count > 0,
                attachments.Select(x => new PanelAttachment(x.FileId, x.Name, opened.Contains(x.FileId))).ToList()),
            new PanelProgress(progress?.MaxScrollPct ?? 0, progress?.ActiveSeconds ?? 0, attachments.Count(x => opened.Contains(x.FileId)), attachments.Count),
            new PanelQuiz(quizRequired, q.Passed, q.Score, q.PassMark, q.AttemptsLeft, q.AttemptsUsed), WithTraining(gate.Missing, trainingOpen),
            a.IsOpen && gate.CanAcknowledge && !trainingOpen, texts, a.CompletedAt, a.Language, a.VersionId);
    }

    /// <summary>The panel's "still to do" list: read-proof items, then required training (TRN-03) when some is outstanding.</summary>
    internal static IReadOnlyList<string> WithTraining(IReadOnlyList<string> missing, bool trainingOpen) => trainingOpen ? [.. missing, "training"] : missing;

    /// <summary>The read-proof and quiz settings of the request's publication (none for seeded or campaign rows without one).</summary>
    private async Task<(ReadProof? Proof, bool Quiz)> SettingsAsync(Attestation a, CancellationToken ct)
    {
        var p = a.PublicationId is { } pid ? await publications.AttestationSettingsAsync(pid, ct) : null;
        if (p is null) return (null, false);
        var r = p.ReadProof;
        return (r.ScrollToEnd || r.MinReadingSeconds is > 0 || r.OpenAttachments ? r : null, p.QuizRequired);
    }

    private async Task<IReadOnlyList<PublishedAttachment>> AttachmentsAsync(Guid documentId, CancellationToken ct) =>
        (await content.GetAsync(documentId, ct))?.Attachments ?? [];

    // ── Actions ──────────────────────────────────────────────────────────────────────────────────────────────────

    public async Task<AttestationPanel> OpenAsync(Guid id, CancellationToken ct)
    {
        permissions.Require(AttPermissions.Attest);
        await uow.ExecuteAsync(async c =>
        {
            var a = await MineAsync(id, c, track: true);
            if (a.OpenedAt is not null || !a.IsOpen) return;
            a.OpenedAt = clock.UtcNow;
            a.Status = AttStateMachine.Next(a.Status, AttStateMachine.Open);
            await db.SaveChangesAsync(c);
            outbox.Publish(new AttOpened(a.Id, a.UserId, a.DocumentId));
        }, ct);
        return await BuildPanelAsync(await MineAsync(id, ct), ct);
    }

    /// <summary>Heartbeat (ATT-03): scroll only grows, active seconds are capped by the time since the last beat, attachments are recorded once.</summary>
    public async Task<ProgressResult> ProgressAsync(Guid id, ProgressRequest body, CancellationToken ct)
    {
        permissions.Require(AttPermissions.Attest);
        return await uow.ExecuteAsync(async c =>
        {
            var a = await MineAsync(id, c, track: true);
            if (!a.IsOpen) throw new EpmsProblemException(409, "attestation_closed");
            var now = clock.UtcNow;
            var (proof, quizRequired) = await SettingsAsync(a, c);
            // Attachments are looked up only when the publication asks for them, or to validate an "opened" claim.
            IReadOnlyList<PublishedAttachment>? docAttachments = null;
            async Task<IReadOnlyList<PublishedAttachment>> Attachments() => docAttachments ??= await AttachmentsAsync(a.DocumentId, c);
            var p = await db.Progress.FirstOrDefaultAsync(x => x.AttestationId == a.Id, c);
            if (p is null) { p = new ReadProgress { AttestationId = a.Id }; db.Progress.Add(p); }
            p.MaxScrollPct = Math.Max(p.MaxScrollPct, Math.Clamp(body.ScrollPct ?? 0, 0, 100));
            p.ActiveSeconds += AttGate.AcceptedSeconds(body.ActiveSecondsDelta ?? 0, p.LastHeartbeatAt, now);
            if (body.AttachmentOpened is { } file && !p.AttachmentsOpened.Contains(file) && (await Attachments()).Any(x => x.FileId == file))
                p.AttachmentsOpened = [.. p.AttachmentsOpened, file];
            p.LastHeartbeatAt = now;
            if (a.OpenedAt is null) { a.OpenedAt = now; outbox.Publish(new AttOpened(a.Id, a.UserId, a.DocumentId)); }
            if (a.Status == AttStatuses.Assigned) a.Status = AttStatuses.InProgress;
            var required = proof?.OpenAttachments == true ? (await Attachments()).Select(x => x.FileId).ToList() : [];
            var passed = quizRequired && (await quiz.StatusAsync(a.UserId, a.VersionId, c)).Passed;
            var gate = AttGate.Evaluate(proof, p, required, quizRequired, passed);
            if (a.ReadProofMetAt is null && gate.ReadProofMet)
            {
                a.ReadProofMetAt = now;
                outbox.Publish(new AttReadProofMet(a.Id, a.UserId, a.DocumentId));
            }
            await db.SaveChangesAsync(c);
            var trainingOpen = await training.OutstandingAsync(a.UserId, a.DocumentId, c) > 0;
            return new ProgressResult(a.Status, new PanelProgress(p.MaxScrollPct, p.ActiveSeconds, required.Count(f => p.AttachmentsOpened.Contains(f)), required.Count),
                WithTraining(gate.Missing, trainingOpen), gate.CanAcknowledge && !trainingOpen, p.AttachmentsOpened);
        }, ct);
    }

    /// <summary>
    /// Acknowledge (ATT-02): the server re-checks every gate, whatever the client shows. Records language, time, IP, user agent, the exact
    /// statement text and its hash, and the quiz result; the row is immutable afterwards (DB trigger).
    /// </summary>
    public async Task<AttestationPanel> AcknowledgeAsync(Guid id, AcknowledgeRequest body, IPAddress? ip, string? userAgent, CancellationToken ct)
    {
        permissions.Require(AttPermissions.Attest);
        if (!body.Agree) throw new EpmsProblemException(422, "agreement_required");
        var language = body.Language is "ar" ? "ar" : body.Language is "en" ? "en" : throw new EpmsProblemException(422, "language_invalid");
        await uow.ExecuteAsync(async c =>
        {
            var a = await MineAsync(id, c, track: true);
            if (!a.IsOpen) throw new EpmsProblemException(409, "attestation_closed");
            var d = await docs.GetAsync(a.DocumentId, c) ?? throw new NotFoundException("document_not_found");
            if (d.Status == "retired" || !await publications.AcceptsNewAssignmentsAsync(d.Id, c)) throw new EpmsProblemException(409, "document_retired");
            var current = await versions.GetPublishedAsync(d.Id, c);
            if (current is not null && current.Id != a.VersionId) throw new EpmsProblemException(409, "version_superseded");
            // TRN-03: training the document requires comes first (it is done outside EPMS, so it can't be part of the reading steps).
            if (await training.OutstandingAsync(a.UserId, a.DocumentId, c) > 0) throw new EpmsProblemException(422, "training_not_completed");
            var (proof, quizRequired) = await SettingsAsync(a, c);
            var progress = await db.Progress.AsNoTracking().FirstOrDefaultAsync(p => p.AttestationId == a.Id, c);
            var attachments = proof?.OpenAttachments == true ? (await AttachmentsAsync(d.Id, c)).Select(x => x.FileId).ToList() : [];
            var q = quizRequired ? await quiz.StatusAsync(a.UserId, a.VersionId, c) : null;
            var gate = AttGate.Evaluate(proof, progress, attachments, quizRequired, q?.Passed == true);
            if (!gate.ReadProofMet)
                throw new EpmsProblemException(422, "read_proof_not_met", new Dictionary<string, string[]> { ["missing"] = [.. gate.Missing] });
            if (quizRequired && q?.Passed != true) throw new EpmsProblemException(422, "quiz_not_passed");
            if (!d.Languages.Contains(language) && d.MasterLanguage != language) throw new EpmsProblemException(422, "language_invalid");
            var text = await statements.RenderAsync(d, a.VersionLabel, language, c);
            var hash = AttStatement.Hash(text);
            if (!string.Equals(hash, body.StatementHash, StringComparison.OrdinalIgnoreCase)) throw new EpmsProblemException(422, "statement_changed");
            var now = clock.UtcNow;
            var retention = (await types.GetAsync(d.TypeCode, c))?.RetentionYears ?? 7;
            a.Status = AttStatuses.Completed; a.CompletedAt = now; a.Late = now > a.DueAt; a.Language = language; a.Ip = ip;
            a.UserAgent = userAgent is { Length: > 1000 } ? userAgent[..1000] : userAgent; a.StatementText = text; a.StatementHash = hash;
            a.QuizScore = q?.Score; a.QuizAttemptId = q?.AttemptId; a.ReadProofMetAt ??= now; a.RetainUntil = AttDates.RetainUntil(now, retention);
            await db.SaveChangesAsync(c);
            audit.Record("att.attestation.completed", "att.attestation", a.Id.ToString(), null,
                new { document = d.Code, version = a.VersionLabel, language, hash, quiz = a.QuizScore, late = a.Late });
            outbox.Publish(new AttCompleted(a.Id, a.UserId, a.DocumentId, a.VersionId, language, a.Late, false));
        }, ct);
        return await BuildPanelAsync(await MineAsync(id, ct), ct);
    }

    /// <summary>Decline with a reason (ATT-05): the owner and everyone with campaign rights (compliance) are notified; ATT-13 may raise a case.</summary>
    public async Task DeclineAsync(Guid id, DeclineRequest body, CancellationToken ct)
    {
        permissions.Require(AttPermissions.Attest);
        var reason = body.Reason?.Trim() ?? "";
        if (reason.Length < MinDeclineReason) throw new EpmsProblemException(422, "reason_required");
        if (reason.Length > MaxDeclineReason) throw new EpmsProblemException(422, "reason_too_long");
        await uow.ExecuteAsync(async c =>
        {
            var a = await MineAsync(id, c, track: true);
            if (!a.IsOpen) throw new EpmsProblemException(409, "attestation_closed");
            var d = await docs.GetAsync(a.DocumentId, c) ?? throw new NotFoundException("document_not_found");
            a.Status = AttStatuses.Declined; a.DeclineReason = reason; a.CompletedAt = clock.UtcNow;
            var retention = (await types.GetAsync(d.TypeCode, c))?.RetentionYears ?? 7;
            a.RetainUntil = AttDates.RetainUntil(a.CompletedAt.Value, retention);
            await db.SaveChangesAsync(c);
            audit.Record("att.attestation.declined", "att.attestation", a.Id.ToString(), null, new { document = d.Code, version = a.VersionLabel, reason });
            outbox.Publish(new AttDeclined(a.Id, a.UserId, a.DocumentId, a.VersionId, reason));
            var compliance = (await users.ListByPermissionAsync(AttPermissions.ManageCampaigns, c)).Select(u => u.Id);
            var name = (await users.GetAsync(a.UserId, c));
            await notify.RaiseAsync("attestation.declined", compliance.Append(d.OwnerId).Where(u => u != a.UserId).ToList(), d.Code, $"att:{a.Id:N}:declined",
                lang => new Dictionary<string, string> { ["employee.name"] = name?.DisplayName(lang) ?? "", ["reason"] = reason }, c);
            await disciplinary.RaiseAsync(a, d, DisciplinaryService.Declined, c);
        }, ct);
    }

    // ── My Acknowledgments ───────────────────────────────────────────────────────────────────────────────────────

    public async Task<IReadOnlyList<MyItem>> MineListAsync(string status, CancellationToken ct)
    {
        var uid = me.Id();
        var q = db.Attestations.AsNoTracking().Where(a => a.UserId == uid);
        q = status == "history" ? q.Where(a => a.Status == AttStatuses.Completed) : q.Where(a => AttStatuses.Open.Contains(a.Status));
        var rows = status == "history" ? await q.OrderByDescending(a => a.CompletedAt).Take(500).ToListAsync(ct) : await q.OrderBy(a => a.DueAt).Take(500).ToListAsync(ct);
        var docMap = (await docs.GetManyAsync(rows.Select(r => r.DocumentId).Distinct().ToList(), ct)).ToDictionary(d => d.Id);
        await calendar.GetAsync(ct);
        var now = clock.UtcNow;
        return rows.Select(a =>
        {
            var d = docMap.GetValueOrDefault(a.DocumentId);
            var status = a.IsOpen && now > a.DueAt ? AttStatuses.Overdue : a.Status;
            return new MyItem(a.Id, d?.Code ?? "", d?.TitleEn, d?.TitleAr, a.VersionLabel, status, a.AssignedAt, a.DueAt,
                AttDates.LocalDay(a.DueAt, calendar.TimeZone).DayNumber - calendar.Today.DayNumber, a.CompletedAt, a.Language, a.QuizScore, a.Offline, a.CampaignId, a.Late);
        }).ToList();
    }

    /// <summary>Completion % = completed / (completed + open); cancelled and declined are left out of the denominator (BR-18).</summary>
    public async Task<MySummary> SummaryAsync(CancellationToken ct)
    {
        var uid = me.Id();
        var rows = await db.Attestations.AsNoTracking().Where(a => a.UserId == uid && (a.Status == AttStatuses.Completed || AttStatuses.Open.Contains(a.Status)))
            .Select(a => new { a.Status, a.DueAt, a.CompletedAt }).ToListAsync(ct);
        var now = clock.UtcNow;
        var completed = rows.Count(r => r.Status == AttStatuses.Completed);
        var open = rows.Count - completed;
        var overdue = rows.Count(r => r.Status != AttStatuses.Completed && r.DueAt < now);
        await calendar.GetAsync(ct);
        var today = calendar.Today;
        var months = Enumerable.Range(0, 12).Select(i => new DateOnly(today.Year, today.Month, 1).AddMonths(i - 11)).ToList();
        var perMonth = months.Select(m => new MonthCount(m.ToString("yyyy-MM"), rows.Count(r => r.CompletedAt is { } c
            && AttDates.LocalDay(c, calendar.TimeZone) is var day && day.Year == m.Year && day.Month == m.Month))).ToList();
        return new MySummary(completed, open, overdue, AttFunnel.Pct(completed, completed + open), perMonth);
    }
}
