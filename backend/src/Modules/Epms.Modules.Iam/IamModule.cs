using Epms.Kernel.Events;
using Epms.Kernel.Imports;
using Epms.Kernel.Modules;
using Epms.Kernel.Security;
using Epms.Kernel.Tenancy;
using Epms.Modules.Iam.Application;
using Epms.Modules.Iam.Contracts;
using Epms.Modules.Iam.Endpoints;
using Epms.Modules.Iam.Infrastructure;
using Epms.Kernel.Data;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Epms.Modules.Iam;

/// <summary>Identity and access (M01): users, roles, effective permissions, SoD, security policy, sessions, IdPs.</summary>
public sealed class IamModule : IModule
{
    public string Key => "iam";

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        IamErrors.Register();
        services.AddDbContext<IamDbContext>((sp, o) => ModuleDbContextOptions.Configure(o, sp));
        services.AddSingleton(TemplateData.Load());
        services.AddSingleton<IPermissionCatalogue, PermissionCatalogue>();
        services.AddScoped<IamCache>();
        services.Replace(ServiceDescriptor.Scoped<IPrincipalResolver, IamPrincipalResolver>());
        services.AddScoped<IUserDirectory, UserDirectory>();
        services.AddScoped<IUserOrgCache, UserOrgCache>();
        services.AddScoped<IUserProvisioning, UserProvisioning>();
        services.AddScoped<IIdentityProviderStatus, IdentityProviderStatus>();
        services.AddScoped<ISeparationOfDuties, SeparationOfDuties>();
        services.AddScoped<IScopeEvaluator, ScopeEvaluator>();
        // Real Keycloak sync when the admin service account is configured; the no-op otherwise (tests, dev headers only).
        var keycloakAdmin = configuration.GetSection(KeycloakAdminOptions.Section);
        services.Configure<KeycloakAdminOptions>(keycloakAdmin);
        services.AddHttpClient(KeycloakIdentityAdmin.HttpClientName, c => c.Timeout = TimeSpan.FromSeconds(15));
        if (keycloakAdmin.Get<KeycloakAdminOptions>()?.Enabled == true)
        {
            services.TryAddScoped<IIdentityAdmin, KeycloakIdentityAdmin>();
            services.TryAddScoped<IIdentityEvents, KeycloakIdentityAdmin>();
        }
        else
        {
            services.TryAddScoped<IIdentityAdmin, NoopIdentityAdmin>();
            services.TryAddScoped<IIdentityEvents, NoIdentityEvents>();
        }
        services.AddScoped<LockoutSyncJob>();
        services.AddScoped<SessionService>();
        services.AddScoped<UserHandlers>();
        services.AddScoped<RoleHandlers>();
        services.AddScoped<PolicyHandlers>();
        services.AddScoped<MeHandlers>();
        services.AddScoped<IImporter, UserImporter>();
        services.AddScoped<InvitationJob>();
        services.Configure<OidcOptions>(configuration.GetSection(OidcOptions.Section));
        services.AddHttpClient("oidc", c => c.Timeout = TimeSpan.FromSeconds(10));
        services.TryAddSingleton<OidcClient>();
        services.AddScoped<BffService>();
        services.AddScoped<IIdentitySource, BffIdentitySource>();
        services.AddScoped<IRequestGuard, IamRequestGuard>();
    }

    public void MapEndpoints(IEndpointRouteBuilder app)
    {
        IamEndpoints.Map(app);
        BffEndpoints.Map(app);
        app.ServiceProvider.GetRequiredService<IJobScheduler>().RecurringPerTenant<LockoutSyncJob>("iam.lockout-sync", "*/5 * * * *");
    }

    public Task SeedAsync(IServiceProvider services, TenantInfo tenant, CancellationToken ct) => IamSeeder.SeedAsync(services, tenant, ct);
}
