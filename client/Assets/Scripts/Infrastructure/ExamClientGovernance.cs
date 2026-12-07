using System;
using System.Collections;
using UnityEngine;
using UnityEngine.UI;

public sealed partial class ExamClientDemo
{
    private IEnumerator OpenDeletionRequest()
    {
        var session = token;
        yield return Send("/api/auth/deletion-request", null, "GET", session, json =>
        {
            if (currentPage != UiPage.Settings && currentPage != UiPage.Login) return;
            var preview = JsonUtility.FromJson<DeletionStatus>(json);
            var status = preview.status;
            var title = status switch
            {
                "Pending" => "删除申请 · 待处理",
                "Reviewing" => "删除申请 · 核对中",
                "Rejected" => "删除申请 · 已驳回",
                _ => "申请删除账号"
            };
            ShowPage(UiPage.Login);
            var summary = $"涉及账号资料、练习历史 {preview.practiceEntries} 条、答卷 {preview.examAttempts} 份、代码 {preview.codeAnswers} 份、已开放成绩记录 {preview.publishedExamResults} 份";
            if (preview.schoolIdentity) summary += "，含学校身份";
            if (preview.managedClasses > 0 || preview.managedExams > 0)
                summary += $"。待核对负责班级 {preview.managedClasses} 个、考试 {preview.managedExams} 场";
            accounts.ShowDeletionForm(title, status is "Pending" or "Reviewing", summary, () => ShowPage(UiPage.Settings),
                password => StartCoroutine(SubmitDeletionRequest(session, password)));
        });
    }

    private IEnumerator SubmitDeletionRequest(string session, string password)
    {
        if (session != token || reviewMutationPending) yield break;
        reviewMutationPending = true;
        yield return Send("/api/auth/deletion-request", JsonUtility.ToJson(new DeletionPassword { password = password }), "POST", session, _ =>
        {
            uiRoot.View.accountPassword.SetTextWithoutNotify("");
            StartCoroutine(OpenDeletionRequest());
        });
        reviewMutationPending = false;
    }

    private bool ReadValidityText(string text, out string category, out string note, out string reason)
    {
        var fields = text.Replace("\r", "").Split(new[] { '\n' }, 3);
        category = fields.Length == 3 ? fields[0].Trim() : "";
        note = fields.Length == 3 ? fields[1].Trim() : "";
        reason = fields.Length == 3 ? fields[2].Trim() : "";
        if (category.Length is > 0 and <= 40 && note.Length is > 0 and <= 500 && reason.Length is > 0 and <= 1000)
            return true;
        SetStatus("请依次填写公开分类、公开说明和内部原因，每项一行。");
        return false;
    }

    private void ShowVoidEditor(TeacherExamDto exam, TeacherAttemptDto[] attempts)
    {
        ShowResultEditor("第一行补考说明，第二行内部原因", false, (points, text) =>
        {
            var lines = text.Replace("\r", "").Split(new[] { '\n' }, 2);
            if (lines.Length != 2 || string.IsNullOrWhiteSpace(lines[0]) || string.IsNullOrWhiteSpace(lines[1]))
            {
                SetStatus("请分别填写补考说明和作废原因。");
                return;
            }
            StartCoroutine(SaveResultChange(exam, "void", new ResultChangeNote { publicNote = lines[0].Trim(), reason = lines[1].Trim() }));
        }, () => ShowTeacherAttempts(exam, attempts));
    }

    private void ShowCorrectionEditor(TeacherExamDto exam, TeacherAttemptDto attempt, ReviewAnswerDto[] answers, bool? invalid)
    {
        var title = invalid is null ? "输入更正后的总分及原因" : invalid.Value
            ? "每行填写一项：公开分类、公开说明、内部原因" : "填写恢复有效的原因";
        ShowResultEditor(title, invalid is null, (points, text) =>
        {
            object input;
            if (invalid is null)
            {
                if (!int.TryParse(points, out var score) || score < 0) { SetStatus("请输入非负整数总分。"); return; }
                input = new ScoreCorrection { score = score, reason = text };
            }
            else if (invalid.Value)
            {
                if (!ReadValidityText(text, out var category, out var note, out var reason)) return;
                input = new ValidityCorrection { isInvalid = true, reason = reason, publicCategory = category, publicNote = note };
            }
            else input = new ValidityCorrection { isInvalid = false, reason = text };
            StartCoroutine(SaveResultChange(exam, $"attempts/{attempt.id}/correction", input));
        }, () => ShowTeacherAnswers(exam, attempt, answers));
    }

    private void ShowResultEditor(string title, bool points, Action<string, string> submit, Action cancel)
    {
        var view = uiRoot.View;
        view.gradePoints.gameObject.SetActive(points);
        view.gradePoints.SetTextWithoutNotify("");
        view.gradeFeedback.SetTextWithoutNotify("");
        view.gradeHint.text = title;
        view.saveGrade.onClick.RemoveAllListeners();
        view.saveGrade.onClick.AddListener(() => submit(view.gradePoints.text, view.gradeFeedback.text.Trim()));
        view.closeGradeEditor.onClick.RemoveAllListeners();
        view.closeGradeEditor.onClick.AddListener(() => QueueUi(() =>
        {
            view.gradeEditor.SetActive(false);
            cancel();
        }));
        view.gradeEditor.SetActive(true);
    }

    private IEnumerator SaveResultChange(TeacherExamDto exam, string path, object input)
    {
        if (reviewMutationPending) yield break;
        reviewMutationPending = true;
        yield return Send($"/api/teacher/exams/{exam.id}/{path}", JsonUtility.ToJson(input), "POST", token, json =>
        {
            uiRoot.View.gradeEditor.SetActive(false);
            var response = JsonUtility.FromJson<ResultChangeResponse>(json);
            SetStatus(response.pending ? "已提交学校复核。" : "考试已作废。");
            StartCoroutine(LoadTeacherAttempts(exam));
        });
        reviewMutationPending = false;
    }

