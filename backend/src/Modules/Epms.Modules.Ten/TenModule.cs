using Epms.Kernel.Api;
using Epms.Kernel.Events;
using Epms.Kernel.Modules;
using Epms.Kernel.Security;
using Epms.Kernel.Tenancy;
using Epms.Modules.Notifications.Contracts;
using Epms.Modules.Ten.Application;
using Epms.Modules.Ten.Contracts;
using Epms.Modules.Ten.Endpoints;
using Epms.Modules.Ten.Infrastructure;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Epms.Modules.Ten;

/// <summary>
/// Tenancy, plans and the operator console (M19): tenant lifecycle (create, suspend, terminate with export, purge and certificate), plans and
/// feature flags, quotas, usage metering, TEN-09 operator access grants, platform health, onboarding, custom domains and the tenant switcher.
/// </summary>
public sealed class TenModule : IModule
{
    public string Key => "ten";

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        RegisterErrors();
        services.Configure<TenOptions>(configuration.GetSection(TenOptions.Section));
        services.Configure<OperatorOidcOptions>(configuration.GetSection(OperatorOidcOptions.Section));
        services.AddSingleton<PlatformDb>();
        services.AddSingleton<PlatformAudit>();
        services.AddSingleton<OperatorDirectory>();
        services.AddSingleton<OperatorSessions>();
        services.AddSingleton<OperatorOidcClient>();
        services.AddHttpClient("ten-prometheus", c => c.Timeout = TimeSpan.FromSeconds(5));
        services.AddScoped<OperatorContext>();
        services.AddScoped<TenantScopes>();
        services.AddScoped<OperatorAudit>();
        services.AddScoped<TenantUrls>();
        services.AddScoped<FlagWriter>();
        services.AddScoped<UsageReader>();
        services.AddScoped<PlanReader>();
        services.AddScoped<QuotaService>();
        services.AddScoped<IPlanEntitlements, PlanEntitlements>();
        services.AddScoped<TenantQueries>();
        services.AddScoped<TenantCommands>();
        services.AddScoped<PlanService>();
        services.AddScoped<HealthService>();
        services.AddScoped<TerminationService>();
        services.AddScoped<OperatorAccessService>();
        services.AddScoped<TenantAccessService>();
        services.AddScoped<IOperatorAccessGrant, OperatorAccessGrant>();
        services.AddScoped<IOperatorPrincipalResolver, OperatorPrincipalResolver>();
        services.AddScoped<IIdentitySource, OperatorGrantIdentitySource>();
        services.AddScoped<IRequestGuard, OperatorReadOnlyGuard>();
        services.AddScoped<OperatorSessionStarter>();
        services.AddScoped<SubscriptionService>();
        services.AddScoped<OnboardingService>();
        services.AddScoped<DomainService>();
        services.TryAddSingleton<IDnsResolver, UdpDnsResolver>();
        services.TryAddSingleton<ICertificateIssuer, DevCertificateIssuer>();
        services.AddScoped<TenantSwitchService>();
        services.AddScoped<ITenantDirectory, TenantDirectory>();
        services.AddScoped<ProvisionTenantJob>();
        services.AddScoped<UsageSnapshotJob>();
        services.AddScoped<AccessExpiryJob>();
        services.AddScoped<TenantExportJob>();
        services.AddScoped<TenantPurgeJob>();
        services.AddScoped<INotificationObjectSource, OperatorAccessObjectSource>();
        services.AddScoped<INotificationObjectSource, SubscriptionObjectSource>();
    }

    private static void RegisterErrors()
    {
        void E(string code, string en, string ar) => ErrorCatalog.Register(code, en, ar);
        E("operator_unauthenticated", "Sign in to the operator console.", "سجّل الدخول إلى وحدة تحكم المشغّل.");
        E("mfa_required", "The operator console needs a second sign-in factor.", "تتطلب وحدة تحكم المشغّل عامل تحقق ثانيًا.");
        E("operator_access_required", "This needs the tenant administrator's approval for operator access.", "يتطلب هذا موافقة مسؤول المنشأة على وصول المشغّل.");
        E("operator_read_only", "Operator access is read-only.", "وصول المشغّل للقراءة فقط.");
        E("quota_exceeded", "Quota reached — contact your administrator.", "تم بلوغ الحصة — تواصل مع المسؤول.");
        E("tenant_suspended", "This organization's access is suspended — contact your administrator.", "تم إيقاف وصول هذه المنظمة — تواصل مع المسؤول.");
        E("confirm_name_mismatch", "The name doesn't match the tenant name exactly.", "الاسم لا يطابق اسم المنشأة تمامًا.");
        E("subdomain_taken", "That subdomain is taken.", "هذا النطاق الفرعي مستخدم.");
        E("subdomain_reserved", "That subdomain is reserved.", "هذا النطاق الفرعي محجوز.");
        E("subdomain_invalid", "Use 3–30 lowercase letters, digits or hyphens.", "استخدم من 3 إلى 30 حرفًا لاتينيًا صغيرًا أو أرقامًا أو شرطات.");
        E("region_not_configured", "That data region isn't available in this deployment.", "منطقة البيانات هذه غير متاحة في هذا النشر.");
        E("region_unchanged", "The tenant is already in that region.", "المنشأة في هذه المنطقة بالفعل.");
        E("second_operator_required", "A different operator must approve a region migration.", "يجب أن يعتمد ترحيل المنطقة مشغّل آخر.");
        E("plan_not_found", "That plan doesn't exist or was replaced by a newer version.", "هذه الباقة غير موجودة أو استُبدلت بإصدار أحدث.");
        E("plan_code_taken", "A plan with this code already exists.", "توجد باقة بهذا الرمز.");
        E("plan_superseded", "Edit the current version of this plan.", "عدّل الإصدار الحالي من هذه الباقة.");
        E("reason_required", "Give a reason.", "اذكر السبب.");
        E("invalid_tenant_status", "That action isn't possible in the tenant's current status.", "لا يمكن تنفيذ هذا الإجراء في حالة المنشأة الحالية.");
        E("invalid_request_status", "This request has already been decided.", "تم البت في هذا الطلب مسبقًا.");
        E("legal_hold", "Blocked by legal hold.", "محجوب بسبب حجز قانوني.");
        E("retention_window_open", "The retention window hasn't ended yet.", "لم تنتهِ فترة الاحتفاظ بعد.");
        E("subscription_not_found", "No subscription is set up for this organization.", "لا يوجد اشتراك لهذه المنظمة.");
        E("domain_invalid", "Enter a valid domain name, like policies.example.com.", "أدخل اسم نطاق صحيحًا، مثل policies.example.com.");
        E("domain_reserved", "Use a domain your organization owns.", "استخدم نطاقًا تملكه منظمتك.");
        E("domain_taken", "Another organization already uses this domain.", "تستخدم منظمة أخرى هذا النطاق.");
        E("domain_not_set", "Add a custom domain first.", "أضف نطاقًا مخصصًا أولًا.");
        E("tenant_not_member", "You aren't a member of that organization.", "لست عضوًا في هذه المنظمة.");
    }

    public void MapEndpoints(IEndpointRouteBuilder app)
    {
        TenEndpoints.Map(app);
        var jobs = app.ServiceProvider.GetRequiredService<IJobScheduler>();
        jobs.RecurringPerTenant<UsageSnapshotJob>("ten.usage-snapshot", "15 1 * * *");
        jobs.RecurringPerTenant<AccessExpiryJob>("ten.access-expiry", "*/5 * * * *");
    }

    public Task SeedAsync(IServiceProvider services, TenantInfo tenant, CancellationToken ct) => TenSeeder.SeedAsync(services, tenant, ct);
}
