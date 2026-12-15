using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using ClosedXML.Excel;
using Epms.Kernel.Events;
using Epms.Kernel.Imports;
using Hangfire;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Epms.Kernel.Tests.Integration;

[Collection("epms")]
public sealed class OutboxTests(EpmsFixture f)
{
    [Fact]
    public async Task Redelivered_event_has_exactly_one_effect()
    {
        var stats = () => f.ScalarAsync("SELECT coalesce(max(created_count), 0) FROM sample.item_stats", f.Nour.Id, f.AppConnectionString);
        await f.DrainJobsAsync();
        // Flush anything pending from earlier tests first.
        var dispatcher = ActivatorUtilities.CreateInstance<OutboxDispatcher>(f.Services);
        await dispatcher.DispatchTenantAsync(f.Nour.Id, default);
        await f.DrainJobsAsync();
        var before = await stats();

        var res = await f.Client().PostAsJsonAsync("/api/v1/sample/items", new { code = "OUTBOX-1", name = "Event" });
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        Assert.Equal(1, await dispatcher.DispatchTenantAsync(f.Nour.Id, default));
        var job = Assert.Single(f.Jobs.Pending);

        // Simulate "worker killed after the effect but before the job was marked done": run the same job twice.
        f.Jobs.Pending.Clear();
        for (var i = 0; i < 2; i++)
        {
            await using var scope = f.Services.CreateAsyncScope();
            await (Task)job.Method.Invoke(scope.ServiceProvider.GetRequiredService(job.Type), job.Args.ToArray())!;
        }
        Assert.Equal(before + 1, await stats());
        Assert.Equal(0, await dispatcher.DispatchTenantAsync(f.Nour.Id, default)); // already processed
    }

    [Fact]
    public void Handlers_retry_ten_times_then_park()
    {
        var attr = typeof(EventHandlerJob).GetMethod(nameof(EventHandlerJob.RunAsync))!
            .GetCustomAttributes(typeof(AutomaticRetryAttribute), false).Cast<AutomaticRetryAttribute>().Single();
        Assert.Equal(10, attr.Attempts);
        Assert.Equal(AttemptsExceededAction.Fail, attr.OnAttemptsExceeded);
    }
}

[Collection("epms")]
public sealed class FilePipelineTests(EpmsFixture f)
{
    internal static async Task<Guid> UploadAsync(EpmsFixture f, HttpClient c, string name, byte[] content, string type = "application/pdf", string owner = "sample")
    {
        var begin = await (await c.PostAsJsonAsync("/api/v1/kernel/files", new { ownerModule = owner, name, contentType = type, size = content.Length }))
            .EnsureSuccessStatusCode().Content.ReadFromJsonAsync<JsonElement>();
        var id = begin.GetProperty("fileId").GetGuid();
        var put = await c.PutAsync(begin.GetProperty("uploadUrl").GetString(), new ByteArrayContent(content));
        Assert.Equal(HttpStatusCode.NoContent, put.StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, (await c.PostAsync($"/api/v1/kernel/files/{id}/complete", null)).StatusCode);
        await f.DrainJobsAsync(); // the scan job
        return id;
    }

    [Fact]
    public async Task Speak_up_uploads_lose_identifying_metadata_and_other_modules_keep_theirs()
    {
        var c = f.Client();
        var photo = Unit.IdentifyingFiles.Jpeg(withMetadata: true);

        var vio = await UploadAsync(f, c, "IMG_0042.jpg", photo, "image/jpeg", owner: "vio");
        var info = await c.GetFromJsonAsync<JsonElement>($"/api/v1/kernel/files/{vio}");
        Assert.Equal("clean", info.GetProperty("status").GetString());
        var stored = await c.GetByteArrayAsync(info.GetProperty("downloadUrl").GetString());
        Assert.False(Unit.IdentifyingFiles.Contains(stored, Unit.IdentifyingFiles.Secret));
        Assert.Equal(Unit.IdentifyingFiles.ScanData, stored[^Unit.IdentifyingFiles.ScanData.Length..]);
        // Size and hash describe what is stored; the audit says metadata was stripped, without any of it.
        Assert.Equal(stored.Length, info.GetProperty("size").GetInt64());
        Assert.Equal(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(stored)), info.GetProperty("sha256").GetString());
        Assert.Equal(1, await f.ScalarAsync(
            $"SELECT count(*) FROM kernel.audit_event WHERE action = 'kernel.file.scanned' AND object_id = '{vio}' AND after_json::text LIKE '%stripped%'", f.Nour.Id));
        Assert.Equal(0, await f.ScalarAsync(
            $"SELECT count(*) FROM kernel.audit_event a WHERE a::text LIKE '%{Unit.IdentifyingFiles.Secret}%'", f.Nour.Id));

