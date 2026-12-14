using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Epms.Kernel.Api;
using Epms.Kernel.Tenancy;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;

namespace Epms.Kernel.Security;

/// <summary>
/// Per-request anonymity (M16 speak-up, SDC-22). Once <see cref="MakeAnonymous"/> is called, the audit trail records the request's events as
/// <c>actor_type='anonymous'</c> with no actor, IP or user agent, and uploaded files keep no uploader. There's no way back within the request.
/// </summary>
public sealed class PrivacyScope
{
    public bool Anonymous { get; private set; }

    public void MakeAnonymous() => Anonymous = true;
}

/// <summary>
/// Paths whose requests must leave no client trace (the public speak-up channel and anonymous reporting). Modules register prefixes at startup.
/// For these requests the client IP and user agent are dropped before anything else reads them (logs, traces, audit), and the rate limiter
/// uses a keyed one-way fingerprint of the IP instead, kept only in memory and in short-lived Valkey counters.
/// </summary>
public static class PrivatePaths
{
    private static readonly List<PathString> Prefixes = [];
    private static readonly List<PathString> Identityless = [];
    private static readonly Lock Gate = new();

    /// <summary>A path whose requests keep no IP or user agent (the caller may still be signed in, e.g. an in-app report).</summary>
    public static void Register(string prefix)
    {
        lock (Gate) if (!Prefixes.Contains(prefix)) Prefixes.Add(prefix);
    }

    /// <summary>A public path that also never sees who the caller is: sign-in cookies and tokens are dropped at the door, so a reporter who is
    /// signed in to EPMS in the same browser stays unlinked. Only cookies named <paramref name="keepCookiePrefix"/>* get through.</summary>
    public static void RegisterIdentityless(string prefix, string keepCookiePrefix)
    {
        Register(prefix);
        lock (Gate)
        {
            if (!Identityless.Contains(prefix)) Identityless.Add(prefix);
            KeepCookiePrefix = keepCookiePrefix;
        }
    }

    internal static string KeepCookiePrefix { get; private set; } = "\0";

    public static bool Match(PathString path)
    {
        lock (Gate) return Prefixes.Any(p => path.StartsWithSegments(p));
    }

    public static bool MatchIdentityless(PathString path)
    {
        lock (Gate) return Identityless.Any(p => path.StartsWithSegments(p));
    }

    /// <summary>HttpContext item: a keyed HMAC of the client IP for private paths (never the IP itself).</summary>
    public const string FingerprintItem = "epms.client_fingerprint";

    /// <summary>Trace tags that would carry the client's address or software.</summary>
    internal static readonly string[] ClientTags = ["client.address", "client.port", "network.peer.address", "network.peer.port", "user_agent.original",
        "http.client_ip", "net.peer.ip", "net.sock.peer.addr", "http.user_agent"];

    public static void ScrubActivity(Activity? activity)
    {
        if (activity is null) return;
        foreach (var t in ClientTags) activity.SetTag(t, null);
    }
}

/// <summary>Strips the client's IP and user agent from private-path requests (after the IP allow-list guard, before rate limiting).</summary>
internal sealed class PrivacyMiddleware(RequestDelegate next, IOptions<KernelOptions> options)
{
    public async Task InvokeAsync(HttpContext ctx, ITenantContext tenant)
    {
        if (!PrivatePaths.Match(ctx.Request.Path)) { await next(ctx); return; }
        var ip = ctx.Connection.RemoteIpAddress?.ToString() ?? "";
        var secret = options.Value.Crypto.UrlSigningKey is { Length: > 0 } k ? Convert.FromBase64String(k) : Encoding.UTF8.GetBytes("epms-dev-fingerprint");
        var scope = tenant.HasTenant ? tenant.TenantId.ToString() : "-";
        ctx.Items[PrivatePaths.FingerprintItem] = Convert.ToHexString(HMACSHA256.HashData(secret, Encoding.UTF8.GetBytes($"{scope}|{ip}")))[..32];
        ctx.Connection.RemoteIpAddress = null;
        ctx.Connection.RemotePort = 0;
        ctx.Request.Headers.Remove("User-Agent");
        ctx.Request.Headers.Remove("X-Forwarded-For");
        ctx.Request.Headers.Remove("X-Real-IP");
        PrivatePaths.ScrubActivity(Activity.Current);
        ctx.Response.OnStarting(() => { PrivatePaths.ScrubActivity(Activity.Current); return Task.CompletedTask; });
        await next(ctx);
        PrivatePaths.ScrubActivity(Activity.Current);
    }
}

/// <summary>First in the pipeline: identity-less paths lose every credential (session cookies, bearer tokens, dev headers) before anything reads them.</summary>
internal sealed class IdentitylessIngressMiddleware(RequestDelegate next)
{
    private static readonly string[] CredentialHeaders = ["Authorization", "X-Dev-User", "X-Dev-Org", "X-Dev-Roles", "X-Dev-Permissions", "X-Api-Key"];

    public Task InvokeAsync(HttpContext ctx)
    {
        if (PrivatePaths.MatchIdentityless(ctx.Request.Path))
        {
            // A browser on the public page never sends these. A client that does is refused rather than silently stripped: an anonymous
            // channel must not appear to accept an identity (and a foreign tenant's token gets the same refusal as everywhere else).
            if (CredentialHeaders.Any(h => ctx.Request.Headers.ContainsKey(h)))
                throw new EpmsProblemException(400, "identity_not_accepted");
            var keep = ctx.Request.Cookies.Where(c => c.Key.StartsWith(PrivatePaths.KeepCookiePrefix, StringComparison.Ordinal))
                .Select(c => $"{c.Key}={Uri.EscapeDataString(c.Value)}").ToList();
            if (keep.Count == 0) ctx.Request.Headers.Remove("Cookie");
            else ctx.Request.Headers.Cookie = string.Join("; ", keep);
        }
        return next(ctx);
    }
}
