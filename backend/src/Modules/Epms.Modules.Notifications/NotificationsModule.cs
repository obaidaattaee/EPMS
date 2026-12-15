using Epms.Kernel.Api;
using Epms.Kernel.Data;
using Epms.Kernel.Events;
using Epms.Kernel.Modules;
using Epms.Kernel.Notifications;
using Epms.Kernel.Tenancy;
using Epms.Modules.Notifications.Application;
using Epms.Modules.Notifications.Contracts;
using Epms.Modules.Notifications.Endpoints;
using Epms.Modules.Notifications.Infrastructure;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Epms.Modules.Notifications;

/// <summary>Notifications (M07): event catalogue, channel router (e-mail, in-app; Teams/Slack/push plug in), templates, preferences, digests and delivery tracking.</summary>
public sealed class NotificationsModule : IModule
{
    public string Key => "ntf";

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        RegisterErrors();
        services.Configure<NtfOptions>(configuration.GetSection("Notifications"));
        services.AddHttpClient("ntf.postmark", c => c.Timeout = TimeSpan.FromSeconds(15));
        services.AddDbContext<NtfDbContext>((sp, o) => ModuleDbContextOptions.Configure(o, sp));

        // Replaces M00's log notifier (registered last, so it wins).
        services.AddScoped<INotifier, NtfNotifier>();
        services.AddScoped<DeepLinkBuilder>();
        services.AddScoped<IDeepLinkBuilder>(sp => sp.GetRequiredService<DeepLinkBuilder>());
        services.AddScoped<INotificationObjectSource, DocumentObjectSource>();

        services.AddScoped<IEmailTransport, SmtpTransport>();
        services.AddScoped<IEmailTransport, PostmarkTransport>();
        services.AddScoped<INotificationChannel, EmailChannel>();
        services.AddScoped<INotificationChannel, InAppChannel>();
        services.AddScoped<INotificationChannel, SmsChannel>();
        services.AddScoped<ChannelRegistry>();
        services.AddScoped<IDomainVerifier, ConfiguredDomainVerifier>();

        services.AddScoped<RenderContext>();
        services.AddScoped<NotificationFanOut>();
        services.AddScoped<SendDeliveriesJob>();
        services.AddScoped<FanOutChunkJob>();
        services.AddScoped<DigestJob>();
        services.AddScoped<DeliveryRetentionJob>();
        services.AddScoped<InboxService>();
        services.AddScoped<PreferenceService>();
        services.AddScoped<TemplateService>();
        services.AddScoped<Epms.Kernel.Imports.IImporter, TemplateImporter>();
        services.AddScoped<Epms.Kernel.Imports.IImporter, PreferenceImporter>();
        services.AddScoped<DeliveryLogService>();
        services.AddScoped<SenderDomainService>();
        services.AddScoped<WebhookService>();
    }

    private static void RegisterErrors()
    {
        ErrorCatalog.Register("notification_not_found", "We couldn't find that notification.", "تعذّر العثور على هذا الإشعار.");
        ErrorCatalog.Register("mandatory_category", "Attestation and approval notices can't be turned off.", "لا يمكن إيقاف إشعارات الإقرارات والاعتمادات.");
        ErrorCatalog.Register("channel_disabled", "That channel isn't enabled for your organisation.", "هذه القناة غير مفعّلة لمؤسستك.");
        ErrorCatalog.Register("event_not_found", "We couldn't find that notification event.", "تعذّر العثور على حدث الإشعار هذا.");
        ErrorCatalog.Register("template_not_found", "That channel has no editable template.", "لا يوجد قالب قابل للتعديل لهذه القناة.");
        ErrorCatalog.Register("unknown_placeholder", "The template uses a placeholder this event doesn't have.", "يستخدم القالب عنصرًا نائبًا غير متاح لهذا الحدث.");
        ErrorCatalog.Register("both_languages_required", "Both languages are required.", "اللغتان مطلوبتان.");
        ErrorCatalog.Register("send_failed", "The e-mail couldn't be sent. Try again later.", "تعذّر إرسال البريد. حاول لاحقًا.");
        ErrorCatalog.Register("sender_domain_not_found", "Add a sender domain first.", "أضف نطاق الإرسال أولًا.");
        ErrorCatalog.Register("invalid_signature", "The webhook signature is invalid.", "توقيع الإشعار الوارد غير صالح.");
    }

    public void RegisterEvents(EventRegistry registry) => registry.AddHandler(typeof(NotificationRaised), typeof(NotificationFanOut));

    public void MapEndpoints(IEndpointRouteBuilder app)
    {
        NtfEndpoints.Map(app);
        var jobs = app.ServiceProvider.GetRequiredService<IJobScheduler>();
        jobs.RecurringPerTenant<DigestJob>("ntf.digest", "0 * * * *");
        jobs.RecurringPerTenant<DeliveryRetentionJob>("ntf.delivery-retention", "35 3 * * *");
    }

    public Task SeedAsync(IServiceProvider services, TenantInfo tenant, CancellationToken ct) => NtfSeeder.SeedAsync(services, tenant, ct);
}
