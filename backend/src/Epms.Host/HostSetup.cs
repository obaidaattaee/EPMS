using Microsoft.AspNetCore.HttpOverrides;
using System.Diagnostics;
using System.Globalization;
using Epms.Kernel;
using Epms.Kernel.Data;
using Epms.Kernel.Tenancy;
using Hangfire;
using Hangfire.Dashboard;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Localization;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using Npgsql;
using OpenSearch.Client;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using Scalar.AspNetCore;
using Serilog;
using StackExchange.Redis;

namespace Epms.Host;

internal static class HostSetup
{
    public static IServiceCollection AddEpmsHost(this IServiceCollection services, IConfiguration config, HostRole role)
    {
        services.AddOpenApi("v1", o => o.AddDocumentTransformer((doc, _, _) =>
        {
            doc.Info.Title = "EPMS API";
            doc.Info.Version = "v1";
            doc.Info.Description = "Enterprise Policy Management System. Errors use RFC 9457 Problem Details with a stable `code`.";
            return Task.CompletedTask;
        }));

        services.AddHttpClient("health", c => c.Timeout = TimeSpan.FromSeconds(3));
        services.AddSingleton<ReadinessCache>();
        services.AddHealthChecks()
            .AddCheck("live", () => HealthCheckResult.Healthy(), ["live"])
            .AddCheck<PostgresCheck>("postgres", tags: ["ready"])
            .AddCheck<ReadyCheck>("dependencies", tags: ["ready"]);

        services.AddOpenTelemetry()
            .ConfigureResource(r => r.AddService("epms-" + role.ToString().ToLowerInvariant()))
            .WithTracing(t => t
                .AddSource("Epms.Outbox", "Epms.Jobs", "Npgsql")
                .AddAspNetCoreInstrumentation(o =>
                {
                    o.Filter = ctx => !ctx.Request.Path.StartsWithSegments("/health");
                    // Private paths (speak-up, SDC-22): no client address or user agent on the span.
                    o.EnrichWithHttpRequest = (a, req) => { if (Epms.Kernel.Security.PrivatePaths.Match(req.Path)) Epms.Kernel.Security.PrivatePaths.ScrubActivity(a); };
                    o.EnrichWithHttpResponse = (a, res) => { if (Epms.Kernel.Security.PrivatePaths.Match(res.HttpContext.Request.Path)) Epms.Kernel.Security.PrivatePaths.ScrubActivity(a); };
                })
                .AddHttpClientInstrumentation()
                .AddNpgsql()
                .AddOtlpExporter())
            .WithMetrics(m => m
                .AddMeter(Epms.Kernel.Telemetry.KernelMetrics.MeterName, "Npgsql")
                .AddAspNetCoreInstrumentation()
                .AddHttpClientInstrumentation()
                .AddOtlpExporter());

        services.Configure<RequestLocalizationOptions>(o =>
        {
            var cultures = new[] { new CultureInfo("en"), new CultureInfo("ar") };
            o.DefaultRequestCulture = new RequestCulture("en");
            o.SupportedCultures = cultures;
            o.SupportedUICultures = cultures;
            o.RequestCultureProviders = [new AcceptLanguageHeaderRequestCultureProvider()];
        });
        return services;
    }

    public static WebApplication UseEpmsHost(this WebApplication app)
    {
        // Client IP and scheme from the ingress / dev proxy, trusted only from configured networks (the IP allow-list depends on it).
        var forwarded = new ForwardedHeadersOptions { ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto, ForwardLimit = 2 };
        forwarded.KnownIPNetworks.Clear();
        forwarded.KnownProxies.Clear();
        foreach (var cidr in (app.Configuration["Epms:TrustedProxies"] ?? "127.0.0.0/8,::1/128,10.0.0.0/8,172.16.0.0/12,192.168.0.0/16")
                     .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            forwarded.KnownIPNetworks.Add(System.Net.IPNetwork.Parse(cidr));
        app.UseForwardedHeaders(forwarded);
        app.UseRequestLocalization();
        app.Use(async (ctx, next) =>
        {
            // W3C trace context goes back to the client so the UI can show a copyable traceId (UI-04).
            ctx.Response.OnStarting(() =>
            {
                if (Activity.Current is { } a) ctx.Response.Headers["traceparent"] = a.Id;
                return Task.CompletedTask;
            });
            await next();
        });
        app.UseSerilogRequestLogging(o =>
        {
            o.MessageTemplate = "HTTP {RequestMethod} {RequestPath} responded {StatusCode} in {Elapsed:0.0} ms";
            o.EnrichDiagnosticContext = (diag, http) =>
            {
                // Path only (no query string: may hold signatures). No bodies, no PII (SDC-22).
                var tenant = http.RequestServices.GetService<ITenantContext>();
                if (tenant?.HasTenant == true) diag.Set("TenantId", tenant.TenantId);
                diag.Set("Module", http.Request.Path.Value?.Split('/', StringSplitOptions.RemoveEmptyEntries).ElementAtOrDefault(2) ?? "-");
            };
        });
        return app;
    }

    public static WebApplication MapEpmsHostEndpoints(this WebApplication app, HostRole role)
    {
        app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = c => c.Tags.Contains("live") });
        app.MapHealthChecks("/health/ready", new HealthCheckOptions
        {
            Predicate = c => c.Tags.Contains("ready"),
            ResponseWriter = async (ctx, report) =>
            {
                ctx.Response.ContentType = "application/json";
                await ctx.Response.WriteAsJsonAsync(new
                {
                    status = report.Status.ToString(),
                    checks = report.Entries.ToDictionary(e => e.Key, e => new
                    {
                        status = e.Value.Status.ToString(),
                        data = e.Value.Data,
                    }),
                });
            },
        });

