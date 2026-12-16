using System.Collections.Concurrent;
using System.Net.Http.Headers;
using Epms.Host;
using Epms.Kernel.Events;
using Epms.Kernel.Files;
using Epms.Kernel.Modules;
using Epms.Kernel.Tenancy;
using Epms.Kernel.Time;
using Hangfire;
using Hangfire.Common;
using Hangfire.States;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Testcontainers.PostgreSql;
using Testcontainers.Redis;

namespace Epms.Kernel.Tests.Integration;

/// <summary>Boots the real host against throwaway Postgres + Valkey containers, migrated and seeded.</summary>
public sealed class EpmsFixture : WebApplicationFactory<Program>, IAsyncLifetime
{
    private const string SuperPassword = "test-super";
    private readonly PostgreSqlContainer _pg = new PostgreSqlBuilder("postgres:17-alpine")
        .WithDatabase("epms").WithUsername("postgres").WithPassword(SuperPassword).Build();
    // Smaller machines (a shared ~6 GB Docker VM) can lower the search heap: EPMS_TEST_OPENSEARCH_HEAP=256m.
    private static readonly string OpenSearchHeap = Environment.GetEnvironmentVariable("EPMS_TEST_OPENSEARCH_HEAP") is { Length: > 0 } h ? $"-Xms{h} -Xmx{h}" : "-Xms512m -Xmx512m";
    private readonly RedisContainer _redis = new RedisBuilder("valkey/valkey:8-alpine").Build();
    // A throwaway single-node OpenSearch for the library index (M03 search, facets and visibility filters).
    private readonly IContainer _search = new ContainerBuilder("opensearchproject/opensearch:2")
        .WithEnvironment("discovery.type", "single-node").WithEnvironment("DISABLE_SECURITY_PLUGIN", "true")
        .WithEnvironment("DISABLE_INSTALL_DEMO_CONFIG", "true").WithEnvironment("OPENSEARCH_JAVA_OPTS", OpenSearchHeap)
        .WithPortBinding(9200, true)
        .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(r => r.ForPort(9200).ForPath("/_cluster/health")))
        .Build();

    // Gotenberg 8 for M04 exports and DOCX previews (Chromium + LibreOffice).
    private readonly IContainer _gotenberg = new ContainerBuilder("gotenberg/gotenberg:8")
        .WithPortBinding(3000, true)
        .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(r => r.ForPort(3000).ForPath("/health")))
        .Build();

    public MutableClock Clock { get; } = new();
    public InMemoryObjectStore Store { get; } = new();
    /// <summary>M18 anchors: a WORM store with the Object Lock contract (no overwrite, no delete before the lock date).</summary>
    public Epms.Modules.Aud.Application.InMemoryWormStore Worm { get; } = new();
    public CapturingJobClient Jobs { get; } = new();
    public CapturingLogSink Logs { get; } = new();
    /// <summary>Outgoing HR webhook requests (M10 disciplinary channel); answered 200 without leaving the test.</summary>
    public CapturedRequests Webhooks { get; } = new();
    public RecordingIdentityAdmin IdentityAdmin { get; } = new();
    public CapturingMail Mail { get; } = new();
    /// <summary>M20: outbound integration calls (webhooks, connectors) answered in memory, and a DNS table for the SSRF guard.</summary>
    public FakeOutbound Outbound { get; } = new();
    public IReadOnlyDictionary<string, string?> Settings { get; private set; } = new Dictionary<string, string?>();

    // The throwaway container has no TLS: skip the SSL request, which can stall through Docker Desktop's port proxy on Windows. "localhost"
    // resolves to ::1 first, and that proxy can hang instead of refusing, so use IPv4 directly.
    public string SuperConnectionString => new NpgsqlConnectionStringBuilder(_pg.GetConnectionString())
    {
        Host = V4(_pg.Hostname), SslMode = SslMode.Disable,
    }.ConnectionString;
    public string AppConnectionString => Role("epms_app", "test-app");
    public string MigratorConnectionString => Role("epms_migrator", "test-migrator");
    public TenantInfo Nour { get; private set; } = null!;
    public TenantInfo TestB { get; private set; } = null!;

    /// <summary>The container is ready inside Docker before Docker Desktop's port proxy forwards to it; wait until a real connection opens.</summary>
    private async Task WaitForPortProxyAsync()
    {
        var cs = new NpgsqlConnectionStringBuilder(SuperConnectionString) { Timeout = 5, Pooling = false }.ConnectionString;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await using var c = new NpgsqlConnection(cs);
                await c.OpenAsync();
                File.AppendAllText(Path.Combine(Path.GetTempPath(), "epms-fixture.log"), $"{DateTime.Now:O} pg open after {attempt} attempts, {sw.ElapsedMilliseconds} ms\n");
                return;
            }
            catch (NpgsqlException) when (sw.Elapsed < TimeSpan.FromMinutes(2))
            {
                await Task.Delay(500);
            }
        }
    }

    private static string V4(string hostOrConnection) => hostOrConnection.Replace("localhost", "127.0.0.1", StringComparison.Ordinal);

    private string Role(string user, string pw) =>
        new NpgsqlConnectionStringBuilder(SuperConnectionString) { Username = user, Password = pw }.ConnectionString;

    public async ValueTask InitializeAsync()
    {
        await Task.WhenAll(_pg.StartAsync(), _redis.StartAsync(), _search.StartAsync(), _gotenberg.StartAsync());
        await WaitForPortProxyAsync();
        Settings = new Dictionary<string, string?>
        {
            ["EPMS_ROLE"] = "api",
            ["ConnectionStrings:App"] = AppConnectionString,
            ["ConnectionStrings:Resolver"] = Role("epms_resolver", "test-resolver"),
            ["ConnectionStrings:Migrator"] = MigratorConnectionString,
            ["ConnectionStrings:Admin"] = SuperConnectionString,
            ["ConnectionStrings:Valkey"] = V4(_redis.GetConnectionString()),
            ["Epms:DevAuth"] = "true",
            ["Epms:Crypto:MasterKey"] = Convert.ToBase64String(new byte[32].Select((_, i) => (byte)(i + 1)).ToArray()),
            ["Epms:Crypto:UrlSigningKey"] = Convert.ToBase64String(new byte[32].Select((_, i) => (byte)(i + 7)).ToArray()),
            ["Epms:Files:PublicBaseUrl"] = "",
            ["Epms:Search:Url"] = $"http://{V4(_search.Hostname)}:{_search.GetMappedPublicPort(9200)}",
            ["Epms:Aut:GotenbergUrl"] = $"http://{V4(_gotenberg.Hostname)}:{_gotenberg.GetMappedPublicPort(3000)}",
            ["Epms:Aut:CollabSecret"] = Convert.ToBase64String(new byte[32].Select((_, i) => (byte)(i + 3)).ToArray()),
            ["Epms:Aut:InternalKey"] = "test-internal-key",
            ["OTEL_EXPORTER_OTLP_ENDPOINT"] = "http://127.0.0.1:1",
            // BFF on a fake IdP (FakeOidcClient); plain-HTTP cookies in tests.
            ["Epms:Oidc:Authority"] = "https://idp.test/realms/epms",
            ["Epms:Oidc:ClientSecret"] = "test-only",
            ["Epms:Oidc:SecureCookies"] = "false",
            ["Notifications:WebUrl"] = "https://{tenant}.epms.test",
            ["Notifications:WebhookSecrets:test"] = "test-hook-secret",
            ["Notifications:VerifiedDomains:0"] = "test-b.example",
            // M18: the demo packs are not generated during the shared seed (tests build their own).
            ["Epms:Audit:SeedDemoPacks"] = "false",
        };
        foreach (var (k, v) in Settings) Environment.SetEnvironmentVariable(k.Replace(":", "__"), v);

        var modules = Services.GetRequiredService<IReadOnlyList<IModule>>();
        var config = Services.GetRequiredService<Microsoft.Extensions.Configuration.IConfiguration>();
        await HostCommands.MigrateAsync(config, modules, NullLogger.Instance, CancellationToken.None);
        await HostCommands.SeedAsync(Services, config, modules, NullLogger.Instance, CancellationToken.None);
        var dir = Services.GetRequiredService<ITenantDirectoryReader>();
        Nour = (await dir.FindBySlugAsync("nour", CancellationToken.None))!;
        TestB = (await dir.FindBySlugAsync("test-b", CancellationToken.None))!;
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        foreach (var (k, v) in Settings) builder.UseSetting(k, v);
        builder.ConfigureServices(s =>
        {
            s.RemoveAll<IClock>();
            s.AddSingleton<IClock>(Clock);
            s.RemoveAll<IObjectStore>();
            s.AddSingleton<IObjectStore>(Store);
            s.RemoveAll<Epms.Modules.Aud.Application.IWormStore>();
            s.AddSingleton<Epms.Modules.Aud.Application.IWormStore>(Worm);
            s.RemoveAll<IMalwareScanner>();
            s.AddSingleton<IMalwareScanner, EicarScanner>();
            s.RemoveAll<IBackgroundJobClient>();
            s.AddSingleton<IBackgroundJobClient>(Jobs);
            s.AddSingleton<Serilog.Core.ILogEventSink>(Logs);
            s.RemoveAll<Epms.Modules.Iam.Infrastructure.OidcClient>();
            s.AddSingleton<Epms.Modules.Iam.Infrastructure.OidcClient, FakeOidcClient>();
            s.RemoveAll<Epms.Modules.Iam.Application.IIdentityAdmin>();
            s.AddSingleton<Epms.Modules.Iam.Application.IIdentityAdmin>(IdentityAdmin);
            s.RemoveAll<Epms.Modules.Notifications.Application.IEmailTransport>();
            s.AddSingleton<Epms.Modules.Notifications.Application.IEmailTransport>(Mail);
            // M12: a controllable My Tasks source (slow / failing) for the partial-feed tests.
            s.AddScoped<Epms.Kernel.Tasks.ITaskSource, ProbeTaskSource>();
            s.AddHttpClient("att-webhook").ConfigurePrimaryHttpMessageHandler(() => new CapturingHandler(Webhooks));
            s.RemoveAll<Epms.Modules.Int.Application.IOutboundHandlerFactory>();
            s.AddSingleton<Epms.Modules.Int.Application.IOutboundHandlerFactory>(Outbound);
            s.RemoveAll<Epms.Modules.Int.Application.IDnsResolver>();
            s.AddSingleton<Epms.Modules.Int.Application.IDnsResolver>(Outbound);
        });
    }

    /// <summary>HTTP client for a tenant host with a dev identity.</summary>
    public HttpClient Client(string tenant = "nour", string? user = "u06", string? roles = null, string? org = null, string? lang = null)
    {
        var c = CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri($"http://{tenant}.localhost"), AllowAutoRedirect = false });
        if (user is not null) c.DefaultRequestHeaders.Add("X-Dev-User", user);
        if (roles is not null) c.DefaultRequestHeaders.Add("X-Dev-Roles", roles);
        if (org is not null) c.DefaultRequestHeaders.Add("X-Dev-Org", org);
        if (lang is not null) c.DefaultRequestHeaders.AcceptLanguage.Add(new StringWithQualityHeaderValue(lang));
        return c;
    }

    public Task<AsyncServiceScope> TenantScope(TenantInfo t) =>
        Services.GetRequiredService<ITenantScopeFactory>().CreateAsync(t.Id, "test", CancellationToken.None);

    /// <summary>Runs every captured background job (as the worker would), repeating until the queue is empty.</summary>
    public async Task DrainJobsAsync()
    {
        for (var guard = 0; guard < 1000 && Jobs.Pending.TryDequeue(out var job); guard++)
        {
            await using var scope = Services.CreateAsyncScope();
            var target = scope.ServiceProvider.GetRequiredService(job.Type);
            await (Task)job.Method.Invoke(target, job.Args.ToArray())!;
        }
    }

    public async Task<long> ScalarAsync(string sql, Guid? tenant = null, string? cs = null)
    {
        await using var conn = new NpgsqlConnection(cs ?? SuperConnectionString);
        await conn.OpenAsync();
        if (tenant is not null)
        {
            await using var set = new NpgsqlCommand($"SELECT set_config('app.tenant_id', '{tenant}', false)", conn);
            await set.ExecuteNonQueryAsync();
        }
        await using var cmd = new NpgsqlCommand(sql, conn);
        return Convert.ToInt64(await cmd.ExecuteScalarAsync());
    }

    public new async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        await _pg.DisposeAsync();
        await _redis.DisposeAsync();
        await _search.DisposeAsync();
        await _gotenberg.DisposeAsync();
    }
}

