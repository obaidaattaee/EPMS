using Epms.Kernel.Api;
using Epms.Kernel.Data;
using Epms.Kernel.Events;
using Epms.Kernel.Modules;
using Epms.Kernel.Tenancy;
using Epms.Modules.Authoring.Contracts;
using Epms.Modules.Loc.Application;
using Epms.Modules.Loc.Contracts;
using Epms.Modules.Loc.Endpoints;
using Epms.Modules.Loc.Infrastructure;
using Epms.Modules.Versions.Contracts;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Epms.Modules.Loc;

/// <summary>Localization (M06): translation variants per version, master change flags, the BR-19 gate, publication rule and reader language.</summary>
public sealed class LocModule : IModule
{
    public string Key => "loc";

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        RegisterErrors();
        services.AddDbContext<LocDbContext>((sp, o) => ModuleDbContextOptions.Configure(o, sp));
        services.AddScoped<TranslationService>();
        services.AddScoped<ITranslationStatus>(sp => sp.GetRequiredService<TranslationService>());
        services.AddScoped<ILocalizationGate>(sp => sp.GetRequiredService<TranslationService>());
        services.AddScoped<IReaderLanguage>(sp => sp.GetRequiredService<TranslationService>());
        services.AddScoped<ITranslationCommands>(sp => sp.GetRequiredService<TranslationService>());
        services.AddScoped<ISubmitCheckProvider, TranslationSubmitChecks>();
        services.AddScoped<Epms.Kernel.Imports.IImporter, TranslationImporter>();
        services.AddScoped<MasterChangeHandler>();
        services.AddScoped<DocumentDeletedHandler>();
        services.AddScoped<LocSyncJob>();
    }

    private static void RegisterErrors()
    {
        ErrorCatalog.Register("translation_not_found", "We couldn't find that translation.", "تعذّر العثور على هذه الترجمة.");
        ErrorCatalog.Register("translation_exists", "This version already has a translation in that language.", "لهذا الإصدار ترجمة بهذه اللغة من قبل.");
        ErrorCatalog.Register("clause_not_found", "That clause isn't part of this translation.", "هذا البند ليس جزءًا من هذه الترجمة.");
        ErrorCatalog.Register("clause_not_flagged", "This clause is already current.", "هذا البند محدَّث من قبل.");
        ErrorCatalog.Register("no_change_since_flag", "Edit the translation of this clause before marking it updated.", "عدّل ترجمة هذا البند قبل تعليمه كمحدَّث.");
        ErrorCatalog.Register("clause_untranslated", "Add the translation of this clause first.", "أضف ترجمة هذا البند أولًا.");
        ErrorCatalog.Register("ai_pending_review", "Accept or reject the AI translation of this clause first.", "اقبل ترجمة الذكاء الاصطناعي لهذا البند أو ارفضها أولًا.");
        ErrorCatalog.Register("clause_not_removed", "Only clauses removed from the master can be removed here.", "لا يمكن هنا إلا حذف البنود المحذوفة من النسخة الأساسية.");
        ErrorCatalog.Register("flags_outstanding", "Resolve every flagged clause before marking the translation current.", "عالج كل البنود المعلَّمة قبل اعتماد الترجمة كمحدَّثة.");
    }

    public void RegisterEvents(EventRegistry registry)
    {
        registry.AddHandler(typeof(ContentSaved), typeof(MasterChangeHandler));
        registry.AddHandler(typeof(ClauseStructureChanged), typeof(MasterChangeHandler));
        registry.AddHandler(typeof(VersionCreated), typeof(MasterChangeHandler));
        registry.AddHandler(typeof(Epms.Modules.Lib.Contracts.DocumentDeleted), typeof(DocumentDeletedHandler));
    }

    public void MapEndpoints(IEndpointRouteBuilder app) => LocEndpoints.Map(app);

    public Task SeedAsync(IServiceProvider services, TenantInfo tenant, CancellationToken ct) => LocSeeder.SeedAsync(services, tenant, ct);
}
