using System.Text.Json.Nodes;
using Epms.Kernel.Api;
using Epms.Kernel.Audit;
using Epms.Kernel.Data;
using Epms.Kernel.Events;
using Epms.Kernel.Files;
using Epms.Kernel.Security;
using Epms.Kernel.Time;
using Epms.Modules.Authoring.Domain;
using Epms.Modules.Authoring.Infrastructure;
using Epms.Modules.Lib.Contracts;
using Epms.Modules.Versions.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Authoring.Application;

/// <summary>The new-document wizard (AUT-02/03/09) and "New version" on a published document (VER-05, LIB-04).</summary>
internal sealed class DraftService(AutDbContext db, IUnitOfWork uow, AutAccess access, IDocumentCatalogue docs, IDocumentCommands commands,
    IDocumentLifecycle lifecycle, IDocumentIndexer indexer, IVersionQueries versions, IVersionCommands versionCommands, TemplateService templates,
    IPublishedContentProvider published, IAuditWriter audit, IOutbox outbox, IClock clock, IFileService files, SourceService sources,
    IPermissionService permissions, ContentStore store, IEnumerable<Contracts.IFrameworkTemplateSource> frameworkTemplates)
{
    /// <summary>A framework template above this many controls must be narrowed to one domain (a draft of hundreds of clauses helps no one).</summary>
    internal const int MaxFrameworkControls = 150;

    private static ValidationFailedException Invalid(string field, string code) => new(new Dictionary<string, string[]> { [field] = [code] });

    public async Task<DraftCreatedResult> CreateAsync(CreateDraftRequest r, CancellationToken ct)
    {
        permissions.Require(LibPermissions.Edit);
        var m = r.Meta ?? new DraftMeta(null, null, null, null, null, null, null, null, null, null);
        var start = r.Start ?? "template";
        if (start is "ai") throw new EpmsProblemException(409, "option_unavailable"); // M22
        if (start is not ("template" or "upload" or "clone" or "framework")) throw Invalid("start", "unknown");
        var master = m.MasterLanguage is "ar" ? "ar" : "en";

        // Check the starting point before anything is created.
        FileInfoDto? source = null;
        JsonObject? cloneJson = null;
        DocumentInfo? cloneOf = null;
        if (start == "upload")
        {
            source = r.SourceFileId is { } fid ? await files.GetAsync(fid, ct) : null;
            if (source is null || source.OwnerModule != "aut") throw Invalid("sourceFileId", "required");
            if (source.Status == FileStatus.Rejected) throw new EpmsProblemException(422, "file_rejected");
            if (!SourceFiles.IsSupported(source.Name)) throw new EpmsProblemException(422, "unsupported_source");
            await SourceFiles.SniffAsync(files, source, ct); // scanned and of the type its name claims
        }
        Contracts.FrameworkOutline? outline = null;
        var frameworkSource = frameworkTemplates.LastOrDefault();
        if (start == "framework")
        {
            // AUT-09: the framework key as the wizard lists it, optionally "key/domain" to narrow it to one domain.
            if (frameworkSource is null) throw new EpmsProblemException(409, "option_unavailable");
            var parts = (r.FrameworkTemplateId ?? "").Split('/', 2, StringSplitOptions.TrimEntries);
            outline = parts[0].Length == 0 ? null : await frameworkSource.OutlineAsync(parts[0], parts.Length > 1 ? parts[1] : null, ct);
            if (outline is null || outline.Domains.Count == 0) throw Invalid("frameworkTemplateId", "unknown");
            if (outline.Domains.Sum(d => d.Controls.Count) > MaxFrameworkControls) throw new EpmsProblemException(422, "framework_too_large");
        }
        if (start == "clone")
        {
            cloneOf = r.CloneOfDocumentId is { } cid ? await docs.GetForUserAsync(cid, ct) : null;
            if (cloneOf is null) throw Invalid("cloneOfDocumentId", "required");
            cloneJson = await CurrentContentAsync(cloneOf, master, ct);
        }

        var frameworkIds = outline is null ? m.FrameworkIds : [.. (m.FrameworkIds ?? []).Append(outline.Key).Distinct()];
        var created = await commands.CreateDraftDocumentAsync(new CreateDocumentMeta(r.TypeCode ?? "", m.TitleEn, m.TitleAr, m.CategoryId ?? Guid.Empty,
            m.DepartmentCode ?? "", m.OwnerId ?? access.Me, m.Classification ?? Classifications.Internal, master, m.ReviewFrequencyMonths, frameworkIds, m.Custom), ct);
        try
        {
            var version = await versionCommands.CreateDraftAsync(created.Id, access.Me, null, null, ct);
            await uow.ExecuteAsync(async c =>
            {
                JsonObject content;
                Guid? templateId = null;
                if (cloneJson is not null) content = ContentModel.WithNewKeys(cloneJson, StableKeys.New); // clones are new documents
                else if (await templates.GetActiveAsync(r.TypeCode!, c) is { } tpl) { content = TemplateDocuments.Build(tpl, master, StableKeys.New); templateId = tpl.Id; }
                else content = TemplateDocuments.Blank(master, StableKeys.New);
                // From a framework template: the type template (if any) followed by one section per domain and one clause per control.
                var controlByClause = outline is null ? [] : TemplateDocuments.AppendFramework(content, outline, master, StableKeys.New, templateId is null);
                var v = NewVariant(created.Id, version.Id, master, content);
                v.TemplateId = templateId;
                if (source is not null) { v.SourceFileId = source.Id; v.SourceMode = SourceModes.Uploaded; }
                db.Variants.Add(v);
                await Projection.ApplyAsync(db, v, content, c);
                if (outline is not null)
                {
                    var numbers = db.Clauses.Local.Where(x => x.VariantId == v.Id && !x.IsHeading).ToDictionary(x => x.StableKey, x => x.Number);
                    await db.SaveChangesAsync(c);
                    var mapped = await frameworkSource!.MapDraftAsync(created.Id, controlByClause
                        .Select(x => new Contracts.FrameworkClauseLink(x.Value, x.Key, numbers.GetValueOrDefault(x.Key) ?? "")).ToList(), c);
                    audit.Record("aut.draft.from_framework", "lib.document", created.Code, after: new { framework = outline.Short, controls = controlByClause.Count, mapped });
                }
                if (cloneOf is not null && r.CopyAttachments) CopyAttachments(await AttachmentsOfDocumentAsync(cloneOf.Id, c), version.Id);
                audit.Record("doc.create", "lib.document", created.Code,
                    after: new { start, version = version.ProvisionalLabel, cloneOf = cloneOf?.Code, source = source?.Name });
                if (source is not null) audit.Record("aut.source.uploaded", "lib.document", created.Code, after: new { file = source.Id, name = source.Name });
                outbox.Publish(new Contracts.DraftCreated(created.Id, version.Id, start));
            }, ct);
            if (source is not null) await sources.ProcessAsync(source.Id, ct); // text for search and the preview
            await indexer.ReindexAsync(created.Id, ct);
            return new DraftCreatedResult(created.Id, created.Code, version.Id);
        }
        catch
        {
            // "Document + draft + variant" stay whole: a half-created draft is removed (its code stays used, BR-15).
            try { await commands.DeleteNeverApprovedDraftAsync(created.Id, CancellationToken.None); }
            catch (EpmsProblemException) { /* best effort */ }
            throw;
        }
    }

    /// <summary>
    /// A draft with the current content (same stable keys) and the attachments by reference; the document goes Under revision.
    /// A second press opens the existing draft: 409 draft_exists with its URL.
    /// </summary>
    public Task<DraftCreatedResult> NewVersionAsync(Guid documentId, CancellationToken ct) => NewVersionAsync(documentId, trusted: false, ct);

    /// <summary><paramref name="trusted"/>: the caller checked its own permission (M13 review outcome), so the document is loaded as is.</summary>
    internal async Task<DraftCreatedResult> NewVersionAsync(Guid documentId, bool trusted, CancellationToken ct)
    {
        var d = trusted ? await docs.GetAsync(documentId, ct) ?? throw new NotFoundException("document_not_found") : await access.ViewableAsync(documentId, null, ct);
        if (!trusted && !access.CanManage(d)) throw new EpmsProblemException(403, "forbidden");
        if (await versions.GetDraftAsync(d.Id, ct) is { } existing)
        {
            // A seeded draft can sit under a document that is still Published (D-M04-3): opening it starts the revision.
            if (d.Status != DocumentStatuses.Published) throw new EpmsProblemException(409, "draft_exists", detail: $"/documents/{d.Code}/edit");
            await uow.ExecuteAsync(async c =>
            {
                await lifecycle.RequestStatusAsync(d.Id, DocumentStatuses.UnderRevision, "new_version", "aut", c);
                audit.Record("aut.draft.opened", "lib.document", d.Code, after: new { version = existing.ProvisionalLabel });
            }, ct);
            return new DraftCreatedResult(d.Id, d.Code, existing.Id);
        }
        if (d.Status is not (DocumentStatuses.Published or DocumentStatuses.UnderRevision)) throw new EpmsProblemException(409, "invalid_transition");
        // The new draft starts from the version in force: every language variant and attachment, same stable keys (VER-05).
        var inForce = await versions.GetPublishedAsync(d.Id, ct);
        var copyVersion = inForce is not null && await db.Variants.AnyAsync(v => v.VersionId == inForce.Id, ct);
        var content = copyVersion ? null : await CurrentContentAsync(d, d.MasterLanguage, ct);
        var attachments = copyVersion ? [] : await AttachmentsOfDocumentAsync(d.Id, ct);
        var version = await versionCommands.CreateDraftAsync(d.Id, access.Me, d.CurrentVersionLabel, null, ct);
        await uow.ExecuteAsync(async c =>
        {
            if (copyVersion) await store.CopyForNewVersionAsync(inForce!.Id, version.Id, c);
            else
            {
                var v = NewVariant(d.Id, version.Id, d.MasterLanguage, content!);
                db.Variants.Add(v);
                await Projection.ApplyAsync(db, v, content!, c);
                CopyAttachments(attachments, version.Id);
            }
            if (d.Status == DocumentStatuses.Published)
                await lifecycle.RequestStatusAsync(d.Id, DocumentStatuses.UnderRevision, "new_version", "aut", c);
            audit.Record("aut.draft.created", "lib.document", d.Code, after: new { version = version.ProvisionalLabel, basedOn = d.CurrentVersionLabel });
            outbox.Publish(new Contracts.DraftCreated(d.Id, version.Id, "new_version"));
        }, ct);
        return new DraftCreatedResult(d.Id, d.Code, version.Id);
    }

    private ContentVariant NewVariant(Guid documentId, Guid versionId, string lang, JsonObject content) => new()
    {
        Id = Guid.CreateVersion7(), DocumentId = documentId, VersionId = versionId, Language = lang, IsMaster = true, ContentJson = content.ToJsonString(),
        ContentHash = Projection.Hash(content), SavedAt = clock.UtcNow, SavedBy = access.Me,
    };

    private void CopyAttachments(IEnumerable<Attachment> from, Guid versionId)
    {
        foreach (var a in from)
            db.Attachments.Add(new Attachment
            {
                Id = Guid.CreateVersion7(), VersionId = versionId, FileId = a.FileId, TitleEn = a.TitleEn, TitleAr = a.TitleAr, Kind = a.Kind, Sort = a.Sort,
                AddedBy = access.Me, AddedAt = clock.UtcNow,
            });
    }

    /// <summary>What a new draft or a clone starts from: the latest variant of the document, else its published clauses.</summary>
    private async Task<JsonObject> CurrentContentAsync(DocumentInfo d, string lang, CancellationToken ct)
    {
        var variant = await db.Variants.AsNoTracking().Where(v => v.DocumentId == d.Id)
            .OrderByDescending(v => v.Language == lang).ThenByDescending(v => v.SavedAt).FirstOrDefaultAsync(ct);
        if (variant is not null) return ContentModel.WithoutComments(JsonNode.Parse(variant.ContentJson)!.AsObject());
        return PublishedDocuments.ToJson(await published.GetAsync(d.Id, ct), lang);
    }

    private async Task<List<Attachment>> AttachmentsOfDocumentAsync(Guid documentId, CancellationToken ct)
    {
        var versionIds = await db.Variants.AsNoTracking().Where(v => v.DocumentId == documentId).Select(v => v.VersionId).Distinct().ToListAsync(ct);
        var list = await db.Attachments.AsNoTracking().Where(a => versionIds.Contains(a.VersionId)).OrderBy(a => a.Sort).ToListAsync(ct);
        return list.GroupBy(a => a.FileId).Select(g => g.First()).ToList();
    }
}

