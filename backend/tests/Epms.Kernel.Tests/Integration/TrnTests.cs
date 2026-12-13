using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ClosedXML.Excel;
using Epms.Kernel.Events;
using Epms.Modules.Trn.Contracts;
using Epms.Modules.Versions.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Epms.Kernel.Tests.Integration;

/// <summary>
/// M11 integration on the Nour seed: the seeded quizzes, learning aids and LMS link; the builder (validation, AI drafts with audit, lock at
/// publish, the freeze trigger); publish refused until the quiz is ready; the runner (no answers leak, idempotent submit, attempts, final
/// failure with the owner notified, extra attempt, pass, review) and M10's gate; BR-21 across versions; statistics; LMS completion ingest.
/// </summary>
[Collection("epms")]
public sealed class TrnTests(EpmsFixture f)
{
    private const string Sara = "u01", Khalid = "u02", Noura = "u03", Reem = "u05";
    private const string Trn = "/api/v1/trn";

    private HttpClient C(string user) => f.Client(user: user);

    private static async Task<JsonElement> Json(HttpResponseMessage r)
    {
        var text = await r.Content.ReadAsStringAsync();
        Assert.True(r.IsSuccessStatusCode, $"{(int)r.StatusCode} {text}");
        return text.Length == 0 ? default : JsonDocument.Parse(text).RootElement;
    }

    private static async Task<JsonElement> Problem(HttpResponseMessage r, HttpStatusCode status)
    {
        var text = await r.Content.ReadAsStringAsync();
        Assert.True(r.StatusCode == status, $"expected {(int)status}, got {(int)r.StatusCode} {text}");
        return text.Length == 0 ? default : JsonDocument.Parse(text).RootElement;
    }

    private static string Code(JsonElement problem) => problem.GetProperty("code").GetString()!;
    private Task<long> Count(string sql) => f.ScalarAsync(sql, f.Nour.Id, f.AppConnectionString);

    private async Task Expect(long expected, string sql)
    {
        var actual = await Count(sql);
        Assert.True(actual == expected, $"expected {expected}, got {actual}: {sql}");
    }

