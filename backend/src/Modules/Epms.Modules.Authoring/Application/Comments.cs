using Epms.Kernel.Api;
using Epms.Kernel.Audit;
using Epms.Kernel.Data;
using Epms.Kernel.Events;
using Epms.Kernel.Notifications;
using Epms.Kernel.Time;
using Epms.Modules.Authoring.Contracts;
using Epms.Modules.Authoring.Domain;
using Epms.Modules.Authoring.Infrastructure;
using Epms.Modules.Iam.Contracts;
using Epms.Modules.Lib.Contracts;
using Epms.Modules.Versions.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Authoring.Application;

/// <summary>A comment; <paramref name="Mentions"/> resolves the body's @{id} tokens to names for display.</summary>
public sealed record CommentDto(Guid Id, PersonRef? Author, string Body, DateTimeOffset CreatedAt, DateTimeOffset? EditedAt, bool CanEdit, bool CanDelete,
    IReadOnlyList<PersonRef> Mentions);
public sealed record ThreadDto(Guid Id, string? ClauseKey, string? ClauseNumber, string? Quote, string Status, bool Detached, PersonRef? CreatedBy,
    DateTimeOffset CreatedAt, PersonRef? ResolvedBy, DateTimeOffset? ResolvedAt, IReadOnlyList<CommentDto> Comments);
public sealed record NewThreadRequest(string? ClauseKey, string? Quote, string? Body);
public sealed record CommentRequest(string? Body);

