using System.Reflection;
using Epms.Kernel.Events;
using Epms.Kernel.Tenancy;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Epms.Kernel.Modules;

/// <summary>
/// A business module. It owns one Postgres schema, registers its services, endpoints, event handlers and
/// importers, and ships its SQL migrations as embedded resources named "*.sql" under Migrations/.
/// </summary>
public interface IModule
{
    /// <summary>Short module key, e.g. "sample", "lib". Used in routes (/api/v1/{key}), schemas and telemetry.</summary>
    string Key { get; }
    void AddServices(IServiceCollection services, IConfiguration configuration);
    void MapEndpoints(IEndpointRouteBuilder app);
    void RegisterEvents(EventRegistry registry) { }
    /// <summary>Idempotent seed for one tenant, run inside that tenant's scope.</summary>
    Task SeedAsync(IServiceProvider services, TenantInfo tenant, CancellationToken ct) => Task.CompletedTask;
    Assembly MigrationsAssembly => GetType().Assembly;
}

public static class EventHandlerRegistration
{
    /// <summary>Registers a handler in DI and in the event registry.</summary>
    public static void AddEventHandler<TEvent, THandler>(this IServiceCollection services, EventRegistry registry)
        where TEvent : IntegrationEvent where THandler : class, IIntegrationEventHandler<TEvent>
    {
        services.AddScoped<THandler>();
        registry.AddHandler(typeof(TEvent), typeof(THandler));
    }
}
