using System.Text.Json;
using System.Text.Json.Nodes;
using Epms.Kernel.Api;
using Epms.Kernel.Security;
using Epms.Modules.Int.Application;
using Epms.Modules.Int.Domain;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Epms.Modules.Int.Endpoints;

/// <summary>
/// M20 endpoints: the management API under /api/v1/int (§6.2, `integrations.manage` or `config.org`), the OAuth endpoints under
/// /api/v1/oauth (§6.1), and the SCIM 2.0 server under /scim/v2 (§6.3). Inbound hooks live in their adapters' endpoint files.
/// </summary>
internal static class IntEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/v1/int").WithTags("int").RequireUser();

        // Connected apps
        g.MapGet("/connectors", async (ConnectorService s, CancellationToken ct) => Results.Ok(new { items = await s.ListAsync(ct) })).WithName("ListConnectors");
        g.MapPut("/connectors/{kind}", async (string kind, ConnectorRequest body, ConnectorService s, CancellationToken ct) =>
            Results.Ok(await s.PutAsync(kind, body, ct))).WithName("PutConnector");
        g.MapPost("/connectors/{kind}/test", async (string kind, ConnectorService s, CancellationToken ct) => Results.Ok(await s.TestAsync(kind, ct)))
            .WithName("TestConnector");
        g.MapDelete("/connectors/{kind}", async (string kind, ConnectorService s, CancellationToken ct) =>
        {
            await s.DeleteAsync(kind, ct);
            return Results.NoContent();
        }).WithName("DeleteConnector");

        // Outbound proxy and allow-list (COM-03)
        g.MapGet("/proxy", async (ProxyService s, CancellationToken ct) => Results.Ok(await s.GetAsync(ct))).WithName("GetOutboundProxy");
        g.MapPut("/proxy", async (ProxyRequest body, ProxyService s, CancellationToken ct) => Results.Ok(await s.PutAsync(body, ct))).WithName("PutOutboundProxy");

        // API clients
        g.MapGet("/api-scopes", () => Results.Ok(new { items = ApiClientService.Scopes() })).WithName("ListApiScopes");
        g.MapGet("/api-clients", async (ApiClientService s, CancellationToken ct) => Results.Ok(new { items = await s.ListAsync(ct) })).WithName("ListApiClients");
        g.MapPost("/api-clients", async (CreateApiClientRequest body, ApiClientService s, CancellationToken ct) =>
        {
            var r = await s.CreateAsync(body, ct);
            return Results.Created($"/api/v1/int/api-clients/{r.Client.Id}", r);
        }).WithName("CreateApiClient");
        g.MapPost("/api-clients/{id:guid}/rotate", async (Guid id, ApiClientService s, CancellationToken ct) => Results.Ok(await s.RotateAsync(id, ct)))
            .WithName("RotateApiClient");
        g.MapPost("/api-clients/{id:guid}/revoke", async (Guid id, ApiClientService s, CancellationToken ct) => Results.Ok(await s.RevokeAsync(id, ct)))
            .WithName("RevokeApiClient");

        // Webhooks
        g.MapGet("/webhooks", async (WebhookService s, CancellationToken ct) => Results.Ok(await s.ListAsync(ct))).WithName("ListWebhooks");
        g.MapGet("/webhooks/stats", async (int? days, WebhookService s, CancellationToken ct) => Results.Ok(new { days = await s.StatsAsync(days, ct) }))
            .WithName("GetWebhookStats");
        g.MapPost("/webhooks", async (WebhookRequest body, WebhookService s, CancellationToken ct) =>
        {
            var r = await s.CreateAsync(body, ct);
            return Results.Created($"/api/v1/int/webhooks/{r.Webhook.Id}", r);
        }).WithName("CreateWebhook");
        g.MapPatch("/webhooks/{id:guid}", async (Guid id, WebhookRequest body, WebhookService s, CancellationToken ct) => Results.Ok(await s.PatchAsync(id, body, ct)))
            .WithName("PatchWebhook");
        g.MapDelete("/webhooks/{id:guid}", async (Guid id, WebhookService s, CancellationToken ct) =>
        {
            await s.DeleteAsync(id, ct);
            return Results.NoContent();
        }).WithName("DeleteWebhook");
        g.MapPost("/webhooks/{id:guid}/rotate-secret", async (Guid id, WebhookService s, CancellationToken ct) => Results.Ok(await s.RotateSecretAsync(id, ct)))
            .WithName("RotateWebhookSecret");
        g.MapGet("/webhooks/{id:guid}/deliveries", async (Guid id, string? status, string? cursor, int? limit, WebhookService s, CancellationToken ct) =>
            Results.Ok(await s.DeliveriesAsync(id, status, cursor, limit, ct))).WithName("ListWebhookDeliveries");
        g.MapPost("/webhooks/{id:guid}/replay", async (Guid id, string? status, DateTimeOffset? since, WebhookService s, CancellationToken ct) =>
            Results.Ok(new { requeued = await s.ReplayAsync(id, status, since, ct) })).WithName("ReplayWebhookDeliveries");
        g.MapPost("/webhooks/deliveries/{deliveryId:guid}/replay", async (Guid deliveryId, WebhookService s, CancellationToken ct) =>
            Results.Ok(await s.ReplayOneAsync(deliveryId, ct))).WithName("ReplayWebhookDelivery");
        g.MapPost("/webhooks/{id:guid}/test", async (Guid id, WebhookService s, CancellationToken ct) => Results.Ok(await s.TestAsync(id, ct)))
            .WithName("TestWebhook");

        // SCIM tokens (Security › SCIM provisioning)
        g.MapGet("/scim-tokens", async (ScimTokenService s, CancellationToken ct) => Results.Ok(await s.ListAsync(ct))).WithName("ListScimTokens");
        g.MapPost("/scim-tokens", async (CreateScimTokenRequest body, ScimTokenService s, CancellationToken ct) =>
        {
            var r = await s.CreateAsync(body, ct);
            return Results.Created($"/api/v1/int/scim-tokens/{r.Token.Id}", r);
        }).WithName("CreateScimToken");
        g.MapPost("/scim-tokens/{id:guid}/revoke", async (Guid id, ScimTokenService s, CancellationToken ct) => Results.Ok(await s.RevokeAsync(id, ct)))
            .WithName("RevokeScimToken");

        foreach (var area in IntModule.Areas) area.MapEndpoints(app, g);

        // RPT-05: read-only reporting export API over M17's dataset registry, computed in the caller's reporting scope.
        app.MapGroup("/api/v1/reports").WithTags("reports").RequireUser()
            .MapGet("/datasets/{key}/data", async (string key, string? groupBy, string? fields, int? limit, HttpContext http,
                Epms.Modules.Rpt.Contracts.IReportDataset datasets, IPermissionService permissions, CancellationToken ct) =>
            {
                if (!permissions.Has("rpt.view")) throw new ForbiddenException();
                var def = datasets.Definitions.FirstOrDefault(d => d.Key == key) ?? throw new NotFoundException("dataset_not_found");
                var filters = http.Request.Query.Where(q => q.Key.StartsWith("filter.", StringComparison.Ordinal))
                    .ToDictionary(q => q.Key["filter.".Length..], q => q.Value.ToString());
                var fieldList = string.IsNullOrWhiteSpace(fields) ? def.Fields.Where(f => f.Measure).Select(f => f.Key).ToList()
                    : fields.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
                var by = groupBy ?? def.Fields.FirstOrDefault(f => f.Groupable)?.Key ?? "";
                return Results.Ok(await datasets.QueryAsync(new Epms.Modules.Rpt.Contracts.DatasetQuery(key, by, fieldList, filters, Math.Clamp(limit ?? 1000, 1, 10_000)), ct));
            }).WithName("GetReportDatasetData").RequireApiScope("reports.read");

        MapOAuth(app);
        MapScim(app);
    }

    private static void MapOAuth(IEndpointRouteBuilder app)
    {
        var o = app.MapGroup("/api/v1/oauth").WithTags("oauth");
        // RFC 6749 §4.4 / §4.1.3. Errors use the OAuth body, not problem details.
        o.MapPost("/token", async (HttpContext http, TokenService s, CancellationToken ct) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            http.Response.Headers.Pragma = "no-cache";
            try
            {
                IReadOnlyDictionary<string, string> form;
                if (http.Request.HasFormContentType)
                    form = (await http.Request.ReadFormAsync(ct)).ToDictionary(kv => kv.Key, kv => kv.Value.ToString());
                else
                {
                    var json = await JsonNode.ParseAsync(http.Request.Body, cancellationToken: ct) as JsonObject ?? [];
                    form = json.ToDictionary(kv => kv.Key, kv => kv.Value?.ToString() ?? "");
                }
                var t = await s.IssueAsync(form, http.Request.Headers.Authorization.ToString(), ct);
                return Results.Json(new { access_token = t.AccessToken, token_type = t.TokenType, expires_in = t.ExpiresIn, scope = t.Scope });
            }
            catch (OAuthException e)
            {
                if (e.Status == 401) http.Response.Headers.WWWAuthenticate = "Basic realm=\"epms\"";
                return Results.Json(new { error = e.Error, error_description = e.Description }, statusCode: e.Status);
            }
            catch (JsonException)
            {
                return Results.Json(new { error = "invalid_request" }, statusCode: 400);
            }
        }).DisableAntiforgery().WithName("IssueToken");

        // Authorization code + PKCE with explicit consent (outside /api: a server-rendered page and a form post protected by a single-use
        // consent token bound to the user and the browser session).
        var consent = app.MapGroup("/oauth").WithTags("oauth").RequireUser().DisableAntiforgery();
        consent.MapGet("/authorize", async ([Microsoft.AspNetCore.Mvc.FromQuery(Name = "response_type")] string? responseType,
                [Microsoft.AspNetCore.Mvc.FromQuery(Name = "client_id")] string? clientId,
                [Microsoft.AspNetCore.Mvc.FromQuery(Name = "redirect_uri")] string? redirectUri, string? scope, string? state,
                [Microsoft.AspNetCore.Mvc.FromQuery(Name = "code_challenge")] string? codeChallenge,
                [Microsoft.AspNetCore.Mvc.FromQuery(Name = "code_challenge_method")] string? method, HttpContext http, AuthorizeService s, CancellationToken ct) =>
        {
            var o = await s.BeginAsync(new AuthorizeRequest(responseType, clientId, redirectUri, scope, state, codeChallenge, method), ct);
            if (o.Redirect is { } to) return Results.Redirect(to);
            http.Response.Headers.CacheControl = "no-store";
            http.Response.Headers["X-Frame-Options"] = "DENY";
            http.Response.Headers.ContentSecurityPolicy = "default-src 'none'; style-src 'unsafe-inline'; form-action 'self'; frame-ancestors 'none'";
            return Results.Content(AuthorizeService.Page(o.Consent!, RequestLanguage.Of(http)), "text/html; charset=utf-8");
        }).WithName("AuthorizeClient");
        consent.MapPost("/authorize", async (HttpContext http, AuthorizeService s, CancellationToken ct) =>
        {
            var form = await http.Request.ReadFormAsync(ct);
            return Results.Redirect(await s.DecideAsync(form["consent"].ToString(), form["decision"].ToString() == "approve", ct));
        }).WithName("ConsentClient");
    }

    private static void MapScim(IEndpointRouteBuilder app)
    {
        var scim = app.MapGroup("/scim/v2").WithTags("scim").AddEndpointFilter(async (ctx, next) =>
        {
            var http = ctx.HttpContext;
            try
            {
                await http.RequestServices.GetRequiredService<ScimAuthenticator>().AuthenticateAsync(http.Request.Headers.Authorization.ToString(), http.RequestAborted);
                var result = await next(ctx);
                return result;
            }
            catch (ScimException e) { return ScimError(e.Status, e.ScimType, e.Message); }
            catch (EpmsProblemException e) { return ScimError(e.Status, null, e.Code); }
        });

        static async Task<JsonObject> Body(HttpContext http)
        {
            try { return await JsonNode.ParseAsync(http.Request.Body, cancellationToken: http.RequestAborted) as JsonObject ?? throw new ScimException(400, "invalidSyntax", "A JSON object is required."); }
            catch (JsonException) { throw new ScimException(400, "invalidSyntax", "The body is not valid JSON."); }
        }

        scim.MapGet("/ServiceProviderConfig", (ScimService s) => Scim(s.ServiceProviderConfig())).WithName("ScimServiceProviderConfig");
        scim.MapGet("/ResourceTypes", (ScimService s) => Scim(s.ResourceTypes())).WithName("ScimResourceTypes");
        scim.MapGet("/Schemas", (ScimService s) => Scim(s.Schemas())).WithName("ScimSchemas");

        scim.MapGet("/Users", async (string? filter, int? startIndex, int? count, ScimService s, CancellationToken ct) =>
            Scim(await s.ListUsersAsync(filter, startIndex, count, ct))).WithName("ScimListUsers");
        scim.MapGet("/Users/{id:guid}", async (Guid id, ScimService s, CancellationToken ct) => Scim(await s.GetUserAsync(id, ct))).WithName("ScimGetUser");
        scim.MapPost("/Users", async (HttpContext http, ScimService s, CancellationToken ct) =>
        {
            var (res, _) = await s.CreateUserAsync(await Body(http), ct);
            return Scim(res, 201);
        }).WithName("ScimCreateUser");
        scim.MapPut("/Users/{id:guid}", async (Guid id, HttpContext http, ScimService s, CancellationToken ct) => Scim(await s.ReplaceUserAsync(id, await Body(http), ct)))
            .WithName("ScimReplaceUser");
        scim.MapPatch("/Users/{id:guid}", async (Guid id, HttpContext http, ScimService s, CancellationToken ct) => Scim(await s.PatchUserAsync(id, await Body(http), ct)))
            .WithName("ScimPatchUser");
        scim.MapDelete("/Users/{id:guid}", async (Guid id, ScimService s, CancellationToken ct) =>
        {
            await s.DeleteUserAsync(id, ct);
            return Results.NoContent();
        }).WithName("ScimDeleteUser");

        scim.MapGet("/Groups", async (string? filter, int? startIndex, int? count, string? excludedAttributes, ScimService s, CancellationToken ct) =>
            Scim(await s.ListGroupsAsync(filter, startIndex, count, excludedAttributes, ct))).WithName("ScimListGroups");
        scim.MapGet("/Groups/{id:guid}", async (Guid id, ScimService s, CancellationToken ct) => Scim(await s.GetGroupAsync(id, ct))).WithName("ScimGetGroup");
        scim.MapPost("/Groups", async (HttpContext http, ScimService s, CancellationToken ct) => Scim(await s.CreateGroupAsync(await Body(http), ct), 201))
            .WithName("ScimCreateGroup");
        scim.MapPut("/Groups/{id:guid}", async (Guid id, HttpContext http, ScimService s, CancellationToken ct) => Scim(await s.ReplaceGroupAsync(id, await Body(http), ct)))
            .WithName("ScimReplaceGroup");
        scim.MapPatch("/Groups/{id:guid}", async (Guid id, HttpContext http, ScimService s, CancellationToken ct) => Scim(await s.PatchGroupAsync(id, await Body(http), ct)))
            .WithName("ScimPatchGroup");
        scim.MapDelete("/Groups/{id:guid}", async (Guid id, ScimService s, CancellationToken ct) =>
        {
            await s.DeleteGroupAsync(id, ct);
            return Results.NoContent();
        }).WithName("ScimDeleteGroup");
    }

    private static IResult Scim(JsonObject body, int status = 200) =>
        Results.Text(body.ToJsonString(), ScimSchemas.MediaType, System.Text.Encoding.UTF8, status);

    private static IResult ScimError(int status, string? scimType, string detail)
    {
        var body = new JsonObject { ["schemas"] = new JsonArray(ScimSchemas.Error), ["status"] = status.ToString(System.Globalization.CultureInfo.InvariantCulture), ["detail"] = detail };
        if (scimType is not null) body["scimType"] = scimType;
        return Scim(body, status);
    }
}
