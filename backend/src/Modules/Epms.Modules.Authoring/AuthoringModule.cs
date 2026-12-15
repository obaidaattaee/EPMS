using Epms.Kernel.Api;
using Epms.Kernel.Data;
using Epms.Kernel.Events;
using Epms.Kernel.Files;
using Epms.Kernel.Modules;
using Epms.Kernel.Tenancy;
using Epms.Modules.Adm.Contracts;
using Epms.Modules.Authoring.Application;
using Epms.Modules.Authoring.Contracts;
using Epms.Modules.Authoring.Endpoints;
using Epms.Modules.Authoring.Infrastructure;
using Epms.Modules.Lib.Contracts;
using Epms.Modules.Versions.Contracts;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Epms.Modules.Authoring;

/// <summary>Authoring and templates (M04): the wizard, the structured editor, uploads, comments, attachments, export and templates.</summary>
public sealed class AuthoringModule : IModule
{
    public string Key => "aut";

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        AutErrors.Register();
        services.Configure<AutOptions>(configuration.GetSection(AutOptions.Section));
        services.AddDbContext<AutDbContext>((sp, o) => ModuleDbContextOptions.Configure(o, sp));

        services.AddScoped<AutAccess>();
        services.TryAddScoped<IVersionReviewers, NoVersionReviewers>();
        services.AddScoped<SettingsService>();
        services.AddScoped<TemplateService>();
        services.AddScoped<ITemplateCatalog>(sp => sp.GetRequiredService<TemplateService>());
        services.AddScoped<ILinkedTemplateSource>(sp => sp.GetRequiredService<TemplateService>());
        services.AddScoped<Epms.Kernel.Imports.IImporter, TemplateImporter>();
        services.AddScoped<ContentService>();
        services.AddScoped<IClauseEditor>(sp => sp.GetRequiredService<ContentService>());
        services.AddScoped<ISubmitReadiness>(sp => sp.GetRequiredService<ContentService>());
        services.AddScoped<DraftService>();
        services.AddScoped<IRevisionStarter, RevisionStarter>();
        services.AddScoped<IContentPurger, ContentPurger>();
        services.AddScoped<SourceService>();
        services.AddScoped<CommentService>();
        services.AddScoped<AttachmentService>();
        services.AddScoped<IAttachmentReader>(sp => sp.GetRequiredService<AttachmentService>());
        services.AddScoped<ExportService>();
        services.AddScoped<IExportService>(sp => sp.GetRequiredService<ExportService>());
        services.AddScoped<ExportJobRunner>();
        services.AddScoped<ContentStore>();
        services.AddScoped<IContentStore>(sp => sp.GetRequiredService<ContentStore>());
        services.AddScoped<IContentCommands>(sp => sp.GetRequiredService<ContentStore>());
        services.AddScoped<IDraftContentProvider, DraftContentProvider>();
        services.AddScoped<IVersionContentSource, VersionContentSource>();

        services.AddSingleton<TextExtractor>();
        services.AddSingleton<ITextExtractor>(sp => sp.GetRequiredService<TextExtractor>());
        // Lib's bulk import reads Word/PDF text through the same extractor (LIB-05, G-M03-1).
        services.AddSingleton<Epms.Modules.Lib.Contracts.IAttachmentTextExtractor>(sp => sp.GetRequiredService<TextExtractor>());
        services.AddScoped<AttachmentTextService>();
        services.AddHttpClient<IDocumentRenderer, GotenbergRenderer>(c => c.Timeout = TimeSpan.FromSeconds(90))
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { ConnectTimeout = TimeSpan.FromSeconds(5) });

        services.AddScoped<SourceScannedHandler>();
        services.AddScoped<DocumentDeletedHandler>();
    }

    public void RegisterEvents(EventRegistry registry)
    {
        registry.AddHandler(typeof(FileScanned), typeof(SourceScannedHandler));
        registry.AddHandler(typeof(Epms.Modules.Lib.Contracts.DocumentDeleted), typeof(DocumentDeletedHandler));
    }

    public void MapEndpoints(IEndpointRouteBuilder app) => AutEndpoints.Map(app);

    public Task SeedAsync(IServiceProvider services, TenantInfo tenant, CancellationToken ct) => AutSeeder.SeedAsync(services, tenant, ct);
}

