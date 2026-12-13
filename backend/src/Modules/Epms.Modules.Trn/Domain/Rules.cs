namespace Epms.Modules.Trn.Domain;

public sealed record OptionInput(Guid? Id, string TextEn, string? TextAr, bool IsCorrect);
public sealed record QuestionInput(Guid? Id, string Type, string TextEn, string? TextAr, string? ClauseKey, bool InBank, IReadOnlyList<OptionInput> Options,
    bool PendingAi = false);
public sealed record QuizSettings(int PassMark, int? AttemptsAllowed, bool Randomize, bool DrawFromBank, int? DrawCount);
public sealed record QuestionError(int Index, Guid? QuestionId, string Code);

/// <summary>A question as served: its type and the ids of its correct options.</summary>
public sealed record ServedQuestion(Guid Id, string Type, IReadOnlySet<Guid> Correct);

/// <summary>Builder validation, drawing and scoring (M11 §5). Pure, so it is unit tested without a database.</summary>
public static class QuizRules
{
    public const int DefaultPassMark = 80, DefaultAttempts = 2, MaxAttempts = 10, MaxQuestions = 100, MaxOptions = 8, MaxText = 1000;

    public static bool PassMarkValid(int mark) => mark is >= 50 and <= 100 && mark % 5 == 0;

    /// <summary>Settings errors (pass mark, attempts, bank size). The bank counts accepted questions marked "in bank".</summary>
    public static IReadOnlyList<string> SettingsErrors(QuizSettings s, int bankSize)
    {
        var errors = new List<string>();
        if (!PassMarkValid(s.PassMark)) errors.Add("pass_mark_invalid");
        if (s.AttemptsAllowed is { } a && a is < 1 or > MaxAttempts) errors.Add("attempts_invalid");
        if (s.DrawFromBank)
        {
            if (s.DrawCount is not { } n || n < 1) errors.Add("draw_count_invalid");
            else if (n > bankSize) errors.Add("bank_too_small");
        }
        return errors;
    }

    /// <summary>
    /// Errors per question. Arabic text is required for the question and every option when the document requires Arabic (code
    /// <c>missing_translation:ar</c>). True/false has exactly two options with one correct; single choice exactly one correct; multiple
    /// choice at least one; both need two or more options.
    /// </summary>
    public static IReadOnlyList<QuestionError> QuestionErrors(IReadOnlyList<QuestionInput> questions, bool requireArabic)
    {
        var errors = new List<QuestionError>();
        if (questions.Count > MaxQuestions) errors.Add(new QuestionError(-1, null, "too_many_questions"));
        for (var i = 0; i < questions.Count; i++)
        {
            var q = questions[i];
            void E(string code) => errors.Add(new QuestionError(i, q.Id, code));
            if (!QuestionTypes.All.Contains(q.Type)) { E("type_invalid"); continue; }
            if (string.IsNullOrWhiteSpace(q.TextEn)) E("text_required");
            if (q.TextEn.Length > MaxText || (q.TextAr?.Length ?? 0) > MaxText) E("text_too_long");
            var correct = q.Options.Count(o => o.IsCorrect);
            if (q.Type == QuestionTypes.TrueFalse)
            {
                if (q.Options.Count != 2) E("tf_requires_two_options");
                else if (correct != 1) E("no_correct_option");
            }
            else
            {
                if (q.Options.Count < 2) E("too_few_options");
                if (q.Options.Count > MaxOptions) E("too_many_options");
                if (correct == 0) E("no_correct_option");
                else if (q.Type == QuestionTypes.Single && correct > 1) E("one_correct_option");
                if (q.Type != QuestionTypes.TrueFalse && q.Options.Any(o => string.IsNullOrWhiteSpace(o.TextEn))) E("option_text_required");
            }
            if (requireArabic && (string.IsNullOrWhiteSpace(q.TextAr)
                || (q.Type != QuestionTypes.TrueFalse && q.Options.Any(o => string.IsNullOrWhiteSpace(o.TextAr)))))
                E("missing_translation:ar");
        }
        return errors;
    }

    /// <summary>Ready to serve: valid, at least one accepted question, and no AI draft waiting for review (BR-20).</summary>
    public static bool IsReady(IReadOnlyList<QuestionInput> questions, IReadOnlyList<string> settingsErrors, IReadOnlyList<QuestionError> questionErrors) =>
        settingsErrors.Count == 0 && questionErrors.Count == 0 && questions.Any(q => !q.PendingAi) && !questions.Any(q => q.PendingAi);

