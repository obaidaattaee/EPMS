using Epms.Kernel.Events;
using Epms.Kernel.Modules;
using Epms.Kernel.Tenancy;
using Epms.Modules.Versions.Application;
using Epms.Modules.Versions.Contracts;
using Epms.Modules.Versions.Endpoints;
using Epms.Modules.Versions.Infrastructure;
using Epms.Kernel.Data;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Epms.Modules.Versions;

/// <summary>Versions (M05). M04 implements the draft skeleton here so the version aggregate stays in its owning module (SDC-02).</summary>
public sealed class VersionsModule : IModule
{
    public string Key => "ver";

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        Epms.Kernel.Api.ErrorCatalog.Register("draft_exists", "This document already has a draft. It has been opened instead.", "لهذه الوثيقة مسودة قائمة، وقد فُتحت بدلًا من إنشاء أخرى.");
        Epms.Kernel.Api.ErrorCatalog.Register("version_locked", "This version can't be changed any more.", "لم يعد بالإمكان تعديل هذا الإصدار.");
        services.AddDbContext<VerDbContext>((sp, o) => ModuleDbContextOptions.Configure(o, sp));
        services.AddScoped<VersionService>();
        services.AddScoped<IVersionQueries>(sp => sp.GetRequiredService<VersionService>());
        services.AddScoped<IVersionCommands>(sp => sp.GetRequiredService<VersionService>());
    }

    public void RegisterEvents(EventRegistry registry) { }

    public void MapEndpoints(IEndpointRouteBuilder app) => VerEndpoints.Map(app);

    public Task SeedAsync(IServiceProvider services, TenantInfo tenant, CancellationToken ct) => Task.CompletedTask;
}
