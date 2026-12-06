using Epms.Kernel.Api;
using Epms.Kernel.Security;
using Epms.Modules.Iam.Contracts;
using Epms.Modules.Lib.Contracts;
using Epms.Modules.Versions.Application;
using Epms.Modules.Versions.Contracts;
using Epms.Modules.Versions.Domain;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Epms.Modules.Versions.Endpoints;

public sealed record VersionPerson(Guid Id, string NameEn, string? NameAr, string Initials, string AvatarColor);
public sealed record VersionItem(DocumentVersionInfo Version, VersionPerson? Author, IReadOnlyList<VersionPerson> CoAuthors, bool CanEditChangeInfo);
public sealed record VersionListResponse(Guid DocumentId, string Code, string Status, bool CanRestore, bool SeesDrafts, IReadOnlyList<VersionItem> Items);
public sealed record ChangeInfoRequest(string? ChangeClass, string? SummaryEn, string? SummaryAr, string? WhatChangedEn, string? WhatChangedAr,
    string? WhatChangedAiInteractionId, bool WhatChangedConfirmed);

/// <summary>Version endpoints under /api/v1/ver: history, compare, change info, restore and published content (M05).</summary>
internal static class VerEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        var ver = app.MapGroup("/api/v1/ver").WithTags("ver").RequireUser();

        ver.MapGet("/documents/{documentId:guid}/draft", async (Guid documentId, IDocumentCatalogue docs, IVersionQueries versions, CancellationToken ct) =>
        {
            if (await docs.GetForUserAsync(documentId, ct) is null) throw new NotFoundException("document_not_found");
            return await versions.GetDraftAsync(documentId, ct) is { } v ? Results.Ok(v) : Results.NoContent();
        }).WithName("GetDocumentDraft");

        ver.MapGet("/documents/{documentId:guid}/versions", async (Guid documentId, IDocumentCatalogue docs, IVersionQueries versions, VerAccess access,
            IUserDirectory users, CancellationToken ct) =>
        {
            var d = await docs.GetForUserAsync(documentId, ct) ?? throw new NotFoundException("document_not_found");
            var visible = new List<DocumentVersionInfo>();
            foreach (var v in await versions.ListAsync(d.Id, ct))
                if (await access.CanSeeAsync(d, v, ct)) visible.Add(v);
            var people = await PeopleAsync(users, visible, ct);
            return Results.Ok(new VersionListResponse(d.Id, d.Code, d.Status, access.CanEdit(d), access.SeesHistory(d),
                visible.Select(v => Item(v, people, access, d)).ToList()));
        }).WithName("ListDocumentVersions");

        ver.MapGet("/versions/{versionId:guid}", async (Guid versionId, IVersionQueries versions, VerAccess access, IUserDirectory users, CancellationToken ct) =>
        {
            var v = await versions.GetAsync(versionId, ct);
            var d = await access.VisibleAsync(v, ct);
            return Results.Ok(Item(v!, await PeopleAsync(users, [v!], ct), access, d));
        }).WithName("GetVersion");

        ver.MapGet("/compare", async (Guid a, Guid b, string? lang, IVersionQueries versions, VerAccess access, IVersionDiff diff, CancellationToken ct) =>
        {
            var va = await versions.GetAsync(a, ct);
            var vb = await versions.GetAsync(b, ct);
            await access.VisibleAsync(va, ct);
            await access.VisibleAsync(vb, ct);
            return Results.Ok(await diff.CompareAsync(a, b, lang ?? "en", ct));
        }).WithName("CompareVersions");

        ver.MapPut("/versions/{versionId:guid}/change-info", async (Guid versionId, ChangeInfoRequest body, IVersionQueries versions, IVersionCommands commands,
            VerAccess access, CancellationToken ct) =>
        {
            var v = await versions.GetAsync(versionId, ct);
            var d = await access.VisibleAsync(v, ct);
            if (!v!.CanBeEditedBy(access.Me) && !access.CanEdit(d)) throw new EpmsProblemException(403, "forbidden"); // locked versions → 409 below
            return Results.Ok(await commands.SetChangeInfoAsync(versionId, new ChangeInfo(body.ChangeClass, body.SummaryEn, body.SummaryAr,
                body.WhatChangedEn, body.WhatChangedAr, body.WhatChangedAiInteractionId, body.WhatChangedConfirmed), ct));
        }).WithName("SetVersionChangeInfo");

        ver.MapPost("/versions/{versionId:guid}/restore", async (Guid versionId, RestoreService restore, IDocumentCatalogue docs, CancellationToken ct) =>
        {
            var draft = await restore.RestoreAsync(versionId, ct);
            var d = await docs.GetAsync(draft.DocumentId, ct);
            return Results.Ok(new { draft, documentId = draft.DocumentId, code = d?.Code });
        }).WithName("RestoreVersion");

        ver.MapGet("/documents/{documentId:guid}/published-content", async (Guid documentId, IDocumentCatalogue docs, IPublishedContentProvider published,
            CancellationToken ct) =>
        {
            if (await docs.GetForUserAsync(documentId, ct) is null) throw new NotFoundException("document_not_found");
            return await published.GetAsync(documentId, ct) is { } p ? Results.Ok(p) : Results.NoContent();
        }).WithName("GetPublishedContent");
    }

    private static bool CanEditChangeInfo(DocumentVersionInfo v, VerAccess access, DocumentInfo d) =>
        v.Status == VersionStatuses.Draft && (v.CanBeEditedBy(access.Me) || access.CanEdit(d));

    private static VersionItem Item(DocumentVersionInfo v, IReadOnlyDictionary<Guid, VersionPerson> people, VerAccess access, DocumentInfo d) =>
        new(v, people.GetValueOrDefault(v.AuthorId), [.. v.CoAuthorIds.Where(people.ContainsKey).Select(id => people[id])], CanEditChangeInfo(v, access, d));

    private static async Task<IReadOnlyDictionary<Guid, VersionPerson>> PeopleAsync(IUserDirectory users, IEnumerable<DocumentVersionInfo> versions, CancellationToken ct)
    {
        var ids = versions.SelectMany(v => v.CoAuthorIds.Append(v.AuthorId)).Distinct().ToList();
        return (await users.GetManyAsync(ids, ct)).ToDictionary(u => u.Id, u => new VersionPerson(u.Id, u.NameEn, u.NameAr, u.Initials, u.AvatarColor));
    }
}
