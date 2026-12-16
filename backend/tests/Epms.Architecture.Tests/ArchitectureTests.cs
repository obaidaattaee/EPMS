using System.Reflection;
using System.Text.RegularExpressions;
using Epms.Kernel.Modules;
using NetArchTest.Rules;

namespace Epms.Architecture.Tests;

/// <summary>Module boundary and licence rules (doc 12 §3.1, SDC-02, SDC-23). Shared CI step for every module.</summary>
public sealed class ArchitectureTests
{
    private static readonly Assembly[] ModuleAssemblies = typeof(Epms.Modules.Sample.SampleModule).Assembly
        .GetReferencedAssemblies().Select(Assembly.Load).Append(typeof(Epms.Modules.Sample.SampleModule).Assembly)
        .Concat(AppDomain.CurrentDomain.GetAssemblies())
        .Where(a => a.GetName().Name!.StartsWith("Epms.Modules.", StringComparison.Ordinal))
        .Distinct().ToArray();

    private static string ModuleName(Assembly a) => a.GetName().Name!["Epms.Modules.".Length..];

    [Fact]
    public void Every_module_has_the_five_folders()
    {
        foreach (var asm in ModuleAssemblies)
        {
            var root = $"Epms.Modules.{ModuleName(asm)}";
            var namespaces = asm.GetTypes().Select(t => t.Namespace ?? "").Distinct().ToList();
            foreach (var folder in new[] { "Domain", "Application", "Infrastructure", "Endpoints", "Contracts" })
                Assert.Contains($"{root}.{folder}", namespaces);
            Assert.Contains(asm.GetTypes(), t => typeof(IModule).IsAssignableFrom(t));
        }
    }

    [Fact]
    public void Modules_reference_only_other_modules_contracts()
    {
        foreach (var asm in ModuleAssemblies)
        {
            var me = ModuleName(asm);
            var forbidden = ModuleAssemblies.Where(a => a != asm).SelectMany(other =>
                new[] { "Domain", "Application", "Infrastructure", "Endpoints" }.Select(f => $"Epms.Modules.{ModuleName(other)}.{f}")).ToArray();
            if (forbidden.Length == 0) continue;
            var result = Types.InAssembly(asm).ShouldNot().HaveDependencyOnAny(forbidden).GetResult();
            Assert.True(result.IsSuccessful, $"{me} depends on another module's internals: {string.Join(", ", result.FailingTypeNames ?? [])}");
        }
    }

    [Fact]
    public void Domain_is_pure()
    {
        foreach (var asm in ModuleAssemblies)
        {
            var result = Types.InAssembly(asm).That().ResideInNamespace($"Epms.Modules.{ModuleName(asm)}.Domain")
                .ShouldNot().HaveDependencyOnAny("Microsoft.EntityFrameworkCore", "Microsoft.AspNetCore", "Npgsql", "System.Net.Http")
                .GetResult();
            Assert.True(result.IsSuccessful, string.Join(", ", result.FailingTypeNames ?? []));
        }
    }

    [Fact]
    public void Contracts_do_not_leak_internals()
    {
        foreach (var asm in ModuleAssemblies)
        {
            var m = ModuleName(asm);
            var result = Types.InAssembly(asm).That().ResideInNamespace($"Epms.Modules.{m}.Contracts")
                .ShouldNot().HaveDependencyOnAny($"Epms.Modules.{m}.Infrastructure", $"Epms.Modules.{m}.Endpoints", "Microsoft.EntityFrameworkCore")
                .GetResult();
            Assert.True(result.IsSuccessful, string.Join(", ", result.FailingTypeNames ?? []));
        }
    }

