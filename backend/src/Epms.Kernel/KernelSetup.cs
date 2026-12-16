using Amazon.Runtime;
using Amazon.S3;
using Epms.Kernel.Ai;
using Epms.Kernel.Api;
using Epms.Kernel.Audit;
using Epms.Kernel.Data;
using Epms.Kernel.Events;
using Epms.Kernel.Files;
using Epms.Kernel.Flags;
using Epms.Kernel.Imports;
using Epms.Kernel.Modules;
using Epms.Kernel.Notifications;
using Epms.Kernel.Search;
using Epms.Kernel.Security;
using Epms.Kernel.Tenancy;
using Epms.Kernel.Time;
using Hangfire;
using Hangfire.PostgreSql;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Npgsql;
using OpenSearch.Client;
using StackExchange.Redis;

namespace Epms.Kernel;

public enum HostRole { Api, Worker, All }

public static class KernelSetup
{
    /// <summary>Registers every kernel service, the modules, and (for worker roles) the background machinery.</summary>
    public static IServiceCollection AddEpmsKernel(this IServiceCollection services, IConfiguration config,
        IReadOnlyList<IModule> modules, HostRole role)
    {
        services.Configure<KernelOptions>(config.GetSection(KernelOptions.Section));
        services.AddSingleton(modules);
        services.AddHttpContextAccessor();
        services.TryAddSingleton(TimeProvider.System);
        services.AddProblemDetails();
        services.AddExceptionHandler<ProblemExceptionHandler>();

        // Data sources: app (RLS applies), resolver (kernel.tenant only)
        // Pool caps keep bursts queueing in the pool instead of exhausting Postgres max_connections (default 100), which the app pool,
        // the resolver pool and the Hangfire storage share. A "Maximum Pool Size" in the connection string wins.
        services.AddSingleton(_ => new AppDataSource(BuildDataSource(config.GetConnectionString("App"), config.GetValue("Database:AppMaxPoolSize", 50))));
        services.AddSingleton(_ => new ResolverDataSource(BuildDataSource(config.GetConnectionString("Resolver"), config.GetValue("Database:ResolverMaxPoolSize", 10))));
        services.AddScoped<DbSession>();
        services.AddScoped<TenantConnections>();
        services.AddScoped<IUnitOfWork, UnitOfWork>();

        // Tenancy & security
        services.AddScoped<ITenantContext, TenantContext>();
        services.AddSingleton<ITenantDirectoryReader, TenantDirectoryReader>();
        services.AddSingleton<ITenantScopeFactory, TenantScopeFactory>();
        services.AddSingleton(_ => RoleTemplates.Load());
        services.AddScoped<CurrentUser>();
        services.TryAddScoped<IPrincipalResolver, TemplatePrincipalResolver>(); // replaced by the identity module
        services.AddScoped<ICurrentUser>(sp => sp.GetRequiredService<CurrentUser>());
        services.AddScoped<IPermissionService, PermissionService>();
        // M19 replaces these: plan quotas, TEN-09 grants and operator principals (kernel defaults: unlimited, no operator access).
        services.TryAddScoped<IPlanEntitlements, UnlimitedEntitlements>();
        services.TryAddScoped<IOperatorAccessGrant, NoOperatorGrants>();
        services.TryAddScoped<IOperatorPrincipalResolver, NoOperatorPrincipals>();
        services.TryAddScoped<IElevatedAccessService, NoElevatedAccess>(); // replaced by M18

        // Audit & outbox (both are pre-commit hooks of the unit of work)
        services.AddScoped<PrivacyScope>();
        services.AddScoped<AuditWriter>();
        services.AddScoped<IAuditWriter>(sp => sp.GetRequiredService<AuditWriter>());
        services.AddScoped<IAuditBackfill>(sp => sp.GetRequiredService<AuditWriter>());
        services.AddScoped<IPreCommitHook>(sp => sp.GetRequiredService<AuditWriter>());
        services.AddScoped<IAuditChainVerifier, AuditChainVerifier>();
        services.AddScoped<Outbox>();
        services.AddScoped<IOutbox>(sp => sp.GetRequiredService<Outbox>());
        services.AddScoped<IPreCommitHook>(sp => sp.GetRequiredService<Outbox>());

        // Time, flags, notifications, AI
        services.AddSingleton<IClock, SystemClock>();
        services.AddSingleton<IWorkingDayProvider, StubWorkingDayProvider>();
        services.AddScoped<ICalendar, TenantCalendar>();
        services.AddScoped<IFeatureFlags, FeatureFlags>();
        services.AddScoped<INotifier, LogNotifier>();
        services.AddSingleton<IAiGateway, DisabledAiGateway>();

        // Cache / rate limit (Valkey)
        services.AddSingleton<IConnectionMultiplexer>(_ =>
        {
            var o = ConfigurationOptions.Parse(config.GetConnectionString("Valkey") ?? "localhost:6379");
            o.AbortOnConnectFail = false;
            o.ConnectTimeout = 2000;
            return ConnectionMultiplexer.Connect(o);
        });
        services.AddScoped<ITenantCache, ValkeyTenantCache>();

        // Files
        services.AddSingleton<IAmazonS3>(sp =>
        {
            var f = sp.GetRequiredService<IOptions<KernelOptions>>().Value.Files;
            return new AmazonS3Client(new BasicAWSCredentials(f.S3AccessKey, f.S3SecretKey),
                new AmazonS3Config { ServiceURL = f.S3Endpoint, ForcePathStyle = true, AuthenticationRegion = "us-east-1" });
        });
        services.AddSingleton<IObjectStore, S3ObjectStore>();
        services.AddSingleton<IMalwareScanner, ClamAvScanner>();
        services.AddSingleton<IMetadataScrubber, MetadataScrubber>();
        services.AddSingleton<UrlSigner>();
        services.AddScoped<ITenantKeyring, TenantKeyring>();
        services.AddScoped<IFileService, FileService>();
        services.AddScoped<FileScanJob>();

        // Search
        services.AddSingleton<IOpenSearchClient>(sp =>
        {
            var s = sp.GetRequiredService<IOptions<KernelOptions>>().Value.Search;
            return new OpenSearchClient(new ConnectionSettings(new Uri(s.Url)).DefaultMappingFor<SearchDocument>(m => m.IdProperty(d => d.Id))
                .RequestTimeout(TimeSpan.FromSeconds(10)));
        });
        services.AddScoped<ISearchPrincipalProvider, DefaultSearchPrincipalProvider>();
        services.AddScoped<OpenSearchService>();
        services.AddScoped<ISearchIndexer>(sp => sp.GetRequiredService<OpenSearchService>());
        services.AddScoped<ISearchQuery>(sp => sp.GetRequiredService<OpenSearchService>());

        // Imports
        services.AddScoped<IImportPipeline, ImportPipeline>();
        services.AddScoped<Tasks.ITaskFeed, Tasks.TaskFeed>();
        services.AddScoped<ImportContext>();
        services.AddScoped<ImportCommitJob>();

        // Events & jobs
        var registry = new EventRegistry();
        services.AddSingleton(registry);
        services.AddSingleton<RecurringJobRegistry>();
        services.AddSingleton<IJobScheduler, JobScheduler>();
        services.AddScoped<EventHandlerJob>();
        services.AddScoped<TenantJobRunner>();
        services.AddHangfire((sp, h) => h
            .SetDataCompatibilityLevel(CompatibilityLevel.Version_180)
            .UseSimpleAssemblyNameTypeSerializer()
            .UseRecommendedSerializerSettings()
            .UsePostgreSqlStorage(o => o.UseNpgsqlConnection(Capped(config.GetConnectionString("App"), config.GetValue("Database:JobsMaxPoolSize", 20))),
                new PostgreSqlStorageOptions { PrepareSchemaIfNecessary = false, SchemaName = "hangfire", QueuePollInterval = TimeSpan.FromSeconds(1) }));

        foreach (var m in modules)
        {
            m.AddServices(services, config);
            m.RegisterEvents(registry);
        }

        if (role is HostRole.Worker or HostRole.All)
        {
            services.AddHangfireServer(o => { o.WorkerCount = Math.Max(4, Environment.ProcessorCount); o.SchedulePollingInterval = TimeSpan.FromSeconds(1); });
            services.AddHostedService<OutboxDispatcher>();
            services.AddHostedService<RecurringJobReconciler>();
            services.AddHostedService<Telemetry.JobQueueGauges>();
        }

        foreach (var h in registry.AllHandlerTypes) services.TryAddScoped(h);
        return services;
    }

