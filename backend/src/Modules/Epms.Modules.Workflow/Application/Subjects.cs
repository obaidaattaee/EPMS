using System.Text.Json.Nodes;
using Epms.Modules.Lib.Contracts;
using Epms.Modules.Versions.Contracts;
using Epms.Modules.Workflow.Contracts;

namespace Epms.Modules.Workflow.Application;

/// <summary>Document versions (M05) as approval subjects: facts from the version and its document, effects through <see cref="IVersionLifecycle"/>.</summary>
internal sealed class DocumentVersionSubject(IVersionQueries versions, IVersionLifecycle lifecycle, IDocumentCatalogue docs, IDocumentLifecycle docLifecycle) : IApprovalSubject
{
    public string Kind => SubjectKinds.DocumentVersion;

    public async Task<SubjectFacts?> GetFactsAsync(Guid subjectId, CancellationToken ct)
    {
        var v = await versions.GetAsync(subjectId, ct);
        if (v is null) return null;
        var d = await docs.GetAsync(v.DocumentId, ct);
        if (d is null) return null;
        // SoD: the author and everyone who saved content (editors, frozen at submit), WF-09.
        var editors = v.Editors;
        var conflicted = editors.Append(v.AuthorId).Distinct().ToList();
        return new SubjectFacts(Kind, v.Id, d.Code, d.Title("en"), d.Title("ar"), v.ContentHash ?? "", v.AuthorId, conflicted, d.TypeCode, v.ChangeClass,
            d.Classification, d.DepartmentCode, d.OwnerId, null, null, Fields(d.Custom))
        {
            NotificationObjectType = "document", NotificationObjectId = d.Code, Label = v.DisplayLabel,
            CompareWithId = (await versions.GetPublishedAsync(d.Id, ct)) is { } pub && pub.Id != v.Id ? pub.Id : v.BasedOnVersionId,
        };
    }

    private static IReadOnlyDictionary<string, string> Fields(JsonObject custom)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (k, node) in custom)
            if (node is JsonValue val) map[k] = val.ToString();
            else if (node is JsonArray arr) map[k] = string.Join(',', arr.Select(x => x?.ToString()));
        return map;
    }

    public async Task<string?> CurrentHashAsync(Guid subjectId, CancellationToken ct) => (await versions.GetAsync(subjectId, ct))?.ContentHash;

    public async Task OnApprovedAsync(Guid subjectId, Guid instanceId, string expectedHash, CancellationToken ct)
    {
        // M05 recomputes the hash from the stored content: a mismatch means the text changed after submit.
        try { await lifecycle.ApproveAsync(subjectId, instanceId, expectedHash, ct); }
        catch (Epms.Kernel.Api.EpmsProblemException e) when (e.Code == "hash_mismatch") { throw new Epms.Kernel.Api.EpmsProblemException(409, "subject_changed"); }
    }

    public async Task OnAssignedAsync(Guid subjectId, IReadOnlyCollection<Guid> userIds, CancellationToken ct)
    {
        if (await versions.GetAsync(subjectId, ct) is { } v) await docLifecycle.AddReviewersAsync(v.DocumentId, userIds, ct);
    }

    public async Task OnEndedAsync(Guid subjectId, Guid instanceId, string outcome, CancellationToken ct)
    {
        var v = await versions.GetAsync(subjectId, ct);
        if (v?.Status == "in_review") await lifecycle.ReturnToDraftAsync(subjectId, ct);
    }
}
