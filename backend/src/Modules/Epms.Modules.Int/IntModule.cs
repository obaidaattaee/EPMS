using Epms.Kernel.Api;
using Epms.Kernel.Events;
using Epms.Kernel.Modules;
using Epms.Kernel.Security;
using Epms.Kernel.Tenancy;
using Epms.Modules.Int.Application;
using Epms.Modules.Int.Contracts;
using Epms.Modules.Int.Endpoints;
using Epms.Modules.Int.Infrastructure;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Epms.Modules.Int;

/// <summary>
/// One functional area of the integration hub (HR sync, directory connectors, adapters). Each registers its own services, events,
/// endpoints, jobs and seed so the areas stay in separate files.
/// </summary>
internal interface IIntArea
{
    void AddServices(IServiceCollection services, IConfiguration configuration);
    void RegisterEvents(EventRegistry registry) { }
    void MapEndpoints(IEndpointRouteBuilder app, RouteGroupBuilder management) { }
    void ScheduleJobs(IJobScheduler jobs) { }
    Task SeedAsync(IServiceProvider services, TenantInfo tenant, CancellationToken ct) => Task.CompletedTask;
}

/// <summary>
/// Integrations and public API (M20): connectors, outbound proxy and SSRF guard, OAuth API clients and scope enforcement, signed webhooks with
/// retries and replay, the SCIM 2.0 server, HR sync, directory connectors, chat (Teams/Slack), ITSM, LMS/LTI, SIEM and BI feeds.
/// </summary>
public sealed class IntModule : IModule
{
    public string Key => "int";

    internal static readonly IIntArea[] Areas = [new HrArea(), new DirectoryArea(), new AdapterArea()];

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        RegisterErrors();
        IntNotifications.Register();
        services.AddScoped<Epms.Modules.Notifications.Contracts.INotificationObjectSource, ProfileObjectSource>();
        services.Configure<IntOptions>(configuration.GetSection("Integrations"));
        services.AddDbContext<IntDbContext>((sp, o) => Epms.Kernel.Data.ModuleDbContextOptions.Configure(o, sp));
        services.AddScoped<IntAccess>();
        services.AddScoped<SecretBox>();
        services.TryAddSingleton<IDnsResolver, SystemDnsResolver>();
        services.TryAddSingleton<IOutboundHandlerFactory, SocketsOutboundHandlerFactory>();
        services.AddScoped<IOutboundHttp, OutboundHttp>();
        services.AddScoped<ConnectorService>();
        services.AddScoped<IConnectorSettingsReader>(sp => sp.GetRequiredService<ConnectorService>());
        services.AddScoped<ProxyService>();

        // Public API: scopes, tokens, the token identity, the API-client principal and the scope guard (API-02..05).
        services.AddSingleton<IApiScopeRegistry, ApiScopeRegistry>();
        services.AddScoped<ApiTokenStore>();
        services.AddScoped<ApiUsage>();
        services.AddScoped<ApiClientService>();
        services.AddScoped<TokenService>();
        services.AddScoped<AuthorizeService>();
        services.AddScoped<IIdentitySource, ApiTokenIdentitySource>();
        services.AddScoped<IRequestGuard, ApiScopeGuard>();
        DecoratePrincipalResolver(services);
        PublicApiDocs.Configure(services);

        // Webhooks (API-06)
        services.AddScoped<WebhookQueue>();
        services.AddScoped<WebhookFanout>();
        services.AddScoped<WebhookService>();
        services.AddScoped<WebhookEventHandlers>();

        // SCIM (IAM-03, INT-01)
        services.AddScoped<ScimTokenService>();
        services.AddScoped<ScimAuthenticator>();
        services.AddScoped<ScimService>();

        // SDC-24
        services.AddScoped<Epms.Kernel.Imports.IImporter, WebhookImporter>();
        services.AddScoped<Epms.Kernel.Imports.IImporter, LmsLinkImporter>();

