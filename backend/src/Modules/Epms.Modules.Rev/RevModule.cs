using Epms.Kernel.Api;
using Epms.Kernel.Data;
using Epms.Kernel.Events;
using Epms.Kernel.Modules;
using Epms.Kernel.Tenancy;
using Epms.Modules.Adm.Contracts;
using Epms.Modules.Iam.Contracts;
using Epms.Modules.Pub.Contracts;
using Epms.Modules.Rev.Application;
using Epms.Modules.Rev.Contracts;
using Epms.Modules.Rev.Endpoints;
using Epms.Modules.Rev.Infrastructure;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Epms.Modules.Rev;

/// <summary>Review and lifecycle (M13): review schedules, reminders and outcomes, ownership transfer, retention and legal holds.</summary>
public sealed class RevModule : IModule
{
    public string Key => "rev";

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        RegisterErrors();
        services.AddDbContext<RevDbContext>((sp, o) => ModuleDbContextOptions.Configure(o, sp));
        services.AddScoped<RevAccess>();
        services.AddScoped<RevNotifier>();
        services.AddScoped<TypeRules>();
        services.AddScoped<ScheduleService>();
        services.AddScoped<SweepService>();
        services.AddScoped<ReviewService>();
        services.AddScoped<IReviewQuery>(sp => sp.GetRequiredService<ReviewService>());
        services.AddScoped<OwnershipService>();
        services.AddScoped<RetentionService>();
        services.AddScoped<Epms.Kernel.Imports.IImporter, ScheduleImporter>();
        services.AddScoped<Epms.Kernel.Imports.IImporter, LegalHoldImporter>();
        services.AddScoped<IRetentionQuery>(sp => sp.GetRequiredService<RetentionService>());
        services.AddScoped<LifecycleEvents>();
        services.AddScoped<Epms.Kernel.Tasks.ITaskSource, ReviewTaskSource>();
        services.AddScoped<RevReminderSweepJob>();
        services.AddScoped<RevEscalationSweepJob>();
        services.AddScoped<RevOwnershipWatchdogJob>();
        services.AddScoped<RevRetentionJob>();
        services.AddScoped<PublishedHandler>();
        services.AddScoped<RetiredHandler>();
        services.AddScoped<RetireUndoneHandler>();
        services.AddScoped<TypeChangedHandler>();
        services.AddScoped<LeaverHandler>();
        services.AddScoped<MoverHandler>();
    }

    private static void RegisterErrors()
    {
        void E(string code, string en, string ar) => ErrorCatalog.Register(code, en, ar);
        E("review_cycle_not_found", "We couldn't find that review.", "تعذّر العثور على هذه المراجعة.");
        E("cycle_already_completed", "This review already has an outcome.", "سُجّلت نتيجة هذه المراجعة بالفعل.");
        E("cycle_not_open", "This review is closed.", "هذه المراجعة مغلقة.");
        E("review_outcome_pending", "An outcome is already in progress for this review.", "توجد نتيجة قيد التنفيذ لهذه المراجعة.");
        E("review_override_not_allowed", "Owners can't change the review frequency of this document type.", "لا يمكن للملاك تغيير دورية مراجعة هذا النوع من الوثائق.");
        E("review_not_scheduled", "This document has no review schedule yet. It gets one when it's published.", "لا يوجد جدول مراجعة لهذه الوثيقة بعد، ويُنشأ عند نشرها.");
        E("idempotency_key_required", "This request needs an Idempotency-Key header.", "يتطلب هذا الطلب ترويسة Idempotency-Key.");
        E("legal_hold_not_found", "We couldn't find that legal hold.", "تعذّر العثور على هذا الحجز القانوني.");
        E("legal_hold_released", "This legal hold was already released.", "رُفع هذا الحجز القانوني بالفعل.");
    }

    public void RegisterEvents(EventRegistry registry)
    {
        registry.AddHandler(typeof(VersionPublished), typeof(PublishedHandler));
        registry.AddHandler(typeof(DocumentRetired), typeof(RetiredHandler));
        registry.AddHandler(typeof(RetireUndone), typeof(RetireUndoneHandler));
        registry.AddHandler(typeof(DocumentTypeChanged), typeof(TypeChangedHandler));
        registry.AddHandler(typeof(UserDeactivated), typeof(LeaverHandler));
        registry.AddHandler(typeof(UserUpdated), typeof(MoverHandler));
    }

    public void MapEndpoints(IEndpointRouteBuilder app)
    {
        RevEndpoints.Map(app);
        var jobs = app.ServiceProvider.GetRequiredService<IJobScheduler>();
        jobs.RecurringPerTenant<RevReminderSweepJob>("rev.reminder-sweep", "20 * * * *");
        jobs.RecurringPerTenant<RevEscalationSweepJob>("rev.escalation-sweep", "25 * * * *");
        jobs.RecurringPerTenant<RevOwnershipWatchdogJob>("rev.ownership-watchdog", "40 6 * * *");
        jobs.RecurringPerTenant<RevRetentionJob>("rev.retention", "5 * * * *");
    }

    public Task SeedAsync(IServiceProvider services, TenantInfo tenant, CancellationToken ct) => RevSeeder.SeedAsync(services, tenant, ct);
}
