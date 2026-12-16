using System.Text.Json.Nodes;
using Epms.Modules.Int.Application;
using Epms.Modules.Int.Domain;

namespace Epms.Modules.Int.Tests;

/// <summary>HR sync rules (ADM-02): CSV parsing, the mapping language, joiner/mover/leaver detection, idempotency, bad rows, the safety stop, cron.</summary>
public sealed class HrSyncTests
{
    private const string Header = "Employee_ID,Work_Email,First_Name,Last_Name,Department_Code,Job_Title,Manager_Email,Status";

    private static Csv.Table Table(params string[] rows) => Csv.Parse(string.Join("\n", [Header, .. rows]));

    private static Dictionary<string, SnapshotEntry> Snapshot(Csv.Table t)
    {
        var r = JmlEngine.Diff(new Dictionary<string, SnapshotEntry>(), t, HrFields.DefaultMapping);
        return r.Changes.Where(c => c.ErrorCode is null && c.Event == JmlEvents.Join)
            .ToDictionary(c => c.EmployeeNo, c => new SnapshotEntry(c.Record, true, Guid.NewGuid()));
    }

    [Fact]
    public void Csv_handles_quotes_line_breaks_bom_and_semicolons()
    {
        var t = Csv.Parse("﻿a;b;c\r\n1;\"x;y\";\"he said \"\"hi\"\"\"\r\n2;\"multi\nline\";\r\n\r\n");
        Assert.Equal(';', t.Delimiter);
        Assert.Equal(["a", "b", "c"], t.Header);
        Assert.Equal(2, t.Rows.Count);
        Assert.Equal("x;y", t.Rows[0][1]);
        Assert.Equal("he said \"hi\"", t.Rows[0][2]);
        Assert.Equal("multi\nline", t.Rows[1][1]);
        Assert.Equal("", t.Rows[1][2]);
        Assert.Equal(',', Csv.Parse("a,b\n1,2").Delimiter);
        Assert.Equal('\t', Csv.Parse("a\tb\n1\t2").Delimiter);
        Assert.Throws<FormatException>(() => Csv.Parse("a,b\n\"open,2"));
    }

    [Fact]
    public void Mapping_language_concatenates_columns_literals_and_functions()
    {
        var row = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["First_Name"] = "Sara", ["Last_Name"] = " Al-Harbi ", ["Mail"] = "SARA@Nour.SA", ["Dept"] = " fin ",
        };
        Assert.Equal("Sara Al-Harbi", HrMapping.Evaluate("First_Name + ' ' + Last_Name", row));
        Assert.Equal("sara@nour.sa", HrMapping.Evaluate("lower(Mail)", row));
        Assert.Equal("FIN", HrMapping.Evaluate("upper(trim(Dept))", row));
        Assert.Equal("FIN-x", HrMapping.Evaluate("upper(Dept) + '-x'", row));
        Assert.Null(HrMapping.Evaluate("Missing", row));
        Assert.Null(HrMapping.Evaluate("'only literal'", row));
        Assert.Equal(["First_Name", "Last_Name"], HrMapping.Columns("First_Name + ' ' + Last_Name"));
        Assert.Equal(["Mail"], HrMapping.Columns("lower(Mail)"));

