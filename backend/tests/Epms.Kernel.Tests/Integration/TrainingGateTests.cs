using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Npgsql;

namespace Epms.Kernel.Tests.Integration;

/// <summary>
/// G-M11-1 (TRN-03): LMS training marked "required before acknowledgment" blocks the acknowledgment until the person completes it. Uses one of
/// Sara's open seeded requests; the link and completion are removed afterwards.
/// </summary>
[Collection("epms")]
public sealed class TrainingGateTests(EpmsFixture f)
{
    private const string Att = "/api/v1/att";

    private static async Task<JsonElement> Json(HttpResponseMessage r)
    {
        var text = await r.Content.ReadAsStringAsync();
        Assert.True(r.IsSuccessStatusCode, $"{(int)r.StatusCode} {text}");
        return JsonDocument.Parse(text).RootElement;
    }

    [Fact]
    public async Task Required_training_blocks_the_acknowledgment_until_it_is_completed()
    {
        var t = f.Nour.Id;
        await using var conn = new NpgsqlConnection(f.SuperConnectionString);
        await conn.OpenAsync();
        Guid attId, docId, userId;
        await using (var pick = new NpgsqlCommand($"""
            SELECT a.id, a.document_id, a.user_id FROM att.attestation a JOIN iam."user" u ON u.id = a.user_id
            JOIN ver.document_version v ON v.id = a.version_id AND v.status = 'published'
            JOIN lib.document d ON d.id = a.document_id AND d.status = 'published'
            WHERE a.tenant_id = '{t}' AND u.email LIKE 'sara.%' AND a.status IN ('assigned', 'in_progress')
              AND NOT EXISTS (SELECT 1 FROM trn.lms_link l WHERE l.document_id = a.document_id)
            ORDER BY a.due_at LIMIT 1
            """, conn))
        await using (var r = await pick.ExecuteReaderAsync())
        {
            Assert.True(await r.ReadAsync(), "Sara has no open seeded request");
            (attId, docId, userId) = (r.GetGuid(0), r.GetGuid(1), r.GetGuid(2));
        }
        var link = Guid.NewGuid();
        await f.ScalarAsync($"INSERT INTO trn.lms_link (id, tenant_id, document_id, title_en, url, required_before_ack, created_at) VALUES ('{link}', '{t}', '{docId}', 'Required course', 'https://lms.example/course', true, now())");
        try
        {
            var sara = f.Client(user: "u01");
            var panel = await Json(await sara.GetAsync($"{Att}/documents/{docId}/my"));
            Assert.Equal(attId, panel.GetProperty("id").GetGuid());
            Assert.Contains("training", panel.GetProperty("missing").EnumerateArray().Select(x => x.GetString()));
            Assert.False(panel.GetProperty("canAcknowledge").GetBoolean());
            var hash = panel.GetProperty("statements")[0].GetProperty("hash").GetString();
            var refused = await sara.PostAsJsonAsync($"{Att}/{attId}/acknowledge", new { language = "en", statementHash = hash, agree = true });
            Assert.Equal((HttpStatusCode)422, refused.StatusCode);
            Assert.Contains("training_not_completed", await refused.Content.ReadAsStringAsync());

            await f.ScalarAsync($"INSERT INTO trn.lms_completion (id, tenant_id, lms_link_id, user_id, completed_at, external_ref) VALUES (gen_random_uuid(), '{t}', '{link}', '{userId}', now(), 'gate-test')");
            var after = await Json(await sara.GetAsync($"{Att}/documents/{docId}/my"));
            Assert.DoesNotContain("training", after.GetProperty("missing").EnumerateArray().Select(x => x.GetString()));
        }
        finally
        {
            await f.ScalarAsync($"DELETE FROM trn.lms_completion WHERE lms_link_id = '{link}'");
            await f.ScalarAsync($"DELETE FROM trn.lms_link WHERE id = '{link}'");
        }
    }
}
