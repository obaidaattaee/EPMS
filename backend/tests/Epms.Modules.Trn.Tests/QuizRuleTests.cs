using Epms.Modules.Trn.Domain;

namespace Epms.Modules.Trn.Tests;

public class QuizRuleTests
{
    private static readonly Guid A = Guid.NewGuid(), B = Guid.NewGuid(), C = Guid.NewGuid();

    private static Dictionary<Guid, IReadOnlyList<Guid>> Answers(params (Guid Q, Guid[] Chosen)[] a) => a.ToDictionary(x => x.Q, x => (IReadOnlyList<Guid>)x.Chosen);

    [Fact]
    public void Single_and_true_false_score_one_point_for_the_correct_option()
    {
        Guid q1 = Guid.NewGuid(), q2 = Guid.NewGuid();
        var served = new[] { new ServedQuestion(q1, QuestionTypes.Single, new HashSet<Guid> { A }), new ServedQuestion(q2, QuestionTypes.TrueFalse, new HashSet<Guid> { B }) };
        Assert.Equal((2, 100), QuizRules.Score(served, Answers((q1, [A]), (q2, [B]))));
        Assert.Equal((1, 50), QuizRules.Score(served, Answers((q1, [A]), (q2, [C]))));
        // Two options on a single choice question is never right, even when one of them is.
        Assert.Equal((0, 0), QuizRules.Score(served, Answers((q1, [A, B]), (q2, [C]))));
    }

    [Fact]
    public void Multiple_choice_needs_exactly_the_correct_set()
    {
        var q = Guid.NewGuid();
        var served = new[] { new ServedQuestion(q, QuestionTypes.Multi, new HashSet<Guid> { A, B }) };
        Assert.Equal(100, QuizRules.Score(served, Answers((q, [B, A]))).Score);
        Assert.Equal(0, QuizRules.Score(served, Answers((q, [A]))).Score);
        Assert.Equal(0, QuizRules.Score(served, Answers((q, [A, B, C]))).Score);
        Assert.Equal(0, QuizRules.Score(served, Answers((q, [A, A]))).Score);
    }

    [Fact]
    public void Score_rounds_half_away_from_zero_and_unanswered_counts_as_wrong()
    {
        var qs = Enumerable.Range(0, 8).Select(_ => new ServedQuestion(Guid.NewGuid(), QuestionTypes.Single, new HashSet<Guid> { A })).ToList();
        // 5 of 8 = 62.5 → 63.
        Assert.Equal(63, QuizRules.Score(qs, qs.Take(5).ToDictionary(q => q.Id, _ => (IReadOnlyList<Guid>)[A])).Score);
        var three = qs.Take(3).ToList();
        Assert.Equal(67, QuizRules.Score(three, three.Take(2).ToDictionary(q => q.Id, _ => (IReadOnlyList<Guid>)[A])).Score);
        Assert.Equal(0, QuizRules.Score([], Answers()).Score);
    }

    [Theory]
    [InlineData(79, 80, false)]
    [InlineData(80, 80, true)]
    [InlineData(100, 100, true)]
    [InlineData(99, 100, false)]
    public void Pass_is_score_at_or_above_the_mark(int score, int mark, bool passed) => Assert.Equal(passed, QuizRules.Passed(score, mark));

    [Fact]
    public void Attempts_left_counts_grants_and_never_goes_negative()
    {
        Assert.Equal(1, QuizRules.AttemptsLeft(2, 0, 1));
        Assert.Equal(0, QuizRules.AttemptsLeft(2, 0, 2));
        Assert.Equal(1, QuizRules.AttemptsLeft(2, 1, 2));
        Assert.Equal(0, QuizRules.AttemptsLeft(2, 0, 5));
        Assert.Null(QuizRules.AttemptsLeft(null, 0, 40));
    }

    [Fact]
    public void Complete_requires_an_answer_per_served_question_and_one_option_for_single()
    {
        Guid q1 = Guid.NewGuid(), q2 = Guid.NewGuid();
        var served = new[] { new ServedQuestion(q1, QuestionTypes.Single, new HashSet<Guid> { A }), new ServedQuestion(q2, QuestionTypes.Multi, new HashSet<Guid> { A, B }) };
        Assert.True(QuizRules.Complete(served, Answers((q1, [A]), (q2, [A, B]))));
        Assert.False(QuizRules.Complete(served, Answers((q1, [A]))));
        Assert.False(QuizRules.Complete(served, Answers((q1, [A, B]), (q2, [A]))));
        Assert.False(QuizRules.Complete(served, Answers((q1, [A]), (q2, []))));
    }

    private static QuestionInput Q(string type, int options = 3, int correct = 1, string? ar = "نص", bool pending = false, bool inBank = true) =>
        new(null, type, "Text", ar, "c3-2", inBank,
            Enumerable.Range(0, options).Select(i => new OptionInput(null, $"Option {i}", ar is null ? null : $"خيار {i}", i < correct)).ToList(), pending);