    /// <summary>
    /// The questions of one attempt: every accepted question not in the bank, plus <c>DrawCount</c> distinct bank questions when drawing
    /// from the bank (otherwise all of them). With randomise on, question and option order are shuffled; otherwise the author's order.
    /// Returns question id → option ids in serving order.
    /// </summary>
    public static IReadOnlyList<(Guid QuestionId, IReadOnlyList<Guid> OptionIds)> Draw(
        IReadOnlyList<(Guid Id, int Order, bool InBank, IReadOnlyList<(Guid Id, int Order)> Options)> accepted, QuizSettings s, Random rnd)
    {
        var ordered = accepted.OrderBy(q => q.Order).ToList();
        var chosen = s.DrawFromBank && s.DrawCount is { } n
            ? ordered.Where(q => !q.InBank).Concat(Shuffle(ordered.Where(q => q.InBank).ToList(), rnd).Take(n)).ToList()
            : ordered;
        if (s.Randomize) chosen = Shuffle(chosen, rnd);
        else chosen = [.. chosen.OrderBy(q => q.Order)];
        return chosen.Select(q => (q.Id, (IReadOnlyList<Guid>)(s.Randomize
            ? Shuffle(q.Options.ToList(), rnd).Select(o => o.Id).ToList()
            : q.Options.OrderBy(o => o.Order).Select(o => o.Id).ToList()))).ToList();
    }

    private static List<T> Shuffle<T>(List<T> items, Random rnd)
    {
        var list = new List<T>(items);
        for (var i = list.Count - 1; i > 0; i--)
        {
            var j = rnd.Next(i + 1);
            (list[i], list[j]) = (list[j], list[i]);
        }
        return list;
    }

    /// <summary>
    /// One point per question answered exactly right: single and true/false when the chosen option is the correct one, multiple choice
    /// only when the chosen set equals the correct set (no partial credit). Score = round(points / served × 100).
    /// </summary>
    public static (int Points, int Score) Score(IReadOnlyList<ServedQuestion> served, IReadOnlyDictionary<Guid, IReadOnlyList<Guid>> answers)
    {
        if (served.Count == 0) return (0, 0);
        var points = served.Count(q => answers.TryGetValue(q.Id, out var chosen) && chosen.Distinct().Count() == chosen.Count
            && (q.Type == QuestionTypes.Multi ? chosen.Count == q.Correct.Count && chosen.All(q.Correct.Contains) : chosen.Count == 1 && q.Correct.Contains(chosen[0])));
        return (points, (int)Math.Round(points * 100m / served.Count, MidpointRounding.AwayFromZero));
    }

    public static bool Passed(int score, int passMark) => score >= passMark;

    /// <summary>Attempts left (null = unlimited): allowed plus granted extras, minus submitted attempts.</summary>
    public static int? AttemptsLeft(int? allowed, int grants, int used) => allowed is { } a ? Math.Max(0, a + grants - used) : null;

    /// <summary>Every served question has an answer, and single/true-false answers name one option.</summary>
    public static bool Complete(IReadOnlyList<ServedQuestion> served, IReadOnlyDictionary<Guid, IReadOnlyList<Guid>> answers) =>
        served.All(q => answers.TryGetValue(q.Id, out var a) && a.Count > 0 && (q.Type == QuestionTypes.Multi || a.Count == 1));
}

/// <summary>Learning aid limits (M11 §7.4).</summary>
public static class LearningRules
{
    public const int SummaryMax = 600, HighlightsMax = 8, HighlightMax = 300, FaqMax = 30, FaqTextMax = 2000;

    /// <summary>Highlights are stored as a markdown bullet list; these convert both ways.</summary>
    public static string ToBullets(IEnumerable<string> items) => string.Join('\n', items.Select(i => i.Trim()).Where(i => i.Length > 0).Select(i => $"- {i}"));

    public static IReadOnlyList<string> FromBullets(string? text) => string.IsNullOrWhiteSpace(text)
        ? []
        : text.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).Select(l => l.StartsWith("- ") ? l[2..].Trim() : l.TrimStart('-', '*', ' ')).ToList();
}