        // A HEIC photo can't be cleaned, so a speak-up upload refuses it (fail closed) and keeps nothing.
        var heic = await UploadAsync(f, c, "IMG_0044.HEIC", Unit.IdentifyingFiles.Heic(), "image/heic", owner: "vio");
        var refused = await c.GetFromJsonAsync<JsonElement>($"/api/v1/kernel/files/{heic}");
        Assert.Equal("rejected", refused.GetProperty("status").GetString());
        Assert.Equal("metadata_not_removable", refused.GetProperty("rejectReason").GetString());
        Assert.DoesNotContain(f.Store.Objects.Keys, k => k.EndsWith(heic.ToString(), StringComparison.Ordinal));

        var sample = await UploadAsync(f, c, "IMG_0043.jpg", photo, "image/jpeg", owner: "sample");
        var sampleInfo = await c.GetFromJsonAsync<JsonElement>($"/api/v1/kernel/files/{sample}");
        Assert.Equal(photo, await c.GetByteArrayAsync(sampleInfo.GetProperty("downloadUrl").GetString()));
    }

    [Fact]
    public async Task Clean_pdf_becomes_downloadable_encrypted_and_link_expires()
    {
        var c = f.Client();
        var pdf = Encoding.ASCII.GetBytes("%PDF-1.7\n1 0 obj << >> endobj\ntrailer << >>\n%%EOF");
        var id = await UploadAsync(f, c, "policy.pdf", pdf);

        var info = await c.GetFromJsonAsync<JsonElement>($"/api/v1/kernel/files/{id}");
        Assert.Equal("clean", info.GetProperty("status").GetString());
        var url = info.GetProperty("downloadUrl").GetString()!;
        var expires = info.GetProperty("downloadExpiresAt").GetDateTimeOffset();
        Assert.InRange(expires - DateTimeOffset.UtcNow, TimeSpan.FromMinutes(4), TimeSpan.FromMinutes(5.1));

        Assert.Equal(pdf, await c.GetByteArrayAsync(url));
        var stored = f.Store.Objects[$"t/{f.Nour.Id}/files/{id}"];
        Assert.False(Encoding.ASCII.GetString(stored).StartsWith("%PDF")); // encrypted with the tenant DEK
        Assert.DoesNotContain(f.Store.Objects.Keys, k => k.Contains($"quarantine/{id}"));

        f.Clock.Offset = TimeSpan.FromMinutes(6);
        try
        {
            var expired = await c.GetAsync(url);
            Assert.Equal(HttpStatusCode.Forbidden, expired.StatusCode);
            Assert.Equal("link_expired", (await expired.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
        }
        finally { f.Clock.Offset = TimeSpan.Zero; }

        // Another tenant can't see it, nor can another user of the same tenant (a file id alone never yields a link), and a tampered signature fails.
        Assert.Equal(HttpStatusCode.NotFound, (await f.Client("test-b").GetAsync($"/api/v1/kernel/files/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await f.Client(user: "u12").GetAsync($"/api/v1/kernel/files/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await c.GetAsync(url[..^3] + "abc")).StatusCode);
    }

    [Fact]
    public async Task Eicar_is_rejected_and_never_downloadable()
    {
        var c = f.Client();
        var id = await UploadAsync(f, c, "eicar.txt", Encoding.ASCII.GetBytes(EpmsFixture_Eicar), "text/plain");
        var info = await c.GetFromJsonAsync<JsonElement>($"/api/v1/kernel/files/{id}");
        Assert.Equal("rejected", info.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, info.GetProperty("downloadUrl").ValueKind);
        Assert.Equal(1, await f.ScalarAsync($"SELECT count(*) FROM kernel.outbox_message WHERE type = 'Kernel.FileRejected' AND payload->>'fileId' = '{id}'", f.Nour.Id, f.AppConnectionString));
        Assert.DoesNotContain(f.Store.Objects.Keys, k => k.Contains(id.ToString()));
    }

    [Fact]
    public async Task Blocked_types_and_oversized_files_are_refused()
    {
        var c = f.Client();
        Assert.Equal(HttpStatusCode.UnsupportedMediaType,
            (await c.PostAsJsonAsync("/api/v1/kernel/files", new { ownerModule = "sample", name = "x.exe", size = 10 })).StatusCode);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge,
            (await c.PostAsJsonAsync("/api/v1/kernel/files", new { ownerModule = "sample", name = "big.pdf", size = 1L << 40 })).StatusCode);
    }

    private const string EpmsFixture_Eicar = EicarScanner.Eicar;
}

[Collection("epms")]
public sealed class ImportPipelineTests(EpmsFixture f)
{
    private static byte[] Workbook(IEnumerable<string?[]> rows)
    {
        using var wb = new XLWorkbook();
        var ws = wb.Worksheets.Add("data");
        var r = 1;
        foreach (var row in rows)
        {
            for (var c = 0; c < row.Length; c++) ws.Cell(r, c + 1).SetValue(row[c] ?? "");
            r++;
        }
        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return ms.ToArray();
    }

    [Fact]
    public async Task Template_has_english_and_arabic_headers_and_an_example()
    {
        var bytes = await f.Client(user: "u05").GetByteArrayAsync("/api/v1/kernel/importers/sample.items/template?format=xlsx");
        using var wb = new XLWorkbook(new MemoryStream(bytes));
        var ws = wb.Worksheets.First();
        Assert.Equal("Code *", ws.Cell(1, 1).GetString());
        Assert.Equal("الرمز *", ws.Cell(2, 1).GetString());
        Assert.Equal("ITEM-0001", ws.Cell(3, 1).GetString());
    }

    [Fact]
    public async Task Thousand_rows_dry_run_commit_resume_and_idempotent_rerun()
    {
        var c = f.Client(user: "u05", lang: "ar");
        var rows = new List<string?[]> { new[] { "Code *", "Name *", "Description" }, new[] { "الرمز *", "الاسم *", "الوصف" } };
        for (var i = 1; i <= 1000; i++)
            rows.Add(i % 100 == 0 ? [$"BAD {i}", "", null] : [$"IMP-{i:0000}", $"Imported {i}", i % 2 == 0 ? "even" : null]);
        var fileId = await FilePipelineTests.UploadAsync(f, c, "items.xlsx", Workbook(rows),
            "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");

        var job = await (await c.PostAsJsonAsync("/api/v1/kernel/imports", new { importerKey = "sample.items", fileId }))
            .EnsureSuccessStatusCode().Content.ReadFromJsonAsync<JsonElement>();
        var id = job.GetProperty("id").GetString();
        Assert.Equal("code", job.GetProperty("mapping").GetProperty("code").GetString()!.ToLowerInvariant().Replace(" *", ""));
        Assert.Contains(job.GetProperty("columns").EnumerateArray(), col => col.GetString()!.ToLowerInvariant().StartsWith("code"));

        var dry = await (await c.PostAsync($"/api/v1/kernel/imports/{id}/dry-run", null)).Content.ReadFromJsonAsync<JsonElement>();
        var counts = dry.GetProperty("counts");
        Assert.Equal(990, counts.GetProperty("create").GetInt32());
        Assert.Equal(10, counts.GetProperty("error").GetInt32());
        Assert.Equal(0, await f.ScalarAsync("SELECT count(*) FROM sample.item WHERE code LIKE 'IMP-%'", f.Nour.Id, f.AppConnectionString));

        // Commit, crashing after the first chunk; the retry resumes without duplicates.
        Assert.Equal(HttpStatusCode.Accepted, (await c.PostAsync($"/api/v1/kernel/imports/{id}/commit", null)).StatusCode);
        var commitJob = Assert.Single(f.Jobs.Pending);
        f.Jobs.Pending.Clear();
        ImportCommitJob.CrashAfterChunk = n => n == 1;
        try
        {
            await using var s1 = f.Services.CreateAsyncScope();
            await Assert.ThrowsAnyAsync<Exception>(() => (Task)commitJob.Method.Invoke(s1.ServiceProvider.GetRequiredService(commitJob.Type), commitJob.Args.ToArray())!);
        }
        finally { ImportCommitJob.CrashAfterChunk = null; }
        Assert.Equal(500, await f.ScalarAsync("SELECT count(*) FROM sample.item WHERE code LIKE 'IMP-%'", f.Nour.Id, f.AppConnectionString));
        await using (var s2 = f.Services.CreateAsyncScope())
            await (Task)commitJob.Method.Invoke(s2.ServiceProvider.GetRequiredService(commitJob.Type), commitJob.Args.ToArray())!;

        Assert.Equal(990, await f.ScalarAsync("SELECT count(*) FROM sample.item WHERE code LIKE 'IMP-%'", f.Nour.Id, f.AppConnectionString));
        var done = await c.GetFromJsonAsync<JsonElement>($"/api/v1/kernel/imports/{id}");
        Assert.Equal("done", done.GetProperty("status").GetString());
        Assert.Equal(1, await f.ScalarAsync($"SELECT count(*) FROM kernel.outbox_message WHERE type = 'Kernel.ImportCompleted' AND payload->>'importId' = '{id}'", f.Nour.Id, f.AppConnectionString));

        // Error file: the 10 bad rows plus Arabic "Level" and "Error" columns (levels: error / warning, LIB-08).
        var errBytes = await c.GetByteArrayAsync($"/api/v1/kernel/imports/{id}/errors.xlsx");
        using (var wb = new XLWorkbook(new MemoryStream(errBytes)))
        {
            var ws = wb.Worksheets.First();
            Assert.Equal("المستوى", ws.Cell(1, 4).GetString());
            Assert.Equal("الخطأ", ws.Cell(1, 5).GetString());
            Assert.Equal("خطأ", ws.Cell(2, 4).GetString());
            Assert.Equal(11, ws.RowsUsed().Count());
        }

        // Re-running the same file creates nothing (natural-key idempotency).
        var again = await (await c.PostAsJsonAsync("/api/v1/kernel/imports", new { importerKey = "sample.items", fileId }))
            .Content.ReadFromJsonAsync<JsonElement>();
        var dry2 = await (await c.PostAsync($"/api/v1/kernel/imports/{again.GetProperty("id").GetString()}/dry-run", null)).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(0, dry2.GetProperty("counts").GetProperty("create").GetInt32());
        Assert.Equal(990, dry2.GetProperty("counts").GetProperty("unchanged").GetInt32());
    }

    [Fact]
    public async Task Rejected_files_and_missing_permission_are_refused()
    {
        var admin = f.Client(user: "u05");
        var eicarId = await FilePipelineTests.UploadAsync(f, admin, "bad.csv", Encoding.ASCII.GetBytes(EicarScanner.Eicar), "text/csv");
        Assert.Equal(HttpStatusCode.Gone,
            (await admin.PostAsJsonAsync("/api/v1/kernel/imports", new { importerKey = "sample.items", fileId = eicarId })).StatusCode);

        var employee = f.Client(user: "u01");
        Assert.Equal(HttpStatusCode.Forbidden, (await employee.GetAsync("/api/v1/kernel/importers/sample.items/template")).StatusCode);
        var list = await employee.GetFromJsonAsync<JsonElement>("/api/v1/kernel/importers");
        Assert.Equal(0, list.GetArrayLength());
    }
}