    [Fact]
    public void Question_validation_catches_each_rule()
    {
        string[] Codes(QuestionInput q, bool ar = false) => QuizRules.QuestionErrors([q], ar).Select(e => e.Code).ToArray();
        Assert.Empty(Codes(Q(QuestionTypes.Single)));
        Assert.Contains("no_correct_option", Codes(Q(QuestionTypes.Single, correct: 0)));
        Assert.Contains("one_correct_option", Codes(Q(QuestionTypes.Single, correct: 2)));
        Assert.Empty(Codes(Q(QuestionTypes.Multi, correct: 2)));
        Assert.Contains("too_few_options", Codes(Q(QuestionTypes.Multi, options: 1)));
        Assert.Contains("too_many_options", Codes(Q(QuestionTypes.Single, options: 9)));
        Assert.Contains("tf_requires_two_options", Codes(Q(QuestionTypes.TrueFalse, options: 3)));
        Assert.Empty(Codes(Q(QuestionTypes.TrueFalse, options: 2)));
        Assert.Contains("missing_translation:ar", Codes(Q(QuestionTypes.Single, ar: null), ar: true));
        Assert.Empty(Codes(Q(QuestionTypes.Single, ar: null), ar: false));
        Assert.Contains("type_invalid", Codes(Q("essay")));
        Assert.Contains("text_required", Codes(Q(QuestionTypes.Single) with { TextEn = " " }));
    }

    [Fact]
    public void Settings_validation_covers_pass_mark_attempts_and_bank_size()
    {
        Assert.Empty(QuizRules.SettingsErrors(new QuizSettings(80, 2, true, false, null), 0));
        Assert.Contains("pass_mark_invalid", QuizRules.SettingsErrors(new QuizSettings(82, 2, true, false, null), 0));
        Assert.Contains("pass_mark_invalid", QuizRules.SettingsErrors(new QuizSettings(45, 2, true, false, null), 0));
        Assert.Contains("attempts_invalid", QuizRules.SettingsErrors(new QuizSettings(80, 0, true, false, null), 0));
        Assert.Empty(QuizRules.SettingsErrors(new QuizSettings(80, null, true, false, null), 0));
        Assert.Contains("bank_too_small", QuizRules.SettingsErrors(new QuizSettings(80, 2, true, true, 4), 3));
        Assert.Contains("draw_count_invalid", QuizRules.SettingsErrors(new QuizSettings(80, 2, true, true, null), 3));
        Assert.Empty(QuizRules.SettingsErrors(new QuizSettings(80, 2, true, true, 3), 3));
    }

    [Fact]
    public void A_quiz_with_an_unaccepted_ai_draft_or_no_accepted_question_is_not_ready()
    {
        var ok = Q(QuestionTypes.Single);
        Assert.True(QuizRules.IsReady([ok], [], []));
        Assert.False(QuizRules.IsReady([ok, Q(QuestionTypes.Single, pending: true)], [], []));
        Assert.False(QuizRules.IsReady([Q(QuestionTypes.Single, pending: true)], [], []));
        Assert.False(QuizRules.IsReady([], [], []));
        Assert.False(QuizRules.IsReady([ok], ["bank_too_small"], []));
    }

    private static List<(Guid Id, int Order, bool InBank, IReadOnlyList<(Guid Id, int Order)> Options)> Pool(int n, int fixedCount = 0) =>
        Enumerable.Range(0, n).Select(i => (Guid.NewGuid(), i, i >= fixedCount,
            (IReadOnlyList<(Guid, int)>)Enumerable.Range(0, 4).Select(j => (Guid.NewGuid(), j)).ToList())).ToList();

    [Fact]
    public void Without_randomise_the_author_order_is_kept()
    {
        var pool = Pool(5);
        var drawn = QuizRules.Draw(pool, new QuizSettings(80, 2, false, false, null), new Random(1));
        Assert.Equal(pool.Select(p => p.Id), drawn.Select(d => d.QuestionId));
        Assert.Equal(pool[0].Options.Select(o => o.Id), drawn[0].OptionIds);
    }

    [Fact]
    public void Randomise_shuffles_questions_and_options_reproducibly_per_seed()
    {
        var pool = Pool(8);
        var s = new QuizSettings(80, 2, true, false, null);
        var a = QuizRules.Draw(pool, s, new Random(42));
        var b = QuizRules.Draw(pool, s, new Random(42));
        Assert.Equal(a.Select(x => x.QuestionId), b.Select(x => x.QuestionId));
        Assert.Equal(a.SelectMany(x => x.OptionIds), b.SelectMany(x => x.OptionIds));
        Assert.Equal(pool.Select(p => p.Id).OrderBy(x => x), a.Select(x => x.QuestionId).OrderBy(x => x));
        // Over many seeds both orders change at least once.
        var orders = Enumerable.Range(0, 30).Select(seed => QuizRules.Draw(pool, s, new Random(seed))).ToList();
        Assert.Contains(orders, d => !d.Select(x => x.QuestionId).SequenceEqual(pool.Select(p => p.Id)));
        Assert.Contains(orders, d => !d[0].OptionIds.SequenceEqual(pool.First(p => p.Id == d[0].QuestionId).Options.Select(o => o.Id)));
    }

    [Fact]
    public void Bank_draw_serves_fixed_questions_plus_distinct_bank_questions()
    {
        var pool = Pool(10, fixedCount: 2);
        var s = new QuizSettings(80, 2, true, true, 3);
        for (var seed = 0; seed < 50; seed++)
        {
            var drawn = QuizRules.Draw(pool, s, new Random(seed)).Select(d => d.QuestionId).ToList();
            Assert.Equal(5, drawn.Count);
            Assert.Equal(5, drawn.Distinct().Count());
            Assert.Contains(pool[0].Id, drawn);
            Assert.Contains(pool[1].Id, drawn);
        }
    }

    [Fact]
    public void Highlights_round_trip_through_bullets()
    {
        var items = new[] { "One", "  Two  ", "", "Three" };
        var text = LearningRules.ToBullets(items);
        Assert.Equal("- One\n- Two\n- Three", text);
        Assert.Equal(["One", "Two", "Three"], LearningRules.FromBullets(text));
        Assert.Empty(LearningRules.FromBullets(null));
    }
}
