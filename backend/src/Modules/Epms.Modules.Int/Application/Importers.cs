using Epms.Kernel.Audit;
using Epms.Kernel.Imports;
using Epms.Kernel.Time;
using Epms.Modules.Int.Contracts;
using Epms.Modules.Int.Domain;
using Epms.Modules.Int.Infrastructure;
using Epms.Modules.Lib.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Epms.Modules.Int.Application;

/// <summary>
/// SDC-24: webhook subscriptions are importable (URL, events, active). A new subscription gets a fresh secret that is never exported or imported
/// (rotate it on the Webhooks screen to see it). Credentials are not importable by design: API client secrets and SCIM tokens are minted, never
/// loaded (D-M20-9); delivery and sync logs are evidence produced by the system.
/// </summary>
internal sealed class WebhookImporter(IntDbContext db, SecretBox secrets, IClock clock, IAuditWriter audit, IOptions<IntOptions> options) : IImporter
{
    public string Key => "int.webhooks";
    public string LabelEn => "Webhook subscriptions";
    public string LabelAr => "اشتراكات خطافات الويب";
    public string Permission => IntPermissions.Manage;

    public ImportSchema Schema { get; } = new(
    [
        new ImportField("url", "URL", "العنوان", true, Example: "https://grc.example.com/epms", MaxLength: 2000),
        new ImportField("events", "Events", "الأحداث", true, Example: "document.published; exception.*"),
        new ImportField("active", "Active", "نشط", false, ImportFieldType.Boolean, "yes"),
    ]);

    public IReadOnlyList<RowError> Validate(ImportRow row)
    {
        var errors = new List<RowError>();
        // Static URL rules here; resolved addresses are checked again on every delivery.
        var verdict = SsrfRules.CheckUrl(row.Get("url"), new OutboundPolicy(options.Value.OnPrem, options.Value.AirGapped, [], null, []));
        if (!verdict.Allowed && !(options.Value.OnPrem && verdict.Code is "url_not_allowed"))
            errors.Add(new RowError("url", verdict.Code!, "The URL must be a public HTTPS address.", "يجب أن يكون العنوان عنوان HTTPS عامًا."));
        var events = ImportValues.List(row.Get("events"));
        if (events.Count == 0 || events.Any(e => !WebhookCatalogue.IsValidPattern(e)))
            errors.Add(new RowError("events", "invalid_event", "Use events from the catalogue, e.g. document.published or exception.*.",
                "استخدم أحداثًا من القائمة، مثل document.published أو exception.*."));
        return errors;
    }

    public string NaturalKey(ImportRow row) => row.Get("url")!.Trim();

    public async Task<IReadOnlyDictionary<string, RowOutcome>> ClassifyAsync(IReadOnlyList<ImportRow> rows, CancellationToken ct)
    {
        var urls = rows.Select(NaturalKey).ToList();
        var existing = (await db.Webhooks.AsNoTracking().Where(w => w.DeletedAt == null && urls.Contains(w.Url)).ToListAsync(ct)).ToDictionary(w => w.Url);
        return rows.ToDictionary(NaturalKey, r => existing.TryGetValue(NaturalKey(r), out var w)
            ? Same(w, r) ? RowOutcome.Unchanged : RowOutcome.Update
            : RowOutcome.Create);
    }

    private static string[] Events(ImportRow r) => ImportValues.List(r.Get("events")).Distinct().Order(StringComparer.Ordinal).ToArray();
    private static bool Active(ImportRow r) => ImportValues.Bool(r.Get("active")) ?? true;
    private static bool Same(WebhookSubscription w, ImportRow r) => w.Events.Order(StringComparer.Ordinal).SequenceEqual(Events(r)) && w.Active == Active(r);

    public async Task<ImportApplyResult> ApplyAsync(IReadOnlyList<ImportRow> chunk, CancellationToken ct)
    {
        int created = 0, updated = 0, unchanged = 0;
        foreach (var r in chunk)
        {
            var url = NaturalKey(r);
            var w = await db.Webhooks.FirstOrDefaultAsync(x => x.Url == url && x.DeletedAt == null, ct);
            var now = clock.UtcNow;
            if (w is null)
            {
                w = new WebhookSubscription
                {
                    Id = Guid.CreateVersion7(), Url = url, Events = Events(r), Active = Active(r), CreatedAt = now, UpdatedAt = now,
                    SecretEnc = await secrets.SealOneAsync(Credentials.NewSecret(Credentials.WebhookSecretPrefix), ct),
                };
                db.Webhooks.Add(w);
                audit.Record("int.webhook.created", "int.webhook", w.Id.ToString(), after: new { w.Url, w.Events, w.Active, source = "import" });
                created++;
            }
            else if (Same(w, r)) unchanged++;
            else
            {
                var before = new { w.Events, w.Active };
                (w.Events, w.Active, w.UpdatedAt) = (Events(r), Active(r), now);
                audit.Record("int.webhook.updated", "int.webhook", w.Id.ToString(), before, new { w.Events, w.Active, source = "import" });
                updated++;
            }
        }
        return new ImportApplyResult(created, updated, unchanged);
    }
}