    private async Task ExecSuperAsync(string sql)
    {
        await using var conn = new NpgsqlConnection(f.SuperConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(sql, conn);
        await cmd.ExecuteNonQueryAsync();
    }

    private async Task DispatchAsync()
    {
        var dispatcher = ActivatorUtilities.CreateInstance<OutboxDispatcher>(f.Services);
        for (var i = 0; i < 4; i++)
        {
            while (await dispatcher.DispatchTenantAsync(f.Nour.Id, default) > 0) { }
            await f.DrainJobsAsync();
        }
    }

    private async Task<Guid> DocIdAsync(string code) =>
        (await Json(await C(Reem).GetAsync($"/api/v1/lib/documents/{code}"))).GetProperty("document").GetProperty("id").GetGuid();

    private async Task<(Guid Published, Guid Next)> VersionsOfAsync(string code)
    {
        var id = await DocIdAsync(code);
        await using var scope = await f.TenantScope(f.Nour);
        var list = await scope.ServiceProvider.GetRequiredService<IVersionQueries>().ListAsync(id, default);
        return (list.First(v => v.Status == "published").Id, list.Where(v => v.Status is "draft" or "in_review" or "approved").MaxBy(v => v.CreatedAt)!.Id);
    }

    private async Task<Guid> CategoryAsync(string key) =>
        (await C(Noura).GetFromJsonAsync<JsonElement>("/api/v1/lib/catalog")).GetProperty("categories").EnumerateArray()
            .First(c => c.GetProperty("key").GetString() == key).GetProperty("id").GetGuid();

    /// <summary>A new POL document owned by Noura with an approved first version.</summary>
    private async Task<(string Code, Guid DocumentId, Guid VersionId)> ApprovedAsync(string title)
    {
        var created = await Json(await C(Noura).PostAsJsonAsync("/api/v1/aut/drafts", new
        {
            typeCode = "POL", start = "template",
            meta = new
            {
                titleEn = $"Test · {title}", titleAr = "سياسة اختبار المعرفة", categoryId = await CategoryAsync("sec"), departmentCode = "OPS", classification = "internal",
                masterLanguage = "en", custom = new Dictionary<string, string> { ["risk_rating"] = "medium", ["regulatory_reference"] = "NCA ECC 2-1" },
            },
        }));
        var documentId = created.GetProperty("documentId").GetGuid();
        var versionId = created.GetProperty("versionId").GetGuid();
        await using (var scope = await f.TenantScope(f.Nour))
            await scope.ServiceProvider.GetRequiredService<IVersionSeeding>().FreezeAsync(versionId, new SeedVersionSpec("1.0", "major", "approved", f.Clock.UtcNow), default);
        await ExecSuperAsync($"UPDATE lib.document SET status = 'approved' WHERE id = '{documentId}'");
        return (created.GetProperty("code").GetString()!, documentId, versionId);
    }

    private async Task<Guid> NextApprovedVersionAsync(Guid documentId, string label)
    {
        await using var scope = await f.TenantScope(f.Nour);
        var sp = scope.ServiceProvider;
        var published = await sp.GetRequiredService<IVersionQueries>().GetPublishedAsync(documentId, default);
        var owner = (await sp.GetRequiredService<Epms.Modules.Lib.Contracts.IDocumentCatalogue>().GetAsync(documentId, default))!.OwnerId;
        var draft = await sp.GetRequiredService<IVersionCommands>().CreateDraftAsync(documentId, owner, published!.Label, published.Id, default);
        await sp.GetRequiredService<IVersionSeeding>().FreezeAsync(draft.Id, new SeedVersionSpec(label, "major", "approved", f.Clock.UtcNow), default);
        return draft.Id;
    }

    private static object Fin => new { mode = "include", attr = "org_unit", values = new[] { "FIN" }, includeDescendants = true };

    private async Task<HttpResponseMessage> PublishAsync(Guid versionId, bool quizRequired) =>
        await C(Reem).PostAsJsonAsync("/api/v1/pub/publications", new
        {
            versionId, when = "now", silent = false,
            audience = new { rules = new[] { Fin }, dynamic = true },
            attestation = new { required = true, dueDays = 14, readProof = new { scrollToEnd = false, minReadingSeconds = 0, openAttachments = false }, quizRequired },
        });

    private static object Question(string en, string ar, string clause, params (string En, string Ar, bool Correct)[] options) => new
    {
        type = "single", textEn = en, textAr = ar, clauseKey = clause, inBank = true,
        options = options.Select(o => new { textEn = o.En, textAr = o.Ar, isCorrect = o.Correct }).ToArray(),
    };

    /// <summary>Four single-choice questions, the first option correct: one wrong answer is 75% (fails at 80%).</summary>
    private static object[] FourQuestions =>
    [
        Question("Share passwords?", "مشاركة كلمات المرور؟", "c3-2", ("No", "لا", true), ("Yes", "نعم", false)),
        Question("Confidential storage?", "تخزين السري؟", "c3-3", ("Approved storage", "التخزين المعتمد", true), ("USB stick", "ذاكرة USB", false)),
        Question("Lost laptop?", "حاسوب مفقود؟", "c3-6", ("Within 2 hours", "خلال ساعتين", true), ("Next week", "الأسبوع القادم", false)),
        Question("Software?", "البرامج؟", "c3-4", ("Approved only", "المعتمدة فقط", true), ("Anything", "أي شيء", false)),
    ];

    private async Task<JsonElement> SaveQuizAsync(Guid versionId, object[] questions, int passMark = 80, int? attempts = 2, string user = Noura) =>
        await Json(await C(user).PutAsJsonAsync($"{Trn}/versions/{versionId}/quiz", new
        {
            settings = new { passMark, attemptsAllowed = attempts, randomize = true, drawFromBank = false, drawCount = (int?)null },
            questions,
        }));

    /// <summary>Answers for a served attempt: right for all but <paramref name="wrong"/> questions, read from the builder's correct flags.</summary>
    private static Dictionary<string, string[]> AnswersFor(JsonElement attempt, JsonElement builder, int wrong)
    {
        var correct = builder.GetProperty("questions").EnumerateArray().ToDictionary(q => q.GetProperty("id").GetGuid(),
            q => q.GetProperty("options").EnumerateArray().Where(o => o.GetProperty("isCorrect").GetBoolean()).Select(o => o.GetProperty("id").GetGuid()).ToHashSet());
        var answers = new Dictionary<string, string[]>();
        var i = 0;
        foreach (var q in attempt.GetProperty("questions").EnumerateArray())
        {
            var id = q.GetProperty("id").GetGuid();
            var options = q.GetProperty("options").EnumerateArray().Select(o => o.GetProperty("id").GetGuid()).ToList();
            var pick = i++ < wrong ? options.First(o => !correct[id].Contains(o)) : options.First(correct[id].Contains);
            answers[id.ToString()] = [pick.ToString()];
        }
        return answers;
    }

    private async Task<HttpResponseMessage> SubmitAsync(string user, Guid attemptId, object answers, string? key = null)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, $"{Trn}/attempts/{attemptId}/submit") { Content = JsonContent.Create(new { answers }) };
        req.Headers.Add("Idempotency-Key", key ?? Guid.NewGuid().ToString());
        return await C(user).SendAsync(req);
    }

    // ── Seed ─────────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task The_seed_has_both_quizzes_the_learning_aids_and_the_LMS_link()
    {
        var (published, next) = await VersionsOfAsync("POL-IT-0012");
        var frozen = await Json(await C(Noura).GetAsync($"{Trn}/versions/{published}/quiz"));
        Assert.False(frozen.GetProperty("editable").GetBoolean());
        Assert.Equal("quiz_locked", frozen.GetProperty("lockedReason").GetString());
        Assert.Equal(3, frozen.GetProperty("questions").GetArrayLength());
        Assert.Equal("ready", frozen.GetProperty("quiz").GetProperty("status").GetString());
        Assert.Equal(80, frozen.GetProperty("quiz").GetProperty("passMark").GetInt32());
        // The locked quiz points to the newer working version (v4.0 is in review, not a draft).
        Assert.Equal(next, frozen.GetProperty("newerDraft").GetProperty("versionId").GetGuid());

        var draft = await Json(await C(Noura).GetAsync($"{Trn}/versions/{next}/quiz"));
        Assert.True(draft.GetProperty("editable").GetBoolean());
        var questions = draft.GetProperty("questions").EnumerateArray().ToList();
        Assert.Equal(4, questions.Count);
        Assert.Equal(2, questions.Count(q => q.GetProperty("pending").GetBoolean()));
        Assert.Equal(["c3-2", "c3-3", "c3-5", "c3-6"], questions.Select(q => q.GetProperty("clauseKey").GetString()).ToArray());
        Assert.False(draft.GetProperty("ready").GetBoolean());
        Assert.Contains(draft.GetProperty("clauses").EnumerateArray(), c => c.GetProperty("key").GetString() == "c3-5");

        // An employee has no builder (403), and doesn't see the in-review version at all (404).
        await Problem(await C(Sara).GetAsync($"{Trn}/versions/{published}/quiz"), HttpStatusCode.Forbidden);
        await Problem(await C(Sara).GetAsync($"{Trn}/versions/{next}/quiz"), HttpStatusCode.NotFound);

        // Sara reads the summary, highlights and FAQs of the version in force, in Arabic too.
        var learning = await Json(await C(Sara).GetAsync($"{Trn}/documents/{await DocIdAsync("POL-IT-0012")}/learning?lang=ar"));
        Assert.StartsWith("توضح هذه السياسة", learning.GetProperty("summary").GetProperty("text").GetString());
        Assert.Equal(4, learning.GetProperty("highlights").GetProperty("items").GetArrayLength());
        Assert.True(learning.GetProperty("highlights").GetProperty("ai").GetBoolean());
        var faqs = learning.GetProperty("faqs").EnumerateArray().ToList();
        Assert.Equal(2, faqs.Count);
        Assert.Equal("من يعتمد البرامج الإضافية؟", faqs[1].GetProperty("question").GetString());
        Assert.True(faqs[1].GetProperty("promoted").GetBoolean());

        var security = await Json(await C(Sara).GetAsync($"{Trn}/documents/{await DocIdAsync("POL-IS-0001")}/learning?lang=en"));
        var course = security.GetProperty("training").EnumerateArray().Single();
        Assert.Equal("Security awareness 101", course.GetProperty("title").GetString());
        Assert.Equal(JsonValueKind.String, course.GetProperty("completedAt").ValueKind);
        // Khalid has no completion of his own.
        var other = await Json(await C(Khalid).GetAsync($"{Trn}/documents/{await DocIdAsync("POL-IS-0001")}/learning?lang=en"));
        Assert.Equal(JsonValueKind.Null, other.GetProperty("training")[0].GetProperty("completedAt").ValueKind);
    }

    // ── Builder ──────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task The_builder_validates_reviews_AI_drafts_with_audit_and_locks_at_publish()
    {
        var (code, docId, v1) = await ApprovedAsync("Knowledge Check Builder Policy");
        // Validation, all errors at once and per question.
        var bad = await Problem(await C(Noura).PutAsJsonAsync($"{Trn}/versions/{v1}/quiz", new
        {
            settings = new { passMark = 83, attemptsAllowed = 2, randomize = true, drawFromBank = true, drawCount = 5 },
            questions = new object[]
            {
                Question("Fine", "جيد", "c1", ("A", "أ", true), ("B", "ب", false)),
                Question("No answer", "بلا إجابة", "c1", ("A", "أ", false), ("B", "ب", false)),
                new { type = "tf", textEn = "Three options", textAr = "ثلاثة", options = new[] { new { textEn = "T", textAr = "ص", isCorrect = true }, new { textEn = "F", textAr = "خ", isCorrect = false }, new { textEn = "X", textAr = "س", isCorrect = false } } },
            },
        }), (HttpStatusCode)422);
        Assert.Equal("quiz_invalid", Code(bad));
        var errors = bad.GetProperty("errors");
        Assert.Contains("pass_mark_invalid", errors.GetProperty("settings").EnumerateArray().Select(e => e.GetString()));
        Assert.Contains("bank_too_small", errors.GetProperty("settings").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal("no_correct_option", errors.GetProperty("questions[1]")[0].GetString());
        Assert.Equal("tf_requires_two_options", errors.GetProperty("questions[2]")[0].GetString());
        Assert.False(errors.TryGetProperty("questions[0]", out _));
        // Nothing was written.
        await Expect(0, $"SELECT count(*) FROM trn.quiz WHERE version_id = '{v1}'");
        // Only editors build quizzes.
        await Problem(await C(Khalid).PutAsJsonAsync($"{Trn}/versions/{v1}/quiz", new { settings = new { passMark = 80 }, questions = FourQuestions }), HttpStatusCode.NotFound);

        var saved = await SaveQuizAsync(v1, FourQuestions);
        Assert.True(saved.GetProperty("ready").GetBoolean());

        // M22 adds two AI drafts: the quiz is no longer ready, and publishing with "quiz required" is refused.
        IReadOnlyList<Guid> drafts;
        await using (var scope = await f.TenantScope(f.Nour))
            drafts = await scope.ServiceProvider.GetRequiredService<IQuizDraftSink>().AddDraftsAsync(v1,
            [
                new("single", "AI one?", "ذكاء واحد؟", "c1", [new("Yes", "نعم", true), new("No", "لا", false)]),
                new("single", "AI two?", null, "c1", [new("Yes", null, true), new("No", null, false)]),
            ], "claude-sonnet-5-5", default);
        var withDrafts = await Json(await C(Noura).GetAsync($"{Trn}/versions/{v1}/quiz"));
        Assert.False(withDrafts.GetProperty("ready").GetBoolean());
        Assert.Equal(2, withDrafts.GetProperty("questions").EnumerateArray().Count(q => q.GetProperty("pending").GetBoolean()));
        var blocked = await Problem(await PublishAsync(v1, quizRequired: true), (HttpStatusCode)422);
        Assert.Contains("quiz_not_ready", blocked.GetRawText());

        // Accept one (the acceptor is recorded and audited), discard the other.
        await Json(await C(Noura).PostAsync($"{Trn}/versions/{v1}/quiz/questions/{drafts[0]}/accept", null));
        await Json(await C(Noura).PostAsync($"{Trn}/versions/{v1}/quiz/questions/{drafts[1]}/discard", null));
        await Expect(1, $"SELECT count(*) FROM trn.question WHERE id = '{drafts[0]}' AND accepted_by IS NOT NULL AND accepted_at IS NOT NULL");
        await Expect(0, $"SELECT count(*) FROM trn.question WHERE id = '{drafts[1]}'");
        await Expect(1, $"SELECT count(*) FROM kernel.audit_event WHERE action = 'trn.question.accepted' AND object_id = '{drafts[0]}'");
        await Expect(1, $"SELECT count(*) FROM kernel.audit_event WHERE action = 'trn.question.discarded' AND object_id = '{drafts[1]}'");
        Assert.Equal("question_not_draft", Code(await Problem(await C(Noura).PostAsync($"{Trn}/versions/{v1}/quiz/questions/{drafts[0]}/accept", null), HttpStatusCode.Conflict)));
        var ready = await Json(await C(Noura).GetAsync($"{Trn}/versions/{v1}/quiz"));
        Assert.True(ready.GetProperty("ready").GetBoolean());
        Assert.Equal(5, ready.GetProperty("questions").GetArrayLength());

        // The publish wizard shows the knowledge check.
        var wizard = await Json(await C(Reem).GetAsync($"/api/v1/pub/documents/{docId}/publish-draft"));
        Assert.True(wizard.GetProperty("quiz").GetProperty("ready").GetBoolean());
        Assert.Equal(5, wizard.GetProperty("quiz").GetProperty("questions").GetInt32());

        // Publish freezes it: the API answers 409 and the database refuses direct changes.
        await Json(await PublishAsync(v1, quizRequired: true));
        await DispatchAsync();
        await Expect(1, $"SELECT count(*) FROM trn.quiz WHERE version_id = '{v1}' AND frozen");
        var locked = await Problem(await C(Noura).PutAsJsonAsync($"{Trn}/versions/{v1}/quiz", new
        {
            settings = new { passMark = 80, attemptsAllowed = 2, randomize = true, drawFromBank = false }, questions = FourQuestions,
        }), HttpStatusCode.Conflict);
        Assert.Equal("quiz_locked", Code(locked));
        var ex = await Assert.ThrowsAsync<PostgresException>(() => ExecSuperAsync($"UPDATE trn.question SET text_en = 'Changed' WHERE id = '{drafts[0]}'"));
        Assert.Contains("frozen", ex.MessageText);
        _ = code;
    }

    [Fact]
    public async Task Arabic_is_required_when_the_document_is_bilingual_and_copy_forward_never_copies_attempts()
    {
        var (_, next) = await VersionsOfAsync("POL-IT-0012");
        var missing = await Problem(await C(Noura).PutAsJsonAsync($"{Trn}/versions/{next}/quiz", new
        {
            settings = new { passMark = 80, attemptsAllowed = 2, randomize = true, drawFromBank = false },
            questions = new[] { new { type = "tf", textEn = "Passwords can be shared.", textAr = (string?)null, clauseKey = "c3-2", options = new[] { new { textEn = "True", textAr = (string?)null, isCorrect = false }, new { textEn = "False", textAr = (string?)null, isCorrect = true } } } },
        }), (HttpStatusCode)422);
        Assert.Contains("missing_translation:ar", missing.GetProperty("errors").GetProperty("questions[0]").EnumerateArray().Select(e => e.GetString()));

        // A new version copies the quiz of the version it is based on.
        var (_, docId, v1) = await ApprovedAsync("Copy Forward Policy");
        await SaveQuizAsync(v1, FourQuestions);
        await Json(await PublishAsync(v1, quizRequired: true));
        await DispatchAsync();
        var v2 = await NextApprovedVersionAsync(docId, "2.0");
        var offer = await Json(await C(Noura).GetAsync($"{Trn}/versions/{v2}/quiz"));
        Assert.Equal(v1, offer.GetProperty("copyFrom").GetProperty("versionId").GetGuid());
        var copied = await Json(await C(Noura).PostAsync($"{Trn}/versions/{v2}/quiz/copy-from/{v1}", null));
        Assert.Equal(4, copied.GetProperty("questions").GetArrayLength());
        Assert.True(copied.GetProperty("ready").GetBoolean());
        await Expect(0, $"SELECT count(*) FROM trn.attempt WHERE version_id = '{v2}'");
    }

    // ── Runner + M10 gate ────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Sara_fails_twice_gets_an_extra_attempt_passes_and_acknowledges_on_that_version_only()
    {
        var (code, docId, v1) = await ApprovedAsync("Knowledge Check Runner Policy");
        var builder = await SaveQuizAsync(v1, FourQuestions);
        await Json(await PublishAsync(v1, quizRequired: true));
        await DispatchAsync();

        // Nobody without an open request takes the quiz; editors may preview it without it counting.
        Assert.Equal("no_open_attestation", Code(await Problem(await C(Noura).PostAsJsonAsync($"{Trn}/versions/{v1}/attempts", new { }), HttpStatusCode.Forbidden)));
        var preview = await Json(await C(Noura).PostAsJsonAsync($"{Trn}/versions/{v1}/attempts", new { preview = true }));
        var previewResult = await Json(await SubmitAsync(Noura, preview.GetProperty("attemptId").GetGuid(), AnswersFor(preview, builder, 1)));
        Assert.True(previewResult.GetProperty("preview").GetBoolean());
        Assert.Equal(JsonValueKind.Array, previewResult.GetProperty("review").ValueKind);

        // The panel asks for the quiz; acknowledging without it is refused.
        var panel = await Json(await C(Sara).GetAsync($"/api/v1/att/documents/{docId}/my"));
        var attestation = panel.GetProperty("id").GetGuid();
        Assert.True(panel.GetProperty("quiz").GetProperty("required").GetBoolean());
        Assert.False(panel.GetProperty("quiz").GetProperty("passed").GetBoolean());
        var hash = panel.GetProperty("statements").EnumerateArray().First(s => s.GetProperty("language").GetString() == "en").GetProperty("hash").GetString();
        Assert.Equal("quiz_not_passed", Code(await Problem(await C(Sara).PostAsJsonAsync($"/api/v1/att/{attestation}/acknowledge", new { language = "en", statementHash = hash, agree = true }), (HttpStatusCode)422)));

        // Start: questions without any answer flag. A reload serves the same attempt.
        var startResponse = await C(Sara).PostAsJsonAsync($"{Trn}/versions/{v1}/attempts", new { language = "ar" });
        var raw = await startResponse.Content.ReadAsStringAsync();
        Assert.True(startResponse.IsSuccessStatusCode, raw);
        Assert.DoesNotContain("correct", raw, StringComparison.OrdinalIgnoreCase);
        var start = JsonDocument.Parse(raw).RootElement;
        Assert.Equal(4, start.GetProperty("questions").GetArrayLength());
        Assert.Equal(2, start.GetProperty("attemptsLeft").GetInt32());
        Assert.Equal("مشاركة كلمات المرور؟", start.GetProperty("questions").EnumerateArray().Select(q => q.GetProperty("text").GetString()).First(t => t!.StartsWith("مشاركة")));
        var again = await Json(await C(Sara).PostAsJsonAsync($"{Trn}/versions/{v1}/attempts", new { language = "ar" }));
        Assert.Equal(start.GetProperty("attemptId").GetGuid(), again.GetProperty("attemptId").GetGuid());
        var attempt1 = start.GetProperty("attemptId").GetGuid();

        // Incomplete answers are refused; someone else's attempt is invisible.
        Assert.Equal("answers_incomplete", Code(await Problem(await SubmitAsync(Sara, attempt1, new Dictionary<string, string[]>()), (HttpStatusCode)422)));
        await Problem(await SubmitAsync(Khalid, attempt1, AnswersFor(start, builder, 0)), HttpStatusCode.NotFound);

        // 75%: failed, one attempt left, no answers revealed. The same Idempotency-Key replays; a new key is a conflict.
        var key = Guid.NewGuid().ToString();
        var first = await Json(await SubmitAsync(Sara, attempt1, AnswersFor(start, builder, 1), key));
        Assert.Equal(75, first.GetProperty("score").GetInt32());
        Assert.False(first.GetProperty("passed").GetBoolean());
        Assert.Equal(1, first.GetProperty("attemptsLeft").GetInt32());
        Assert.Equal(JsonValueKind.Null, first.GetProperty("review").ValueKind);
        var replay = await Json(await SubmitAsync(Sara, attempt1, AnswersFor(start, builder, 1), key));
        Assert.Equal(first.GetRawText(), replay.GetRawText());
        Assert.Equal("attempt_submitted", Code(await Problem(await SubmitAsync(Sara, attempt1, AnswersFor(start, builder, 0)), HttpStatusCode.Conflict)));
        await Expect(1, $"SELECT count(*) FROM trn.attempt WHERE version_id = '{v1}' AND submitted_at IS NOT NULL AND NOT preview");
        // A submitted attempt is immutable in the database too.
        await Assert.ThrowsAsync<PostgresException>(() => ExecSuperAsync($"UPDATE trn.attempt SET score = 100 WHERE id = '{attempt1}'"));

        // Second failure is final: the owner is told, and there's nothing left to start.
        var second = await Json(await C(Sara).PostAsJsonAsync($"{Trn}/versions/{v1}/attempts", new { language = "en" }));
        var final = await Json(await SubmitAsync(Sara, second.GetProperty("attemptId").GetGuid(), AnswersFor(second, builder, 2)));
        Assert.Equal(50, final.GetProperty("score").GetInt32());
        Assert.True(final.GetProperty("final").GetBoolean());
        Assert.Equal(0, final.GetProperty("attemptsLeft").GetInt32());
        Assert.Equal(JsonValueKind.Null, final.GetProperty("review").ValueKind);
        Assert.Equal("no_attempts_left", Code(await Problem(await C(Sara).PostAsJsonAsync($"{Trn}/versions/{v1}/attempts", new { }), HttpStatusCode.Conflict)));
        var noura = await f.ScalarAsync("SELECT count(*) FROM iam.\"user\" WHERE email = 'noura.alharbi@nour.example'", f.Nour.Id, f.AppConnectionString);
        Assert.Equal(1, noura);
        await DispatchAsync();
        await Expect(1, $"SELECT count(*) FROM ntf.notification n JOIN iam.\"user\" u ON u.id = n.user_id WHERE n.event_key = 'quiz.failed_max_attempts' AND n.object_id = '{code}' AND u.email = 'noura.alharbi@nour.example'");
        await Expect(1, $"SELECT count(*) FROM kernel.outbox_message WHERE type = 'Trn.QuizFailedFinal' AND payload->>'versionId' = '{v1}'");

        // Statistics: two attempts by one person, no pass, one final failure; the owner can grant.
        var stats = await Json(await C(Noura).GetAsync($"{Trn}/versions/{v1}/quiz/stats"));
        Assert.Equal(2, stats.GetProperty("attempts").GetInt32());
        Assert.Equal(0, stats.GetProperty("passRate").GetInt32());
        Assert.Equal(63, stats.GetProperty("averageScore").GetInt32());
        Assert.Equal(1, stats.GetProperty("finalFailures").GetInt32());
        Assert.True(stats.GetProperty("canGrant").GetBoolean());
        Assert.Equal(JsonValueKind.String, stats.GetProperty("mostMissed").ValueKind);
        var saraId = stats.GetProperty("failures")[0].GetProperty("userId").GetGuid();
        await Problem(await C(Sara).GetAsync($"{Trn}/versions/{v1}/quiz/stats"), HttpStatusCode.Forbidden);

        // One extra attempt (reason required, audited); a manager can't grant it.
        Assert.Equal("reason_required", Code(await Problem(await C(Noura).PostAsJsonAsync($"{Trn}/versions/{v1}/users/{saraId}/extra-attempt", new { reason = "ok" }), (HttpStatusCode)422)));
        await Problem(await C(Khalid).PostAsJsonAsync($"{Trn}/versions/{v1}/users/{saraId}/extra-attempt", new { reason = "Please let her try again." }), HttpStatusCode.Forbidden);
        var grant = await C(Noura).PostAsJsonAsync($"{Trn}/versions/{v1}/users/{saraId}/extra-attempt", new { reason = "Discussed the policy with her." });
        Assert.Equal(HttpStatusCode.NoContent, grant.StatusCode);
        await Expect(1, $"SELECT count(*) FROM kernel.audit_event WHERE action = 'trn.quiz.extra_attempt_granted' AND object_id = '{saraId}'");
        Assert.Equal("attempts_remaining", Code(await Problem(await C(Noura).PostAsJsonAsync($"{Trn}/versions/{v1}/users/{saraId}/extra-attempt", new { reason = "Discussed the policy with her." }), HttpStatusCode.Conflict)));

        // Third attempt passes: the review shows the answers, the panel unlocks and the record keeps the score.
        var third = await Json(await C(Sara).PostAsJsonAsync($"{Trn}/versions/{v1}/attempts", new { language = "en" }));
        Assert.Equal(1, third.GetProperty("attemptsLeft").GetInt32());
        var pass = await Json(await SubmitAsync(Sara, third.GetProperty("attemptId").GetGuid(), AnswersFor(third, builder, 0)));
        Assert.Equal(100, pass.GetProperty("score").GetInt32());
        Assert.True(pass.GetProperty("passed").GetBoolean());
        Assert.Equal(4, pass.GetProperty("review").GetArrayLength());
        Assert.Equal("quiz_already_passed", Code(await Problem(await C(Sara).PostAsJsonAsync($"{Trn}/versions/{v1}/attempts", new { }), HttpStatusCode.Conflict)));
        var unlocked = await Json(await C(Sara).GetAsync($"/api/v1/att/documents/{docId}/my"));
        Assert.True(unlocked.GetProperty("quiz").GetProperty("passed").GetBoolean());
        Assert.True(unlocked.GetProperty("canAcknowledge").GetBoolean());
        await Json(await C(Sara).PostAsJsonAsync($"/api/v1/att/{attestation}/acknowledge", new { language = "en", statementHash = hash, agree = true }));
        await Expect(1, $"SELECT count(*) FROM att.attestation WHERE id = '{attestation}' AND status = 'completed' AND quiz_score = 100 AND quiz_attempt_id = '{third.GetProperty("attemptId").GetGuid()}'");
        await DispatchAsync();
        await Expect(1, $"SELECT count(*) FROM kernel.outbox_message WHERE type = 'Trn.QuizPassed' AND payload->>'versionId' = '{v1}'");

        // BR-21: a pass on 1.0 doesn't count for 2.0.
        var v2 = await NextApprovedVersionAsync(docId, "2.0");
        await SaveQuizAsync(v2, FourQuestions);
        await using var scope = await f.TenantScope(f.Nour);
        var gate = scope.ServiceProvider.GetRequiredService<Epms.Modules.Att.Contracts.IQuizGate>();
        Assert.True(await gate.HasPassedAsync(saraId, v1, default));
        Assert.False(await gate.HasPassedAsync(saraId, v2, default));
    }

    // ── LMS ──────────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task LMS_completions_need_the_client_scope_and_are_idempotent()
    {
        var docId = await DocIdAsync("POL-IS-0001");
        var link = (await Json(await C(Noura).GetAsync($"{Trn}/documents/{docId}/lms-links"))).GetProperty("items")[0].GetProperty("id").GetGuid();
        var body = new { linkId = link, userRef = "reem.aldosari@nour.example", completedAt = f.Clock.UtcNow.AddDays(-1), score = 88, externalRef = $"lms-{Guid.NewGuid():N}" };

        await Problem(await C(Reem).PostAsJsonAsync($"{Trn}/lms/completions", body), HttpStatusCode.Forbidden);
        var client = C(Reem);
        client.DefaultRequestHeaders.Add("X-Dev-Permissions", TrnPermissions.CompletionsWrite);
        var created = await client.PostAsJsonAsync($"{Trn}/lms/completions", body);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var first = await Json(created);
        var repeat = await client.PostAsJsonAsync($"{Trn}/lms/completions", body);
        Assert.Equal(HttpStatusCode.OK, repeat.StatusCode);
        Assert.Equal(first.GetProperty("id").GetGuid(), (await Json(repeat)).GetProperty("id").GetGuid());
        await Expect(1, $"SELECT count(*) FROM trn.lms_completion WHERE external_ref = '{body.externalRef}'");
        await Expect(1, $"SELECT count(*) FROM kernel.outbox_message WHERE type = 'Trn.LmsCompletionRecorded' AND payload->>'linkId' = '{link}' AND payload->>'score' = '88'");

        Assert.Equal("user_not_found", Code(await Problem(await client.PostAsJsonAsync($"{Trn}/lms/completions", body with { userRef = "nobody@nour.example" }), HttpStatusCode.NotFound)));
        Assert.Equal("lms_completion_invalid", Code(await Problem(await client.PostAsJsonAsync($"{Trn}/lms/completions", body with { score = 140 }), (HttpStatusCode)422)));
        // A link with completions stays.
        Assert.Equal("lms_link_has_completions", Code(await Problem(await C(Noura).DeleteAsync($"{Trn}/documents/{docId}/lms-links/{link}"), HttpStatusCode.Conflict)));
        // Only https links; LTI waits for M20.
        var invalid = await Problem(await C(Noura).PostAsJsonAsync($"{Trn}/documents/{docId}/lms-links", new { titleEn = "Course", titleAr = "دورة", url = "http://lms.example/x", kind = "lti13" }), (HttpStatusCode)422);
        Assert.Contains("url", invalid.GetProperty("errors").EnumerateObject().Select(p => p.Name));
        Assert.Contains("kind", invalid.GetProperty("errors").EnumerateObject().Select(p => p.Name));
    }

    // ── Learning editor ──────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Learning_aids_need_both_languages_and_AI_drafts_stay_hidden_until_accepted()
    {
        var (_, next) = await VersionsOfAsync("POL-IT-0012");
        var bad = await Problem(await C(Noura).PutAsJsonAsync($"{Trn}/versions/{next}/learning", new
        {
            summary = new { en = "Summary", ar = (string?)null },
            highlights = new { en = new[] { "One" }, ar = new[] { "واحد" } },
            faqs = new[] { new { qEn = "Q?", qAr = "س؟", aEn = "A.", aAr = (string?)null } },
        }), (HttpStatusCode)422);
        Assert.Equal("learning_invalid", Code(bad));
        Assert.Equal("missing_translation:ar", bad.GetProperty("errors").GetProperty("summary")[0].GetString());
        Assert.Equal("missing_translation:ar", bad.GetProperty("errors").GetProperty("faqs[0]")[0].GetString());

        var saved = await Json(await C(Noura).PutAsJsonAsync($"{Trn}/versions/{next}/learning", new
        {
            summary = new { en = "The short version.", ar = "النسخة المختصرة." },
            highlights = new { en = new[] { "One", "Two" }, ar = new[] { "واحد", "اثنان" } },
            faqs = new[] { new { qEn = "Q?", qAr = "س؟", aEn = "A.", aAr = "ج." } },
        }));
        Assert.Equal(2, saved.GetProperty("highlights").GetProperty("en").GetArrayLength());

        await using (var scope = await f.TenantScope(f.Nour))
            await scope.ServiceProvider.GetRequiredService<ILearningDraftSink>().SetDraftAsync(next, "summary", "AI summary.", "ملخص آلي.", "claude-sonnet-5-5", default);
        var reader = await Json(await C(Noura).GetAsync($"{Trn}/versions/{next}/learning?lang=en"));
        Assert.Equal("The short version.", reader.GetProperty("summary").GetProperty("text").GetString());
        var editor = await Json(await C(Noura).GetAsync($"{Trn}/versions/{next}/learning/edit"));
        var draftId = editor.GetProperty("summaryDraft").GetProperty("id").GetGuid();
        await Json(await C(Noura).PostAsync($"{Trn}/learning/{draftId}/accept", null));
        var after = await Json(await C(Noura).GetAsync($"{Trn}/versions/{next}/learning?lang=ar"));
        Assert.Equal("ملخص آلي.", after.GetProperty("summary").GetProperty("text").GetString());
        Assert.True(after.GetProperty("summary").GetProperty("ai").GetBoolean());
        await Expect(1, $"SELECT count(*) FROM trn.learning_aid WHERE version_id = '{next}' AND kind = 'summary'");
        await Expect(1, $"SELECT count(*) FROM kernel.audit_event WHERE action = 'trn.learning.accepted' AND object_id = '{draftId}'");
        // Readers never edit.
        await Problem(await C(Sara).PutAsJsonAsync($"{Trn}/versions/{next}/learning", new { }), HttpStatusCode.NotFound);
    }

    // ── Imports (SDC-24) ─────────────────────────────────────────────────────────────────────────────────────────────

    private static byte[] Workbook(IEnumerable<string?[]> rows)
    {
        using var wb = new XLWorkbook();
        var ws = wb.Worksheets.Add("data");
        var r = 1;
        foreach (var row in rows)
        {
            for (var col = 0; col < row.Length; col++) ws.Cell(r, col + 1).SetValue(row[col] ?? "");
            r++;
        }
        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return ms.ToArray();
    }

    private async Task<(string Id, JsonElement Dry)> DryRunAsync(HttpClient c, string importer, byte[] file)
    {
        var fileId = await FilePipelineTests.UploadAsync(f, c, "import.xlsx", file, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
        var job = await Json(await c.PostAsJsonAsync("/api/v1/kernel/imports", new { importerKey = importer, fileId }));
        var id = job.GetProperty("id").GetString()!;
        return (id, await Json(await c.PostAsync($"/api/v1/kernel/imports/{id}/dry-run", null)));
    }

    [Fact]
    public async Task Questions_and_LMS_completions_are_importable_and_reruns_are_unchanged()
    {
        // Questions: two valid rows and one with a correct option that does not exist.
        var (code, _, v1) = await ApprovedAsync("Question Import Policy");
        var header = new[] { "Document ID *", "Version (blank: the working version)", "Type (single, multi, tf) *", "Question (English) *", "Question (Arabic)",
            "Options (English, separated by |) *", "Options (Arabic, separated by |)", "Correct options (numbers, separated by ,) *", "Clause key" };
        var rows = new List<string?[]>
        {
            header,
            new string?[] { code, null, "single", "Where may Confidential files be stored?", "أين تُحفظ الملفات السرية؟", "Personal cloud|Approved storage", "سحابة شخصية|تخزين معتمد", "2", null },
            new string?[] { code, null, "multi", "Which protect your account?", "ما الذي يحمي حسابك؟", "MFA|Long passphrase|Sharing", "المصادقة|عبارة طويلة|المشاركة", "1,2", null },
            new string?[] { code, null, "single", "Broken row?", "صف معطوب؟", "A|B", "أ|ب", "5", null },
        };
        var noura = C(Noura);
        var (id, dry) = await DryRunAsync(noura, "trn.questions", Workbook(rows));
        Assert.Equal(2, dry.GetProperty("counts").GetProperty("create").GetInt32());
        Assert.Equal(1, dry.GetProperty("counts").GetProperty("error").GetInt32());
        Assert.Equal(HttpStatusCode.Accepted, (await noura.PostAsync($"/api/v1/kernel/imports/{id}/commit", null)).StatusCode);
        await f.DrainJobsAsync();
        var quiz = await Json(await noura.GetAsync($"{Trn}/versions/{v1}/quiz"));
        Assert.Equal(2, quiz.GetProperty("questions").GetArrayLength());
        Assert.True(quiz.GetProperty("ready").GetBoolean());
        var (_, again) = await DryRunAsync(noura, "trn.questions", Workbook(rows.Take(3)));
        Assert.Equal(2, again.GetProperty("counts").GetProperty("unchanged").GetInt32());
        // An employee cannot run the question importer.
        var employee = await C(Sara).GetFromJsonAsync<JsonElement>("/api/v1/kernel/importers");
        Assert.DoesNotContain(employee.EnumerateArray(), i => i.GetProperty("key").GetString() == "trn.questions");

        // LMS completions: needs the completions scope; a rerun is unchanged.
        var docId = await DocIdAsync("POL-IS-0001");
        var url = (await Json(await noura.GetAsync($"{Trn}/documents/{docId}/lms-links"))).GetProperty("items")[0].GetProperty("url").GetString();
        var lmsRows = new List<string?[]>
        {
            new[] { "User e-mail *", "Document ID *", "Course address *", "Completed on *", "Score (0–100)", "LMS record ID *" },
            new string?[] { "omar.alzahrani@nour.example", "POL-IS-0001", url, f.Clock.UtcNow.AddDays(-2).ToString("yyyy-MM-dd"), "77", "IMP-OMAR-1" },
            new string?[] { "nobody@nour.example", "POL-IS-0001", url, f.Clock.UtcNow.AddDays(-2).ToString("yyyy-MM-dd"), "70", "IMP-X" },
        };
        var lms = C(Reem);
        lms.DefaultRequestHeaders.Add("X-Dev-Permissions", TrnPermissions.CompletionsWrite);
        var (lid, ldry) = await DryRunAsync(lms, "trn.lms_completions", Workbook(lmsRows));
        Assert.Equal(1, ldry.GetProperty("counts").GetProperty("create").GetInt32());
        Assert.Equal(1, ldry.GetProperty("counts").GetProperty("error").GetInt32()); // the unknown person
        Assert.Equal(HttpStatusCode.Accepted, (await lms.PostAsync($"/api/v1/kernel/imports/{lid}/commit", null)).StatusCode);
        await f.DrainJobsAsync();
        Assert.Equal(1, await f.ScalarAsync("SELECT count(*) FROM trn.lms_completion WHERE external_ref = 'IMP-OMAR-1' AND source = 'import'", f.Nour.Id, f.AppConnectionString));
        var (_, lagain) = await DryRunAsync(lms, "trn.lms_completions", Workbook(lmsRows.Take(2)));
        Assert.Equal(1, lagain.GetProperty("counts").GetProperty("unchanged").GetInt32());
    }
}