    [Fact]
    public void No_commercially_licensed_mediator_or_mapper()
    {
        var all = ModuleAssemblies.Append(typeof(IModule).Assembly).Append(typeof(Program).Assembly);
        foreach (var asm in all)
        {
            var refs = asm.GetReferencedAssemblies().Select(r => r.Name!).ToList();
            Assert.DoesNotContain(refs, r => r.StartsWith("MediatR", StringComparison.Ordinal) || r.StartsWith("AutoMapper", StringComparison.Ordinal));
        }
    }

    /// <summary>SDC-23: code never compares against role keys. Role keys may appear only in the seed template JSON.</summary>
    [Fact]
    public void No_role_name_checks_in_backend_code()
    {
        var root = FindRepoRoot();
        var roles = Epms.Kernel.Security.RoleTemplates.Load().Templates.Keys.ToArray();
        var pattern = new Regex("\"(" + string.Join('|', roles.Select(Regex.Escape)) + ")\"", RegexOptions.Compiled);
        var offenders = Directory.EnumerateFiles(Path.Combine(root, "backend", "src"), "*.cs", SearchOption.AllDirectories)
            .Where(p => !p.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"))
            .SelectMany(p => File.ReadLines(p).Select((line, i) => (p, i, line)))
            .Where(x => pattern.IsMatch(x.line))
            .Select(x => $"{Path.GetRelativePath(root, x.p)}:{x.i + 1}: {x.line.Trim()}")
            .ToList();
        Assert.Empty(offenders);
    }

    /// <summary>SDC-08 (mirrors `.semgrep/sdc-08-day-offsets.yml`): no day offset written as a number in scheduler code.</summary>
    [Fact]
    public void No_numeric_day_offsets_in_scheduler_code()
    {
        var root = FindRepoRoot();
        var scheduler = new Regex(@"[\\/](Jobs|Scheduling)[\\/]|(Job|Scheduler[^\\/]*|Reminder[^\\/]*|Escalat[^\\/]*)\.cs$", RegexOptions.Compiled);
        var literal = new Regex(@"(\.AddDays|\.AddWorkingDays|TimeSpan\.FromDays)\(\s*-?([2-9]|\d{2,})(\.\d+)?\s*\)", RegexOptions.Compiled);
        var offenders = Directory.EnumerateFiles(Path.Combine(root, "backend", "src"), "*.cs", SearchOption.AllDirectories)
            .Where(p => !p.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && scheduler.IsMatch(p))
            .SelectMany(p => File.ReadLines(p).Select((line, i) => (p, i, line)))
            .Where(x => literal.IsMatch(x.line))
            .Select(x => $"{Path.GetRelativePath(root, x.p)}:{x.i + 1}: {x.line.Trim()}")
            .ToList();
        Assert.Empty(offenders);
        Assert.Matches(literal, "due.AddDays(14)"); // the pattern itself still catches the case it exists for
        Assert.DoesNotMatch(literal, "d.AddDays(1)");
        Assert.Matches(scheduler, Path.Combine("src", "Modules", "X", "Jobs", "A.cs"));
        Assert.Matches(scheduler, Path.Combine("src", "Modules", "X", "ReminderPlanner.cs"));
    }

    /// <summary>M14 DoD: exceptions route through M08 only, so the exc schema has no task tables of its own.</summary>
    [Fact]
    public void Exceptions_have_no_task_tables()
    {
        var root = FindRepoRoot();
        var sql = Directory.EnumerateFiles(Path.Combine(root, "backend", "src", "Modules", "Epms.Modules.Exc", "Migrations"), "*.sql")
            .Select(File.ReadAllText).ToList();
        Assert.NotEmpty(sql);
        var tables = sql.SelectMany(s => Regex.Matches(s, @"CREATE TABLE\s+exc\.(\w+)", RegexOptions.IgnoreCase)).Select(m => m.Groups[1].Value).ToList();
        Assert.NotEmpty(tables);
        Assert.DoesNotContain(tables, t => t.Contains("task", StringComparison.OrdinalIgnoreCase) || t.Contains("step", StringComparison.OrdinalIgnoreCase)
            || t.Contains("approval", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// M16 DoD: violation reports never reach search. The vio module implements no indexer or search source, and its code never names the
    /// search kernel, so report text cannot leak into an index that other users query.
    /// </summary>
    [Fact]
    public void Violations_are_never_indexed_for_search()
    {
        var vio = typeof(Epms.Modules.Vio.VioModule).Assembly;
        Assert.DoesNotContain(vio.GetTypes(), t => typeof(Epms.Kernel.Search.ISearchIndexer).IsAssignableFrom(t) && !t.IsInterface);
        Assert.True(Types.InAssembly(vio).ShouldNot().HaveDependencyOnAny("Epms.Kernel.Search", "Epms.Modules.Lib.Contracts.IDocumentIndexer").GetResult().IsSuccessful);
    }

    /// <summary>
    /// M17 DoD: no query in rpt touches another module's schema (SDC-02). Reporting reads other modules through their query contracts and
    /// events only; every table named in rpt's code and migrations is an rpt (or kernel) table.
    /// </summary>
    [Fact]
    public void Reporting_queries_touch_only_the_rpt_schema()
    {
        var root = Path.Combine(FindRepoRoot(), "backend", "src", "Modules", "Epms.Modules.Rpt");
        var files = Directory.EnumerateFiles(root, "*.*", SearchOption.AllDirectories)
            .Where(p => (p.EndsWith(".cs", StringComparison.Ordinal) || p.EndsWith(".sql", StringComparison.Ordinal))
                && !p.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)).ToList();
        Assert.NotEmpty(files);
        // Every module's own schema, from its migrations; rpt may name only rpt (and kernel for tenant keys).
        var others = Directory.EnumerateFiles(Path.Combine(FindRepoRoot(), "backend", "src"), "*.sql", SearchOption.AllDirectories)
            .SelectMany(p => Regex.Matches(File.ReadAllText(p), @"CREATE SCHEMA IF NOT EXISTS\s+(\w+)", RegexOptions.IgnoreCase).Select(m => m.Groups[1].Value.ToLowerInvariant()))
            .Where(s => s is not ("rpt" or "kernel")).ToHashSet();
        Assert.Contains("att", others);
        var table = new Regex(@"\b(?:FROM|JOIN|INTO|UPDATE|TABLE)\s+""?([a-z_]+)""?\.", RegexOptions.IgnoreCase);
        var offenders = files.SelectMany(p => table.Matches(File.ReadAllText(p)).Select(m => (p, schema: m.Groups[1].Value.ToLowerInvariant(), m.Value)))
            .Where(x => others.Contains(x.schema)).Select(x => $"{Path.GetFileName(x.p)}: {x.Value}").ToList();
        Assert.Empty(offenders);
        Assert.Matches(table, "SELECT 1 FROM att.attestation a"); // the pattern still catches what it exists for
    }

    [Fact]
    public void Alert_rules_cover_parked_jobs_and_outbox_lag()
    {
        // G-M00-5: the Prometheus rules and the Helm chart's copy are the same file and use the kernel's metric names.
        var root = FindRepoRoot();
        var rules = File.ReadAllText(Path.Combine(root, "deploy", "prometheus", "epms-alerts.yaml"));
        Assert.Equal(rules, File.ReadAllText(Path.Combine(root, "deploy", "helm", "epms", "files", "epms-alerts.yaml")));
        Assert.Contains("epms_jobs_failed", rules);
        Assert.Contains("epms_outbox_lag_seconds_bucket", rules);
        var metrics = File.ReadAllText(Path.Combine(root, "backend", "src", "Epms.Kernel", "Telemetry", "KernelMetrics.cs"));
        Assert.Contains("\"epms.jobs.failed\"", metrics);
        Assert.Contains("\"epms.outbox.lag\"", metrics);
    }

    internal static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "packages", "permissions", "role-templates.json"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }
}
