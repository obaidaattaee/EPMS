using System.Text.Json.Nodes;
using Epms.Kernel.Api;
using Epms.Kernel.Audit;
using Epms.Kernel.Data;
using Epms.Kernel.Imports;
using Epms.Modules.Authoring.Contracts;
using Epms.Modules.Lib.Contracts;
using Epms.Modules.Versions.Contracts;
using Microsoft.Extensions.DependencyInjection;

namespace Epms.Modules.Loc.Application;

/// <summary>
/// Clause translations (M06, SDC-24, <c>loc.translations</c>): the text of each clause in a target language, by document and clause number, written
/// into the document's draft like the translation grid does (the translation is started when it doesn't exist yet). Only drafts: an approved or
/// published version is locked. The clause states then follow the grid's rules (imported text never marks a translation "current": a person does).
/// </summary>
internal sealed class TranslationImporter(TranslationService translations, IServiceProvider services, IAuditWriter audit) : IImporter, IImportBatchRules, IImportAuthorizer
{
    private IDocumentCatalogue Docs => services.GetRequiredService<IDocumentCatalogue>();
    private IVersionQueries Versions => services.GetRequiredService<IVersionQueries>();
    private IContentStore Store => services.GetRequiredService<IContentStore>();
    // The commit runs every chunk in one transaction: flush so the reads below see what was just written.
    private Task FlushAsync(CancellationToken ct) => services.GetRequiredService<IUnitOfWork>().FlushAsync(ct);

    public string Key => "loc.translations";
    public string LabelEn => "Clause translations";
    public string LabelAr => "ترجمات البنود";
    public string Permission => "doc.edit";

    public ImportSchema Schema { get; } = new(
    [
        new ImportField("document_code", "Document ID", "معرّف الوثيقة", true, ImportFieldType.Text, "POL-IT-0012", 40),
        new ImportField("language", "Language (en or ar)", "اللغة (en أو ar)", true, ImportFieldType.Text, "ar", 2),
        new ImportField("clause", "Clause number", "رقم البند", true, ImportFieldType.Text, "3.4", 20),
        new ImportField("text", "Translated text", "النص المترجم", true, ImportFieldType.Text, "يجب حفظ الملفات السرية في التخزين المعتمد.", 20_000),
    ]);

    private static string Lang(ImportRow r) => (r.Get("language") ?? "").ToLowerInvariant();

    public IReadOnlyList<RowError> Validate(ImportRow row) =>
        Lang(row) is "en" or "ar" ? [] : [new RowError("language", "unknown_language", "Language must be en or ar.", "يجب أن تكون اللغة en أو ar.")];

    public string NaturalKey(ImportRow row) => $"{row.Get("document_code")?.ToUpperInvariant()}|{Lang(row)}|{row.Get("clause")}";

    private sealed record Target(DocumentInfo? Doc, DocumentVersionInfo? Draft, string? ClauseKey);

    private async Task<Target> ResolveAsync(ImportRow row, CancellationToken ct)
    {
        var d = row.Get("document_code") is { } code ? await Docs.GetByCodeAsync(code.ToUpperInvariant(), ct) : null;
        if (d is null) return new(null, null, null);
        var draft = (await Versions.ListAsync(d.Id, ct)).FirstOrDefault(v => v.IsDraft);
        if (draft is null) return new(d, null, null);
        var number = row.Get("clause");
        var key = (await Store.GetClausesAsync(draft.Id, d.MasterLanguage, ct)).FirstOrDefault(c => c.Number == number && !c.IsHeading)?.StableKey;
        return new(d, draft, key);
    }

    public async Task AuthorizeAsync(IReadOnlyList<ImportRow> rows, CancellationToken ct)
    {
        var access = services.GetRequiredService<IVersionAccess>();
        var seen = new HashSet<Guid>();
        foreach (var row in rows)
            if ((await ResolveAsync(row, ct)).Draft is { } v && seen.Add(v.Id) && !await access.CanEditAsync(v.Id, ct))
                throw new EpmsProblemException(403, "forbidden");
    }

