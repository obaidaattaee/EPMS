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

    internal static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "packages", "permissions", "role-templates.json"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }
}
