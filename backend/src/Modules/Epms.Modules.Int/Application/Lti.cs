using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Epms.Kernel.Api;
using Epms.Kernel.Audit;
using Epms.Kernel.Data;
using Epms.Kernel.Events;
using Epms.Kernel.Tenancy;
using Epms.Kernel.Time;
using Epms.Modules.Iam.Contracts;
using Epms.Modules.Int.Contracts;
using Epms.Modules.Int.Domain;
using Epms.Modules.Int.Infrastructure;
using Epms.Modules.Lib.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using StackExchange.Redis;

namespace Epms.Modules.Int.Application;

/// <summary>The tenant's LTI platform key (RSA 3072; RS256 is what LTI 1.3 mandates): private key sealed with the tenant DEK, public JWK served at /lti/jwks.</summary>
internal sealed class LtiKeys(IntDbContext db, SecretBox secrets, IClock clock, IUnitOfWork uow)
{
    public async Task<LtiKey> CurrentAsync(CancellationToken ct)
    {
        var k = await db.LtiKeys.AsNoTracking().FirstOrDefaultAsync(ct);
        if (k is not null) return k;
        using var rsa = RSA.Create(3072);
        var p = rsa.ExportParameters(false);
        var kid = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8));
        var jwk = new JsonObject
        {
            ["kty"] = "RSA", ["use"] = "sig", ["alg"] = "RS256", ["kid"] = kid,
            ["n"] = Base64UrlEncoder.Encode(p.Modulus), ["e"] = Base64UrlEncoder.Encode(p.Exponent),
        };
        var row = new LtiKey { Kid = kid, PrivateKeyEnc = await secrets.SealOneAsync(rsa.ExportPkcs8PrivateKeyPem(), ct), PublicJwk = jwk.ToJsonString(), CreatedAt = clock.UtcNow };
        await uow.ExecuteAsync(_ => { db.LtiKeys.Add(row); return Task.CompletedTask; }, ct);
        return row;
    }

    public async Task<JsonObject> JwksAsync(CancellationToken ct) => new() { ["keys"] = new JsonArray(JsonNode.Parse((await CurrentAsync(ct)).PublicJwk)) };

    public async Task<string> SignAsync(Dictionary<string, object> claims, TimeSpan ttl, CancellationToken ct)
    {
        var k = await CurrentAsync(ct);
        var rsa = RSA.Create();
        rsa.ImportFromPem(await secrets.OpenOneAsync(k.PrivateKeyEnc, ct));
        var now = clock.UtcNow.UtcDateTime;
        return new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Claims = claims, IssuedAt = now, NotBefore = now, Expires = now + ttl,
            SigningCredentials = new SigningCredentials(new RsaSecurityKey(rsa) { KeyId = k.Kid }, SecurityAlgorithms.RsaSha256),
        });
    }
}

public sealed record LmsLinkDto(Guid DocumentId, string CourseRef, string? DeploymentId, string LaunchUrl, DateTimeOffset UpdatedAt);

public sealed record LmsLinkRequest(string? CourseRef, string? DeploymentId, string? LaunchUrl);

public sealed record CourseDto(bool Linked, string? CourseRef, string? LaunchPath);

internal sealed record LtiHint(Guid TenantId, Guid UserId, Guid DocumentId, string Locale);