/// <summary>Comments anchored to text (AUT-05): threads, replies, resolve and @mentions. Comments never reach exports or published content.</summary>
internal sealed class CommentService(AutDbContext db, IUnitOfWork uow, AutAccess access, IVersionQueries versions, IUserDirectory users,
    INotifier notifier, IAuditWriter audit, IOutbox outbox, IClock clock)
{
    private const int MaxBody = 4000;

    public async Task<IReadOnlyList<ThreadDto>> ListAsync(Guid variantId, CancellationToken ct)
    {
        var (variant, _, _) = await LoadAsync(variantId, Gate.Read, ct);
        var threads = await db.Threads.AsNoTracking().Where(t => t.VariantId == variant.Id).OrderBy(t => t.CreatedAt).ToListAsync(ct);
        var ids = threads.Select(t => t.Id).ToList();
        var comments = await db.Comments.AsNoTracking().Where(c => ids.Contains(c.ThreadId)).OrderBy(c => c.CreatedAt).ToListAsync(ct);
        var numbers = await db.Clauses.AsNoTracking().Where(c => c.VariantId == variant.Id).ToDictionaryAsync(c => c.StableKey, c => c.Number, ct);
        var people = (await users.GetManyAsync(comments.Select(c => c.AuthorId).Concat(threads.Select(t => t.CreatedBy))
            .Concat(threads.Where(t => t.ResolvedBy is not null).Select(t => t.ResolvedBy!.Value)).Concat(comments.SelectMany(c => Mentions.Parse(c.Body)))
            .Distinct().ToList(), ct)).ToDictionary(u => u.Id);
        PersonRef? P(Guid? id) => id is { } x && people.TryGetValue(x, out var u) ? new PersonRef(u.Id, u.NameEn, u.NameAr, u.Initials, u.AvatarColor) : null;
        var now = clock.UtcNow;
        return threads.Select(t =>
        {
            var list = comments.Where(c => c.ThreadId == t.Id).ToList();
            return new ThreadDto(t.Id, t.ClauseKey, t.ClauseKey is { } k && numbers.TryGetValue(k, out var n) ? n : null, t.Quote, t.Status, t.Detached,
                P(t.CreatedBy), t.CreatedAt, P(t.ResolvedBy), t.ResolvedAt,
                list.Select((c, i) => new CommentDto(c.Id, P(c.AuthorId), c.Body, c.CreatedAt, c.EditedAt, CommentRules.CanEdit(c, access.Me, now),
                    CommentRules.CanDelete(c, access.Me, i < list.Count - 1),
                    Mentions.Parse(c.Body).Select(m => P(m)).OfType<PersonRef>().ToList())).ToList());
        }).ToList();
    }

    public async Task<ThreadDto> CreateThreadAsync(Guid variantId, NewThreadRequest r, CancellationToken ct)
    {
        var (variant, d, _) = await LoadAsync(variantId, Gate.Comment, ct);
        var body = Body(r.Body);
        if (string.IsNullOrWhiteSpace(r.ClauseKey) || !await db.Clauses.AnyAsync(c => c.VariantId == variant.Id && c.StableKey == r.ClauseKey, ct))
            throw new ValidationFailedException(new Dictionary<string, string[]> { ["clauseKey"] = ["unknown"] });
        var thread = new CommentThread
        {
            Id = Guid.CreateVersion7(), VariantId = variant.Id, ClauseKey = r.ClauseKey, Quote = r.Quote?.Trim() is { Length: > 0 } q ? q[..Math.Min(q.Length, 300)] : null,
            CreatedBy = access.Me, CreatedAt = clock.UtcNow,
        };
        var comment = new Comment { Id = Guid.CreateVersion7(), ThreadId = thread.Id, AuthorId = access.Me, Body = body, CreatedAt = clock.UtcNow };
        await uow.ExecuteAsync(async c =>
        {
            db.Threads.Add(thread);
            db.Comments.Add(comment);
            await RaiseAsync(d, variant, thread, comment, c);
        }, ct);
        return (await ListAsync(variantId, ct)).First(t => t.Id == thread.Id);
    }

    public async Task<ThreadDto> ReplyAsync(Guid threadId, CommentRequest r, CancellationToken ct)
    {
        var thread = await db.Threads.AsNoTracking().FirstOrDefaultAsync(t => t.Id == threadId, ct) ?? throw new NotFoundException();
        var (variant, d, _) = await LoadAsync(thread.VariantId, Gate.Comment, ct);
        var comment = new Comment { Id = Guid.CreateVersion7(), ThreadId = thread.Id, AuthorId = access.Me, Body = Body(r.Body), CreatedAt = clock.UtcNow };
        await uow.ExecuteAsync(async c =>
        {
            db.Comments.Add(comment);
            await RaiseAsync(d, variant, thread, comment, c);
        }, ct);
        return (await ListAsync(thread.VariantId, ct)).First(t => t.Id == thread.Id);
    }

    public async Task<ThreadDto> ResolveAsync(Guid threadId, bool resolved, CancellationToken ct)
    {
        var thread = await db.Threads.AsNoTracking().FirstOrDefaultAsync(t => t.Id == threadId, ct) ?? throw new NotFoundException();
        // Resolving is the editors' call; a reviewer may only resolve or reopen the threads they started themselves.
        await LoadAsync(thread.VariantId, thread.CreatedBy == access.Me ? Gate.Comment : Gate.Edit, ct);
        await uow.ExecuteAsync(async c =>
        {
            var t = await db.Threads.FirstAsync(x => x.Id == threadId, c);
            t.Status = resolved ? "resolved" : "open";
            t.ResolvedBy = resolved ? access.Me : null;
            t.ResolvedAt = resolved ? clock.UtcNow : null;
        }, ct);
        return (await ListAsync(thread.VariantId, ct)).First(t => t.Id == threadId);
    }

    /// <summary>Editing is allowed for 10 minutes after posting, and only by the author.</summary>
    public async Task EditAsync(Guid commentId, CommentRequest r, CancellationToken ct)
    {
        var (comment, _) = await CommentAsync(commentId, ct);
        if (!CommentRules.CanEdit(comment, access.Me, clock.UtcNow)) throw new EpmsProblemException(409, "comment_locked");
        var body = Body(r.Body);
        await uow.ExecuteAsync(async c =>
        {
            var x = await db.Comments.FirstAsync(y => y.Id == commentId, c);
            x.Body = body; x.EditedAt = clock.UtcNow;
        }, ct);
    }

    /// <summary>Only your own comment, and only while nobody has replied after it. The first comment takes its thread with it.</summary>
    public async Task DeleteAsync(Guid commentId, CancellationToken ct)
    {
        var (comment, thread) = await CommentAsync(commentId, ct);
        var hasLater = await db.Comments.AnyAsync(c => c.ThreadId == thread.Id && c.CreatedAt > comment.CreatedAt, ct);
        if (!CommentRules.CanDelete(comment, access.Me, hasLater)) throw new EpmsProblemException(409, "comment_locked");
        await uow.ExecuteAsync(async c =>
        {
            var first = !await db.Comments.AnyAsync(x => x.ThreadId == thread.Id && x.CreatedAt < comment.CreatedAt, c);
            if (first) db.Threads.Remove(await db.Threads.FirstAsync(t => t.Id == thread.Id, c));
            else db.Comments.Remove(await db.Comments.FirstAsync(x => x.Id == commentId, c));
        }, ct);
    }

    private async Task<(Comment, CommentThread)> CommentAsync(Guid commentId, CancellationToken ct)
    {
        var comment = await db.Comments.AsNoTracking().FirstOrDefaultAsync(c => c.Id == commentId, ct) ?? throw new NotFoundException();
        var thread = await db.Threads.AsNoTracking().FirstAsync(t => t.Id == comment.ThreadId, ct);
        await LoadAsync(thread.VariantId, Gate.Read, ct);
        return (comment, thread);
    }

    private async Task RaiseAsync(DocumentInfo d, ContentVariant variant, CommentThread thread, Comment comment, CancellationToken ct)
    {
        outbox.Publish(new CommentAdded(variant.Id, thread.Id, comment.Id, thread.ClauseKey));
        var mentioned = Mentions.Parse(comment.Body).Where(u => u != access.Me).ToList();
        if (mentioned.Count == 0) return;
        var active = (await users.GetManyAsync(mentioned, ct)).Where(u => u.Status == "active").Select(u => u.Id).ToList();
        if (active.Count == 0) return;
        outbox.Publish(new MentionRaised(variant.Id, thread.Id, comment.Id, active));
        // M07 delivers it (in-app, e-mail, digests); titles and links only, never the comment text (SDC-13).
        await notifier.RaiseAsync(new NotificationRequest("mention.created", active, new NotificationObject("document", d.Code, $"thread:{thread.Id}"),
            new Dictionary<string, string> { ["clause.key"] = thread.ClauseKey ?? "", ["actor.id"] = access.Me.ToString() }, $"mention:{comment.Id}"), ct);
        audit.Record("aut.mention.raised", "lib.document", d.Code, after: new { thread = thread.Id, users = active });
    }

    private static string Body(string? body)
    {
        var b = body?.Trim() ?? "";
        if (b.Length == 0) throw new ValidationFailedException(new Dictionary<string, string[]> { ["body"] = ["required"] });
        if (b.Length > MaxBody) throw new ValidationFailedException(new Dictionary<string, string[]> { ["body"] = [$"max {MaxBody}"] });
        return b;
    }

    private enum Gate { Read, Comment, Edit }

    /// <summary>Read: anyone who can see the document. Comment (new thread, reply): editors of the draft and the assignee of an open M08 task on
    /// the version. Edit (resolve others' threads): editors of the draft only.</summary>
    private async Task<(ContentVariant, DocumentInfo, DocumentVersionInfo)> LoadAsync(Guid variantId, Gate gate, CancellationToken ct)
    {
        var variant = await db.Variants.AsNoTracking().FirstOrDefaultAsync(v => v.Id == variantId, ct) ?? throw new NotFoundException("no_variant");
        var v = await versions.GetAsync(variant.VersionId, ct) ?? throw new NotFoundException();
        var d = gate switch
        {
            Gate.Edit => await access.EditableAsync(variant.DocumentId, v, ct),
            Gate.Comment => await access.CommentableAsync(variant.DocumentId, v, ct),
            _ => await access.ViewableAsync(variant.DocumentId, v, ct),
        };
        return (variant, d, v);
    }
}