        var mapped = HrMapping.Map(new Dictionary<string, string> { [HrFields.Email] = "Mail", ["unknown"] = "Dept" }, row);
        Assert.Equal("sara@nour.sa", mapped[HrFields.Email]);
        Assert.False(mapped.ContainsKey("unknown"));
    }

    [Fact]
    public void Mapping_validation_requires_key_fields_and_known_columns()
    {
        var errors = HrMapping.Validate(new Dictionary<string, string> { [HrFields.Email] = "Mail", ["bogus"] = "x" }, ["Mail"]);
        Assert.Contains("mapping.employeeNo", errors.Keys);
        Assert.Contains("mapping.nameEn", errors.Keys);
        Assert.Contains("mapping.bogus", errors.Keys);
        Assert.Empty(HrMapping.Validate(HrFields.DefaultMapping.Where(kv => HrFields.Required.Contains(kv.Key)).ToDictionary(),
            ["Employee_ID", "Work_Email", "First_Name", "Last_Name"]));
        Assert.Equal(["column_not_found"], HrMapping.Validate(new Dictionary<string, string>
        {
            [HrFields.EmployeeNo] = "Id", [HrFields.Email] = "Mail", [HrFields.NameEn] = "Nope",
        }, ["Id", "Mail"])["mapping.nameEn"]);
    }

    [Fact]
    public void Joiners_movers_leavers_and_noops_are_detected_by_employee_number()
    {
        var day1 = Table("E1,a@x.sa,Aya,One,FIN,Analyst,,Active", "E2,b@x.sa,Badr,Two,IT,Engineer,,Active", "E3,c@x.sa,Cy,Three,HR,Officer,,Active");
        var snapshot = Snapshot(day1);
        Assert.Equal(3, snapshot.Count);

        // E1 moves to IT, E2 gets a new title, E3 is gone from the file, E4 joins, E5 already terminated (never known).
        var day2 = Table("E1,a@x.sa,Aya,One,IT,Analyst,,Active", "E2,b@x.sa,Badr,Two,IT,Lead engineer,,Active", "E4,d@x.sa,Dana,Four,FIN,Clerk,,Active",
            "E5,e@x.sa,Eid,Five,FIN,Clerk,,Terminated");
        var r = JmlEngine.Diff(snapshot, day2, HrFields.DefaultMapping);
        var byNo = r.Changes.ToDictionary(c => c.EmployeeNo);
        Assert.Equal(JmlEvents.Move, byNo["E1"].Event);
        Assert.Equal(("FIN", "IT"), byNo["E1"].Diff[HrFields.OrgUnit]);
        Assert.Equal(JmlEvents.Update, byNo["E2"].Event);
        Assert.Equal(JmlEvents.Leave, byNo["E3"].Event);
        Assert.Equal(JmlEvents.Join, byNo["E4"].Event);
        Assert.Equal(JmlEvents.Noop, byNo["E5"].Event);
        Assert.Equal((1, 1, 1), (r.Count(JmlEvents.Join), r.Count(JmlEvents.Move), r.Count(JmlEvents.Leave)));

        // A status column can make a leaver while the row stays in the file.
        var terminated = JmlEngine.Diff(snapshot, Table("E1,a@x.sa,Aya,One,FIN,Analyst,,Terminated", "E2,b@x.sa,Badr,Two,IT,Engineer,,Active",
            "E3,c@x.sa,Cy,Three,HR,Officer,,Active"), HrFields.DefaultMapping);
        Assert.Equal(JmlEvents.Leave, terminated.Changes.Single(c => c.EmployeeNo == "E1").Event);
    }

    [Fact]
    public void The_same_file_twice_is_all_noop()
    {
        var file = Table("E1,a@x.sa,Aya,One,FIN,Analyst,b@x.sa,Active", "E2,b@x.sa,Badr,Two,IT,Engineer,,Active");
        var snapshot = Snapshot(file);
        var again = JmlEngine.Diff(snapshot, file, HrFields.DefaultMapping);
        Assert.All(again.Changes, c => Assert.Equal(JmlEvents.Noop, c.Event));
        // Hashes are stable whatever the key order.
        Assert.Equal(JmlEngine.Hash(new Dictionary<string, string> { ["a"] = "1", ["b"] = "2" }), JmlEngine.Hash(new Dictionary<string, string> { ["b"] = "2", ["a"] = "1" }));
    }

    [Fact]
    public void Malformed_rows_fail_with_codes_and_valid_rows_still_count()
    {
        var r = JmlEngine.Diff(new Dictionary<string, SnapshotEntry>(), Table(
            "E1,a@x.sa,Aya,One,FIN,Analyst,,Active",
            ",b@x.sa,Badr,Two,IT,Engineer,,Active",
            "E3,not-an-email,Cy,Three,HR,Officer,,Active",
            "E1,dup@x.sa,Dup,Row,HR,Officer,,Active",
            "E5,e@x.sa,Eid,Five,FIN,Clerk,bad-manager,Active",
            "E6,f@x.sa,Fay"), HrFields.DefaultMapping);
        var codes = r.Changes.Where(c => c.ErrorCode is not null).Select(c => c.ErrorCode).ToList();
        Assert.Equal(["missing_employeeNo", "invalid_email", "duplicate_employee_no", "invalid_manager_email", "column_count"], codes);
        Assert.Equal(1, r.Count(JmlEvents.Join));
        Assert.Equal(5, r.Errors);
    }

    [Fact]
    public void A_truncated_file_trips_the_safety_threshold()
    {
        var full = Table(Enumerable.Range(1, 20).Select(i => $"E{i},p{i}@x.sa,P,{i},FIN,Clerk,,Active").ToArray());
        var snapshot = Snapshot(full);
        var truncated = JmlEngine.Diff(snapshot, Table(Enumerable.Range(1, 15).Select(i => $"E{i},p{i}@x.sa,P,{i},FIN,Clerk,,Active").ToArray()), HrFields.DefaultMapping);
        Assert.Equal(5, truncated.Count(JmlEvents.Leave));
        Assert.True(JmlEngine.ExceedsSafety(5, 20, 10));
        Assert.False(JmlEngine.ExceedsSafety(2, 20, 10));
        Assert.False(JmlEngine.ExceedsSafety(5, 0, 10));
        Assert.False(JmlEngine.ExceedsSafety(5, 20, 30));
    }

    [Fact]
    public void Cron_finds_the_last_due_slot()
    {
        var now = new DateTime(2026, 12, 16, 6, 7, 0);
        Assert.Equal(new DateTime(2026, 12, 16, 6, 0, 0), CronSchedule.LastOccurrence("0 6 * * *", now.AddHours(-1), now));
        Assert.Null(CronSchedule.LastOccurrence("0 6 * * *", now.AddMinutes(-5), now));
        Assert.Equal(new DateTime(2026, 12, 16, 6, 0, 0), CronSchedule.LastOccurrence("*/15 * * * *", now.AddMinutes(-10), now));
        // Weekdays only: nothing is due on Saturday 19 Dec after Friday's run.
        Assert.Null(CronSchedule.LastOccurrence("0 6 * * 1-5", new DateTime(2026, 12, 18, 7, 0, 0), new DateTime(2026, 12, 19, 7, 0, 0)));
        Assert.True(CronSchedule.IsValid("0 6 * * *"));
        Assert.True(CronSchedule.IsValid("30 5,18 1-15 */2 0-6"));
        Assert.False(CronSchedule.IsValid("0 25 * * *"));
        Assert.False(CronSchedule.IsValid("daily"));
    }

    [Fact]
    public void Api_json_becomes_csv_with_the_union_of_columns()
    {
        var csv = HrFileReader.JsonToCsv((JsonArray)JsonNode.Parse("""[{"id":"1","name":"A, B"},{"id":"2","dept":"IT"}]""")!);
        var t = Csv.Parse(csv);
        Assert.Equal(["id", "name", "dept"], t.Header);
        Assert.Equal("A, B", t.Rows[0][1]);
        Assert.Equal("IT", t.Rows[1][2]);
    }
}
