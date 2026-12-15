using Npgsql;

namespace Epms.Kernel.Tests.Integration;

/// <summary>
/// G-M00-1 (SDC-02, §3.3 of the architecture): every table that has a <c>tenant_id</c> column has row-level security enabled and forced, and a
/// policy. The migrations list their tables by hand; this test reads the migrated database, so a table added without RLS fails here.
/// </summary>
[Collection("epms")]
public sealed class RlsCoverageTests(EpmsFixture f)
{
    /// <summary>Tables that carry tenant_id but are read across tenants by design, each with the reason. Keep this list short.</summary>
    private static readonly Dictionary<string, string> CrossTenantByDesign = new()
    {
    };

    [Fact]
    public async Task Every_table_with_tenant_id_has_forced_rls_and_a_policy()
    {
        await using var conn = new NpgsqlConnection(f.SuperConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand("""
            SELECT n.nspname || '.' || c.relname, c.relrowsecurity, c.relforcerowsecurity,
                   EXISTS (SELECT 1 FROM pg_policy p WHERE p.polrelid = c.oid)
            FROM pg_class c
            JOIN pg_namespace n ON n.oid = c.relnamespace
            JOIN pg_attribute a ON a.attrelid = c.oid AND a.attname = 'tenant_id' AND NOT a.attisdropped
            WHERE c.relkind IN ('r', 'p') AND n.nspname NOT IN ('pg_catalog', 'information_schema') AND n.nspname NOT LIKE 'hangfire%'
              AND NOT c.relispartition
            ORDER BY 1
            """, conn);
        var missing = new List<string>();
        var checkedTables = 0;
        await using (var r = await cmd.ExecuteReaderAsync())
            while (await r.ReadAsync())
            {
                var table = r.GetString(0);
                checkedTables++;
                if (CrossTenantByDesign.ContainsKey(table)) continue;
                var problems = new List<string>();
                if (!r.GetBoolean(1)) problems.Add("RLS not enabled");
                if (!r.GetBoolean(2)) problems.Add("RLS not forced");
                if (!r.GetBoolean(3)) problems.Add("no policy");
                if (problems.Count > 0) missing.Add($"{table}: {string.Join(", ", problems)}");
            }
        Assert.True(checkedTables > 100, $"only {checkedTables} tenant tables found: is the database migrated?");
        Assert.True(missing.Count == 0, "Tables with tenant_id but without complete RLS:\n" + string.Join('\n', missing));
    }
}
