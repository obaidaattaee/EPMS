using Epms.Kernel.Api;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.OpenApi;

namespace Epms.Modules.Int.Infrastructure;

/// <summary>
/// OpenAPI for the public API (API-01): every endpoint with an <see cref="ApiScopeAttribute"/> also carries the "public" tag, its OAuth scopes
/// (x-epms-scopes) and the client-credentials security requirement, so Scalar at /docs shows the public surface and oasdiff guards it (SDC-21).
/// </summary>
internal static class PublicApiDocs
{
    /// <summary>The public API guide shown in Scalar (/docs): authentication, scopes, conventions, webhooks with verification samples.</summary>
    internal static string Guide()
    {
        var scopes = string.Join("\n", Epms.Modules.Int.Domain.ApiScopeCatalogue.All.Select(d => $"| `{d.Key}` | {d.Resource} | {d.Access} |"));
        var events = string.Join("\n", Epms.Modules.Int.Domain.WebhookCatalogue.Events.Select(e => $"- `{e}`"));
        return $$"""
            ## Public API v1 (tag `public`)
            ### Authentication
            1. A tenant admin creates an API client in **Integrations › API clients** and copies the secret (shown once).
            2. `POST /api/v1/oauth/token` with `grant_type=client_credentials`, `client_id`, `client_secret` (form or HTTP Basic), optional `scope`.
            3. Call the API on your tenant host with `Authorization: Bearer <access_token>`. Tokens last 60 minutes; rotating or revoking the
               client ends them at once.
            On behalf of a user: authorization code + PKCE (S256) at `GET /oauth/authorize` (exact redirect URIs registered on the client); the
            person sees a consent page and approves; the token then carries their own permissions.

            ### Scopes
            | Scope | Resource | Access |
            |---|---|---|
            {{scopes}}

            A token reaches only operations that list one of its scopes (`x-epms-scopes`); others answer `403 insufficient_scope`
            (or `endpoint_not_public`). The permission checks of the screens apply on top (SDC-05).

            ### Conventions
            Cursor pagination (`cursor`, `limit` ≤ 200, response `nextCursor`), `Idempotency-Key` on POST (24 h), `ETag`/`If-Match`,
            RFC 9457 problem details with a stable `code`, `429` with `Retry-After` above 600 requests per minute per client. v1 is additive only.

            ### Webhooks
            Envelope `{ "id", "type", "occurredAt", "tenant", "data": { ids and minimal fields } }`; headers `EPMS-Signature: t=<unix>,v1=<hex>`,
            `EPMS-Event-Id`, `EPMS-Delivery-Attempt`, `EPMS-Event-Type`. Signature = HMAC-SHA256(secret, t + "." + raw body). Reject timestamps
            older than 5 minutes and de-duplicate on `EPMS-Event-Id`. Retries back off exponentially for 24 hours; replays keep the event id.

            Events:
            {{events}}

            C#:
            ```csharp
            var parts = header.Split(',').Select(p => p.Split('=', 2)).ToDictionary(p => p[0], p => p[1]);
            var mac = Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes($"{parts["t"]}.{body}")));
            var ok = CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(mac), Encoding.ASCII.GetBytes(parts["v1"]))
                     && Math.Abs(DateTimeOffset.UtcNow.ToUnixTimeSeconds() - long.Parse(parts["t"])) <= 300;
            ```
            Node.js:
            ```js
            const crypto = require('crypto');
            const p = Object.fromEntries(header.split(',').map((x) => x.split('=')));
            const mac = crypto.createHmac('sha256', secret).update(`${p.t}.${rawBody}`).digest('hex');
            const ok = crypto.timingSafeEqual(Buffer.from(mac), Buffer.from(p.v1)) && Math.abs(Date.now() / 1000 - Number(p.t)) <= 300;
            ```
            Python:
            ```python
            import hmac, hashlib, time
            p = dict(x.split("=", 1) for x in header.split(","))
            mac = hmac.new(secret.encode(), f"{p['t']}.{raw_body}".encode(), hashlib.sha256).hexdigest()
            ok = hmac.compare_digest(mac, p["v1"]) and abs(time.time() - int(p["t"])) <= 300
            ```
            """;
    }

    public const string Scheme = "oauth2";

    public static void Configure(IServiceCollection services) =>
        services.Configure<OpenApiOptions>("v1", o =>
        {
            o.AddDocumentTransformer((doc, _, _) =>
            {
                doc.Components ??= new OpenApiComponents();
                doc.Components.SecuritySchemes ??= new Dictionary<string, IOpenApiSecurityScheme>();
                doc.Components.SecuritySchemes[Scheme] = new OpenApiSecurityScheme
                {
                    Type = SecuritySchemeType.OAuth2,
                    Description = "Client credentials (system) or authorization code + PKCE (on behalf of a user). Tokens: POST /api/v1/oauth/token.",
                    Flows = new OpenApiOAuthFlows
                    {
                        ClientCredentials = new OpenApiOAuthFlow { TokenUrl = new Uri("/api/v1/oauth/token", UriKind.Relative) },
                        AuthorizationCode = new OpenApiOAuthFlow
                        {
                            AuthorizationUrl = new Uri("/oauth/authorize", UriKind.Relative),
                            TokenUrl = new Uri("/api/v1/oauth/token", UriKind.Relative),
                        },
                    },
                };
                doc.Info.Description = (doc.Info.Description ?? "") + "\n\n" + Guide();
                doc.Tags ??= new HashSet<OpenApiTag>();
                if (doc.Tags.All(t => t.Name != ApiScopeEndpointExtensions.PublicTag))
                    doc.Tags.Add(new OpenApiTag
                    {
                        Name = ApiScopeEndpointExtensions.PublicTag,
                        Description = "Public API v1 (additive only). OAuth scopes per operation; cursor pagination; Idempotency-Key on POST; RFC 9457 errors; " +
                                      "429 with Retry-After above the per-client rate limit.",
                    });
                return Task.CompletedTask;
            });
            o.AddOperationTransformer((op, ctx, _) =>
            {
                var scopes = ctx.Description.ActionDescriptor.EndpointMetadata.OfType<ApiScopeAttribute>().Select(a => a.Scope).Distinct().ToList();
                if (scopes.Count == 0) return Task.CompletedTask;
                op.Tags ??= new HashSet<OpenApiTagReference>();
                op.Tags.Add(new OpenApiTagReference(ApiScopeEndpointExtensions.PublicTag, ctx.Document));
                op.Extensions ??= new Dictionary<string, IOpenApiExtension>();
                op.Extensions["x-epms-scopes"] = new JsonNodeExtension(new System.Text.Json.Nodes.JsonArray(scopes.Select(s => (System.Text.Json.Nodes.JsonNode?)s).ToArray()));
                op.Security ??= [];
                op.Security.Add(new OpenApiSecurityRequirement { [new OpenApiSecuritySchemeReference(Scheme, ctx.Document)] = scopes });
                return Task.CompletedTask;
            });
        });
}