/// <summary>SDC-24: LMS course links per document (INT-07) are importable by document code.</summary>
internal sealed class LmsLinkImporter(IntDbContext db, IDocumentCatalogue documents, IClock clock, IAuditWriter audit) : IImporter, IImportBatchRules
{
    public string Key => "int.lms_links";
    public string LabelEn => "LMS course links";
    public string LabelAr => "روابط دورات نظام التعلم";
    public string Permission => IntPermissions.Manage;

    public ImportSchema Schema { get; } = new(
    [
        new ImportField("document_code", "Document ID", "رقم الوثيقة", true, Example: "POL-IT-0012", MaxLength: 40),
        new ImportField("course_ref", "Course reference", "مرجع الدورة", true, Example: "SEC-101", MaxLength: 200),
        new ImportField("launch_url", "Launch URL", "رابط التشغيل", true, Example: "https://lms.example.com/lti/launch", MaxLength: 2000),
        new ImportField("deployment_id", "LTI deployment ID", "معرّف نشر LTI", false, MaxLength: 200),
    ]);

    public IReadOnlyList<RowError> Validate(ImportRow row) =>
        Uri.TryCreate(row.Get("launch_url"), UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps
            ? []
            : [new RowError("launch_url", "url_not_https", "The launch URL must be an HTTPS address.", "يجب أن يكون رابط التشغيل عنوان HTTPS.")];

    public string NaturalKey(ImportRow row) => row.Get("document_code")!.ToUpperInvariant();

    public async Task<IReadOnlyList<(int RowNo, RowError Error)>> ValidateBatchAsync(IReadOnlyList<ImportRow> rows, CancellationToken ct)
    {
        var errors = new List<(int, RowError)>();
        foreach (var r in rows)
            if (await documents.GetByCodeAsync(NaturalKey(r), ct) is null)
                errors.Add((r.RowNo, new RowError("document_code", "document_not_found", "No document has this ID.", "لا توجد وثيقة بهذا الرقم.")));
        return errors;
    }

    public async Task<IReadOnlyDictionary<string, RowOutcome>> ClassifyAsync(IReadOnlyList<ImportRow> rows, CancellationToken ct)
    {
        var result = new Dictionary<string, RowOutcome>();
        foreach (var r in rows)
        {
            var doc = await documents.GetByCodeAsync(NaturalKey(r), ct);
            var link = doc is null ? null : await db.LmsLinks.AsNoTracking().FirstOrDefaultAsync(l => l.DocumentId == doc.Id, ct);
            result[NaturalKey(r)] = link is null ? RowOutcome.Create
                : link.CourseRef == r.Get("course_ref") && link.LaunchUrl == r.Get("launch_url") && link.LtiDeploymentId == r.Get("deployment_id")
                    ? RowOutcome.Unchanged : RowOutcome.Update;
        }
        return result;
    }

    public async Task<ImportApplyResult> ApplyAsync(IReadOnlyList<ImportRow> chunk, CancellationToken ct)
    {
        int created = 0, updated = 0, unchanged = 0;
        foreach (var r in chunk)
        {
            var doc = await documents.GetByCodeAsync(NaturalKey(r), ct);
            if (doc is null) continue;
            var link = await db.LmsLinks.FirstOrDefaultAsync(l => l.DocumentId == doc.Id, ct);
            var (course, url, dep) = (r.Get("course_ref")!, r.Get("launch_url")!, r.Get("deployment_id"));
            if (link is null)
            {
                db.LmsLinks.Add(new LmsLink { DocumentId = doc.Id, CourseRef = course, LaunchUrl = url, LtiDeploymentId = dep, UpdatedAt = clock.UtcNow });
                created++;
            }
            else if (link.CourseRef == course && link.LaunchUrl == url && link.LtiDeploymentId == dep) { unchanged++; continue; }
            else
            {
                (link.CourseRef, link.LaunchUrl, link.LtiDeploymentId, link.UpdatedAt) = (course, url, dep, clock.UtcNow);
                updated++;
            }
            audit.Record("int.lms_link.saved", "int.lms_link", doc.Id.ToString(), after: new { course, url, dep, source = "import" });
        }
        return new ImportApplyResult(created, updated, unchanged);
    }
}