internal static class AutErrors
{
    public static void Register()
    {
        void R(string code, string en, string ar) => ErrorCatalog.Register(code, en, ar);
        R("option_unavailable", "This starting option isn't available yet.", "خيار البدء هذا غير متاح بعد.");
        R("file_rejected", "This file was rejected by the security scan.", "رُفض هذا الملف في الفحص الأمني.");
        R("unsupported_source", "Upload a Word (.docx) or PDF file.", "ارفع ملف Word (.docx) أو PDF.");
        R("file_not_ready", "The file is still being scanned. Try again in a moment.", "لا يزال الملف قيد الفحص. حاول مرة أخرى بعد قليل.");
        R("file_type_mismatch", "The file's content doesn't match its type.", "محتوى الملف لا يطابق نوعه.");
        R("duplicate_clause_key", "Two clauses share the same key. Reload the editor and try again.", "يوجد بندان بالمفتاح نفسه. أعد تحميل المحرر وحاول مجددًا.");
        R("mandatory_section_removed", "A mandatory section can't be removed.", "لا يمكن حذف قسم إلزامي.");
        R("mandatory_section_changed", "A mandatory section stays mandatory and keeps its template key.", "يبقى القسم الإلزامي إلزاميًا ويحتفظ بمفتاح القالب.");
        R("duplicate_section_key", "Two sections use the same template key.", "يستخدم قسمان مفتاح القالب نفسه.");
        R("mandatory_heading_changed", "A mandatory section's heading comes from the template and can't be edited.", "عنوان القسم الإلزامي مأخوذ من القالب ولا يمكن تعديله.");
        R("conversion_disabled", "Converting Word files is turned off for your organization.", "تحويل ملفات Word معطّل في جهتك.");
        R("not_convertible", "Only a scanned Word (.docx) source can be converted.", "يمكن تحويل مصدر Word (.docx) المفحوص فقط.");
        R("no_source", "This draft has no uploaded source.", "لا يوجد ملف مصدر مرفوع لهذه المسودة.");
        R("no_variant", "This language version doesn't exist yet.", "نسخة هذه اللغة غير موجودة بعد.");
        R("master_language", "This is the master language of the document, so it can't be a translation.", "هذه هي اللغة الأساسية للوثيقة، فلا يمكن أن تكون ترجمة.");
        R("no_draft", "This document has no draft.", "لا توجد مسودة لهذه الوثيقة.");
        R("variant_exists", "This language version already exists.", "نسخة هذه اللغة موجودة مسبقًا.");
        R("file_too_large", "The file is larger than the allowed size.", "حجم الملف أكبر من المسموح.");
        R("duplicate_attachment", "This file is already attached.", "هذا الملف مرفق مسبقًا.");
        R("comment_locked", "This comment can't be changed any more.", "لم يعد بالإمكان تعديل هذا التعليق.");
        R("clause_not_found", "This clause no longer exists.", "لم يعد هذا البند موجودًا.");
        R("template_exists", "This document type already has a template.", "لهذا النوع من الوثائق قالب مسبقًا.");
        R("framework_not_found", "We couldn't find that framework.", "تعذّر العثور على هذا الإطار.");
        R("framework_too_large", $"This framework has more than {Application.DraftService.MaxFrameworkControls} controls. Start from one of its domains.",
            $"يضم هذا الإطار أكثر من {Application.DraftService.MaxFrameworkControls} ضابطًا. ابدأ من أحد مجالاته.");
        R("no_published_version", "This document has no published version to export.", "لا توجد نسخة منشورة من هذه الوثيقة لتصديرها.");
    }
}
