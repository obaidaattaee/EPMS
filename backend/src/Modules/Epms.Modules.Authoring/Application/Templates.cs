using System.Text.Json.Nodes;
using Epms.Kernel.Api;
using Epms.Kernel.Audit;
using Epms.Kernel.Data;
using Epms.Kernel.Security;
using Epms.Kernel.Time;
using Epms.Modules.Adm.Contracts;
using Epms.Modules.Authoring.Contracts;
using Epms.Modules.Authoring.Domain;
using Epms.Modules.Authoring.Infrastructure;
using Epms.Modules.Lib.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Authoring.Application;

public sealed record TemplateSectionDto(string Key, string TitleEn, string TitleAr, string? GuidanceEn, string? GuidanceAr, bool Mandatory);
public sealed record SaveTemplateRequest(string? TypeCode, string? NameEn, string? NameAr, IReadOnlyList<TemplateSectionDto>? Sections);
public sealed record TemplateTypeRow(string TypeCode, string NameEn, string NameAr, string Icon, Guid? TemplateId, int? Version, int Sections, int Mandatory,
    DateTimeOffset? UpdatedAt);

/// <summary>Templates per document type (AUT-03). Saving creates a new version; existing drafts keep their structure.</summary>
internal sealed class TemplateService(AutDbContext db, IUnitOfWork uow, IPermissionService permissions, IAuditWriter audit, IClock clock,
    IDocumentTypeCatalogue types, ICurrentUser me) : ITemplateCatalog, ILinkedTemplateSource
{
    public string Kind => "content";

    private static TemplateInfo Map(Template t, IEnumerable<TemplateSection> s) => new(t.Id, t.TypeCode, t.NameEn, t.NameAr, t.Version,
        s.OrderBy(x => x.Sort).Select(x => new TemplateSectionInfo(x.Key, x.TitleEn, x.TitleAr, x.GuidanceEn, x.GuidanceAr, x.Mandatory, x.Sort)).ToList());

    public async Task<TemplateInfo?> GetActiveAsync(string typeCode, CancellationToken ct)
    {
        var t = await db.Templates.AsNoTracking().FirstOrDefaultAsync(x => x.TypeCode == typeCode && x.Active, ct);
        return t is null ? null : Map(t, await db.TemplateSections.AsNoTracking().Where(s => s.TemplateId == t.Id).ToListAsync(ct));
    }

    public async Task<TemplateInfo?> GetAsync(Guid id, CancellationToken ct)
    {
        permissions.Require(LibPermissions.Edit);
        var t = await db.Templates.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException();
        return Map(t, await db.TemplateSections.AsNoTracking().Where(s => s.TemplateId == t.Id).ToListAsync(ct));
    }

    public async Task<IReadOnlyList<TemplateInfo>> ListActiveAsync(CancellationToken ct)
    {
        var list = await db.Templates.AsNoTracking().Where(t => t.Active).OrderBy(t => t.TypeCode).ToListAsync(ct);
        var ids = list.Select(t => t.Id).ToList();
        var sections = await db.TemplateSections.AsNoTracking().Where(s => ids.Contains(s.TemplateId)).ToListAsync(ct);
        return list.Select(t => Map(t, sections.Where(s => s.TemplateId == t.Id))).ToList();
    }

    async Task<IReadOnlyList<TemplateOption>> ILinkedTemplateSource.ListAsync(CancellationToken ct) =>
        (await ListActiveAsync(ct)).Select(t => new TemplateOption(t.Id.ToString(), t.NameEn, t.NameAr)).ToList();

    /// <summary>Every document type with its active template status (the templates admin list).</summary>
    public async Task<IReadOnlyList<TemplateTypeRow>> ListTypesAsync(CancellationToken ct)
    {
        permissions.Require(LibPermissions.Edit);
        var active = (await ListActiveAsync(ct)).ToDictionary(t => t.TypeCode);
        var updated = await db.Templates.AsNoTracking().Where(t => t.Active).ToDictionaryAsync(t => t.TypeCode, t => t.UpdatedAt, ct);
        return (await types.ListAsync(false, ct)).Select(t => active.TryGetValue(t.Code, out var a)
            ? new TemplateTypeRow(t.Code, t.NameEn, t.NameAr, t.Icon, a.Id, a.Version, a.Sections.Count, a.Sections.Count(s => s.Mandatory), updated[t.Code])
            : new TemplateTypeRow(t.Code, t.NameEn, t.NameAr, t.Icon, null, null, 0, 0, null)).ToList();
    }

    public async Task<TemplateInfo> CreateAsync(SaveTemplateRequest r, CancellationToken ct)
    {
        permissions.Require(LibPermissions.ConfigDocuments);
        var type = await types.GetAsync(r.TypeCode ?? "", ct) ?? throw new ValidationFailedException(new Dictionary<string, string[]> { ["typeCode"] = ["unknown"] });
        if (await db.Templates.AnyAsync(t => t.TypeCode == type.Code && t.Active, ct)) throw new ConflictException("template_exists");
        return await SaveVersionAsync(type.Code, null, r with { NameEn = r.NameEn ?? $"{type.NameEn} template", NameAr = r.NameAr ?? $"قالب {type.NameAr}" }, ct);
    }

    public async Task<TemplateInfo> UpdateAsync(Guid id, SaveTemplateRequest r, CancellationToken ct)
    {
        permissions.Require(LibPermissions.ConfigDocuments);
        var current = await db.Templates.AsNoTracking().FirstOrDefaultAsync(t => t.Id == id && t.Active, ct) ?? throw new NotFoundException();
        return await SaveVersionAsync(current.TypeCode, current, r, ct);
    }

    /// <summary>Saves the next template version of a type (no permission check: callers check config.documents, the importer through the pipeline).</summary>
    internal async Task<TemplateInfo> SaveVersionAsync(string typeCode, Template? previous, SaveTemplateRequest r, CancellationToken ct)
    {
        var sections = Validate(r);
        return await uow.ExecuteAsync(async c =>
        {
            if (previous is not null)
            {
                var old = await db.Templates.FirstAsync(t => t.Id == previous.Id, c);
                old.Active = false;
                await db.SaveChangesAsync(c); // free the "one active per type" slot before inserting the new version
            }
            var t = new Template
            {
                Id = Guid.CreateVersion7(), TypeCode = typeCode, NameEn = r.NameEn?.Trim() ?? previous!.NameEn, NameAr = r.NameAr?.Trim() ?? previous!.NameAr,
                Version = (previous?.Version ?? 0) + 1, Active = true, UpdatedBy = Guid.TryParse(me.UserId, out var u) ? u : null, UpdatedAt = clock.UtcNow,
            };
            var rows = sections.Select((s, i) => new TemplateSection
            {
                TemplateId = t.Id, Key = s.Key, TitleEn = s.TitleEn.Trim(), TitleAr = s.TitleAr.Trim(), GuidanceEn = Blank(s.GuidanceEn),
                GuidanceAr = Blank(s.GuidanceAr), Mandatory = s.Mandatory, Sort = i,
            }).ToList();
            var info = Map(t, rows);
            t.ContentJson = TemplateDocuments.Build(info, "en", () => "tpl").ToJsonString();
            db.Templates.Add(t);
            db.TemplateSections.AddRange(rows);
            audit.Record(previous is null ? "aut.template.created" : "aut.template.updated", "aut.template", typeCode,
                after: new { version = t.Version, sections = rows.Select(s => new { s.Key, s.Mandatory }) });
            return info;
        }, ct);
    }

    private static string? Blank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    private static IReadOnlyList<TemplateSectionDto> Validate(SaveTemplateRequest r)
    {
        var errors = new Dictionary<string, string[]>();
        var list = r.Sections ?? [];
        if (list.Count == 0) errors["sections"] = ["required"];
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < list.Count; i++)
        {
            var s = list[i];
            if (string.IsNullOrWhiteSpace(s.Key) || !System.Text.RegularExpressions.Regex.IsMatch(s.Key, "^[a-z][a-z0-9_]{1,39}$")) errors[$"sections[{i}].key"] = ["invalid"];
            else if (!seen.Add(s.Key)) errors[$"sections[{i}].key"] = ["duplicate"];
            if (string.IsNullOrWhiteSpace(s.TitleEn)) errors[$"sections[{i}].titleEn"] = ["required"];
            if (string.IsNullOrWhiteSpace(s.TitleAr)) errors[$"sections[{i}].titleAr"] = ["required"];
        }
        if (errors.Count > 0) throw new ValidationFailedException(errors);
        return list;
    }
}