/// <summary>
/// LTI 1.3 (INT-07): EPMS is the platform. "Open course" starts an OIDC third-party initiated login at the tool; the tool comes back to
/// /lti/authorize, where EPMS signs the resource-link launch (RS256, nonce, deployment) for the signed-in person and form-posts it.
/// </summary>
internal sealed class LtiService(IntDbContext db, IntAccess access, IConnectorSettingsReader connectors, IDocumentVisibility visibility, IDocumentCatalogue docs,
    LtiKeys keys, IConnectionMultiplexer redis, ITenantContext tenant, IOptions<IntOptions> options, IUnitOfWork uow, IAuditWriter audit, IClock clock,
    IOutboundHttp outbound, Epms.Kernel.Security.ICurrentUser me)
{
    private string Issuer => options.Value.WebFor(tenant.Tenant!.Slug);

    public async Task<LmsLinkDto?> GetLinkAsync(Guid documentId, CancellationToken ct)
    {
        access.RequireManage();
        var l = await db.LmsLinks.AsNoTracking().FirstOrDefaultAsync(x => x.DocumentId == documentId, ct);
        return l is null ? null : new LmsLinkDto(l.DocumentId, l.CourseRef, l.LtiDeploymentId, l.LaunchUrl, l.UpdatedAt);
    }

    public async Task<LmsLinkDto> PutLinkAsync(Guid documentId, LmsLinkRequest body, CancellationToken ct)
    {
        access.RequireManage();
        var errors = new Dictionary<string, string[]>();
        var course = body.CourseRef?.Trim() ?? "";
        if (course.Length is < 1 or > 200) errors["courseRef"] = ["required"];
        if (await outbound.CheckUrlAsync(body.LaunchUrl, ct) is { } code) errors["launchUrl"] = [code];
        if (errors.Count > 0) throw new ValidationFailedException(errors);
        if (await docs.GetAsync(documentId, ct) is null) throw new NotFoundException("document_not_found");
        await uow.ExecuteAsync(async c =>
        {
            var l = await db.LmsLinks.FirstOrDefaultAsync(x => x.DocumentId == documentId, c);
            if (l is null) db.LmsLinks.Add(l = new LmsLink { DocumentId = documentId });
            (l.CourseRef, l.LtiDeploymentId, l.LaunchUrl, l.UpdatedAt, l.UpdatedBy) = (course, body.DeploymentId?.Trim(), body.LaunchUrl!.Trim(), clock.UtcNow, access.MeOrNull);
            audit.Record("int.lms_link.saved", "int.lms_link", documentId.ToString(), after: new { l.CourseRef, l.LtiDeploymentId, l.LaunchUrl });
        }, ct);
        return (await GetLinkAsync(documentId, ct))!;
    }

    public async Task DeleteLinkAsync(Guid documentId, CancellationToken ct)
    {
        access.RequireManage();
        await uow.ExecuteAsync(async c =>
        {
            if (await db.LmsLinks.Where(x => x.DocumentId == documentId).ExecuteDeleteAsync(c) > 0)
                audit.Record("int.lms_link.deleted", "int.lms_link", documentId.ToString());
        }, ct);
    }

    public async Task<CourseDto> CourseAsync(Guid documentId, CancellationToken ct)
    {
        if (!await visibility.CanSeeAsync(access.Me, documentId, ct)) throw new NotFoundException("document_not_found");
        var l = await db.LmsLinks.AsNoTracking().FirstOrDefaultAsync(x => x.DocumentId == documentId, ct);
        var on = await connectors.GetAsync(ConnectorKinds.LmsLti, ct) is not null;
        return l is null || !on ? new CourseDto(false, null, null) : new CourseDto(true, l.CourseRef, $"/api/v1/int/lti/launch/{documentId}");
    }

    /// <summary>Step 1: redirect to the tool's OIDC login with a one-time login hint bound to this person and document.</summary>
    public async Task<string> LaunchAsync(Guid documentId, CancellationToken ct)
    {
        var user = access.Me;
        if (!await visibility.CanSeeAsync(user, documentId, ct)) throw new NotFoundException("document_not_found");
        var s = await connectors.GetAsync(ConnectorKinds.LmsLti, ct) ?? throw new EpmsProblemException(422, "lti_not_configured");
        var l = await db.LmsLinks.AsNoTracking().FirstOrDefaultAsync(x => x.DocumentId == documentId, ct) ?? throw new NotFoundException("lms_link_not_found");
        var hint = Credentials.NewSecret("", 24);
        await redis.GetDatabase().StringSetAsync($"int:lti:hint:{Convert.ToHexStringLower(Credentials.Hash(hint))}",
            JsonSerializer.Serialize(new LtiHint(tenant.TenantId, user, documentId, me.PreferredLanguage == "ar" ? "ar" : "en")), TimeSpan.FromMinutes(5));
        var q = new Dictionary<string, string?>
        {
            ["iss"] = Issuer, ["login_hint"] = hint, ["target_link_uri"] = l.LaunchUrl, ["lti_message_hint"] = documentId.ToString(),
            ["client_id"] = s.Str("clientId"), ["lti_deployment_id"] = l.LtiDeploymentId ?? s.Str("deploymentId"),
        };
        await uow.ExecuteAsync(_ => { audit.Record("int.lti.launched", "document", documentId.ToString(), after: new { l.CourseRef }); return Task.CompletedTask; }, ct);
        return Microsoft.AspNetCore.WebUtilities.QueryHelpers.AddQueryString(s.Str("loginUrl")!, q);
    }

    /// <summary>Step 2: the tool's authentication request. Returns the auto-submitting form (or throws for an invalid request).</summary>
    public async Task<string> AuthorizeAsync(IReadOnlyDictionary<string, string> p, CancellationToken ct)
    {
        var s = await connectors.GetAsync(ConnectorKinds.LmsLti, ct) ?? throw new EpmsProblemException(422, "lti_not_configured");
        string P(string k) => p.TryGetValue(k, out var v) ? v : "";
        if (P("scope") != "openid" || P("response_type") != "id_token" || P("response_mode") != "form_post" || P("client_id") != s.Str("clientId")
            || string.IsNullOrEmpty(P("nonce")))
            throw new EpmsProblemException(400, "lti_invalid_request");
        var raw = await redis.GetDatabase().StringGetDeleteAsync($"int:lti:hint:{Convert.ToHexStringLower(Credentials.Hash(P("login_hint")))}");
        var hint = raw.IsNullOrEmpty ? null : JsonSerializer.Deserialize<LtiHint>(raw.ToString());
        if (hint is null || hint.TenantId != tenant.TenantId || hint.UserId != access.Me) throw new EpmsProblemException(400, "lti_invalid_request");
        var l = await db.LmsLinks.AsNoTracking().FirstOrDefaultAsync(x => x.DocumentId == hint.DocumentId, ct) ?? throw new NotFoundException("lms_link_not_found");
        // The id_token only goes to the registered launch URL (never an arbitrary redirect_uri).
        var redirect = P("redirect_uri");
        if (redirect != l.LaunchUrl && redirect != s.Str("launchUrl")) throw new EpmsProblemException(400, "lti_invalid_request");
        var doc = await docs.GetAsync(hint.DocumentId, ct);
        var token = await keys.SignAsync(LtiClaims.For(new LtiClaims.Launch(Issuer, s.Str("clientId")!, l.LtiDeploymentId ?? s.Str("deploymentId") ?? "",
            hint.UserId.ToString(), P("nonce"), l.LaunchUrl, hint.DocumentId, doc?.Code ?? "", l.CourseRef, hint.Locale,
            $"{Issuer}/documents/{Uri.EscapeDataString(doc?.Code ?? "")}")), TimeSpan.FromMinutes(5), ct);
        return FormPost(redirect, new Dictionary<string, string> { ["id_token"] = token, ["state"] = P("state") });
    }

    public static string FormPost(string action, IReadOnlyDictionary<string, string> fields)
    {
        var sb = new StringBuilder("<!doctype html><html><head><meta charset=\"utf-8\"><title>LTI</title></head><body onload=\"document.forms[0].submit()\">");
        sb.Append("<form method=\"post\" action=\"").Append(WebUtility.HtmlEncode(action)).Append("\">");
        foreach (var (k, v) in fields) sb.Append("<input type=\"hidden\" name=\"").Append(WebUtility.HtmlEncode(k)).Append("\" value=\"").Append(WebUtility.HtmlEncode(v)).Append("\">");
        sb.Append("<noscript><button type=\"submit\">Continue</button></noscript></form></body></html>");
        return sb.ToString();
    }

    /// <summary>LMS completion callback (HMAC with the connector's callback secret): publishes Int.LmsCompletionReceived for M11.</summary>
    public async Task<bool> CompletionAsync(string body, string? signature, IUserDirectory users, IOutbox outbox, CancellationToken ct)
    {
        var s = await connectors.GetAsync(ConnectorKinds.LmsLti, ct);
        if (s?.Secret("callbackSecret") is not { Length: > 0 } secret || !WebhookSignature.Verify(secret, signature, body, clock.UtcNow)) return false;
        var o = JsonNode.Parse(body) as JsonObject ?? [];
        var course = JsonCfg.Str(o, "courseRef");
        Guid? userId = Guid.TryParse(JsonCfg.Str(o, "userId"), out var u) ? u : null;
        if (userId is null && JsonCfg.Str(o, "email") is { Length: > 3 } email)
            userId = (await users.FindAsync(email, 5, ct)).FirstOrDefault(x => x.Email.Equals(email, StringComparison.OrdinalIgnoreCase))?.Id;
        if (string.IsNullOrEmpty(course) || userId is null || await users.GetAsync(userId.Value, ct) is null) throw new EpmsProblemException(422, "lms_completion_invalid");
        Guid? documentId = Guid.TryParse(JsonCfg.Str(o, "documentId"), out var d) ? d
            : (await db.LmsLinks.AsNoTracking().FirstOrDefaultAsync(x => x.CourseRef == course, ct))?.DocumentId;
        var at = DateTimeOffset.TryParse(JsonCfg.Str(o, "completedAt"), out var t) ? t : clock.UtcNow;
        await uow.ExecuteAsync(_ =>
        {
            outbox.Publish(new LmsCompletionReceived(userId.Value, course, documentId, at));
            audit.Record("int.lms.completion_received", "iam.user", userId.Value.ToString(), after: new { course, documentId, at });
            return Task.CompletedTask;
        }, ct);
        return true;
    }
}
