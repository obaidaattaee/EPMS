using Epms.Kernel.Api;
using Epms.Kernel.Data;
using Epms.Kernel.Events;
using Epms.Kernel.Imports;
using Epms.Kernel.Modules;
using Epms.Kernel.Tenancy;
using Epms.Modules.Cmp.Application;
using Epms.Modules.Cmp.Contracts;
using Epms.Modules.Cmp.Endpoints;
using Epms.Modules.Cmp.Infrastructure;
using Epms.Modules.Lib.Contracts;
using Epms.Modules.Pub.Contracts;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Epms.Modules.Cmp;

/// <summary>Frameworks and control mapping (M15): tenant frameworks, import wizard, document/clause mappings, coverage, equivalences, AI suggestion
/// inbox and control evidence.</summary>
public sealed class CmpModule : IModule
{
    public string Key => "cmp";

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        RegisterErrors();
        services.AddDbContext<CmpDbContext>((sp, o) => ModuleDbContextOptions.Configure(o, sp));
        services.AddScoped<CmpAccess>();
        services.AddScoped<CoverageService>();
        services.AddScoped<TagSync>();
        services.AddScoped<FrameworkService>();
        services.AddScoped<IFrameworkQuery>(sp => sp.GetRequiredService<FrameworkService>());
        services.AddScoped<IControlQuery>(sp => sp.GetRequiredService<FrameworkService>());
        services.AddScoped<IFrameworkDirectory>(sp => sp.GetRequiredService<FrameworkService>());
        services.AddScoped<MappingService>();
        services.AddScoped<IMappingQuery>(sp => sp.GetRequiredService<MappingService>());
        services.AddScoped<CoverageReads>();
        services.AddScoped<ICoverageQuery>(sp => sp.GetRequiredService<CoverageReads>());
        services.AddScoped<IControlEvidenceProvider>(sp => sp.GetRequiredService<CoverageReads>());
        services.AddScoped<IMappingSuggestionSink>(sp => sp.GetRequiredService<CoverageReads>());
        services.AddScoped<ImportService>();
        services.AddScoped<EvidenceExport>();
        services.AddScoped<IImporter, FrameworkImporter>();
        services.AddScoped<IImporter, MappingImporter>();
        services.AddScoped<IImporter, EquivalenceImporter>();
        services.AddScoped<Epms.Modules.Authoring.Contracts.IFrameworkTemplateSource, FrameworkTemplateSource>();
        services.AddScoped<PublicationEffects>();
        services.AddScoped<CoverageSnapshotJob>();
    }

    private static void RegisterErrors()
    {
        void E(string code, string en, string ar) => ErrorCatalog.Register(code, en, ar);
        E("framework_not_found", "We couldn't find that framework.", "تعذّر العثور على هذا الإطار.");
        E("framework_exists", "A framework with this short code and version already exists.", "يوجد إطار بنفس الرمز المختصر والإصدار.");
        E("domain_exists", "This framework already has a domain with that code.", "يحتوي هذا الإطار على مجال بنفس الرمز.");
        E("control_not_found", "We couldn't find that control.", "تعذّر العثور على هذا الضابط.");
        E("control_code_exists", "This framework already has a control with that code.", "يحتوي هذا الإطار على ضابط بنفس الرمز.");
        E("control_removed", "This control was removed in a newer version of the framework.", "أُزيل هذا الضابط في إصدار أحدث من الإطار.");
        E("mapping_not_found", "We couldn't find that mapping.", "تعذّر العثور على هذا الربط.");
        E("mapping_exists", "This clause is already mapped to that control.", "هذا البند مربوط بالفعل بهذا الضابط.");
        E("clause_not_found", "The document has no such clause in its current version.", "لا يوجد هذا البند في الإصدار الحالي من الوثيقة.");
        E("not_document_owner", "You can only map documents you own.", "يمكنك ربط الوثائق التي تملكها فقط.");
        E("equivalence_self", "A control can't be equivalent to itself.", "لا يمكن أن يكون الضابط مكافئًا لنفسه.");
        E("equivalence_same_framework", "Equivalent controls must be in different frameworks.", "يجب أن يكون الضابطان المتكافئان من إطارين مختلفين.");
        E("equivalence_exists", "These controls are already linked.", "هذان الضابطان مرتبطان بالفعل.");
        E("equivalence_not_found", "We couldn't find that equivalence.", "تعذّر العثور على هذا التكافؤ.");
        E("import_not_found", "We couldn't find that import.", "تعذّر العثور على عملية الاستيراد هذه.");
        E("import_already_saved", "This import was already saved.", "تم حفظ عملية الاستيراد هذه بالفعل.");
        E("import_not_validated", "Validate the file without errors before saving.", "تحقّق من الملف دون أخطاء قبل الحفظ.");
        E("columns_not_mapped", "Map the file's columns first.", "اربط أعمدة الملف أولًا.");
        E("oscal_has_fixed_columns", "OSCAL catalogs use a fixed mapping.", "تستخدم كتالوجات OSCAL ربطًا ثابتًا.");
        E("not_oscal_catalog", "This file isn't an OSCAL catalog.", "هذا الملف ليس كتالوج OSCAL.");
        E("file_unreadable", "We couldn't read this file. Use the XLSX template or a CSV file.", "تعذّرت قراءة الملف. استخدم قالب XLSX أو ملف CSV.");
        E("file_empty", "The file has no rows.", "الملف لا يحتوي على صفوف.");
        E("file_not_scanned", "The file is still being checked. Try again in a moment.", "ما زال الملف قيد الفحص. حاول بعد قليل.");
        E("suggestion_not_found", "We couldn't find that suggestion.", "تعذّر العثور على هذا الاقتراح.");
        E("suggestion_decided", "This suggestion was already decided.", "تم البت في هذا الاقتراح بالفعل.");
    }

    public void RegisterEvents(EventRegistry registry)
    {
        registry.AddHandler(typeof(VersionPublished), typeof(PublicationEffects));
        registry.AddHandler(typeof(DocumentRetired), typeof(PublicationEffects));
        registry.AddHandler(typeof(RetireUndone), typeof(PublicationEffects));
        registry.AddHandler(typeof(DocumentWithdrawn), typeof(PublicationEffects));
    }

    public void MapEndpoints(IEndpointRouteBuilder app)
    {
        CmpEndpoints.Map(app);
        var jobs = app.ServiceProvider.GetRequiredService<IJobScheduler>();
        jobs.RecurringPerTenant<CoverageSnapshotJob>("cmp.coverage-snapshot", "30 1 * * *");
    }

    public Task SeedAsync(IServiceProvider services, TenantInfo tenant, CancellationToken ct) => CmpSeeder.SeedAsync(services, tenant, ct);
}
