using System;
using System.Collections.Generic;
using System.Linq;

internal sealed class ExamSession
{
    internal AttemptQuestionDto[] Questions = Array.Empty<AttemptQuestionDto>();
    internal AttemptDto Attempt;
    internal ExamDto Exam;
    internal DateTimeOffset? Deadline;
    internal int QuestionIndex;
    internal bool DraftWriteFailed;
    internal ExamDraftFile Draft;
    internal long NextRevision;
    internal readonly ExamClock Clock = new();
    internal readonly Dictionary<long, PendingExamAnswer> Pending = new();

    internal void Reset()
    {
        Exam = null;
        Attempt = null;
        Deadline = null;
        Draft = null;
        Questions = Array.Empty<AttemptQuestionDto>();
        QuestionIndex = 0;
        NextRevision = 0;
        DraftWriteFailed = false;
        Pending.Clear();
        Clock.Reset();
    }

    internal (bool Conflict, string Error) LoadDraft(string baseUrl, string signedInName)
    {
        Draft = new ExamDraftFile(baseUrl, signedInName, Exam.id, Attempt.id);
        NextRevision = Questions.Length == 0 ? 0 : Questions.Max(question => question.revision);
        Pending.Clear();
        DraftWriteFailed = false;
        var hadConflict = false;
        try
        {
            foreach (var pending in Draft.Read())
            {
                var question = Questions.FirstOrDefault(item => item.id == pending.questionId);
                if (question == null || ((question.questionType is "FillBlank" or "Program") ? pending.selectedOption != 0 : pending.selectedOption is < 1 or > 4)) continue;
                NextRevision = Math.Max(NextRevision, Math.Max(pending.revision, question.revision));
                if (pending.revision > question.revision)
                {
                    question.selectedOption = pending.selectedOption;
                    question.answerText = pending.answerText;
                    question.revision = pending.revision;
                    Pending[pending.questionId] = pending;
                }
                else if (pending.selectedOption != question.selectedOption ||
                    ((question.questionType is "FillBlank" or "Program") && !string.Equals(pending.answerText ?? "", question.answerText ?? "", StringComparison.Ordinal) &&
                     !(string.IsNullOrWhiteSpace(pending.answerText) && string.IsNullOrWhiteSpace(question.answerText)))) hadConflict = true;
            }
            return (hadConflict, null);
        }
        catch (Exception exception) { return (false, exception.Message); }
    }


    internal string SaveDraft()
    {
        try
        {
            Draft.Write(Pending.Values.ToArray());
            DraftWriteFailed = false;
            return null;
        }
        catch (Exception exception)
        {
            DraftWriteFailed = true;
            return exception.Message;
        }
    }
}

[Serializable] internal sealed class AttemptDto { public long id; public long examId; public string status; public int totalScore; public string endAt; public string serverNow; public bool canWrite; }
[Serializable] internal sealed class AttemptQuestionDto { public long id; public string stem; public string optionA; public string optionB; public string optionC; public string optionD, questionType; public int selectedOption; public long revision; public string answerText; }
[Serializable] internal sealed class ExamDto { public long id; public string title; public int questionCount; public string startAt; public string endAt; public string attemptStatus; public string serverNow; public long attemptId; public string voidPublicNote; }