[CollectionDefinition("epms")]
public sealed class EpmsCollection : ICollectionFixture<EpmsFixture>;

public sealed class MutableClock : IClock
{
    public TimeSpan Offset { get; set; }
    public DateTimeOffset UtcNow => DateTimeOffset.UtcNow + Offset;
}

public sealed class InMemoryObjectStore : IObjectStore
{
    public ConcurrentDictionary<string, byte[]> Objects { get; } = new();
    public Task PutAsync(string key, byte[] content, CancellationToken ct) { Objects[key] = content; return Task.CompletedTask; }
    public Task<byte[]?> GetAsync(string key, CancellationToken ct) => Task.FromResult(Objects.TryGetValue(key, out var v) ? v : null);
    public Task DeleteAsync(string key, CancellationToken ct) { Objects.TryRemove(key, out _); return Task.CompletedTask; }
}

/// <summary>Flags the standard EICAR test string like ClamAV does.</summary>
public sealed class EicarScanner : IMalwareScanner
{
    public const string Eicar = @"X5O!P%@AP[4\PZX54(P^)7CC)7}$EICAR-STANDARD-ANTIVIRUS-TEST-FILE!$H+H*";
    public Task<ScanResult> ScanAsync(byte[] content, CancellationToken ct) =>
        Task.FromResult(System.Text.Encoding.ASCII.GetString(content).Contains(Eicar) ? new ScanResult(false, "Eicar-Signature") : new ScanResult(true, null));
}

