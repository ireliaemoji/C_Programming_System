public static class QuestionVisibilities
{
    public const string TeacherPrivate = "TeacherPrivate";
    public const string ClassOnly = "ClassOnly";
    public const string PublicPractice = "PublicPractice";
}

public sealed record UserRecord(long Id, string Username, string PasswordHash, string Role);
public sealed record QuestionRecord(long Id, string Stem, string OptionA, string OptionB, string OptionC, string OptionD, string? Revision = null);
public sealed record TeacherQuestionRecord(long Id, string Stem, string OptionA, string OptionB, string OptionC, string OptionD, int CorrectOption, bool IsPublished, string Visibility, int Points, string QuestionType, QuestionDefinition? Definition, bool CanEdit, string? PracticeExplanation, string? PracticeTopic, int? PracticeDifficulty,
    long? SharedSchoolId, long? SharedClassId, bool SharedPractice, bool SharedOffline, string? Source, string? Template);
public sealed record QuestionInput(string Stem, string OptionA, string OptionB, string OptionC, string OptionD, int CorrectOption, bool IsPublished, string Visibility, int? Points = null, string QuestionType = ExamQuestionTypes.SingleChoice, QuestionDefinition? Definition = null, string? PracticeExplanation = null);
public sealed record ExamCreateRequest(string Title, IReadOnlyList<long>? QuestionIds, IReadOnlyList<long>? StudentIds, IReadOnlyList<long>? ClassIds, DateTimeOffset? StartAt, DateTimeOffset? EndAt, int? StartDelayMinutes = null, int? DurationMinutes = null, long? TemplateId = null, string? TemplatePreview = null);
public sealed record ClassCreateRequest(string Name);
public sealed record ClassMemberRequest(IReadOnlyList<string> Usernames);
public sealed record ClassRecord(long Id, string Name, string JoinCode, bool IsOpen, int MemberCount, string? School);
public sealed record GradeRecord(long AttemptId, string ExamTitle, int? TotalScore, DateTime SubmittedAt, bool IsInvalid,
    string? InvalidCategory, string? InvalidPublicNote, DateTime? CorrectedAt);
public sealed record ExamSummary(long Id, string Title, int QuestionCount, DateTime? StartAt, DateTime? EndAt, string? AttemptStatus, DateTime ServerNow, long? AttemptId, string? VoidPublicNote);
public sealed record TeacherExamRecord(long Id, string Title, int QuestionCount, int AssignmentCount, DateTime? StartAt, DateTime? EndAt, bool GradesPublished, bool HasEnded, bool IsVoided);
public sealed record TeacherAttemptRecord(long Id, long ExamId, string StudentUsername, string Status, int? TotalScore, DateTime? SubmittedAt, int AnsweredCount, int QuestionCount, bool GradingPending, string? InvalidReason, bool AccessRevoked);
public sealed record AttemptValidityRequest(bool? IsInvalid, string? Reason, string? PublicCategory, string? PublicNote);
public sealed record ReviewAnswerRecord(long QuestionId, int QuestionNumber, string Stem, string OptionA, string OptionB, string OptionC, string OptionD, int SelectedOption, int CorrectOption, int Points, int MaxPoints, bool ManuallyGraded, string QuestionType, string? AnswerText, int? AutomaticPoints, string? Feedback, string? JudgeStatus, IReadOnlyList<ProgramCaseResult>? TestResults, IReadOnlyList<string>? AcceptedAnswers, string? ScoringMode, bool GradingPending, bool CanGrade);
public sealed record GradeAnswerRequest(int? Points, string? Feedback = null);
public sealed record GradeAnswerResult(int TotalScore);
public sealed record AttemptRecord(long Id, long ExamId, string Status, int? TotalScore, DateTime? EndAt, DateTime ServerNow, bool CanWrite);
public sealed record AttemptQuestionRecord(long Id, string Stem, string OptionA, string OptionB, string OptionC, string OptionD, int? SelectedOption, long Revision, string QuestionType, string? AnswerText);
public sealed record ExamAnswerRequest(long QuestionId, int SelectedOption = 0, long? Revision = null, string? AnswerText = null);
public enum ExamAnswerSave { Saved, Unavailable, Stale, Invalid, SessionChanged }
public sealed record AttemptResult(long AttemptId, long ExamId);
public sealed record AuthResponse(string Token, string Username, string Role, long UserId);