/// <summary>Builds a draft document from a template: one section per template section with its guidance and an empty first clause.</summary>
internal static class TemplateDocuments
{
    public static JsonObject Build(TemplateInfo t, string lang, Func<string> newKey) => new()
    {
        ["type"] = "doc",
        ["content"] = new JsonArray(t.Sections.OrderBy(s => s.Sort).Select(s => (JsonNode)Section(s, lang, newKey)).ToArray()),
    };

    public static JsonObject Section(TemplateSectionInfo s, string lang, Func<string> newKey) => new()
    {
        ["type"] = "section",
        ["attrs"] = new JsonObject
        {
            ["key"] = s.Key, ["mandatory"] = s.Mandatory, ["stableKey"] = newKey(), ["guidanceEn"] = s.GuidanceEn, ["guidanceAr"] = s.GuidanceAr,
        },
        ["content"] = new JsonArray(
            new JsonObject
            {
                ["type"] = "heading", ["attrs"] = new JsonObject { ["level"] = 1 },
                ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = lang == "ar" ? s.TitleAr : s.TitleEn }),
            },
            new JsonObject { ["type"] = "clause", ["attrs"] = new JsonObject { ["stableKey"] = newKey(), ["dir"] = "auto", ["aiSuggested"] = false } }),
    };

    /// <summary>
    /// AUT-09: appends one section per framework domain with a clause per control (its code and title as the starting text, the author rewrites
    /// it as policy). <paramref name="replaceBlank"/> drops the generic "Statements" section of a type without a template. Returns clause key → control.
    /// </summary>
    public static Dictionary<string, Guid> AppendFramework(JsonObject doc, FrameworkOutline outline, string lang, Func<string> newKey, bool replaceBlank)
    {
        var content = doc["content"]!.AsArray();
        if (replaceBlank) content.Clear();
        var map = new Dictionary<string, Guid>(StringComparer.Ordinal);
        var used = new HashSet<string>(content.Select(n => n?["attrs"]?["key"]?.GetValue<string>() ?? ""), StringComparer.Ordinal);
        foreach (var d in outline.Domains)
        {
            var baseKey = "fw_" + new string((d.Code ?? "").ToLowerInvariant().Select(ch => char.IsAsciiLetterOrDigit(ch) ? ch : '_').ToArray()).Trim('_');
            if (baseKey.Length > 36) baseKey = baseKey[..36];
            var key = baseKey;
            for (var i = 2; !used.Add(key); i++) key = $"{baseKey}_{i}";
            var name = (lang == "ar" ? d.NameAr ?? d.NameEn : d.NameEn ?? d.NameAr) ?? d.Code;
            var children = new JsonArray(new JsonObject
            {
                ["type"] = "heading", ["attrs"] = new JsonObject { ["level"] = 1 },
                ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = name }),
            });
            foreach (var c in d.Controls)
            {
                var clauseKey = newKey();
                map[clauseKey] = c.Id;
                var title = (lang == "ar" ? c.TitleAr ?? c.TitleEn : c.TitleEn ?? c.TitleAr) ?? "";
                children.Add(new JsonObject
                {
                    ["type"] = "clause", ["attrs"] = new JsonObject { ["stableKey"] = clauseKey, ["dir"] = "auto", ["aiSuggested"] = false },
                    ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = title.Length > 0 ? $"{c.Code} — {title}" : c.Code }),
                });
            }
            content.Add(new JsonObject
            {
                ["type"] = "section",
                ["attrs"] = new JsonObject
                {
                    ["key"] = key, ["mandatory"] = false, ["stableKey"] = newKey(),
                    ["guidanceEn"] = $"Rewrite each clause as the rule your organization follows to meet this {outline.Short} control.",
                    ["guidanceAr"] = $"أعد صياغة كل بند كقاعدة تتبعها مؤسستك لتلبية ضابط {outline.Short} هذا.",
                },
                ["content"] = children,
            });
        }
        return map;
    }

    /// <summary>A blank document when a type has no template: one "Statements" section.</summary>
    public static JsonObject Blank(string lang, Func<string> newKey) =>
        Build(new TemplateInfo(Guid.Empty, "", "", "", 0, [new TemplateSectionInfo("statements", "Statements", "البنود", null, null, false, 0)]), lang, newKey);
}
