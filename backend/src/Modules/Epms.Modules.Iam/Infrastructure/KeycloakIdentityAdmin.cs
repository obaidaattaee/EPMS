using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Epms.Kernel.Api;
using Epms.Kernel.Tenancy;
using Epms.Modules.Iam.Application;
using Epms.Modules.Iam.Domain;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Epms.Modules.Iam.Infrastructure;

/// <summary>Keycloak admin API access through a client-credentials service account (realm-management roles only).</summary>
public sealed class KeycloakAdminOptions
{
    public const string Section = "Epms:KeycloakAdmin";
    /// <summary>Base URL the API reaches Keycloak on (back channel), e.g. http://keycloak:8080.</summary>
    public string? Url { get; set; }
    public string Realm { get; set; } = "epms";
    public string ClientId { get; set; } = "epms-admin";
    public string? ClientSecret { get; set; }
    /// <summary>Client the invitation link returns to, and the tenant sign-in page pattern ({tenant} = slug), e.g. http://{tenant}.localhost:5173/login.
    /// Each URL must be a valid redirect URI of that client. Unset: Keycloak ends on its own "account updated" page.</summary>
    public string InviteClientId { get; set; } = "epms-bff";
    public string? InviteRedirectUrl { get; set; }
    /// <summary>How long the invitation link stays valid.</summary>
    public int InviteLifespanHours { get; set; } = 168;
    public bool Enabled => !string.IsNullOrWhiteSpace(Url) && !string.IsNullOrWhiteSpace(ClientSecret);
}

