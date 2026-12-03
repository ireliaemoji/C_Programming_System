public sealed record PracticeResult(long QuestionId, bool IsCorrect, int CorrectOption, string? Explanation);
internal sealed record PracticeAnswerRequest(int SelectedOption, Guid? SubmissionId, string? Revision);
internal sealed record PracticeAnswerSave(PracticeResult? Result, string? Conflict = null);
internal sealed record PracticeHistoryEntry(long Id, long QuestionId, string Stem, int SelectedOption,
    int CorrectOption, DateTime RecordedAt)
{
    public bool IsCorrect => SelectedOption == CorrectOption;
}
internal sealed record PracticeHistoryPage(IReadOnlyList<PracticeHistoryEntry> Items, long? NextBeforeId);
public sealed record PracticeReviewQuestion(long Id, string Stem, string OptionA, string OptionB, string OptionC, string OptionD, bool Corrected, string Revision);