    private void ShowRetentionControls(TeacherExamDto exam, TeacherAttemptDto[] attempts)
    {
        var list = uiRoot.View.teacherExamList;
        list.Clear();
        list.Add("返回答卷", "", "返回", () => ShowTeacherAttempts(exam, attempts));
        list.Add("正在人工复核", "保留本场考试事件。", "暂停清理", () => StartCoroutine(SetRetention(exam, attempts, true)));
        list.Add("人工复核完成", "按保留期限恢复清理。", "恢复清理", () => StartCoroutine(SetRetention(exam, attempts, false)));
    }

    private IEnumerator SetRetention(TeacherExamDto exam, TeacherAttemptDto[] attempts, bool hold)
    {
        yield return Send($"/api/teacher/exams/{exam.id}/event-retention-hold", JsonUtility.ToJson(new RetentionRequest { hold = hold }), "PUT", token, _ =>
        {
            ShowTeacherAttempts(exam, attempts);
            SetStatus(hold ? "已暂停本场日志清理。" : "已恢复本场日志清理。");
        });
    }

    private IEnumerator LoadResultReviews()
    {
        var version = pageVersion;
        yield return Send("/api/exam-result-reviews", null, "GET", token, json =>
        {
            if (version != pageVersion) return;
            var rows = JsonUtility.FromJson<ResultReviewList>(WrapItems(json))?.items ?? Array.Empty<ResultReview>();
            var list = uiRoot.View.teacherExamList;
            list.Clear();
            list.Add("成绩复核", "", "返回", RenderTeacherExams);
            if (rows.Length == 0) list.Add("暂无复核申请", "");
            foreach (var row in rows)
            {
                var action = row.action == "Void" ? "整场作废" : "更正答卷";
                var status = row.status switch
                {
                    "Pending" => "待处理",
                    "Approved" => "已批准",
                    "Cancelled" => "考试作废后关闭",
                    _ => "已驳回"
                };
                var change = row.action == "Void" ? row.publicNote :
                    $"分数 {(row.hasOldScore ? row.oldScore.ToString() : "—")} → {(row.hasNewScore ? row.newScore.ToString() : "原值")}\n{row.validity}";
                var target = row.action == "Void" ? $"考试 #{row.examId}" : $"学生 {row.studentUsername} · 答卷 #{row.attemptId}";
                list.AddExpanded($"{row.title} · {action}", $"{status}\n{target}\n{change}\n{row.reason}", null, null);
                if (row.canReview)
                {
                    if (row.attemptId > 0)
                        list.Add("本案评阅资料", "查阅公布成绩和可用的程序作答", "查看",
                            () => StartCoroutine(LoadReviewEvidence(row.id)));
                    list.Add("批准此申请", "", "批准", () => StartCoroutine(ReviewResult(row.id, true)));
                    list.Add("驳回此申请", "", "驳回", () => StartCoroutine(ReviewResult(row.id, false)));
                }
            }
        });
    }

    private IEnumerator ReviewResult(long id, bool approve)
    {
        if (reviewMutationPending) yield break;
        reviewMutationPending = true;
        yield return Send($"/api/exam-result-reviews/{id}", JsonUtility.ToJson(new ReviewDecision { approve = approve }), "POST", token,
            _ => StartCoroutine(LoadResultReviews()));
        reviewMutationPending = false;
    }

    private IEnumerator LoadReviewEvidence(long id)
    {
        var version = pageVersion;
        yield return Send($"/api/exam-result-reviews/{id}/evidence", null, "GET", token, json =>
        {
            if (version != pageVersion || currentPage != UiPage.Exams) return;
            var evidence = JsonUtility.FromJson<ReviewEvidence>(json);
            var list = uiRoot.View.teacherExamList;
            list.Clear();
            list.Add("本案评阅资料", "", "返回", () => StartCoroutine(LoadResultReviews()));
            foreach (var program in evidence?.programs ?? Array.Empty<ReviewEvidenceProgram>())
                list.AddExpanded($"第 {program.questionNumber} 题程序作答", program.source, null, null);
            if (evidence?.programs == null || evidence.programs.Length == 0)
                list.Add("无可查阅的程序作答", "");
        });
    }

    [Serializable] private sealed class ReviewEvidence { public ReviewEvidenceProgram[] programs; }
    [Serializable] private sealed class ReviewEvidenceProgram { public int questionNumber; public string source; }

    [Serializable] private sealed class ResultChangeNote { public string reason, publicNote; }
    [Serializable] private sealed class DeletionStatus
    {
        public string status;
        public long practiceEntries, examAttempts, codeAnswers, publishedExamResults, managedClasses, managedExams;
        public bool schoolIdentity;
    }
    [Serializable] private sealed class DeletionPassword { public string password; }
    [Serializable] private sealed class ScoreCorrection { public string reason; public int score; }
    [Serializable] private sealed class ValidityCorrection { public string reason, publicCategory, publicNote; public bool isInvalid; }
    [Serializable] private sealed class ResultChangeResponse { public bool pending; }
    [Serializable] private sealed class RetentionRequest { public bool hold; }
    [Serializable] private sealed class ReviewDecision { public bool approve; }
    [Serializable] private sealed class ResultReviewList { public ResultReview[] items; }
    [Serializable] private sealed class ResultReview
    {
        public long id, examId, attemptId;
        public string title, action, status, reason, publicNote, validity, studentUsername;
        public int oldScore, newScore;
        public bool canReview, hasOldScore, hasNewScore;
    }
}
