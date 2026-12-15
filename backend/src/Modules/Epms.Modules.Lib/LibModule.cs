using Epms.Kernel.Data;
using Epms.Kernel.Events;
using Epms.Kernel.Imports;
using Epms.Kernel.Modules;
using Epms.Kernel.Tenancy;
using Epms.Modules.Adm.Contracts;
using Epms.Modules.Iam.Contracts;
using Epms.Modules.Lib.Application;
using Epms.Modules.Lib.Contracts;
using Epms.Modules.Lib.Endpoints;
using Epms.Modules.Lib.Infrastructure;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Epms.Modules.Lib;

/// <summary>Library and search (M03): the document aggregate, visibility, relations, search, personal shortcuts and bulk import.</summary>
public sealed class LibModule : IModule
{
    public string Key => "lib";

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        LibErrors.Register();
        services.AddDbContext<LibDbContext>((sp, o) => ModuleDbContextOptions.Configure(o, sp));

        services.AddScoped<LibSearchIndex>();
        services.AddScoped<LibIndexer>();
        services.AddScoped<IDocumentIndexer>(sp => sp.GetRequiredService<LibIndexer>());
        services.AddScoped<IDocumentControlTags, DocumentControlTags>();
        // M05 registers the real published content; until then the seed tables serve it (dev flag).
        services.AddScoped<ILegacyContentProvider, LegacyContentProvider>();

        services.AddScoped<ViewerService>();
        services.AddScoped<DocumentVisibility>();
        services.AddScoped<IDocumentVisibility>(sp => sp.GetRequiredService<DocumentVisibility>());
        // M09/M12 replace the provisional applicability rule with the audience-based one.
        services.TryAddScoped<IApplicabilityRule, DefaultApplicabilityRule>();

        services.AddScoped<DocumentService>();
        services.AddScoped<IDocumentCatalogue>(sp => sp.GetRequiredService<DocumentService>());
        services.AddScoped<IDocumentCommands>(sp => sp.GetRequiredService<DocumentService>());
        services.AddScoped<IDocumentLifecycle>(sp => sp.GetRequiredService<DocumentService>());
        services.AddScoped<LibReindexJob>();
        services.AddSingleton<SearchCircuit>();
        services.AddScoped<LibSearchCatchUpJob>();
        services.AddScoped<SearchService>();
        services.AddScoped<PersonalService>();
        services.AddScoped<CatalogService>();

        services.AddScoped<IConfigUsageCounter, LibConfigUsageCounter>();
        services.AddScoped<IImporter, DocumentImporter>();

        services.AddScoped<DocumentImportCompletedHandler>();
        services.AddScoped<OwnerStatusHandler>();
    }

    public void RegisterEvents(EventRegistry registry)
    {
        registry.AddHandler(typeof(ImportCompleted), typeof(DocumentImportCompletedHandler));
        registry.AddHandler(typeof(UserDeactivated), typeof(OwnerStatusHandler));
        registry.AddHandler(typeof(UserReactivated), typeof(OwnerStatusHandler));
    }

    public void MapEndpoints(IEndpointRouteBuilder app)
    {
        LibEndpoints.Map(app);
        app.ServiceProvider.GetRequiredService<IJobScheduler>().RecurringPerTenant<LibSearchCatchUpJob>("lib.search-catch-up", "*/5 * * * *");
    }

    public async Task SeedAsync(IServiceProvider services, TenantInfo tenant, CancellationToken ct)
    {
        await LibSeeder.SeedAsync(services, tenant, ct);
        await LoadSeeder.SeedAsync(services, tenant, ct); // opt-in performance dataset (test-b only)
    }
}

internal static class LibErrors
{
    public static void Register()
    {
        Epms.Kernel.Api.ErrorCatalog.Register("document_not_found", "This document doesn't exist or you don't have access to it.", "هذه الوثيقة غير موجودة أو ليست لديك صلاحية الوصول إليها.");
        Epms.Kernel.Api.ErrorCatalog.Register("cannot_delete_approved", "Only drafts that were never approved can be deleted. Retire or archive it instead.", "لا يمكن حذف إلا المسودات التي لم تُعتمد قط. يمكنك إيقافها أو أرشفتها بدلًا من ذلك.");
        Epms.Kernel.Api.ErrorCatalog.Register("has_children", "This document has child documents. Move or delete them first.", "لهذه الوثيقة وثائق فرعية. انقلها أو احذفها أولًا.");
        Epms.Kernel.Api.ErrorCatalog.Register("restricted_needs_assignment", "A Restricted document needs at least one assigned user or group.", "الوثيقة المقيدة تحتاج مستخدمًا أو مجموعة مسندة واحدة على الأقل.");
        Epms.Kernel.Api.ErrorCatalog.Register("invalid_parent_type", "This document type can't sit under the chosen parent.", "لا يمكن وضع هذا النوع من الوثائق تحت الوثيقة الأم المختارة.");
        Epms.Kernel.Api.ErrorCatalog.Register("invalid_kind", "Unknown relation type.", "نوع العلاقة غير معروف.");
        Epms.Kernel.Api.ErrorCatalog.Register("self_relation", "A document can't be related to itself.", "لا يمكن ربط الوثيقة بنفسها.");
        Epms.Kernel.Api.ErrorCatalog.Register("duplicate_relation", "These documents are already related this way.", "الوثيقتان مرتبطتان بهذه العلاقة مسبقًا.");
        Epms.Kernel.Api.ErrorCatalog.Register("supersedes_cycle", "This would make the documents supersede each other.", "سيجعل هذا الوثيقتين تستبدل كل منهما الأخرى.");
        Epms.Kernel.Api.ErrorCatalog.Register("invalid_transition", "This status change isn't allowed.", "هذا التغيير في الحالة غير مسموح.");
        Epms.Kernel.Api.ErrorCatalog.Register("search_unavailable", "Search is temporarily unavailable. Try again shortly.", "البحث غير متاح مؤقتًا. حاول مرة أخرى بعد قليل.");
    }
}