    public async Task<IReadOnlyList<(int RowNo, RowError Error)>> ValidateBatchAsync(IReadOnlyList<ImportRow> rows, CancellationToken ct)
    {
        var errors = new List<(int, RowError)>();
        foreach (var row in rows)
        {
            var t = await ResolveAsync(row, ct);
            if (t.Doc is null) errors.Add((row.RowNo, new RowError("document_code", "document_not_found", "No document with this ID.", "لا توجد وثيقة بهذا المعرّف.")));
            else if (t.Draft is null) errors.Add((row.RowNo, new RowError("document_code", "version_locked", "The document has no draft: start a new version first.", "لا توجد مسودة للوثيقة: ابدأ إصدارًا جديدًا أولًا.")));
            else if (Lang(row) == t.Doc.MasterLanguage) errors.Add((row.RowNo, new RowError("language", "master_language", "This is the document's master language.", "هذه هي اللغة الأساسية للوثيقة.")));
            else if (t.ClauseKey is null) errors.Add((row.RowNo, new RowError("clause", "clause_not_found", "The draft has no clause with this number.", "لا يوجد بند بهذا الرقم في المسودة.")));
        }
        return errors;
    }

    private async Task<string?> CurrentTextAsync(Guid versionId, string lang, string key, CancellationToken ct) =>
        (await Store.GetClausesAsync(versionId, lang, ct)).FirstOrDefault(c => c.StableKey == key)?.TextPlain;

    public async Task<IReadOnlyDictionary<string, RowOutcome>> ClassifyAsync(IReadOnlyList<ImportRow> rows, CancellationToken ct)
    {
        var result = new Dictionary<string, RowOutcome>();
        foreach (var row in rows)
        {
            var t = await ResolveAsync(row, ct);
            var current = t.Draft is null || t.ClauseKey is null ? null : await CurrentTextAsync(t.Draft.Id, Lang(row), t.ClauseKey, ct);
            result[NaturalKey(row)] = string.IsNullOrWhiteSpace(current) ? RowOutcome.Create
                : current.Trim() == row.Get("text") ? RowOutcome.Unchanged : RowOutcome.Update;
        }
        return result;
    }

    public async Task<ImportApplyResult> ApplyAsync(IReadOnlyList<ImportRow> chunk, CancellationToken ct)
    {
        int created = 0, updated = 0, unchanged = 0;
        var touched = new HashSet<Guid>();
        foreach (var row in chunk)
        {
            var t = await ResolveAsync(row, ct);
            if (t.Doc is null || t.Draft is null || t.ClauseKey is null) throw new EpmsProblemException(422, "import_reference_not_found");
            var lang = Lang(row);
            var text = row.Get("text")!;
            if (await Store.GetVariantAsync(t.Draft.Id, lang, ct) is null)
            {
                await services.GetRequiredService<IContentCommands>().CreateVariantAsync(t.Draft.Id, lang, VariantStart.Skeleton, null, ct);
                await FlushAsync(ct);
                await translations.SyncAsync(await translations.LoadAsync(t.Draft.Id, ct), ct);
            }
            var current = await CurrentTextAsync(t.Draft.Id, lang, t.ClauseKey, ct);
            if (!string.IsNullOrWhiteSpace(current) && current.Trim() == text) { unchanged++; continue; }
            await services.GetRequiredService<IClauseEditor>().UpsertClauseAsync(t.Draft.Id, lang, t.ClauseKey,
                new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text }), Guid.Empty, ct);
            await FlushAsync(ct);
            if (string.IsNullOrWhiteSpace(current)) created++; else updated++;
            if (touched.Add(t.Draft.Id))
                audit.Record("loc.translation.imported", "lib.document", t.Doc.Code, null, new { language = lang });
        }
        foreach (var versionId in touched) await translations.SyncAsync(await translations.LoadAsync(versionId, ct), ct);
        return new ImportApplyResult(created, updated, unchanged);
    }
}
