using Epms.Kernel.Data;
using Epms.Kernel.Events;
using Epms.Kernel.Modules;
using Epms.Kernel.Security;
using Epms.Kernel.Tenancy;
using Epms.Modules.Vio.Application;
using Epms.Modules.Vio.Contracts;
using Epms.Modules.Vio.Endpoints;
using Epms.Modules.Vio.Infrastructure;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Epms.Modules.Vio;

/// <summary>
/// Violation and concern reporting (M16): named and anonymous reports, the reporter's key-based follow-up, the restricted case workspace and
/// anonymised trend counts. Registers no search indexer and no AI source: cases are never searchable or retrievable (M16-US-07).
/// </summary>
public sealed class VioModule : IModule
{
    public string Key => "vio";

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        Errors.Register();
        // SDC-22: report intake and evidence uploads keep no IP or user agent; the public channel also never sees a sign-in.
        PrivatePaths.Register(VioEndpoints.Api + "/reports");
        PrivatePaths.Register(VioEndpoints.Api + "/uploads");
        PrivatePaths.RegisterIdentityless(VioEndpoints.Public, "epms_speakup");

        services.AddDbContext<VioDbContext>((sp, o) => ModuleDbContextOptions.Configure(o, sp));
        services.AddScoped<VioScope>();
        services.AddScoped<CaseCipher>();
        services.AddScoped<VioAccess>();
        services.AddScoped<SettingsReader>();
        services.AddScoped<VioNotifier>();
        services.AddScoped<ReportService>();
        services.AddScoped<IMyReportsQuery, MyReportsQuery>();
        services.AddScoped<CaseService>();
        services.AddScoped<Epms.Kernel.Tasks.ITaskSource, CaseTaskSource>();
        services.AddScoped<FollowUpService>();
        services.AddScoped<SpeakUpSession>();
        services.AddScoped<SettingsService>();
        services.AddScoped<IViolationStats, ViolationStats>();
        services.AddScoped<ICaseExportService, CaseExportService>();
        services.AddScoped<Epms.Kernel.Imports.IImporter, CategoryImporter>();
    }

    public void RegisterEvents(EventRegistry registry) { }

    public void MapEndpoints(IEndpointRouteBuilder app) => VioEndpoints.Map(app);

    public Task SeedAsync(IServiceProvider services, TenantInfo tenant, CancellationToken ct) => VioSeeder.SeedAsync(services, tenant, ct);
}
