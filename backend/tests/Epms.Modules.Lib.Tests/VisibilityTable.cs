using Epms.Modules.Lib.Contracts;
using Epms.Modules.Lib.Domain;

namespace Epms.Modules.Lib.Tests;

/// <summary>
/// The visibility truth table (LIB-10, BR-11): 9 viewers × 11 documents. The same table is replayed against SQL and OpenSearch in
/// the integration suite (LibTests.Visibility_compiles_identically_to_sql_and_search), so the three evaluators can't disagree.
/// </summary>
public static class VisibilityTable
{
    public static readonly Guid Author = Guid.Parse("00000000-0000-7000-8000-0000000000a1");
    public static readonly Guid Approver = Guid.Parse("00000000-0000-7000-8000-0000000000a2");
    public static readonly Guid Other = Guid.Parse("00000000-0000-7000-8000-0000000000a3");
    public static readonly Guid External = Guid.Parse("00000000-0000-7000-8000-0000000000a4");
    public static readonly Guid Employee = Guid.Parse("00000000-0000-7000-8000-0000000000a5");
    public static readonly Guid Group = Guid.Parse("00000000-0000-7000-8000-0000000000b1");

    private static HashSet<string> S(params string[] v) => [.. v];

    public static readonly Dictionary<string, Viewer> Viewers = new()
    {
        ["employee"] = new(Employee, false, S("aud"), S(), []),
        ["external"] = new(External, true, S("asg"), S(), []),
        ["author"] = new(Author, false, S("all"), S("own"), []),
        ["approver"] = new(Approver, false, S("all"), S("asg"), []),
        ["admin"] = new(Guid.Parse("00000000-0000-7000-8000-0000000000a8"), false, S("all"), S("all"), []),
        ["auditor"] = new(Guid.Parse("00000000-0000-7000-8000-0000000000a6"), false, S("all"), S("all"), []),
        ["fin_approver"] = new(Employee, false, S("aud"), S(), [Group]),
        ["fin_admin"] = new(Guid.Parse("00000000-0000-7000-8000-0000000000a9"), false, S("all"), S("all"), [Group]),
        ["none"] = new(Guid.Parse("00000000-0000-7000-8000-0000000000a7"), false, S(), S(), []),
    };

    public static readonly Dictionary<string, DocFacts> Documents = new()
    {
        ["pub_internal"] = new("published", "internal", Other, [], [], "FIN", true),
        ["pub_restricted_group"] = new("published", "restricted", Other, [$"group:{Group}"], [], "FIN", true),
        ["pub_assigned_external"] = new("published", "internal", Other, [$"user:{External}"], [], "IT", false),
        ["pub_confidential"] = new("published", "confidential", Other, [], [], "IT", false),
        ["retired"] = new("retired", "internal", Other, [], [], "IT", false),
        ["draft_mine"] = new("draft", "internal", Author, [], [], "IT", false),
        ["draft_other"] = new("draft", "internal", Other, [], [], "IT", false),
        ["review_assigned"] = new("in_review", "internal", Other, [], [Approver], "IT", false),
        ["restricted_owned_by_author"] = new("published", "restricted", Author, [], [], "IT", false),
        ["draft_restricted_group"] = new("draft", "restricted", Other, [$"group:{Group}"], [], "FIN", false),
        // The published version stays in force while a new draft is prepared (SRS §6.3), so readers still see it.
        ["under_revision"] = new("under_revision", "internal", Other, [], [], "IT", false),
    };

    // Columns in the order of Documents above.
    private static readonly Dictionary<string, string> Expected = new()
    {
        ["employee"] = "1 0 1 1 1 0 0 0 0 0 1",
        ["external"] = "0 0 1 0 0 0 0 0 0 0 0",
        ["author"] = "1 0 1 1 1 1 0 0 1 0 1",
        ["approver"] = "1 0 1 1 1 0 0 1 0 0 1",
        ["admin"] = "1 0 1 1 1 1 1 1 0 0 1",
        ["auditor"] = "1 0 1 1 1 1 1 1 0 0 1",
        ["fin_approver"] = "1 1 1 1 1 0 0 0 0 0 1",
        ["fin_admin"] = "1 1 1 1 1 1 1 1 0 1 1",
        ["none"] = "0 0 0 0 0 0 0 0 0 0 0",
    };

    public static IEnumerable<(string Viewer, string Document, bool Visible)> Cases()
    {
        var docs = Documents.Keys.ToList();
        foreach (var (viewer, row) in Expected)
        {
            var bits = row.Split(' ');
            for (var i = 0; i < docs.Count; i++) yield return (viewer, docs[i], bits[i] == "1");
        }
    }

    public static TheoryData<string, string, bool> Data()
    {
        var d = new TheoryData<string, string, bool>();
        foreach (var (v, doc, e) in Cases()) d.Add(v, doc, e);
        return d;
    }
}
