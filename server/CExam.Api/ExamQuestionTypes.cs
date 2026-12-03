using System.Text;
using System.Text.Json;

public static class ExamQuestionTypes
{
    public const string SingleChoice = "SingleChoice";
    public const string FillBlank = "FillBlank";
    public const string Program = "Program";
    public const string Automatic = "Automatic";
    public const string Manual = "Manual";
    public const string Mixed = "Mixed";
    public const int MaxCodeCharacters = 16_384;
    public const int MaxBlankCharacters = 500;
    public const int MaxFeedbackCharacters = 1_000;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static string? Validate(QuestionInput question)
    {
        if (question.PracticeExplanation?.Trim().Length > 500) return "练习解析最多 500 字。";
        if (string.IsNullOrWhiteSpace(question.Stem) || question.Stem.Length > 4000 || question.Points is <= 0 ||
            question.Visibility is not (QuestionVisibilities.TeacherPrivate or QuestionVisibilities.ClassOnly or QuestionVisibilities.PublicPractice))
            return "请填写有效题干、分值和可见性。";

        return question.QuestionType switch
        {
            SingleChoice when new[] { question.OptionA, question.OptionB, question.OptionC, question.OptionD }
                .All(option => !string.IsNullOrWhiteSpace(option) && option.Length <= 500) &&
                question.CorrectOption is >= 1 and <= 4 && question.Definition is null => null,
            FillBlank when question.Visibility != QuestionVisibilities.PublicPractice &&
                question.Definition is { AcceptedAnswers: { Count: >= 1 and <= 10 } answers, TestCases: null or { Count: 0 }, ScoringMode: null or "" } &&
                answers.All(answer => !string.IsNullOrWhiteSpace(answer) && answer.Length <= MaxBlankCharacters) => null,
            Program when question.Visibility != QuestionVisibilities.PublicPractice &&
                question.Definition is { AcceptedAnswers: null or { Count: 0 } } definition &&
                ValidProgramScoring(definition) => null,
            FillBlank => "填空题需填写 1 至 10 个可接受答案，每个不超过 500 字，供正式考试使用。",
            Program => "请选择有效评分模式。自动和混合评分需配置 1 至 8 组标准输入输出，每项不超过 2048 字。",
            _ => "单选题需填写四个选项，每个不超过 500 字，正确选项为 1 至 4。"
        };
    }

    private static bool ValidProgramScoring(QuestionDefinition definition) => definition.ScoringMode switch
    {
        Manual => definition.TestCases is null or { Count: 0 },
        null or "" or Automatic or Mixed => definition.TestCases is { Count: >= 1 and <= 8 } tests &&
            tests.All(test => test?.Input is { Length: <= 2048 } && test.ExpectedOutput is { Length: <= 2048 }),
        _ => false
    };

    public static bool MatchesBlank(QuestionDefinition definition, string answer) =>
        definition.AcceptedAnswers!.Any(expected => string.Equals(expected.Trim(), answer.Trim(), StringComparison.Ordinal));

    public static T? Deserialize<T>(string? value) => value is null ? default : JsonSerializer.Deserialize<T>(value, Json);
    public static string? Serialize<T>(T? value) => value is null ? null : JsonSerializer.Serialize(value, Json);
}

public sealed record QuestionDefinition(IReadOnlyList<string>? AcceptedAnswers, IReadOnlyList<ProgramTestCase>? TestCases, string? ScoringMode = null);
public sealed record ProgramTestCase(string Input, string ExpectedOutput);
public sealed record ProgramCaseResult(int Number, string Status, int Points);
public sealed record ProgramJudgment(string Status, int Points, IReadOnlyList<ProgramCaseResult> Cases);
public sealed record ProgramJudgeJob(long AttemptId, long QuestionId, string Lease, string Source, int Points, QuestionDefinition Definition);
