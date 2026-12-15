using Epms.Kernel.Api;
using Epms.Kernel.Data;
using Epms.Kernel.Events;
using Epms.Kernel.Modules;
using Epms.Kernel.Tenancy;
using Epms.Modules.Lib.Contracts;
using Epms.Modules.Versions.Application;
using Epms.Modules.Versions.Contracts;
using Epms.Modules.Versions.Endpoints;
using Epms.Modules.Versions.Infrastructure;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Epms.Modules.Versions;

/// <summary>Versions (M05): version records and numbering, the state machine, immutability, compare and restore.</summary>
public sealed class VersionsModule : IModule
{
    public string Key => "ver";

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddScoped<Application.DocumentDeletedHandler>();
        RegisterErrors();
        services.AddDbContext<VerDbContext>((sp, o) => ModuleDbContextOptions.Configure(o, sp));
        services.AddScoped<VerAccess>();
        services.AddScoped<IVersionAccess, VersionAccessService>();
        services.AddScoped<VersionService>();
        services.AddScoped<IVersionQueries>(sp => sp.GetRequiredService<VersionService>());
        services.AddScoped<IVersionCommands>(sp => sp.GetRequiredService<VersionService>());
        services.AddScoped<IVersionLifecycle>(sp => sp.GetRequiredService<VersionService>());
        services.AddScoped<VersionDiffService>();
        services.AddScoped<IVersionDiff>(sp => sp.GetRequiredService<VersionDiffService>());
        services.AddScoped<IClauseReader>(sp => sp.GetRequiredService<VersionDiffService>());
        services.AddScoped<IPublishedContentProvider>(sp => sp.GetRequiredService<VersionDiffService>());
        services.AddScoped<RestoreService>();
        services.AddScoped<HashVerifier>();
        services.AddScoped<IVersionSeeding, VersionSeeding>();
    }

    private static void RegisterErrors()
    {
        ErrorCatalog.Register("draft_exists", "This document already has a draft or a version in review. It has been opened instead.", "لهذه الوثيقة مسودة أو إصدار قيد المراجعة، وقد فُتح بدلًا من إنشاء آخر.");
        ErrorCatalog.Register("version_locked", "This version can't be changed any more.", "لم يعد بالإمكان تعديل هذا الإصدار.");
        ErrorCatalog.Register("version_not_found", "We couldn't find that version.", "تعذّر العثور على هذا الإصدار.");
        ErrorCatalog.Register("invalid_version_transition", "This version can't move to that status from where it is now.", "لا يمكن نقل هذا الإصدار إلى تلك الحالة من حالته الحالية.");
        ErrorCatalog.Register("change_class_required", "Choose whether this is a major or a minor change before submitting.", "حدّد ما إذا كان التغيير رئيسيًا أو فرعيًا قبل الإرسال.");
        ErrorCatalog.Register("change_summary_required", "Write a change summary in the master language before submitting.", "اكتب ملخص التغيير بلغة الوثيقة الأساسية قبل الإرسال.");
        ErrorCatalog.Register("what_changed_unconfirmed", "Review and confirm the AI-drafted \"What changed\" note before submitting.", "راجِع ملاحظة «ما الذي تغيّر» التي صاغها الذكاء الاصطناعي وأكّدها قبل الإرسال.");
        ErrorCatalog.Register("first_version_must_be_major", "The first version of a document is always a major version (1.0).", "الإصدار الأول من أي وثيقة يكون دائمًا إصدارًا رئيسيًا (1.0).");
        ErrorCatalog.Register("version_number_taken", "That version number is already used by this document.", "رقم الإصدار هذا مستخدم من قبل في هذه الوثيقة.");
        ErrorCatalog.Register("hash_mismatch", "The content changed after it was submitted, so it can't be approved or published. An alert has been raised.", "تغيّر المحتوى بعد إرساله، لذا لا يمكن اعتماده أو نشره. وقد أُطلق تنبيه بذلك.");
        ErrorCatalog.Register("already_published_concurrently", "Another version of this document was published at the same moment. Refresh to see it.", "نُشر إصدار آخر من هذه الوثيقة في اللحظة نفسها. حدّث الصفحة لرؤيته.");
        ErrorCatalog.Register("different_documents", "Only versions of the same document can be compared.", "لا تمكن المقارنة إلا بين إصدارات الوثيقة نفسها.");
        ErrorCatalog.Register("restore_not_allowed", "This version can't be restored now.", "لا يمكن استعادة هذا الإصدار الآن.");
        ErrorCatalog.Register("immutable_version", "Approved and published versions can't be changed.", "لا يمكن تعديل الإصدارات المعتمدة أو المنشورة.");
    }

    public void RegisterEvents(EventRegistry registry) =>
        registry.AddHandler(typeof(Epms.Modules.Lib.Contracts.DocumentDeleted), typeof(Application.DocumentDeletedHandler));

    public void MapEndpoints(IEndpointRouteBuilder app)
    {
        VerEndpoints.Map(app);
        app.ServiceProvider.GetRequiredService<IJobScheduler>().RecurringPerTenant<HashVerificationJob>("ver.hash-verify", "40 2 * * *");
    }

    public Task SeedAsync(IServiceProvider services, TenantInfo tenant, CancellationToken ct) => Task.CompletedTask;
}
