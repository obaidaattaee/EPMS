using System.Reflection;
using Epms.Kernel.Modules;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Epms.Kernel.Data;

public sealed record DbRolePasswords(string Migrator, string App, string Resolver);

/// <summary>
/// SQL-first migrations (decision log: RLS, triggers, grants and roles are SQL anyway). Each module embeds
/// Migrations/NNNN_name.sql; scripts run once, in order (kernel first), as epms_migrator, tracked in
/// epms_meta.schema_migrations. Scripts must be expand/contract-safe (SDC-18).
/// </summary>
public static class Migrator
{
    /// <summary>Creates the Postgres roles if missing (needs a superuser/admin connection). Local and CI only.</summary>
    public static async Task BootstrapRolesAsync(string adminConnectionString, string database, DbRolePasswords pw, ILogger log, CancellationToken ct)
    {
        await using var conn = new NpgsqlConnection(adminConnectionString);
        await conn.OpenAsync(ct);
        foreach (var (role, password, extra) in new[]
                 {
                     ("epms_migrator", pw.Migrator, "NOBYPASSRLS"),
                     ("epms_app", pw.App, "NOBYPASSRLS"),
                     ("epms_resolver", pw.Resolver, "NOBYPASSRLS"),
                 })
        {
            // Role names are constants; the password is a bound parameter, quoted server-side with format(%L).
            await using (var set = new NpgsqlCommand("SELECT set_config('epms.bootstrap_pw', $1, false)", conn))
            {
                set.Parameters.Add(new NpgsqlParameter { Value = password });
                await set.ExecuteNonQueryAsync(ct);
            }
            await using var cmd = new NpgsqlCommand($"""
                DO $do$
                BEGIN
                    IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = '{role}') THEN
                        EXECUTE format('CREATE ROLE {role} LOGIN {extra} PASSWORD %L', current_setting('epms.bootstrap_pw'));
                    ELSE
                        EXECUTE format('ALTER ROLE {role} WITH LOGIN {extra} PASSWORD %L', current_setting('epms.bootstrap_pw'));
                    END IF;
                END $do$;
                SELECT set_config('epms.bootstrap_pw', '', false);
                """, conn);
            await cmd.ExecuteNonQueryAsync(ct);
        }
        var db = new NpgsqlCommandBuilder().QuoteIdentifier(database);
        await using (var grants = new NpgsqlCommand($"""
            GRANT CONNECT ON DATABASE {db} TO epms_app, epms_resolver, epms_migrator;
            GRANT CREATE ON DATABASE {db} TO epms_migrator;
            REVOKE CREATE ON SCHEMA public FROM PUBLIC;
            GRANT USAGE, CREATE ON SCHEMA public TO epms_migrator;
            GRANT USAGE ON SCHEMA public TO epms_app;
            """, conn))
            await grants.ExecuteNonQueryAsync(ct);
        // M19 tenant purge (TEN-08): kernel.purge_tenant runs as the owner with triggers in replica mode, so immutability guards don't block
        // deleting a terminated tenant's rows. Production DBAs grant the same (docs/runbooks/tenant-purge.md).
        await using (var purge = new NpgsqlCommand("GRANT SET ON PARAMETER session_replication_role TO epms_migrator", conn))
            await purge.ExecuteNonQueryAsync(ct);
        log.LogInformation("Database roles ensured");
    }

    public static async Task MigrateAsync(string migratorConnectionString, IEnumerable<IModule> modules, ILogger log, CancellationToken ct)
    {
        await using var conn = new NpgsqlConnection(migratorConnectionString);
        await conn.OpenAsync(ct);
        await using (var meta = new NpgsqlCommand("""
            CREATE SCHEMA IF NOT EXISTS epms_meta;
            CREATE TABLE IF NOT EXISTS epms_meta.schema_migrations (id text PRIMARY KEY, applied_at timestamptz NOT NULL DEFAULT now());
            """, conn))
            await meta.ExecuteNonQueryAsync(ct);

        // Serialise concurrent migrators (e.g. several pods).
        await using (var lk = new NpgsqlCommand("SELECT pg_advisory_lock(727001)", conn)) await lk.ExecuteNonQueryAsync(ct);
        try
        {
            var applied = new HashSet<string>();
            await using (var q = new NpgsqlCommand("SELECT id FROM epms_meta.schema_migrations", conn))
            await using (var r = await q.ExecuteReaderAsync(ct))
                while (await r.ReadAsync(ct)) applied.Add(r.GetString(0));

            var sources = new List<(string Module, Assembly Asm)> { ("kernel", typeof(Migrator).Assembly) };
            sources.AddRange(modules.Select(m => (m.Key, m.MigrationsAssembly)));
            foreach (var (module, asm) in sources)
            foreach (var name in asm.GetManifestResourceNames()
                         .Where(n => n.Contains(".Migrations.") && n.EndsWith(".sql")).Order(StringComparer.Ordinal))
            {
                var id = $"{module}:{name[(name.IndexOf(".Migrations.", StringComparison.Ordinal) + 12)..]}";
                if (applied.Contains(id)) continue;
                await using var stream = asm.GetManifestResourceStream(name)!;
                var sql = await new StreamReader(stream).ReadToEndAsync(ct);
                await using var tx = await conn.BeginTransactionAsync(ct);
                await using (var cmd = new NpgsqlCommand(sql, conn, tx)) await cmd.ExecuteNonQueryAsync(ct);
                await using (var mark = new NpgsqlCommand("INSERT INTO epms_meta.schema_migrations (id) VALUES ($1)", conn, tx))
                {
                    mark.Parameters.Add(new NpgsqlParameter { Value = id });
                    await mark.ExecuteNonQueryAsync(ct);
                }
                await tx.CommitAsync(ct);
                log.LogInformation("Applied migration {Migration}", id);
            }
        }
        finally
        {
            await using var ul = new NpgsqlCommand("SELECT pg_advisory_unlock(727001)", conn);
            await ul.ExecuteNonQueryAsync(CancellationToken.None);
        }
    }

    /// <summary>Hangfire's schema is created by the migrator; the app role gets DML only.</summary>
    public static async Task GrantHangfireAsync(string migratorConnectionString, CancellationToken ct)
    {
        await using var conn = new NpgsqlConnection(migratorConnectionString);
        await conn.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand("""
            GRANT USAGE ON SCHEMA hangfire TO epms_app;
            GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA hangfire TO epms_app;
            GRANT USAGE, SELECT, UPDATE ON ALL SEQUENCES IN SCHEMA hangfire TO epms_app;
            """, conn);
        await cmd.ExecuteNonQueryAsync(ct);
    }
}
