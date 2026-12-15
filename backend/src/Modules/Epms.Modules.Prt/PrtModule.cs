using Epms.Kernel.Api;
using Epms.Kernel.Data;
using Epms.Kernel.Events;
using Epms.Kernel.Modules;
using Epms.Kernel.Tenancy;
using Epms.Modules.Prt.Application;
using Epms.Modules.Prt.Endpoints;
using Epms.Modules.Prt.Infrastructure;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Epms.Modules.Prt;

/// <summary>Employee portal (M12): the unified My Tasks feed and hero, acknowledgment states for the library, and Ask the owner.</summary>
public sealed class PrtModule : IModule
{
    public string Key => "prt";

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        RegisterErrors();
        services.AddDbContext<PrtDbContext>((sp, o) => ModuleDbContextOptions.Configure(o, sp));
        services.AddScoped<HomeService>();
        services.AddScoped<CachedTaskFeed>();
        services.AddTransient<Microsoft.AspNetCore.Hosting.IStartupFilter, TaskCacheInvalidation>();
        services.AddScoped<QuestionService>();
    }

    private static void RegisterErrors()
    {
        void E(string code, string en, string ar) => ErrorCatalog.Register(code, en, ar);
        E("question_invalid", "Check the highlighted fields.", "تحقق من الحقول المشار إليها.");
        E("question_not_found", "We couldn't find that question.", "تعذّر العثور على هذا السؤال.");
        E("question_not_open", "This question has already been answered or closed.", "أُجيب عن هذا السؤال أو أُغلق بالفعل.");
        E("question_not_answered", "Answer the question before promoting it.", "أجب عن السؤال قبل ترقيته.");
        E("question_promoted", "This question is already in the FAQ.", "هذا السؤال موجود في الأسئلة الشائعة بالفعل.");
        E("document_not_published", "Questions can be asked about published documents only.", "يمكن طرح الأسئلة على الوثائق المنشورة فقط.");
    }

    public void RegisterEvents(EventRegistry registry) { }

    public void MapEndpoints(IEndpointRouteBuilder app) => PrtEndpoints.Map(app);

    public Task SeedAsync(IServiceProvider services, TenantInfo tenant, CancellationToken ct) => PrtSeeder.SeedAsync(services, tenant, ct);
}
