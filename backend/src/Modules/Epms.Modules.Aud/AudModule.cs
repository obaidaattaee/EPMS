using Epms.Kernel.Api;
using Epms.Kernel.Data;
using Epms.Kernel.Events;
using Epms.Kernel.Imports;
using Epms.Kernel.Modules;
using Epms.Kernel.Security;
using Epms.Kernel.Tenancy;
using Epms.Modules.Aud.Application;
using Epms.Modules.Aud.Contracts;
using Epms.Modules.Aud.Endpoints;
using Epms.Modules.Aud.Infrastructure;
using Epms.Modules.Notifications.Contracts;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Epms.Modules.Aud;

/// <summary>
/// Audit trail and evidence (M18): the audit explorer and exports over kernel.audit_event, continuous chain verification and daily WORM anchors,
/// time-boxed elevated access (IAM-06), signed evidence packs (AUD-05, ATT-10, CMP-09) and personal evidence (PRT-07).
/// </summary>
public sealed class AudModule : IModule
{
    public string Key => "aud";

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        RegisterErrors();
        services.AddDbContext<AudDbContext>((sp, o) => ModuleDbContextOptions.Configure(o, sp));
        services.AddScoped<AudAccess>();
        services.AddScoped<AudRunAs>();
        services.AddScoped<AudSettingsReader>();
        services.AddScoped<TenantTime>();
        services.AddScoped<AuditSql>();
        services.AddScoped<AuditQueries>();
        services.AddScoped<IAuditQuery>(sp => sp.GetRequiredService<AuditQueries>());
        services.AddScoped<IAuditExportCursor, AuditExportCursor>();
        services.AddScoped<AuditExports>();
        services.AddScoped<AuditExportJob>();
        services.AddScoped<ChainService>();
        services.AddScoped<VerifyIncrementalJob>();
        services.AddScoped<VerifyFullJob>();
        services.AddScoped<AnchorService>();
        services.AddScoped<AnchorJob>();
        services.AddScoped<PartitionMaintenanceJob>();
        services.TryAddSingleton<IWormStore, S3WormStore>();
        services.AddScoped<IEvidenceSigner, SoftwareEvidenceSigner>();
        services.AddScoped<ActiveGrantReader>();
        services.AddScoped<IElevatedAccessService>(sp => sp.GetRequiredService<ActiveGrantReader>());
        services.AddScoped<ElevatedService>();
        services.AddScoped<ExpireElevatedJob>();
        services.AddScoped<EvidenceScopeResolver>();
        services.AddScoped<EvidenceService>();
        services.AddScoped<IEvidencePackService>(sp => sp.GetRequiredService<EvidenceService>());
        services.AddScoped<PackBuilder>();
        services.AddScoped<PackPdf>();
        services.AddScoped<PackBuildJob>();
        services.AddScoped<PersonalEvidence>();
        services.AddScoped<ExpireExportsJob>();
        services.AddScoped<IEvidenceSectionProvider, VersionsSection>();
        services.AddScoped<IEvidenceSectionProvider, ApprovalsSection>();
        services.AddScoped<IEvidenceSectionProvider, AttestationsSection>();
        services.AddScoped<IEvidenceSectionProvider, ExceptionsSection>();
        services.AddScoped<IEvidenceSectionProvider, MappingsSection>();
        services.AddScoped<IEvidenceSectionProvider, AuditExtractSection>();
        services.AddScoped<INotificationObjectSource>(_ => new AudLinkSource("evidence_pack", "/evidence?pack={0}", "Evidence pack", "حزمة أدلة"));
        services.AddScoped<INotificationObjectSource>(_ => new AudLinkSource("elevated_access", "/elevated-access?grant={0}", "Elevated access", "الوصول المرتفع"));
        services.AddScoped<INotificationObjectSource>(_ => new AudLinkSource("audit_chain", "/audit", "Audit chain", "سلسلة التدقيق"));
        services.AddScoped<IImporter, ElevatedAccessImporter>();
        services.AddScoped<IImporter, LegacyAuditImporter>();
    }

    private static void RegisterErrors()
    {
        void E(string code, string en, string ar) => ErrorCatalog.Register(code, en, ar);
        E("too_many_rows_for_pdf", "More than 5,000 events match. Export them as CSV instead.", "تطابق أكثر من 5,000 حدث. صدّرها بصيغة CSV بدلًا من ذلك.");
        E("export_not_found", "We couldn't find that export.", "تعذّر العثور على هذا التصدير.");
        E("anchor_not_found", "There's no anchor for that date.", "لا توجد مرساة لهذا التاريخ.");
        E("anchor_store_unavailable", "The anchor store is unavailable. Try again later.", "مخزن المراسي غير متاح. حاول لاحقًا.");
        E("view_name_taken", "You already have a view with this name.", "لديك عرض بهذا الاسم.");
        E("duration_too_long", "That's longer than the maximum allowed duration.", "المدة أطول من الحد الأقصى المسموح.");
        E("sod_violation", "You can't decide a request you made or that grants you access.", "لا يمكنك البت في طلب قدّمته أو يمنحك الوصول.");
        E("grant_not_found", "We couldn't find that access request.", "تعذّر العثور على طلب الوصول هذا.");
        E("grant_not_pending", "This request has already been decided.", "تم البت في هذا الطلب.");
        E("grant_not_active", "This access isn't active.", "هذا الوصول غير نشط.");
        E("pack_not_found", "We couldn't find that evidence pack.", "تعذّر العثور على حزمة الأدلة هذه.");
        E("pack_not_failed", "Only a failed pack can be retried.", "لا يمكن إعادة المحاولة إلا لحزمة فشلت.");
        E("audit_extract_not_permitted", "You need access to the audit log to include an audit log extract.", "تحتاج صلاحية سجل التدقيق لتضمين مستخرج منه.");
    }

    public void RegisterEvents(EventRegistry registry) { }

    public void MapEndpoints(IEndpointRouteBuilder app)
    {
        AudEndpoints.Map(app);
        var jobs = app.ServiceProvider.GetRequiredService<IJobScheduler>();
        jobs.RecurringPerTenant<VerifyIncrementalJob>("aud.verify-incremental", "*/10 * * * *");
        jobs.RecurringPerTenant<VerifyFullJob>("aud.verify-full", "30 2 * * 0");
        jobs.RecurringPerTenant<AnchorJob>("aud.anchor", "15 0 * * *");
        jobs.RecurringPerTenant<ExpireExportsJob>("aud.expire-exports", "40 1 * * *");
        jobs.RecurringPerTenant<ExpireElevatedJob>("aud.expire-elevated", "*/5 * * * *");
        jobs.RecurringPerTenant<PartitionMaintenanceJob>("aud.partition-maintenance", "0 3 1 * *");
    }

    public Task SeedAsync(IServiceProvider services, TenantInfo tenant, CancellationToken ct) => AudSeeder.SeedAsync(services, tenant, ct);
}

/// <summary>Notification objects of M18: a fixed title and the screen (pack names travel as placeholders; never document content).</summary>
internal sealed class AudLinkSource(string type, string path, string titleEn, string titleAr) : INotificationObjectSource
{
    public string ObjectType => type;
    public Task<NotificationObjectInfo?> GetAsync(string id, CancellationToken ct) =>
        Task.FromResult<NotificationObjectInfo?>(new NotificationObjectInfo(titleEn, titleAr, new Dictionary<string, string>()));
    public Task<bool> CanSeeTitleAsync(Guid userId, string id, CancellationToken ct) => Task.FromResult(true);
    public string Path(string id, string? action) => string.Format(System.Globalization.CultureInfo.InvariantCulture, path, Uri.EscapeDataString(id));
}