/// <summary>Captures Hangfire jobs so tests run them deterministically (the worker isn't started in tests).</summary>
public sealed class CapturingJobClient : IBackgroundJobClient
{
    public ConcurrentQueue<Job> Pending { get; } = new();
    public string Create(Job job, IState state) { Pending.Enqueue(job); return Guid.NewGuid().ToString(); }
    public bool ChangeState(string jobId, IState state, string expectedState) => true;
}

/// <summary>Keeps every log event the host writes, rendered as the JSON console formatter would.</summary>
public sealed class CapturingLogSink : Serilog.Core.ILogEventSink
{
    private readonly Serilog.Formatting.Compact.RenderedCompactJsonFormatter _formatter = new();
    public ConcurrentQueue<(Serilog.Events.LogEvent Event, string Json)> Events { get; } = new();

    public void Emit(Serilog.Events.LogEvent logEvent)
    {
        using var w = new StringWriter();
        _formatter.Format(logEvent, w);
        Events.Enqueue((logEvent, w.ToString()));
    }
}

/// <summary>Stands in for Keycloak's admin API: records what would be pushed, and can be told to refuse.</summary>
/// <summary>E-mail transport that records instead of sending (M07). <see cref="Fail"/> makes the next sends fail (transient unless permanent).</summary>
public sealed class CapturingMail : Epms.Modules.Notifications.Application.IEmailTransport
{
    public ConcurrentQueue<Epms.Modules.Notifications.Application.OutgoingEmail> Sent { get; } = new();
    public Func<Epms.Modules.Notifications.Application.OutgoingEmail, bool>? Fail { get; set; }
    public string Provider => "smtp";

