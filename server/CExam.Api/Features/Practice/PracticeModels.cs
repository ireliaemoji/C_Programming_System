public sealed record PracticeResult(long QuestionId, bool IsCorrect, int CorrectOption, string? Explanation);
public sealed record PracticeReviewQuestion(long Id, string Stem, string OptionA, string OptionB, string OptionC, string OptionD, bool Corrected);
