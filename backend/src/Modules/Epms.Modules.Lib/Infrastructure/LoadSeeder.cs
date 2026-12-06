using System.Text.Json.Nodes;
using Epms.Kernel.Data;
using Epms.Kernel.Tenancy;
using Epms.Kernel.Time;
using Epms.Modules.Adm.Contracts;
using Epms.Modules.Iam.Contracts;
using Epms.Modules.Lib.Application;
using Epms.Modules.Lib.Contracts;
using Epms.Modules.Lib.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Epms.Modules.Lib.Infrastructure;

/// <summary>
/// Synthetic performance dataset (M03 §11): N published documents with ~10 bilingual clauses each, for k6 only.
/// Opt-in with <c>Epms:Seed:LoadDocuments</c> (e.g. env <c>Epms__Seed__LoadDocuments=10000</c>) and only in tenant "test-b",
/// so it is never loaded into the demo tenant. Re-running tops the tenant up to N documents.
/// </summary>
internal static class LoadSeeder
{
    public const string Tenant = "test-b";

    private static readonly (string En, string Ar)[] Topics =
    [
        ("information security", "أمن المعلومات"), ("data protection", "حماية البيانات"), ("travel and expenses", "السفر والمصروفات"),
        ("procurement", "المشتريات"), ("health and safety", "الصحة والسلامة"), ("access management", "إدارة الصلاحيات"),
        ("incident response", "الاستجابة للحوادث"), ("business continuity", "استمرارية الأعمال"), ("records retention", "الاحتفاظ بالسجلات"),
        ("vendor risk", "مخاطر الموردين"), ("remote work", "العمل عن بعد"), ("encryption", "التشفير"), ("password management", "إدارة كلمات المرور"),
        ("conflict of interest", "تعارض المصالح"), ("anti-bribery", "مكافحة الرشوة"), ("asset management", "إدارة الأصول"),
        ("change management", "إدارة التغيير"), ("cloud security", "أمن الحوسبة السحابية"), ("customer complaints", "شكاوى العملاء"), ("fraud prevention", "منع الاحتيال"),
    ];
    private static readonly string[] Types = ["POL", "STD", "PRC", "GDL"];
    private static readonly string[] Words =
        ["approval", "review", "evidence", "owner", "exception", "training", "audit", "risk", "control", "report", "register", "escalation", "retention", "monitoring"];

    public static async Task SeedAsync(IServiceProvider sp, TenantInfo tenant, CancellationToken ct)
    {
        var target = sp.GetRequiredService<IConfiguration>().GetValue<int?>("Epms:Seed:LoadDocuments") ?? 0;
        if (target <= 0 || tenant.Slug != Tenant) return;
        var log = sp.GetRequiredService<ILoggerFactory>().CreateLogger("Lib.LoadSeed");
        var db = sp.GetRequiredService<LibDbContext>();
        var existing = await db.Documents.CountAsync(ct);
        if (existing >= target) { log.LogInformation("Load dataset already has {Count} documents", existing); return; }

        var owners = (await sp.GetRequiredService<IUserDirectory>().ListByPermissionAsync(LibPermissions.Edit, ct)).Select(u => u.Id).ToList();
        var cats = (await sp.GetRequiredService<ITaxonomy>().CategoriesAsync(ct)).Where(c => c.Active).Select(c => c.Id).ToList();
        if (owners.Count == 0) owners = (await sp.GetRequiredService<IUserDirectory>().ListByPermissionAsync(LibPermissions.ViewPublished, ct)).Select(u => u.Id).ToList();
        var units = (await sp.GetRequiredService<IOrgDirectory>().UnitsAsync(ct)).Where(u => u.Active).Select(u => u.Code).ToList();
        if (units.Count == 0) units = ["GEN"]; // the test tenant has no org tree; the department code is only a filter value here
        if (owners.Count == 0 || cats.Count == 0) { log.LogWarning("Load dataset skipped: tenant has no owners, categories or units"); return; }
        var uow = sp.GetRequiredService<IUnitOfWork>();
        var now = sp.GetRequiredService<IClock>().UtcNow;
        var today = sp.GetRequiredService<ICalendar>().Today;

        for (var start = existing; start < target; start += 500)
        {
            var end = Math.Min(target, start + 500);
            await uow.ExecuteAsync(async _ =>
            {
                for (var n = start; n < end; n++)
                {
                    var (en, ar) = Topics[n % Topics.Length];
                    var type = Types[n % Types.Length];
                    var word = Words[n % Words.Length];
                    var d = new Document
                    {
                        Id = Guid.CreateVersion7(), Code = $"{type}-LD-{n + 1:D5}", TypeCode = type,
                        TitleEn = $"{char.ToUpperInvariant(en[0])}{en[1..]} {word} {type switch { "POL" => "policy", "STD" => "standard", "PRC" => "procedure", _ => "guideline" }} {n + 1}",
                        TitleAr = $"{ar} {n + 1}", SummaryEn = $"Rules for {en} {word}.", SummaryAr = $"قواعد {ar}.",
                        CategoryId = cats[n % cats.Count], OwnerId = owners[n % owners.Count], DepartmentCode = units[n % units.Count],
                        Classification = "internal", MasterLanguage = "en", Languages = ["en", "ar"], Status = DocumentStatuses.Published,
                        ReviewFrequencyMonths = 12, EffectiveDate = today.AddDays(-(n % 700)), NextReviewDate = today.AddDays(365 - n % 700),
                        AttestationRequired = n % 3 == 0, CurrentVersionLabel = $"{1 + n % 4}.{n % 10}", TranslationStatus = "current", Custom = "{}",
                        FrameworkIds = n % 2 == 0 ? ["f1"] : [], Tags = [word], EverApproved = true, CreatedAt = now, UpdatedAt = now, Version = 1,
                    };
                    db.Documents.Add(d);
                    for (var k = 0; k < 10; k++)
                        db.SeedClauses.Add(new SeedClause
                        {
                            DocumentId = d.Id, StableKey = $"c{k}", Number = $"{1 + k / 3}.{1 + k % 3}", Heading = false, Sort = k,
                            TextEn = $"Clause {k + 1} on {en}: the {Words[(n + k) % Words.Length]} must be recorded and kept with the {Words[(n + 2 * k) % Words.Length]} evidence.",
                            TextAr = $"البند {k + 1} بشأن {ar}: يجب توثيق الإجراء والاحتفاظ بالأدلة.",
                        });
                }
                await Task.CompletedTask;
            }, ct);
            db.ChangeTracker.Clear();
            log.LogInformation("Load dataset: {Count}/{Target} documents", end, target);
        }
        await sp.GetRequiredService<LibIndexer>().RebuildAsync(ct);
    }
}