    private static string Capped(string? cs, int max) =>
        cs is null || cs.Contains("Pool Size", StringComparison.OrdinalIgnoreCase) ? cs ?? "" : new NpgsqlConnectionStringBuilder(cs) { MaxPoolSize = max }.ConnectionString;

    private static NpgsqlDataSource BuildDataSource(string? cs, int defaultMaxPoolSize)
    {
        var b = new NpgsqlDataSourceBuilder(cs ?? throw new InvalidOperationException("Missing connection string."));
        if (!cs.Contains("Pool Size", StringComparison.OrdinalIgnoreCase)) b.ConnectionStringBuilder.MaxPoolSize = defaultMaxPoolSize;
        b.EnableDynamicJson();
        return b.Build();
    }

    /// <summary>Middleware order: errors → dev identity → identity sources (BFF session) → tenant (ARC-01) → principal → guards (IP, CSRF) → privacy (private paths drop IP/UA) → rate limit → idempotency.</summary>
    public static WebApplication UseEpmsKernel(this WebApplication app)
    {
        app.UseExceptionHandler();
        app.UseMiddleware<IdentitylessIngressMiddleware>();
        app.UseMiddleware<DevAuthMiddleware>();
        app.UseMiddleware<IdentitySourceMiddleware>();
        app.UseMiddleware<TenantResolutionMiddleware>();
        app.UseMiddleware<PrincipalMiddleware>();
        app.UseMiddleware<ReadAuditMiddleware>();
        app.UseMiddleware<RequestGuardMiddleware>();
        app.UseMiddleware<PrivacyMiddleware>();
        app.UseMiddleware<RateLimitMiddleware>();
        app.UseMiddleware<IdempotencyMiddleware>();

        var devAuth = app.Environment.IsDevelopment() && app.Services.GetRequiredService<IOptions<KernelOptions>>().Value.DevAuth;
        KernelEndpoints.Map(app, devAuth);
        foreach (var m in app.Services.GetRequiredService<IReadOnlyList<IModule>>()) m.MapEndpoints(app);

        app.Services.GetRequiredService<IJobScheduler>().RecurringPerTenant<IdempotencyPurgeJob>("kernel.idempotency-purge", "17 * * * *");
        return app;
    }
}

/// <summary>Deletes idempotency keys older than 24 h (per tenant, hourly).</summary>
public sealed class IdempotencyPurgeJob(DbSession session) : ITenantJob
{
    public async Task RunAsync(TenantJobContext context, CancellationToken ct)
    {
        var conn = await session.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand("DELETE FROM kernel.idempotency_key WHERE created_at < now() - interval '24 hours'", conn);
        await cmd.ExecuteNonQueryAsync(ct);
    }
}