/// <summary>Published clauses (M05; the M03 seed provider until then) as an editor document, keeping their stable keys.</summary>
internal static class PublishedDocuments
{
    public static JsonObject ToJson(PublishedContent? p, string lang)
    {
        var sections = new JsonArray();
        JsonArray? current = null;
        foreach (var c in p?.Clauses ?? [])
        {
            var text = (lang == "ar" ? c.TextAr ?? c.TextEn : c.TextEn ?? c.TextAr) ?? "";
            if (c.Heading || current is null)
            {
                current = [Heading(c.Heading ? text : "")];
                sections.Add(new JsonObject
                {
                    ["type"] = "section",
                    ["attrs"] = new JsonObject { ["key"] = SectionKeyFor(c.Heading ? c.TextEn ?? text : ""), ["mandatory"] = false, ["stableKey"] = c.Heading ? c.StableKey : StableKeys.New() },
                    ["content"] = current,
                });
                if (c.Heading) continue;
            }
            current.Add(new JsonObject
            {
                ["type"] = "clause",
                ["attrs"] = new JsonObject { ["stableKey"] = c.StableKey, ["dir"] = "auto", ["aiSuggested"] = false },
                ["content"] = text.Length == 0 ? new JsonArray() : new JsonArray(Text(text)),
            });
        }
        return sections.Count == 0 ? TemplateDocuments.Blank(lang, StableKeys.New) : new JsonObject { ["type"] = "doc", ["content"] = sections };
    }

    private static JsonObject Text(string t) => new() { ["type"] = "text", ["text"] = t };

    private static JsonObject Heading(string title) => new()
    {
        ["type"] = "heading", ["attrs"] = new JsonObject { ["level"] = 1 },
        ["content"] = title.Length == 0 ? new JsonArray() : new JsonArray(Text(title)),
    };

    private static string SectionKeyFor(string title)
    {
        var slug = new string(title.ToLowerInvariant().Select(ch => char.IsAsciiLetterOrDigit(ch) ? ch : '_').ToArray()).Trim('_');
        while (slug.Contains("__", StringComparison.Ordinal)) slug = slug.Replace("__", "_", StringComparison.Ordinal);
        return slug.Length is > 1 and < 40 && char.IsAsciiLetter(slug[0]) ? slug : $"s_{Guid.NewGuid():N}"[..12];
    }
}
