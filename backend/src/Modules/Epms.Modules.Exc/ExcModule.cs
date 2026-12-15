using Epms.Kernel.Api;
using Epms.Kernel.Data;
using Epms.Kernel.Events;
using Epms.Kernel.Imports;
using Epms.Kernel.Modules;
using Epms.Kernel.Tenancy;
using Epms.Modules.Exc.Application;
using Epms.Modules.Exc.Contracts;
using Epms.Modules.Exc.Endpoints;
using Epms.Modules.Exc.Infrastructure;
using Epms.Modules.Pub.Contracts;
using Epms.Modules.Workflow.Contracts;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Epms.Modules.Exc;

/// <summary>Exceptions and waivers (M14): requests, risk-routed approval through M08, expiry reminders, renewal, revoke, register and rules.</summary>
public sealed class ExcModule : IModule
{
    public string Key => "exc";

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        RegisterErrors();
        services.AddDbContext<ExcDbContext>((sp, o) => ModuleDbContextOptions.Configure(o, sp));
        services.AddScoped<ExcAccess>();
        services.AddScoped<ExcNotifier>();
        services.AddScoped<SettingsReader>();
        services.AddScoped<ExceptionEffects>();
        services.AddScoped<ExceptionCommands>();
        services.AddScoped<IExceptionService>(sp => sp.GetRequiredService<ExceptionCommands>());
        services.AddScoped<ExceptionQueries>();
        services.AddScoped<ExceptionAttachments>();
        services.AddScoped<IExceptionQuery>(sp => sp.GetRequiredService<ExceptionQueries>());
        services.AddScoped<SettingsService>();
        services.AddScoped<ClauseOptions>();
        services.AddScoped<ExpirySweep>();
        services.AddScoped<ExcExpirySweepJob>();
        services.AddScoped<IApprovalSubject, ExceptionSubject>();
        // Titles and per-recipient visibility of exception notifications (NTF-04, FS-M07-2).
        services.AddScoped<Epms.Modules.Notifications.Contracts.INotificationObjectSource, ExceptionObjectSource>();
        services.AddScoped<IApprovalInboxSource, ExceptionInboxSource>();
        services.AddScoped<Epms.Kernel.Tasks.ITaskSource, ExceptionTaskSource>();
        services.AddScoped<IImporter, ExceptionImporter>();
        services.AddScoped<RetiredHandler>();
    }

    private static void RegisterErrors()
    {
        void E(string code, string en, string ar) => ErrorCatalog.Register(code, en, ar);
        E("exception_not_found", "We couldn't find that exception.", "تعذّر العثور على هذا الاستثناء.");
        E("exception_duration_exceeds_max", "Exceptions can't run longer than the maximum duration your organisation allows.", "لا يمكن أن تتجاوز مدة الاستثناء الحد الأقصى الذي تسمح به منشأتك.");
        E("document_not_published", "Exceptions can only be requested on published documents.", "لا يمكن طلب استثناء إلا على وثيقة منشورة.");
        E("renewal_not_allowed", "A renewal can be requested in the last days before expiry, or after the exception has expired.", "يمكن طلب التجديد في الأيام الأخيرة قبل الانتهاء أو بعد انتهاء الاستثناء.");
        E("renewal_already_pending", "A renewal of this exception is already waiting for a decision.", "يوجد طلب تجديد لهذا الاستثناء بانتظار القرار.");
        E("renewal_disabled", "Your organisation doesn't allow renewing exceptions.", "لا تسمح منشأتك بتجديد الاستثناءات.");
    }

    public void RegisterEvents(EventRegistry registry) => registry.AddHandler(typeof(DocumentRetired), typeof(RetiredHandler));

    public void MapEndpoints(IEndpointRouteBuilder app)
    {
        ExcEndpoints.Map(app);
        var jobs = app.ServiceProvider.GetRequiredService<IJobScheduler>();
        jobs.RecurringPerTenant<ExcExpirySweepJob>("exc.expiry-sweep", "0 8 * * *");
    }

    public Task SeedAsync(IServiceProvider services, TenantInfo tenant, CancellationToken ct) => ExcSeeder.SeedAsync(services, tenant, ct);
}
