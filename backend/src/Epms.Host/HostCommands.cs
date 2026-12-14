using Epms.Kernel.Data;
using Epms.Kernel.Events;
using Epms.Kernel.Flags;
using Epms.Kernel.Modules;
using Epms.Kernel.Tenancy;
using Hangfire.PostgreSql;
using Npgsql;

namespace Epms.Host;

/// <summary>`dotnet run -- migrate` (roles + schema) and `dotnet run -- seed` (idempotent seed tenants).</summary>
internal static class HostCommands
{
    public static async Task RunAsync(string command, WebApplication app, IReadOnlyList<IModule> modules)
    {
        var log = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("epms");
        var config = app.Configuration;
        var ct = CancellationToken.None;
        switch (command)
        {
            case "migrate":
                await MigrateAsync(config, modules, log, ct);
                break;
            case "seed":
                await MigrateAsync(config, modules, log, ct);
                await SeedAsync(app.Services, config, modules, log, ct);
                break;
        }
    }

    internal static async Task MigrateAsync(IConfiguration config, IReadOnlyList<IModule> modules, ILogger log, CancellationToken ct)
    {
        var migratorCs = config.GetConnectionString("Migrator") ?? throw new InvalidOperationException("ConnectionStrings:Migrator missing.");
        if (config.GetConnectionString("Admin") is { Length: > 0 } admin)
        {
            var db = new NpgsqlConnectionStringBuilder(migratorCs).Database!;
            await Migrator.BootstrapRolesAsync(admin, db, new DbRolePasswords(
                new NpgsqlConnectionStringBuilder(migratorCs).Password!,
                new NpgsqlConnectionStringBuilder(config.GetConnectionString("App")).Password!,
                new NpgsqlConnectionStringBuilder(config.GetConnectionString("Resolver")).Password!), log, ct);
        }
        await Migrator.MigrateAsync(migratorCs, modules, log, ct);
        await using (var conn = new NpgsqlConnection(migratorCs))
        {
            await conn.OpenAsync(ct);
            PostgreSqlObjectsInstaller.Install(conn, "hangfire");
        }
        await Migrator.GrantHangfireAsync(migratorCs, ct);
        log.LogInformation("Migrations complete");
    }

    internal static readonly (string Slug, string NameEn, string NameAr)[] SeedTenants =
    [
        ("nour", "Nour Holding Co.", "شركة نور القابضة"),
        ("test-b", "Test Tenant B", "الجهة التجريبية ب"),
    ];

    internal static async Task SeedAsync(IServiceProvider services, IConfiguration config, IReadOnlyList<IModule> modules, ILogger log, CancellationToken ct)
    {
        // Tenants are inserted by the migrator (the app role can't write kernel.tenant).
        await using (var conn = new NpgsqlConnection(config.GetConnectionString("Migrator")))
        {
            await conn.OpenAsync(ct);
            foreach (var (slug, en, ar) in SeedTenants)
            {
                await using var cmd = new NpgsqlCommand("""
                    INSERT INTO kernel.tenant (id, slug, name_en, name_ar, region, edition, status, time_zone, default_language)
                    VALUES ($1, $2, $3, $4, 'ksa', 'shared', 'active', 'Asia/Riyadh', 'en')
                    ON CONFLICT (slug) DO NOTHING
                    """, conn);
                cmd.Parameters.Add(new NpgsqlParameter { Value = Guid.CreateVersion7() });
                cmd.Parameters.Add(new NpgsqlParameter { Value = slug });
                cmd.Parameters.Add(new NpgsqlParameter { Value = en });
                cmd.Parameters.Add(new NpgsqlParameter { Value = ar });
                await cmd.ExecuteNonQueryAsync(ct);
            }
        }

        var directory = services.GetRequiredService<ITenantDirectoryReader>();
        var scopes = services.GetRequiredService<ITenantScopeFactory>();
        foreach (var t in await directory.ListActiveAsync(ct))
        {
            await using var scope = await scopes.CreateAsync(t.Id, "seed", ct);
            var sp = scope.ServiceProvider;
            var session = sp.GetRequiredService<DbSession>();
            var conn = await session.OpenAsync(ct);
            // Flags: kernel.sample (dev) and exceptions (in every plan by default) on, the rest off.
            foreach (var (key, on) in new[] { (KernelFlags.Sample, true), (KernelFlags.AiAssistant, false), (KernelFlags.Exceptions, true), ("ai.mapping", true), ("violations", true) })
            {
                await using var cmd = new NpgsqlCommand("""
                    INSERT INTO kernel.feature_flag (tenant_id, key, enabled, source) VALUES ($1, $2, $3, 'override')
                    ON CONFLICT (tenant_id, key) DO NOTHING
                    """, conn);
                cmd.Parameters.Add(new NpgsqlParameter { Value = t.Id });
                cmd.Parameters.Add(new NpgsqlParameter { Value = key });
                cmd.Parameters.Add(new NpgsqlParameter { Value = on });
                await cmd.ExecuteNonQueryAsync(ct);
            }
            foreach (var m in modules) await m.SeedAsync(sp, t, ct);
            log.LogInformation("Seeded tenant {Tenant}", t.Slug);
        }
    }
}
