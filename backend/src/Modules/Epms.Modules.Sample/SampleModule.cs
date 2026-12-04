using Epms.Kernel.Data;
using Epms.Kernel.Events;
using Epms.Kernel.Imports;
using Epms.Kernel.Modules;
using Epms.Kernel.Tenancy;
using Epms.Modules.Sample.Application;
using Epms.Modules.Sample.Contracts;
using Epms.Modules.Sample.Endpoints;
using Epms.Modules.Sample.Infrastructure;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Epms.Modules.Sample;

/// <summary>Hello-world module (dev only, behind the kernel.sample flag). Template for every new module.</summary>
public sealed class SampleModule : IModule
{
    public string Key => "sample";

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddDbContext<SampleDbContext>((sp, o) => ModuleDbContextOptions.Configure(o, sp));
        services.AddScoped<ItemHandlers>();
        services.AddScoped<IImporter, ItemImporter>();
    }

    public void MapEndpoints(IEndpointRouteBuilder app) => SampleEndpoints.Map(app);

    public void RegisterEvents(EventRegistry registry) => registry.AddHandler(typeof(ItemCreated), typeof(ItemCreatedStatsHandler));

    public async Task SeedAsync(IServiceProvider services, TenantInfo tenant, CancellationToken ct)
    {
        var db = services.GetRequiredService<SampleDbContext>();
        if (await db.Items.AnyAsync(ct)) return;
        var uow = services.GetRequiredService<IUnitOfWork>();
        var audit = services.GetRequiredService<Epms.Kernel.Audit.IAuditWriter>();
        var outbox = services.GetRequiredService<IOutbox>();
        var now = services.GetRequiredService<Epms.Kernel.Time.IClock>().UtcNow;
        await uow.ExecuteAsync(c =>
        {
            foreach (var (code, name) in new[] { ("WELCOME-1", "Welcome to EPMS"), ("WELCOME-2", "Kernel services check") })
            {
                var item = Domain.Item.Create(code, $"{name} ({tenant.Slug})", null, null, "system:seed", now);
                db.Items.Add(item);
                audit.Record("sample.item.created", "sample.item", item.Id.ToString(), after: new { item.Code, item.Name });
                outbox.Publish(new ItemCreated(item.Id, item.Code));
            }
            return Task.CompletedTask;
        }, ct);
    }
}
