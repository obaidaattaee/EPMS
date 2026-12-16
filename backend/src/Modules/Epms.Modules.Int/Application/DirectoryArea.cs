using Epms.Kernel.Api;
using Epms.Kernel.Events;
using Epms.Modules.Int.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Epms.Modules.Int.Application;

/// <summary>Directory connectors (LDAP/AD, Entra ID, Okta, Google Workspace): settings, test, dry run, sync, history and the schedule.</summary>
internal sealed class DirectoryArea : IIntArea
{
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        void E(string code, string en, string ar) => ErrorCatalog.Register(code, en, ar);
        E("directory_not_found", "We couldn't find that directory connection.", "تعذّر العثور على اتصال الدليل هذا.");
        E("directory_exists", "This kind of directory is already connected.", "هذا النوع من الأدلة متصل بالفعل.");
        E("role_not_grantable", "A rule would grant a role with permissions you don't hold.", "إحدى القواعد تمنح دورًا بصلاحيات لا تملكها.");
        E("group_not_owned", "An EPMS group with this name already exists and isn't managed by this directory connector.", "توجد مجموعة بهذا الاسم في النظام ولا يديرها موصل الدليل هذا.");
        E("role_unknown", "A rule names a role that doesn't exist.", "إحدى القواعد تشير إلى دور غير موجود.");

        services.TryAddSingleton<ILdapSearcher, NovellLdapSearcher>();
        services.AddScoped<IDirectoryConnector, LdapDirectoryConnector>();
        services.AddScoped<IDirectoryConnector, EntraDirectoryConnector>();
        services.AddScoped<IDirectoryConnector, OktaDirectoryConnector>();
        services.AddScoped<IDirectoryConnector, GoogleDirectoryConnector>();
        services.AddScoped<DirectorySync>();
        services.AddScoped<DirectoryService>();
    }

    public void MapEndpoints(IEndpointRouteBuilder app, RouteGroupBuilder g)
    {
        var d = g.MapGroup("/directories");
        d.MapGet("", async (DirectoryService s, CancellationToken ct) => Results.Ok(await s.ListAsync(ct))).WithName("ListDirectories");
        d.MapPost("", async (DirectoryRequest body, DirectoryService s, CancellationToken ct) =>
        {
            var r = await s.CreateAsync(body, ct);
            return Results.Created($"/api/v1/int/directories/{r.Id}", r);
        }).WithName("CreateDirectory");
        d.MapPut("/{id:guid}", async (Guid id, DirectoryRequest body, DirectoryService s, CancellationToken ct) => Results.Ok(await s.UpdateAsync(id, body, ct)))
            .WithName("UpdateDirectory");
        d.MapDelete("/{id:guid}", async (Guid id, DirectoryService s, CancellationToken ct) =>
        {
            await s.DeleteAsync(id, ct);
            return Results.NoContent();
        }).WithName("DeleteDirectory");
        d.MapPost("/{id:guid}/test", async (Guid id, DirectoryService s, CancellationToken ct) => Results.Ok(await s.TestAsync(id, ct))).WithName("TestDirectory");
        d.MapPost("/{id:guid}/dry-run", async (Guid id, DirectoryService s, CancellationToken ct) => Results.Ok(await s.RunAsync(id, true, ct)))
            .WithName("DryRunDirectory");
        d.MapPost("/{id:guid}/sync", async (Guid id, DirectoryService s, CancellationToken ct) => Results.Ok(await s.RunAsync(id, false, ct))).WithName("SyncDirectory");
        d.MapGet("/{id:guid}/runs", async (Guid id, DirectoryService s, CancellationToken ct) => Results.Ok(new { items = await s.RunsAsync(id, ct) }))
            .WithName("ListDirectoryRuns");
    }

    public void ScheduleJobs(IJobScheduler jobs) => jobs.RecurringPerTenant<DirectoryScheduleJob>("int.directory-schedule", "*/15 * * * *");
}
