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
        services.AddHealthChecks()
            .AddCheck("live", () => HealthCheckResult.Healthy(), ["live"])
            .AddCheck<PostgresCheck>("postgres", tags: ["ready"])
            .AddCheck<ReadyCheck>("dependencies", tags: ["ready"]);

        services.AddOpenTelemetry()
            .ConfigureResource(r => r.AddService("epms-" + role.ToString().ToLowerInvariant()))
            .WithTracing(t => t
                .AddSource("Epms.Outbox", "Epms.Jobs", "Npgsql")
                .AddAspNetCoreInstrumentation(o => o.Filter = ctx => !ctx.Request.Path.StartsWithSegments("/health"))
                .AddHttpClientInstrumentation()
                .AddNpgsql()
                .AddOtlpExporter())
            .WithMetrics(m => m
                .AddMeter("Epms", "Npgsql")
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

/// <summary>Readiness: Valkey, OpenSearch, S3 and Keycloak reachability (Postgres has its own check).</summary>
internal sealed class ReadyCheck(IConnectionMultiplexer redis, IOpenSearchClient search, IHttpClientFactory http,
    IOptions<KernelOptions> options, IConfiguration config) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken ct = default)
    {
        var data = new Dictionary<string, object>();
        var ok = true;

        async Task Probe(string name, Func<Task<bool>> f)
        {
            try { var r = await f(); data[name] = r ? "up" : "down"; ok &= r; }
            catch (Exception e) { data[name] = "down: " + e.GetType().Name; ok = false; }
        }

        var client = http.CreateClient("health");
        await Probe("valkey", async () => (await redis.GetDatabase().PingAsync()) < TimeSpan.FromSeconds(2));
        await Probe("opensearch", async () => (await search.PingAsync(ct: ct)).IsValid);
        await Probe("s3", async () => (int)(await client.GetAsync(options.Value.Files.S3Endpoint, ct)).StatusCode < 500);
        if (config["Epms:KeycloakUrl"] is { Length: > 0 } kc)
            await Probe("keycloak", async () => (await client.GetAsync(kc.TrimEnd('/') + "/realms/master", ct)).IsSuccessStatusCode);

        return ok ? HealthCheckResult.Healthy("ready", data) : HealthCheckResult.Unhealthy("not ready", data: data);
    }
}