    public Task<Epms.Modules.Notifications.Contracts.ChannelSendResult> SendAsync(Epms.Modules.Notifications.Application.OutgoingEmail email, CancellationToken ct)
    {
        if (Fail?.Invoke(email) == true) return Task.FromResult(new Epms.Modules.Notifications.Contracts.ChannelSendResult(false, null, "SocketException"));
        Sent.Enqueue(email);
        return Task.FromResult(new Epms.Modules.Notifications.Contracts.ChannelSendResult(true, email.MessageId));
    }

    public IReadOnlyList<Epms.Modules.Notifications.Application.OutgoingEmail> To(string address) => [.. Sent.Where(m => m.To == address)];
}

public sealed class RecordingIdentityAdmin : Epms.Modules.Iam.Application.IIdentityAdmin
{
    public ConcurrentQueue<string> Calls { get; } = new();
    public bool Refuse { get; set; }

    private Task Record(string call)
    {
        if (Refuse) throw new Epms.Kernel.Api.EpmsProblemException(502, "identity_provider_unavailable");
        Calls.Enqueue(call);
        return Task.CompletedTask;
    }

    public Task ApplySecurityPolicyAsync(Epms.Modules.Iam.Domain.SecurityPolicy policy, IReadOnlyList<string> enrolTotp, CancellationToken ct) =>
        Record($"policy:v{policy.Version}:mfa={policy.MfaRequiredLocal}:enrol={enrolTotp.Count}");
    public Task UpsertIdentityProviderAsync(Epms.Modules.Iam.Domain.IdpConnection idp, Epms.Modules.Iam.Application.SaveIdpRequest request, CancellationToken ct) =>
        Record($"idp:{idp.KeycloakAlias}");
    public Task SetIdentityProviderEnabledAsync(string alias, bool enabled, CancellationToken ct) => Record($"idp-enabled:{alias}:{enabled}");
    public Task InviteAsync(Epms.Modules.Iam.Application.InviteIdentity i, CancellationToken ct) =>
        Record($"invite:{i.Email}:{i.FirstName}|{i.LastName}:{i.Locale}:totp={i.RequireTotp}");
    public async Task<Epms.Modules.Iam.Application.MfaResetResult> ResetMfaAsync(string email, CancellationToken ct)
    {
        await Record($"mfa-reset:{email}");
        return SharedAccounts.Contains(email) ? Epms.Modules.Iam.Application.MfaResetResult.SharedAccount : Epms.Modules.Iam.Application.MfaResetResult.Reset;
    }
    /// <summary>E-mails whose Keycloak account another tenant also uses.</summary>
    public ConcurrentBag<string> SharedAccounts { get; } = [];
}

public sealed record CapturedRequest(string Url, string Body, IReadOnlyDictionary<string, string> Headers);

public sealed class CapturedRequests
{
    private readonly System.Collections.Concurrent.ConcurrentQueue<CapturedRequest> _items = new();
    public IReadOnlyList<CapturedRequest> Items => [.. _items];
    internal void Add(CapturedRequest r) => _items.Enqueue(r);
}

/// <summary>Records each request and answers 200 (a new handler per client lifetime; the store is shared).</summary>
public sealed class CapturingHandler(CapturedRequests store) : HttpMessageHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct);
        store.Add(new CapturedRequest(request.RequestUri!.ToString(), body,
            request.Headers.ToDictionary(h => h.Key, h => string.Join(",", h.Value), StringComparer.OrdinalIgnoreCase)));
        return new HttpResponseMessage(System.Net.HttpStatusCode.OK);
    }
}
