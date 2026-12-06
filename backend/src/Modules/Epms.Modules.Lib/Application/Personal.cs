using System.Text.Json.Nodes;
using Epms.Kernel.Api;
using Epms.Kernel.Data;
using Epms.Kernel.Time;
using Epms.Modules.Lib.Domain;
using Epms.Modules.Lib.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Lib.Application;

public sealed record SavedViewDto(Guid Id, string Screen, string Name, JsonObject Query, bool IsDefault, DateTimeOffset CreatedAt);
public sealed record SavedViewRequest(string? Screen, string? Name, JsonObject? Query, bool? IsDefault);
public sealed record RecentItem(DocumentListItem Document, DateTimeOffset ViewedAt);

/// <summary>Favourites, recently viewed and saved views (LIB-09). Lists only ever return documents the user can still see.</summary>
internal sealed class PersonalService(LibDbContext db, IUnitOfWork uow, ViewerService viewers, DocumentService documents, IClock clock)
{
    private static readonly string[] Screens = ["library", "documents", "search"];
    private Guid Me => viewers.CurrentUserId ?? throw new EpmsProblemException(401, "unauthenticated");

    public async Task<IReadOnlyList<DocumentListItem>> FavouritesAsync(CancellationToken ct) =>
        (await documents.ListAsync(new DocumentQuery(View: "documents", Favourites: true, Limit: 100), ct)).Items;

    public async Task AddFavouriteAsync(Guid documentId, CancellationToken ct)
    {
        if ((await documents.VisibleAsync([documentId], ct)).Count == 0) throw new NotFoundException("document_not_found");
        var me = Me;
        await uow.ExecuteAsync(async c =>
        {
            if (!await db.Favourites.AnyAsync(f => f.UserId == me && f.DocumentId == documentId, c))
                db.Favourites.Add(new Favourite { UserId = me, DocumentId = documentId, CreatedAt = clock.UtcNow });
        }, ct);
    }

    public async Task RemoveFavouriteAsync(Guid documentId, CancellationToken ct)
    {
        var me = Me;
        await uow.ExecuteAsync(async c =>
        {
            var f = await db.Favourites.FirstOrDefaultAsync(x => x.UserId == me && x.DocumentId == documentId, c);
            if (f is not null) db.Favourites.Remove(f);
        }, ct);
    }

    public async Task<IReadOnlyList<RecentItem>> RecentAsync(int? limit, CancellationToken ct)
    {
        var me = Me;
        var rows = await db.RecentViews.AsNoTracking().Where(r => r.UserId == me).OrderByDescending(r => r.ViewedAt).Take(Math.Clamp(limit ?? 10, 1, 50)).ToListAsync(ct);
        var visible = (await documents.VisibleAsync(rows.Select(r => r.DocumentId).ToList(), ct)).Select(d => d.Id).ToHashSet();
        var ids = rows.Where(r => visible.Contains(r.DocumentId)).ToList();
        if (ids.Count == 0) return [];
        var page = await documents.ItemsForAsync(ids.Select(r => r.DocumentId).ToList(), ct);
        return ids.Where(r => page.ContainsKey(r.DocumentId)).Select(r => new RecentItem(page[r.DocumentId], r.ViewedAt)).ToList();
    }

    // ── Saved views ─────────────────────────────────────────────────────────────────────────────────────────────

    private static SavedViewDto Dto(SavedView v) =>
        new(v.Id, v.Screen, v.Name, JsonNode.Parse(v.Query) as JsonObject ?? [], v.IsDefault, v.CreatedAt);

    public async Task<IReadOnlyList<SavedViewDto>> SavedViewsAsync(string? screen, CancellationToken ct)
    {
        var me = Me;
        var q = db.SavedViews.AsNoTracking().Where(v => v.UserId == me);
        if (!string.IsNullOrEmpty(screen)) q = q.Where(v => v.Screen == screen);
        return (await q.OrderBy(v => v.Name).ToListAsync(ct)).Select(Dto).ToList();
    }

    private static void Validate(SavedViewRequest r, bool create)
    {
        var errors = new Dictionary<string, string[]>();
        if (create || r.Name is not null)
        {
            if (string.IsNullOrWhiteSpace(r.Name)) errors["name"] = ["required"];
            else if (r.Name.Trim().Length > 80) errors["name"] = ["max 80"];
        }
        if ((create || r.Screen is not null) && !Screens.Contains(r.Screen ?? "library")) errors["screen"] = ["unknown"];
        if (errors.Count > 0) throw new ValidationFailedException(errors);
    }

    public async Task<SavedViewDto> CreateSavedViewAsync(SavedViewRequest r, CancellationToken ct)
    {
        Validate(r, true);
        var me = Me;
        var screen = r.Screen ?? "library";
        var view = new SavedView
        {
            Id = Guid.CreateVersion7(), UserId = me, Screen = screen, Name = r.Name!.Trim(), Query = (r.Query ?? []).ToJsonString(),
            IsDefault = r.IsDefault == true, CreatedAt = clock.UtcNow,
        };
        await uow.ExecuteAsync(async c =>
        {
            if (await db.SavedViews.AnyAsync(v => v.UserId == me && v.Screen == screen && v.Name.ToLower() == view.Name.ToLower(), c))
                throw new ConflictException("name_taken");
            if (view.IsDefault) await ClearDefaultAsync(me, screen, c);
            db.SavedViews.Add(view);
        }, ct);
        return Dto(view);
    }

    private async Task ClearDefaultAsync(Guid me, string screen, CancellationToken ct)
    {
        foreach (var v in await db.SavedViews.Where(v => v.UserId == me && v.Screen == screen && v.IsDefault).ToListAsync(ct)) v.IsDefault = false;
    }

    public async Task<SavedViewDto> UpdateSavedViewAsync(Guid id, SavedViewRequest r, CancellationToken ct)
    {
        Validate(r, false);
        var me = Me;
        SavedView? view = null;
        await uow.ExecuteAsync(async c =>
        {
            view = await db.SavedViews.FirstOrDefaultAsync(v => v.Id == id && v.UserId == me, c) ?? throw new NotFoundException();
            if (r.Name is { } name)
            {
                var n = name.Trim();
                if (await db.SavedViews.AnyAsync(v => v.UserId == me && v.Screen == view.Screen && v.Id != id && v.Name.ToLower() == n.ToLower(), c))
                    throw new ConflictException("name_taken");
                view.Name = n;
            }
            if (r.Query is { } query) view.Query = query.ToJsonString();
            if (r.IsDefault is { } def)
            {
                if (def) await ClearDefaultAsync(me, view.Screen, c);
                view.IsDefault = def;
            }
        }, ct);
        return Dto(view!);
    }

    public async Task DeleteSavedViewAsync(Guid id, CancellationToken ct)
    {
        var me = Me;
        await uow.ExecuteAsync(async c =>
        {
            var v = await db.SavedViews.FirstOrDefaultAsync(x => x.Id == id && x.UserId == me, c) ?? throw new NotFoundException();
            db.SavedViews.Remove(v);
        }, ct);
    }
}
