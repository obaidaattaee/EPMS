using Epms.Kernel.Api;
using Epms.Kernel.Data;
using Epms.Kernel.Events;
using Epms.Kernel.Modules;
using Epms.Kernel.Tenancy;
using Epms.Modules.Adm.Contracts;
using Epms.Modules.Iam.Contracts;
using Epms.Modules.Lib.Contracts;
using Epms.Modules.Pub.Application;
using Epms.Modules.Pub.Contracts;
using Epms.Modules.Pub.Endpoints;
using Epms.Modules.Pub.Infrastructure;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Epms.Modules.Pub;

/// <summary>Publishing and distribution (M09): publish wizard, audience rules with live counts, dynamic audiences, schedule, retire with undo, external and public access.</summary>
public sealed class PubModule : IModule
{
    public string Key => "pub";

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        RegisterErrors();
        services.AddDbContext<PubDbContext>((sp, o) => ModuleDbContextOptions.Configure(o, sp));
        services.AddScoped<AudienceService>();
        services.AddScoped<IAudienceResolver>(sp => sp.GetRequiredService<AudienceService>());
        services.AddScoped<PubNotifier>();
        services.AddScoped<PublishingService>();
        services.AddScoped<IKnowledgeCheck, NoKnowledgeCheck>(); // M11 registers the real one after this module
        services.AddScoped<RetirementService>();
        services.AddScoped<IPublishing>(sp => sp.GetRequiredService<RetirementService>());
        services.AddScoped<PublicationReader>();
        services.AddScoped<IPublicationReader>(sp => sp.GetRequiredService<PublicationReader>());
        services.AddScoped<IAudienceMembership, AudienceMembership>();
        services.AddScoped<Epms.Kernel.Tasks.ITaskSource, PublishTaskSource>();
        services.AddScoped<PublicLinkService>();
        services.AddScoped<DynamicAudience>();
        services.AddScoped<GoLiveJob>();
        services.AddScoped<MaterialiseJob>();
        services.AddScoped<RetireCommitJob>();
        services.AddScoped<JoinerHandler>();
        services.AddScoped<ReactivatedHandler>();
        services.AddScoped<MoverHandler>();
        services.AddScoped<LeaverHandler>();
        services.AddScoped<GroupMembershipHandler>();
        services.AddScoped<OrgUnitMovedHandler>();
    }

    private static void RegisterErrors()
    {
        void E(string code, string en, string ar) => ErrorCatalog.Register(code, en, ar);
        E("publish_blocked", "Fix the items listed before publishing.", "عالج العناصر المذكورة قبل النشر.");
        E("not_approved", "Only an approved version can be published.", "يمكن نشر الإصدار المعتمد فقط.");
        E("already_scheduled", "This version is already scheduled or published.", "هذا الإصدار مجدول أو منشور بالفعل.");
        E("already_published_concurrently", "Someone else published this document at the same moment. Refresh and check.", "نشر شخص آخر هذا المستند في اللحظة نفسها. حدّث الصفحة وتحقق.");
        E("silent_major_not_allowed", "Silent publishing is only allowed for minor versions.", "النشر الصامت مسموح للإصدارات الفرعية فقط.");
        E("audience_required", "Choose at least one person when acknowledgment is required.", "اختر شخصًا واحدًا على الأقل عند طلب الإقرار.");
        E("mass_confirmation_required", "Confirm the number of people before publishing to more than 500.", "أكّد عدد الأشخاص قبل النشر لأكثر من 500 شخص.");
        E("restricted_requires_explicit", "Restricted documents can only target named people or groups.", "يمكن توجيه المستندات المقيدة إلى أشخاص أو مجموعات محددة فقط.");
        E("audience_invalid", "One of the audience rules isn't valid.", "إحدى قواعد الجمهور غير صالحة.");
        E("audience_value_required", "Choose at least one value for each rule.", "اختر قيمة واحدة على الأقل لكل قاعدة.");
        E("audience_too_large", "An audience can have at most 50 rules.", "يمكن أن يضم الجمهور 50 قاعدة كحد أقصى.");
        E("audience_not_found", "We couldn't find that audience.", "تعذّر العثور على هذا الجمهور.");
        E("timing_invalid", "Choose to publish now or on a date.", "اختر النشر الآن أو في تاريخ محدد.");
        E("publication_not_found", "We couldn't find that publication.", "تعذّر العثور على هذا النشر.");
        E("not_scheduled", "This publication isn't scheduled any more.", "لم يعد هذا النشر مجدولًا.");
        E("nothing_to_withdraw", "There is no approved or scheduled version to withdraw.", "لا يوجد إصدار معتمد أو مجدول لسحبه.");
        E("to_status_invalid", "Choose where the version goes back to.", "اختر الحالة التي يعود إليها الإصدار.");
        E("reason_too_long", "The reason is too long.", "السبب طويل جدًا.");
        E("effective_date_past", "The effective date can't be in the past.", "لا يمكن أن يكون تاريخ السريان في الماضي.");
        E("not_published", "Only a published document can be retired.", "يمكن إيقاف المستند المنشور فقط.");
        E("retirement_in_progress", "This document is already being retired.", "هذا المستند قيد الإيقاف بالفعل.");
        E("retirement_not_found", "We couldn't find that retirement.", "تعذّر العثور على عملية الإيقاف هذه.");
        E("undo_window_closed", "The 10 minutes to undo have passed.", "انقضت الدقائق العشر المتاحة للتراجع.");
        E("classification_not_public", "Only documents classified Public can have a public link.", "يمكن إنشاء رابط عام للمستندات المصنفة عامة فقط.");
        E("slug_invalid", "Enter a link name with letters or numbers.", "أدخل اسم رابط يحتوي على أحرف أو أرقام.");
        E("slug_taken", "Another document already uses that link name.", "يستخدم مستند آخر اسم الرابط هذا.");
        E("public_link_not_found", "This document has no public link.", "لا يوجد رابط عام لهذا المستند.");
        E("feature_disabled", "This feature is turned off.", "هذه الميزة معطلة.");
    }

    public void RegisterEvents(EventRegistry registry)
    {
        registry.AddHandler(typeof(UserProvisioned), typeof(JoinerHandler));
        registry.AddHandler(typeof(UserReactivated), typeof(ReactivatedHandler));
        registry.AddHandler(typeof(UserUpdated), typeof(MoverHandler));
        registry.AddHandler(typeof(UserDeactivated), typeof(LeaverHandler));
        registry.AddHandler(typeof(OrgMembershipChanged), typeof(GroupMembershipHandler));
        registry.AddHandler(typeof(OrgUnitChanged), typeof(OrgUnitMovedHandler));
    }

    public void MapEndpoints(IEndpointRouteBuilder app) => PubEndpoints.Map(app);

    public Task SeedAsync(IServiceProvider services, TenantInfo tenant, CancellationToken ct) => PubSeeder.SeedAsync(services, tenant, ct);
}
