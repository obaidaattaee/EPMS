using System.Text;
using System.Text.Json.Nodes;
using Epms.Kernel.Api;
using Epms.Kernel.Data;
using Epms.Kernel.Events;
using Epms.Kernel.Security;
using Epms.Kernel.Tenancy;
using Epms.Kernel.Time;
using Epms.Modules.Exc.Contracts;
using Epms.Modules.Iam.Contracts;
using Epms.Modules.Int.Domain;
using Epms.Modules.Int.Infrastructure;
using Epms.Modules.Notifications.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Epms.Modules.Int.Application;

/// <summary>Adapters: Teams/Slack chat, ITSM, LMS/LTI, SIEM, BI feed, SharePoint/Drive import, e-signature and GRC probes.</summary>
internal sealed class AdapterArea : IIntArea
{
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        RegisterErrors();
        services.AddScoped<IntRunAs>();
        // Chat (INT-04): M07 channels, linking, inbound hooks, actions.
        services.AddScoped<SlackApi>();
        services.AddScoped<TeamsApi>();
        services.AddScoped<ChatLinkService>();
        services.AddScoped<ChatCardFactory>();
        services.AddScoped<ChatActions>();
        services.AddScoped<INotificationChannel, SlackChannel>();
        services.AddScoped<INotificationChannel, TeamsChannel>();
        services.TryAddScoped<IBotFrameworkKeys, BotFrameworkKeys>();
        services.AddScoped<SlackHooks>();
        services.AddScoped<TeamsHooks>();
        // ITSM, LTI, SIEM, BI, document import.
        services.AddScoped<ItsmService>();
        services.AddScoped<ItsmEventHandlers>();
        services.AddScoped<LtiKeys>();
        services.AddScoped<LtiService>();
        services.TryAddSingleton<ISyslogTransport, TcpSyslogTransport>();
        services.TryAddScoped<IBiFeedTarget, BiFeedTarget>();
        services.AddScoped<DocImportService>();
        // Test connection, one per kind.
        foreach (var t in new[] { typeof(TeamsProbe), typeof(SlackProbe), typeof(SharePointProbe), typeof(GDriveProbe), typeof(ServiceNowProbe), typeof(JiraProbe),
                     typeof(LtiProbe), typeof(DocuSignProbe), typeof(GrcProbe), typeof(SiemWebhookProbe), typeof(SyslogProbe), typeof(BiFeedProbe) })
            services.AddScoped(typeof(IConnectorProbe), t);
    }

    private static void RegisterErrors()
    {
        void E(string code, string en, string ar) => ErrorCatalog.Register(code, en, ar);
        E("chat_link_code_invalid", "That code doesn't match. Check the code the bot sent you.", "الرمز غير مطابق. تحقق من الرمز الذي أرسله البوت.");
        E("chat_link_unconfirmed", "Confirm the link to continue.", "أكّد الربط للمتابعة.");
        E("import_too_large", "The selected files are larger than 200 MB together. Import a smaller folder.", "حجم الملفات المحددة معًا يتجاوز 200 ميغابايت. استورد مجلدًا أصغر.");
        E("chat_link_invalid", "This link has expired or was already used. Ask the bot for a new one.", "انتهت صلاحية هذا الرابط أو استُخدم مسبقًا. اطلب رابطًا جديدًا من البوت.");
        E("itsm_not_configured", "Connect ServiceNow or Jira first.", "اربط ServiceNow أو Jira أولًا.");
        E("lti_not_configured", "Connect the LMS (LTI 1.3) first.", "اربط نظام إدارة التعلم (LTI 1.3) أولًا.");
        E("lti_invalid_request", "The course launch request isn't valid. Start it again from the document.", "طلب فتح الدورة غير صالح. ابدأه مجددًا من الوثيقة.");
        E("lms_link_not_found", "This document has no linked course.", "لا توجد دورة مرتبطة بهذه الوثيقة.");
        E("lms_completion_invalid", "The completion names an unknown person or course.", "يشير الإتمام إلى شخص أو دورة غير معروفين.");
        E("import_source_empty", "No files were found in that folder.", "لم يُعثر على ملفات في هذا المجلد.");
        E("import_source_auth_failed", "The document source refused the connection. Check the connector settings.", "رفض مصدر الوثائق الاتصال. تحقّق من إعدادات الموصل.");
        E("service_account_key_invalid", "The service account key isn't valid.", "مفتاح حساب الخدمة غير صالح.");
    }

    public void RegisterEvents(EventRegistry registry) => registry.AddHandler(typeof(ExceptionApproved), typeof(ItsmEventHandlers));

    public void ScheduleJobs(IJobScheduler jobs)
    {
        jobs.RecurringPerTenant<SiemShipJob>("int.siem-ship", "* * * * *");
        jobs.RecurringPerTenant<BiFeedJob>("int.bi-feed", "0 * * * *");
    }

    public void MapEndpoints(IEndpointRouteBuilder app, RouteGroupBuilder g)
    {
        // Chat account linking (the signed-in person).
        g.MapGet("/chat/link", async (string? token, ChatLinkService s, CancellationToken ct) => Results.Ok(await s.PreviewAsync(token, ct))).WithName("PreviewChatLink");
        g.MapPost("/chat/link", async (ChatLinkBody body, ChatLinkService s, CancellationToken ct) => Results.Ok(await s.LinkAsync(body.Token, body.Code, body.Confirm == true, ct))).WithName("LinkChatAccount");
        g.MapGet("/chat/links/me", async (ChatLinkService s, CancellationToken ct) => Results.Ok(new { items = await s.MineAsync(ct) })).WithName("MyChatLinks");
        g.MapDelete("/chat/links/{platform}", async (string platform, ChatLinkService s, CancellationToken ct) =>
        {
            await s.UnlinkAsync(platform, ct);
            return Results.NoContent();
        }).WithName("UnlinkChatAccount");

        // ITSM tickets.
        g.MapGet("/tickets", async (string? objectType, Guid? objectId, ItsmService s, IntAccess access, CancellationToken ct) =>
        {
            access.RequireManage();
            return Results.Ok(new { items = await s.ListAsync(objectType, objectId, ct) });
        }).WithName("ListExternalTickets");
        g.MapPost("/tickets", async (PushTicketRequest body, ItsmService s, CancellationToken ct) => Results.Ok(await s.PushAsync(body, ct))).WithName("PushExternalTicket");

        // LMS links and launch.
        g.MapGet("/lms/documents/{documentId:guid}", async (Guid documentId, LtiService s, CancellationToken ct) =>
            await s.GetLinkAsync(documentId, ct) is { } l ? Results.Ok(l) : Results.NoContent()).WithName("GetLmsLink");
        g.MapPut("/lms/documents/{documentId:guid}", async (Guid documentId, LmsLinkRequest body, LtiService s, CancellationToken ct) =>
            Results.Ok(await s.PutLinkAsync(documentId, body, ct))).WithName("PutLmsLink");
        g.MapDelete("/lms/documents/{documentId:guid}", async (Guid documentId, LtiService s, CancellationToken ct) =>
        {
            await s.DeleteLinkAsync(documentId, ct);
            return Results.NoContent();
        }).WithName("DeleteLmsLink");
        g.MapGet("/lms/documents/{documentId:guid}/course", async (Guid documentId, LtiService s, CancellationToken ct) => Results.Ok(await s.CourseAsync(documentId, ct)))
            .WithName("GetDocumentCourse");
        g.MapGet("/lti/launch/{documentId:guid}", async (Guid documentId, LtiService s, CancellationToken ct) => Results.Redirect(await s.LaunchAsync(documentId, ct)))
            .WithName("LaunchLtiCourse");

        // SharePoint / Drive import (dry run in the import center).
        g.MapPost("/imports/{kind}", async (string kind, DocImportRequest body, DocImportService s, CancellationToken ct) => Results.Ok(await s.StartAsync(kind, body, ct)))
            .WithName("StartSourceImport");

        // Feed runs (SIEM, BI) and run-now for the BI feed.
        g.MapGet("/feeds/runs", async (string? feed, IntDbContext db, IntAccess access, CancellationToken ct) =>
        {
            access.RequireManage();
            var q = db.FeedRuns.AsNoTracking();
            if (!string.IsNullOrEmpty(feed)) q = q.Where(r => r.Feed == feed);
            var rows = await q.OrderByDescending(r => r.StartedAt).Take(100).ToListAsync(ct);
            return Results.Ok(new { items = rows.Select(r => new FeedRunDto(r.Id, r.Feed, r.StartedAt, r.FinishedAt, r.Rows, r.Status, r.Target, r.CursorFrom, r.CursorTo, r.Error)) });
        }).WithName("ListFeedRuns");
        g.MapPost("/feeds/bi/run", async (IntAccess access, IServiceProvider sp, CancellationToken ct) =>
        {
            access.RequireManage();
            var run = await ActivatorUtilities.CreateInstance<BiFeedJob>(sp).RunAsync(force: true, ct) ?? throw new NotFoundException("connector_not_connected");
            return Results.Ok(new FeedRunDto(run.Id, run.Feed, run.StartedAt, run.FinishedAt, run.Rows, run.Status, run.Target, null, null, run.Error));
        }).WithName("RunBiFeed");

        // LTI platform endpoints on the tenant host.
        app.MapGet("/lti/jwks", async (LtiKeys keys, CancellationToken ct) => Results.Text((await keys.JwksAsync(ct)).ToJsonString(), "application/json"))
            .WithTags("lti").ExcludeFromDescription();
        app.MapMethods("/lti/authorize", ["GET", "POST"], async (HttpContext http, LtiService s, CancellationToken ct) =>
        {
            var p = http.Request.Query.ToDictionary(kv => kv.Key, kv => kv.Value.ToString());
            if (HttpMethods.IsPost(http.Request.Method) && http.Request.HasFormContentType)
                foreach (var kv in await http.Request.ReadFormAsync(ct)) p[kv.Key] = kv.Value.ToString();
            http.Response.Headers.CacheControl = "no-store";
            http.Response.Headers.ContentSecurityPolicy = "default-src 'none'; script-src 'unsafe-inline'; form-action https:";
            return Results.Content(await s.AuthorizeAsync(p, ct), "text/html; charset=utf-8");
        }).RequireUser().DisableAntiforgery().WithTags("lti").ExcludeFromDescription();

        // Inbound hooks: tenant by slug in the path (/hooks is tenantless); each verifies its own signature.
        var hooks = app.MapGroup("/hooks").WithTags("hooks").ExcludeFromDescription().DisableAntiforgery();
        hooks.MapPost("/slack/{tenant}/{kind:regex(^(events|interactivity)$)}", (string tenant, string kind, HttpContext http, CancellationToken ct) =>
            InTenant(http, tenant, "hook:slack", sp => sp.GetRequiredService<SlackHooks>().HandleAsync(http, kind, ct), ct));
        hooks.MapPost("/teams/{tenant}/messages", (string tenant, HttpContext http, CancellationToken ct) =>
            InTenant(http, tenant, "hook:teams", sp => sp.GetRequiredService<TeamsHooks>().HandleAsync(http, ct), ct));
        hooks.MapPost("/itsm/{tenant}/{system}", (string tenant, string system, HttpContext http, CancellationToken ct) =>
            InTenant(http, tenant, "hook:itsm", async sp =>
            {
                var body = await ReadAsync(http, ct);
                return await sp.GetRequiredService<ItsmService>().CallbackAsync(system, body, http.Request.Headers[WebhookSignature.Header].ToString(), ct)
                    ? Results.NoContent() : Results.Unauthorized();
            }, ct));
        hooks.MapPost("/lms/{tenant}/completion", (string tenant, HttpContext http, CancellationToken ct) =>
            InTenant(http, tenant, "hook:lms", async sp =>
            {
                var body = await ReadAsync(http, ct);
                return await sp.GetRequiredService<LtiService>().CompletionAsync(body, http.Request.Headers[WebhookSignature.Header].ToString(),
                    sp.GetRequiredService<IUserDirectory>(), sp.GetRequiredService<IOutbox>(), ct) ? Results.NoContent() : Results.Unauthorized();
            }, ct));
    }

    private static async Task<string> ReadAsync(HttpContext http, CancellationToken ct)
    {
        using var reader = new StreamReader(http.Request.Body, Encoding.UTF8);
        return await reader.ReadToEndAsync(ct);
    }

    private static async Task<IResult> InTenant(HttpContext http, string slug, string actor, Func<IServiceProvider, Task<IResult>> work, CancellationToken ct)
    {
        if (await HookScope.OpenAsync(http.RequestServices, slug, actor, ct) is not { } scope) return Results.NotFound();
        await using (scope)
        {
            try { return await work(scope.ServiceProvider); }
            catch (EpmsProblemException e) { return Results.Problem(statusCode: e.Status, title: e.Code); }
            catch (System.Text.Json.JsonException) { return Results.BadRequest(); }
        }
    }

    public async Task SeedAsync(IServiceProvider sp, TenantInfo tenant, CancellationToken ct)
    {
        if (tenant.Slug != "nour") return;
        var db = sp.GetRequiredService<IntDbContext>();
        var secrets = sp.GetRequiredService<SecretBox>();
        var clock = sp.GetRequiredService<IClock>();
        var uow = sp.GetRequiredService<IUnitOfWork>();
        var existing = (await db.Connectors.AsNoTracking().Select(c => c.Kind).ToListAsync(ct)).ToHashSet();
        Guid? biUser = null;
        try
        {
            var holders = await sp.GetRequiredService<IUserDirectory>().ScopesByPermissionAsync("rpt.view", ct);
            biUser = holders.FirstOrDefault(h => h.Value.Contains(Epms.Kernel.Security.Scope.All)).Key is var k && k != Guid.Empty ? k : null;
        }
        catch (InvalidOperationException) { }
        // §11: Compose fakes and placeholder credentials (substitutes; see PROGRESS "Substitutes in use").
        var seeds = new (string Kind, JsonObject Config, Dictionary<string, string> Secrets)[]
        {
            (ConnectorKinds.Teams, new JsonObject { ["appId"] = "00000000-0000-0000-0000-00000000b07a", ["azureTenantId"] = "nour.example" },
                new() { ["appPassword"] = "dev-placeholder-teams" }),
            (ConnectorKinds.SharePoint, new JsonObject { ["azureTenantId"] = "nour.example", ["clientId"] = "00000000-0000-0000-0000-0000000005a1",
                ["siteUrl"] = "https://nour.sharepoint.com/sites/Policies" }, new() { ["clientSecret"] = "dev-placeholder-sharepoint" }),
            (ConnectorKinds.ServiceNow, new JsonObject { ["instanceUrl"] = "https://nour-dev.service-now.com", ["username"] = "epms.integration", ["table"] = "incident" },
                new() { ["password"] = "dev-placeholder-servicenow", ["callbackSecret"] = "dev-placeholder-servicenow-callback" }),
            (ConnectorKinds.SiemSyslog, new JsonObject { ["host"] = "vector", ["port"] = 6514, ["tls"] = true, ["appName"] = "epms" }, new()),
            (ConnectorKinds.BiFeed, new JsonObject
            {
                ["target"] = "sftp", ["host"] = "sftp", ["port"] = 22, ["path"] = "/upload/bi", ["username"] = "epms", ["hour"] = 6,
                ["datasets"] = new JsonArray("documents", "attestations", "exceptions", "reviews"), ["runAsUserId"] = biUser?.ToString(), [BiRunAs.SetByField] = biUser?.ToString(),
            }, new() { ["password"] = "dev-placeholder-sftp" }),
        };
        var now = clock.UtcNow;
        await uow.ExecuteAsync(async c =>
        {
            foreach (var (kind, config, values) in seeds.Where(x => !existing.Contains(x.Kind)))
                db.Connectors.Add(new Connector
                {
                    Id = Guid.CreateVersion7(), Kind = kind, Status = ConnectorStatus.Connected, Config = config.ToJsonString(),
                    SecretEnc = values.Count == 0 ? null : await secrets.SealAsync(values, c), SecretsSet = [.. values.Keys.Order(StringComparer.Ordinal)],
                    LastOkAt = now.AddHours(-1), CreatedAt = now, UpdatedAt = now,
                });
        }, ct);
    }
}

public sealed record ChatLinkBody(string? Token, string? Code = null, bool? Confirm = null);