/// <summary>
/// Pushes the tenant's identity configuration to Keycloak (doc 12 §4: Keycloak stays the source of truth for sign-in).
/// Security policy → realm password policy, brute-force lockout and the TOTP enrolment action. Identity providers →
/// realm IdP instances, each with a hard-coded <c>organization</c> mapper so brokered users carry the tenant claim.
/// One realm serves every tenant, so password and lockout settings are realm-wide (decision D-M01-4).
/// </summary>
public sealed class KeycloakIdentityAdmin(IHttpClientFactory http, IOptions<KeycloakAdminOptions> options, ITenantContext tenant,
    ILogger<KeycloakIdentityAdmin> log) : IIdentityAdmin, IIdentityEvents
{
    /// <summary>Realm events EPMS reads back (lockouts for the auth.lockout audit, IAM-02); kept 30 days in Keycloak.</summary>
    internal static readonly string[] LockoutEventTypes = ["USER_DISABLED_BY_TEMPORARY_LOCKOUT", "USER_DISABLED_BY_PERMANENT_LOCKOUT"];
    internal static readonly string[] StoredEventTypes = ["LOGIN", "LOGIN_ERROR", .. LockoutEventTypes];

    internal const string HttpClientName = "keycloak-admin";
    private KeycloakAdminOptions O => options.Value;
    private string Admin => $"{O.Url!.TrimEnd('/')}/admin/realms/{O.Realm}";

    public async Task ApplySecurityPolicyAsync(SecurityPolicy p, IReadOnlyList<string> enrolTotp, CancellationToken ct)
    {
        using var c = await ClientAsync(ct);
        var realm = new JsonObject
        {
            ["passwordPolicy"] = $"length({p.PwMinLength}) and passwordHistory({p.PwHistory}) and notUsername and notEmail",
            ["bruteForceProtected"] = true,
            ["permanentLockout"] = false,
            ["failureFactor"] = p.LockoutAttempts,
            ["waitIncrementSeconds"] = p.LockoutMinutes * 60,
            ["maxFailureWaitSeconds"] = p.LockoutMinutes * 60,
            // Stored sign-in events: the lockout sync reads them back (G-M01-3).
            ["eventsEnabled"] = true,
            ["eventsExpiration"] = 30 * 24 * 3600,
            ["enabledEventTypes"] = new JsonArray([.. StoredEventTypes.Select(t => (JsonNode)t)]),
        };
        await SendAsync(c, HttpMethod.Put, Admin, realm, ct);

        // TOTP enrolment is never a realm default: that would also hit brokered SSO users, whose own IdP owns MFA.
        var totp = await c.GetFromJsonAsync<JsonObject>($"{Admin}/authentication/required-actions/CONFIGURE_TOTP", ct)
            ?? throw new InvalidOperationException("CONFIGURE_TOTP is missing in the realm");
        if (totp["enabled"]?.GetValue<bool>() != true || totp["defaultAction"]?.GetValue<bool>() != false)
        {
            totp["enabled"] = true;
            totp["defaultAction"] = false;
            await SendAsync(c, HttpMethod.Put, $"{Admin}/authentication/required-actions/CONFIGURE_TOTP", totp, ct);
        }
        foreach (var email in enrolTotp) await RequireTotpAsync(c, email, ct);
        log.LogInformation("Security policy v{Version} pushed to Keycloak ({Count} local users asked to enrol TOTP)", p.Version, enrolTotp.Count);
    }

    public async Task<IReadOnlyList<LockoutEvent>> LockoutsSinceAsync(DateTimeOffset since, CancellationToken ct)
    {
        using var c = await ClientAsync(ct);
        var types = string.Join('&', LockoutEventTypes.Select(t => $"type={t}"));
        // dateFrom is a day (yyyy-MM-dd); the exact cut is applied here.
        var list = await Reach(() => c.GetFromJsonAsync<JsonArray>($"{Admin}/events?{types}&dateFrom={since.UtcDateTime:yyyy-MM-dd}&max=1000", ct), ct) ?? [];
        return [.. ParseLockouts(list).Where(e => e.At >= since)];
    }

    internal static IEnumerable<LockoutEvent> ParseLockouts(JsonArray events)
    {
        foreach (var e in events.OfType<JsonObject>())
        {
            if (e["userId"]?.GetValue<string>() is not { Length: > 0 } sub || e["time"] is not JsonValue time) continue;
            var type = e["type"]?.GetValue<string>();
            if (type is null || !LockoutEventTypes.Contains(type)) continue;
            yield return new LockoutEvent(sub, DateTimeOffset.FromUnixTimeMilliseconds(time.GetValue<long>()), e["ipAddress"]?.GetValue<string>(),
                type == "USER_DISABLED_BY_PERMANENT_LOCKOUT");
        }
    }

    /// <summary>Adds CONFIGURE_TOTP to a local account that has no OTP yet; people not in Keycloak yet are skipped.</summary>
    private async Task RequireTotpAsync(HttpClient c, string email, CancellationToken ct)
    {
        var found = await c.GetFromJsonAsync<JsonArray>($"{Admin}/users?email={Uri.EscapeDataString(email)}&exact=true", ct) ?? [];
        if (found.FirstOrDefault() is not JsonObject user) return;
        var id = user["id"]!.GetValue<string>();
        var creds = await c.GetFromJsonAsync<JsonArray>($"{Admin}/users/{id}/credentials", ct) ?? [];
        if (creds.Any(x => x?["type"]?.GetValue<string>() == "otp")) return;
        var actions = user["requiredActions"]?.AsArray().Select(a => a!.GetValue<string>()).ToList() ?? [];
        if (actions.Contains("CONFIGURE_TOTP")) return;
        actions.Add("CONFIGURE_TOTP");
        await SendAsync(c, HttpMethod.Put, $"{Admin}/users/{id}", new JsonObject { ["requiredActions"] = new JsonArray([.. actions.Select(a => (JsonNode)a)]) }, ct);
    }

    public async Task UpsertIdentityProviderAsync(IdpConnection idp, SaveIdpRequest req, CancellationToken ct)
    {
        using var c = await ClientAsync(ct);
        var instance = $"{Admin}/identity-provider/instances/{Uri.EscapeDataString(idp.KeycloakAlias)}";
        var existing = await c.GetAsync(instance, ct);
        var current = existing.IsSuccessStatusCode ? await existing.Content.ReadFromJsonAsync<JsonObject>(ct) : null;

        var config = current?["config"]?.AsObject() ?? [];
        var source = idp.Kind == "saml" ? req.MetadataUrl : req.DiscoveryUrl;
        if (!string.IsNullOrWhiteSpace(source))
        {
            // Keycloak reads the discovery document / SAML metadata itself and returns the endpoint settings.
            var imported = await SendAsync(c, HttpMethod.Post, $"{Admin}/identity-provider/import-config",
                new JsonObject { ["providerId"] = idp.Kind, ["fromUrl"] = source }, ct);
            foreach (var (k, v) in imported?.AsObject() ?? []) config[k] = v?.DeepClone();
        }
        if (idp.Kind == "oidc")
        {
            if (!string.IsNullOrWhiteSpace(req.ClientId)) config["clientId"] = req.ClientId;
            if (!string.IsNullOrWhiteSpace(req.ClientSecret)) config["clientSecret"] = req.ClientSecret;
            config["clientAuthMethod"] ??= "client_secret_post";
            config["pkceEnabled"] = "true";
            config["pkceMethod"] = "S256";
            config["defaultScope"] ??= "openid profile email";
        }
        config["syncMode"] = "FORCE";

        var body = new JsonObject
        {
            ["alias"] = idp.KeycloakAlias,
            ["displayName"] = idp.DisplayName,
            ["providerId"] = idp.Kind,
            ["enabled"] = idp.Status != "disabled",
            ["trustEmail"] = true,
            ["storeToken"] = false,
            ["firstBrokerLoginFlowAlias"] = "first broker login",
            ["config"] = config.DeepClone(),
        };
        if (current is null) await SendAsync(c, HttpMethod.Post, $"{Admin}/identity-provider/instances", body, ct);
        else await SendAsync(c, HttpMethod.Put, instance, body, ct);

        // Brokered users get the tenant's organization claim (checked against the subdomain at every sign-in).
        var mappers = await c.GetFromJsonAsync<JsonArray>($"{instance}/mappers", ct) ?? [];
        if (!mappers.Any(m => m?["name"]?.GetValue<string>() == "organization"))
            await SendAsync(c, HttpMethod.Post, $"{instance}/mappers", new JsonObject
            {
                ["name"] = "organization",
                ["identityProviderAlias"] = idp.KeycloakAlias,
                ["identityProviderMapper"] = "hardcoded-attribute-idp-mapper",
                ["config"] = new JsonObject { ["attribute"] = "organization", ["attribute.value"] = tenant.Tenant!.Slug, ["syncMode"] = "INHERIT" },
            }, ct);
        // The IdP's group claim is kept on the user (idp_groups) and reaches the BFF, which maps groups to roles.
        if (!mappers.Any(m => m?["name"]?.GetValue<string>() == "groups"))
            await SendAsync(c, HttpMethod.Post, $"{instance}/mappers", new JsonObject
            {
                ["name"] = "groups",
                ["identityProviderAlias"] = idp.KeycloakAlias,
                ["identityProviderMapper"] = idp.Kind == "saml" ? "saml-user-attribute-idp-mapper" : "oidc-user-attribute-idp-mapper",
                ["config"] = idp.Kind == "saml"
                    ? new JsonObject { ["attribute.name"] = "groups", ["user.attribute"] = "idp_groups", ["syncMode"] = "FORCE" }
                    : new JsonObject { ["claim"] = "groups", ["user.attribute"] = "idp_groups", ["syncMode"] = "FORCE" },
            }, ct);
        log.LogInformation("Identity provider {Alias} pushed to Keycloak", idp.KeycloakAlias);
    }

    public async Task SetIdentityProviderEnabledAsync(string alias, bool enabled, CancellationToken ct)
    {
        using var c = await ClientAsync(ct);
        var instance = $"{Admin}/identity-provider/instances/{Uri.EscapeDataString(alias)}";
        var current = await c.GetFromJsonAsync<JsonObject>(instance, ct) ?? throw new NotFoundException();
        current["enabled"] = enabled;
        await SendAsync(c, HttpMethod.Put, instance, current, ct);
    }

    public async Task InviteAsync(InviteIdentity invite, CancellationToken ct)
    {
        using var c = await ClientAsync(ct);
        var slug = tenant.Tenant!.Slug;
        var user = await FindUserAsync(c, invite.Email, ct);
        List<string> actions;
        if (user is null)
        {
            actions = ["UPDATE_PASSWORD", "VERIFY_EMAIL"];
            if (invite.RequireTotp) actions.Add("CONFIGURE_TOTP");
            var id = await CreateAsync(c, new JsonObject
            {
                ["username"] = invite.Email,
                ["email"] = invite.Email,
                ["firstName"] = invite.FirstName,
                ["lastName"] = invite.LastName,
                ["enabled"] = true,
                ["emailVerified"] = false,
                ["attributes"] = new JsonObject { ["organization"] = new JsonArray(slug), ["locale"] = new JsonArray(invite.Locale) },
                ["requiredActions"] = new JsonArray([.. actions.Select(a => (JsonNode)a)]),
            }, ct);
            user = new JsonObject { ["id"] = id };
        }
        else
        {
            // Already has an account (another tenant, or invited before): add this tenant, never touch the password.
            // Sign-in doesn't re-check MFA, so a tenant that requires it must not inherit an account without a second factor.
            var id = user["id"]!.GetValue<string>();
            var attributes = user["attributes"]?.AsObject() ?? [];
            var orgs = attributes["organization"]?.AsArray().Select(o => o!.GetValue<string>()).ToList() ?? [];
            actions = user["requiredActions"]?.AsArray().Select(a => a!.GetValue<string>()).ToList() ?? [];
            var changed = false;
            if (!orgs.Contains(slug, StringComparer.OrdinalIgnoreCase))
            {
                attributes["organization"] = new JsonArray([.. orgs.Append(slug).Select(o => (JsonNode)o)]);
                user["attributes"] = attributes.DeepClone();
                changed = true;
            }
            if (invite.RequireTotp && !actions.Contains("CONFIGURE_TOTP"))
            {
                var creds = await c.GetFromJsonAsync<JsonArray>($"{Admin}/users/{id}/credentials", ct) ?? [];
                if (!creds.Any(x => x?["type"]?.GetValue<string>() == "otp"))
                {
                    actions.Add("CONFIGURE_TOTP");
                    user["requiredActions"] = new JsonArray([.. actions.Select(a => (JsonNode)a)]);
                    changed = true;
                }
            }
            if (changed) await SendAsync(c, HttpMethod.Put, $"{Admin}/users/{id}", user, ct);
        }
        // Someone who already set up their account just signs in; only pending set-up steps get an e-mail.
        if (actions.Count == 0) { log.LogInformation("Invited user already has an active account; no set-up e-mail"); return; }
        var query = $"lifespan={O.InviteLifespanHours * 3600}";
        if (!string.IsNullOrWhiteSpace(O.InviteRedirectUrl))
            query += $"&client_id={Uri.EscapeDataString(O.InviteClientId)}&redirect_uri={Uri.EscapeDataString(O.InviteRedirectUrl.Replace("{tenant}", slug, StringComparison.Ordinal))}";
        await SendAsync(c, HttpMethod.Put, $"{Admin}/users/{user["id"]!.GetValue<string>()}/execute-actions-email?{query}",
            new JsonArray([.. actions.Select(a => (JsonNode)a)]), ct);
        log.LogInformation("Invitation e-mail requested from Keycloak ({Actions})", string.Join(",", actions));
    }

    public async Task<MfaResetResult> ResetMfaAsync(string email, CancellationToken ct)
    {
        using var c = await ClientAsync(ct);
        if (await FindUserAsync(c, email, ct) is not { } user) return MfaResetResult.NoAccount;
        var orgs = user["attributes"]?["organization"]?.AsArray().Select(o => o!.GetValue<string>()).ToList() ?? [];
        if (orgs.Count != 1 || !orgs[0].Equals(tenant.Tenant!.Slug, StringComparison.OrdinalIgnoreCase))
        {
            log.LogWarning("MFA reset refused: the account is not owned by this tenant alone ({Count} organizations)", orgs.Count);
            return MfaResetResult.SharedAccount;
        }
        var id = user["id"]!.GetValue<string>();
        var creds = await c.GetFromJsonAsync<JsonArray>($"{Admin}/users/{id}/credentials", ct) ?? [];
        foreach (var otp in creds.Where(x => x?["type"]?.GetValue<string>() == "otp"))
            await SendAsync(c, HttpMethod.Delete, $"{Admin}/users/{id}/credentials/{otp!["id"]!.GetValue<string>()}", null, ct);
        var actions = user["requiredActions"]?.AsArray().Select(a => a!.GetValue<string>()).ToList() ?? [];
        if (!actions.Contains("CONFIGURE_TOTP"))
        {
            user["requiredActions"] = new JsonArray([.. actions.Append("CONFIGURE_TOTP").Select(a => (JsonNode)a)]);
            await SendAsync(c, HttpMethod.Put, $"{Admin}/users/{id}", user, ct);
        }
        await SendAsync(c, HttpMethod.Post, $"{Admin}/users/{id}/logout", null, ct);
        log.LogInformation("MFA reset in Keycloak: {Count} OTP credential(s) removed, enrolment required, sessions ended", creds.Count(x => x?["type"]?.GetValue<string>() == "otp"));
        return MfaResetResult.Reset;
    }

    private async Task<JsonObject?> FindUserAsync(HttpClient c, string email, CancellationToken ct)
    {
        var found = await Reach(() => c.GetFromJsonAsync<JsonArray>($"{Admin}/users?email={Uri.EscapeDataString(email)}&exact=true&briefRepresentation=false", ct), ct) ?? [];
        return found.FirstOrDefault() as JsonObject;
    }

    /// <summary>POST /users answers 201 with the new id in Location; 409 means another account already uses the e-mail or username.</summary>
    private async Task<string> CreateAsync(HttpClient c, JsonObject body, CancellationToken ct)
    {
        using var res = await Reach(() => c.PostAsJsonAsync($"{Admin}/users", body, ct), ct);
        if (res.StatusCode == HttpStatusCode.Conflict) throw new EpmsProblemException(409, "email_taken");
        if (!res.IsSuccessStatusCode || res.Headers.Location is null) throw Unavailable($"POST /users {(int)res.StatusCode}");
        return res.Headers.Location.Segments[^1];
    }

    private async Task<HttpClient> ClientAsync(CancellationToken ct)
    {
        var c = http.CreateClient(HttpClientName);
        using var res = await Reach(() => c.PostAsync($"{O.Url!.TrimEnd('/')}/realms/{O.Realm}/protocol/openid-connect/token", new FormUrlEncodedContent(
            new Dictionary<string, string> { ["grant_type"] = "client_credentials", ["client_id"] = O.ClientId, ["client_secret"] = O.ClientSecret! }), ct), ct);
        if (!res.IsSuccessStatusCode) throw Unavailable($"token {(int)res.StatusCode}");
        var token = (await res.Content.ReadFromJsonAsync<JsonElement>(ct)).GetProperty("access_token").GetString();
        c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return c;
    }

    private static async Task<JsonNode?> SendAsync(HttpClient c, HttpMethod method, string url, JsonNode? body, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(method, url) { Content = body is null ? null : JsonContent.Create(body) };
        using var res = await Reach(() => c.SendAsync(req, ct), ct);
        if (res.StatusCode == HttpStatusCode.BadRequest && url.EndsWith("/import-config", StringComparison.Ordinal))
            throw new ValidationFailedException(new Dictionary<string, string[]> { ["metadataUrl"] = ["unreachable"] });
        if (!res.IsSuccessStatusCode) throw Unavailable($"{method} {new Uri(url).AbsolutePath} {(int)res.StatusCode}");
        var text = await res.Content.ReadAsStringAsync(ct);
        return string.IsNullOrWhiteSpace(text) ? null : JsonNode.Parse(text);
    }

    private static EpmsProblemException Unavailable(string detail) => new(502, "identity_provider_unavailable", detail: detail);

    /// <summary>
    /// Keycloak slow or down (connection refused, HttpClient timeout): a 503 "sign-in service isn't reachable" the UI can explain, not an
    /// unhandled 500 (FS-M01-4). A cancel from the caller (request aborted) still propagates as is.
    /// </summary>
    internal static async Task<T> Reach<T>(Func<Task<T>> call, CancellationToken ct)
    {
        try { return await call(); }
        catch (HttpRequestException e) { throw new EpmsProblemException(503, "idp_unavailable", detail: e.Message); }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested) { throw new EpmsProblemException(503, "idp_unavailable", detail: "timeout"); }
    }
}
