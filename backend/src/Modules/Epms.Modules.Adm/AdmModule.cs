using Epms.Kernel.Data;
using Epms.Kernel.Events;
using Epms.Kernel.Imports;
using Epms.Kernel.Modules;
using Epms.Kernel.Tenancy;
using Epms.Kernel.Time;
using Epms.Modules.Adm.Application;
using Epms.Modules.Adm.Contracts;
using Epms.Modules.Adm.Endpoints;
using Epms.Modules.Adm.Infrastructure;
using Epms.Modules.Iam.Contracts;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Epms.Modules.Adm;

/// <summary>Organization and configuration (M02): org structure, document setup, taxonomy, time rules, branding and config history.</summary>
public sealed class AdmModule : IModule
{
    public string Key => "adm";

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        AdmErrors.Register();
        services.AddDbContext<AdmDbContext>((sp, o) => ModuleDbContextOptions.Configure(o, sp));

        services.AddScoped<ConfigHistory>();
        services.AddScoped<IConfigHistoryRecorder>(sp => sp.GetRequiredService<ConfigHistory>());
        services.AddScoped<OrgHandlers>();
        services.AddScoped<DocSetupHandlers>();
        services.AddScoped<TimeRuleHandlers>();
        services.AddScoped<BrandingHandlers>();
        services.AddScoped<IConfigRestorer>(sp => sp.GetRequiredService<OrgHandlers>());
        services.AddScoped<IConfigRestorer>(sp => sp.GetRequiredService<DocSetupHandlers>());
        services.AddScoped<IConfigRestorer>(sp => sp.GetRequiredService<TimeRuleHandlers>());
        services.AddScoped<IConfigRestorer>(sp => sp.GetRequiredService<BrandingHandlers>());

        services.AddScoped<OrgDirectory>();
        services.AddScoped<IOrgDirectory>(sp => sp.GetRequiredService<OrgDirectory>());
        services.AddScoped<IOrgUnitSource>(sp => sp.GetRequiredService<OrgDirectory>());
        services.AddScoped<IOrgDirectoryWriter, OrgDirectoryWriter>();
        services.AddScoped<IDocumentTypeCatalogue, DocumentTypeCatalogue>();
        services.AddScoped<IDocumentCodeGenerator, DocumentCodeGenerator>();
        services.AddScoped<IMetadataSchema, MetadataSchema>();
        services.AddScoped<ITaxonomy, Taxonomy>();
        services.AddScoped<IBranding>(sp => sp.GetRequiredService<BrandingHandlers>());
        services.AddScoped<ILinkedTemplateSource, PlaceholderWorkflowTemplates>();

        // The tenant calendar replaces the kernel's fixed one for every scheduler (ARC-02).
        services.AddSingleton<CalendarCache>();
        services.AddScoped<AdmTenantCalendar>();
        services.AddScoped<ITenantCalendar>(sp => sp.GetRequiredService<AdmTenantCalendar>());
        services.Replace(ServiceDescriptor.Scoped<ICalendar>(sp => sp.GetRequiredService<AdmTenantCalendar>()));
        services.AddScoped<IReminderPolicy, ReminderPolicyService>();

        services.AddScoped<IImporter, OrgUnitImporter>();
        services.AddScoped<IImporter, LocationImporter>();
        services.AddScoped<IImporter, JobTitleImporter>();
        services.AddScoped<IImporter, GroupImporter>();
        services.AddScoped<IImporter, TaxonomyImporter>();
        services.AddScoped<IImporter, HolidayImporter>();
        services.AddScoped<IImporter, DocumentTypeImporter>();
        services.AddScoped<IImporter, MetadataFieldImporter>();

        services.AddScoped<ImportCompletedHistoryHandler>();
        services.AddScoped<HeadDeactivatedHandler>();
        services.AddScoped<SecurityPolicyHistoryHandler>();
    }

    public void RegisterEvents(EventRegistry registry)
    {
        registry.AddHandler(typeof(ImportCompleted), typeof(ImportCompletedHistoryHandler));
        registry.AddHandler(typeof(UserDeactivated), typeof(HeadDeactivatedHandler));
        registry.AddHandler(typeof(SecurityPolicyChanged), typeof(SecurityPolicyHistoryHandler));
    }

    public void MapEndpoints(IEndpointRouteBuilder app) => AdmEndpoints.Map(app);

    public Task SeedAsync(IServiceProvider services, TenantInfo tenant, CancellationToken ct) => AdmSeeder.SeedAsync(services, tenant, ct);
}