        foreach (var a in Areas) a.AddServices(services, configuration);
    }

    /// <summary>API-client subjects resolve in M20; every other subject still goes to M01's resolver (registered before this module).</summary>
    private static void DecoratePrincipalResolver(IServiceCollection services)
    {
        var inner = services.LastOrDefault(d => d.ServiceType == typeof(IPrincipalResolver))
                    ?? throw new InvalidOperationException("IPrincipalResolver must be registered before the integration module.");
        services.Remove(inner);
        services.AddScoped<IPrincipalResolver>(sp =>
        {
            var resolved = inner.ImplementationFactory is { } f ? (IPrincipalResolver)f(sp)
                : inner.ImplementationInstance as IPrincipalResolver
                  ?? (IPrincipalResolver)ActivatorUtilities.CreateInstance(sp, inner.ImplementationType!);
            return new ApiClientPrincipalResolver(resolved, sp.GetRequiredService<IntDbContext>());
        });
    }

    private static void RegisterErrors()
    {
        void E(string code, string en, string ar) => ErrorCatalog.Register(code, en, ar);
        E("invalid_token", "The access token is invalid or has expired.", "رمز الوصول غير صالح أو منتهي الصلاحية.");
        E("insufficient_scope", "This token's scopes don't allow this call.", "نطاقات هذا الرمز لا تسمح بهذا الطلب.");
        E("endpoint_not_public", "This endpoint isn't part of the public API.", "نقطة النهاية هذه ليست جزءًا من الواجهة العامة.");
        E("api_not_in_plan", "The public API isn't included in your plan.", "الواجهة البرمجية العامة غير مشمولة في باقتك.");
        E("not_in_plan", "This integration isn't included in your plan.", "هذا التكامل غير مشمول في باقتك.");
        E("unavailable_in_deployment", "This integration is unavailable in this deployment.", "هذا التكامل غير متاح في هذا النشر.");
        E("api_client_not_found", "We couldn't find that API client.", "تعذّر العثور على عميل الواجهة هذا.");
        E("api_client_exists", "An active API client already has this name.", "يوجد عميل واجهة نشط بهذا الاسم.");
        E("api_client_revoked", "This API client has been revoked.", "تم إلغاء عميل الواجهة هذا.");
        E("invalid_client", "Unknown or revoked API client.", "عميل واجهة غير معروف أو ملغى.");
        E("invalid_redirect_uri", "The redirect address isn't registered for this client.", "عنوان إعادة التوجيه غير مسجّل لهذا العميل.");
        E("webhook_not_found", "We couldn't find that webhook.", "تعذّر العثور على خطاف الويب هذا.");
        E("webhook_inactive", "This webhook is paused.", "خطاف الويب هذا متوقف مؤقتًا.");
        E("delivery_not_found", "We couldn't find that delivery.", "تعذّر العثور على هذا الإرسال.");
        E("scim_token_not_found", "We couldn't find that SCIM token.", "تعذّر العثور على رمز SCIM هذا.");
        E("connector_not_connected", "This app isn't connected.", "هذا التطبيق غير متصل.");
        E("connector_kind_unknown", "Unknown integration.", "تكامل غير معروف.");
        E("consent_invalid", "This approval page has expired or was already used. Start again from the app.", "انتهت صلاحية صفحة الموافقة هذه أو استُخدمت. ابدأ من جديد من التطبيق.");
        E("proxy_not_allowed", "A custom outbound proxy can only be set in an on-premises deployment.", "لا يمكن ضبط وكيل خروج مخصص إلا في النشر المحلي.");
        E("run_as_not_grantable", "The feed's account sees reports you can't see yourself. Pick yourself or an account with no wider reporting scope.", "يرى حساب التغذية تقارير لا تراها أنت. اختر نفسك أو حسابًا لا يتجاوز نطاق تقاريرك.");
        E("scope_not_grantable", "You can't give a client access you don't have yourself.", "لا يمكنك منح عميل صلاحيات لا تملكها.");
        E("dataset_not_found", "We couldn't find that dataset.", "تعذّر العثور على مجموعة البيانات هذه.");
    }

    public void RegisterEvents(EventRegistry registry)
    {
        foreach (var e in WebhookEventHandlers.Events) registry.AddHandler(e, typeof(WebhookEventHandlers));
        foreach (var a in Areas) a.RegisterEvents(registry);
    }

    public void MapEndpoints(IEndpointRouteBuilder app)
    {
        IntEndpoints.Map(app);
        var jobs = app.ServiceProvider.GetRequiredService<IJobScheduler>();
        jobs.RecurringPerTenant<WebhookSweepJob>("int.webhook-sweep", "*/5 * * * *");
        foreach (var a in Areas) a.ScheduleJobs(jobs);
    }

    public async Task SeedAsync(IServiceProvider services, TenantInfo tenant, CancellationToken ct)
    {
        await IntSeeder.SeedAsync(services, tenant, ct);
        foreach (var a in Areas) await a.SeedAsync(services, tenant, ct);
    }
}