        var docsOpen = app.Environment.IsDevelopment() || app.Configuration.GetValue<bool>("Epms:PublicDocs");
        if (docsOpen)
        {
            app.MapOpenApi("/openapi/{documentName}.json");
            app.MapScalarApiReference("/docs", o => o.WithTitle("EPMS API").WithOpenApiRoutePattern("/openapi/{documentName}.json"));
        }

        if (app.Environment.IsDevelopment() && role is HostRole.Worker or HostRole.All)
            app.MapHangfireDashboard("/hangfire", new DashboardOptions { Authorization = [new DevOnlyDashboardAuth()] });

        app.MapGet("/", () => Results.Redirect(docsOpen ? "/docs" : "/health/live")).ExcludeFromDescription();
        return app;
    }
}

internal sealed class PostgresCheck(AppDataSource source) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken ct = default)
    {
        await using var conn = await source.DataSource.OpenConnectionAsync(ct);
        await using var cmd = new NpgsqlCommand("SELECT 1", conn);
        await cmd.ExecuteScalarAsync(ct);
        return HealthCheckResult.Healthy();
    }
}

internal sealed class DevOnlyDashboardAuth : IDashboardAuthorizationFilter
{
    public bool Authorize(DashboardContext context) => true; // mapped in Development only
}

/// <summary>
/// Readiness: Valkey, S3 and Keycloak reachability (Postgres has its own check). OpenSearch is optional: when it is down the
/// result is Degraded (still HTTP 200, so the instance keeps taking traffic) and search answers from the database.
/// Probes run in parallel with a short timeout, and the result is cached briefly so frequent probes
/// (load balancers, k8s, load tests) never fan out to every dependency on each call.
/// </summary>
internal sealed class ReadyCheck(IConnectionMultiplexer redis, IOpenSearchClient search, IHttpClientFactory http,
    IOptions<KernelOptions> options, IConfiguration config, ReadinessCache cache, Epms.Kernel.Time.IClock clock,
    IWebHostEnvironment env) : IHealthCheck
{
    internal static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(2);
    /// <summary>Dependencies whose outage degrades the product but doesn't stop it.</summary>
    internal static readonly HashSet<string> Optional = ["opensearch"];

    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken ct = default) =>
        cache.GetAsync(clock.UtcNow, ProbeAllAsync);

    private async Task<HealthCheckResult> ProbeAllAsync()
    {
        using var cts = new CancellationTokenSource(ProbeTimeout);
        var client = http.CreateClient("health");
        var probes = new List<(string Name, Task<bool> Task)>
        {
            ("valkey", Guarded(async t => (await redis.GetDatabase().PingAsync().WaitAsync(t)) < ProbeTimeout, cts.Token)),
            ("opensearch", Guarded(async t => (await search.PingAsync(ct: t)).IsValid, cts.Token)),
            ("s3", Guarded(async t => (int)(await client.GetAsync(options.Value.Files.S3Endpoint, t)).StatusCode < 500, cts.Token)),
        };
        // With dev identity headers on (Development only) sign-in does not go through Keycloak, so it is not a dependency.
        if (config["Epms:KeycloakUrl"] is { Length: > 0 } kc && !(env.IsDevelopment() && options.Value.DevAuth))
            probes.Add(("keycloak", Guarded(async t => (await client.GetAsync(kc.TrimEnd('/') + "/realms/master", t)).IsSuccessStatusCode, cts.Token)));

        await Task.WhenAll(probes.Select(p => p.Task));
        var data = probes.ToDictionary(p => p.Name, p => (object)(p.Task.Result ? "up" : "down"));
        var required = probes.Where(p => !Optional.Contains(p.Name)).ToList();
        if (!required.All(p => p.Task.Result)) return HealthCheckResult.Unhealthy("not ready", data: data);
        return probes.All(p => p.Task.Result) ? HealthCheckResult.Healthy("ready", data) : HealthCheckResult.Degraded("ready without optional services", data: data);
    }

    private static async Task<bool> Guarded(Func<CancellationToken, Task<bool>> probe, CancellationToken ct)
    {
        try { return await probe(ct); }
        catch (Exception) { return false; }
    }
}

/// <summary>Single-flight cache for the readiness result.</summary>
internal sealed class ReadinessCache
{
    internal static readonly TimeSpan Ttl = TimeSpan.FromSeconds(5);
    private readonly SemaphoreSlim _gate = new(1, 1);
    private (DateTimeOffset At, HealthCheckResult Result)? _last;

    public async Task<HealthCheckResult> GetAsync(DateTimeOffset now, Func<Task<HealthCheckResult>> probe)
    {
        if (_last is { } l && now - l.At < Ttl) return l.Result;
        await _gate.WaitAsync();
        try
        {
            if (_last is { } again && now - again.At < Ttl) return again.Result;
            var result = await probe();
            _last = (now, result);
            return result;
        }
        finally { _gate.Release(); }
    }
}
