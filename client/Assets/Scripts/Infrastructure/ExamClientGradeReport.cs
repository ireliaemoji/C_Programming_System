using System;
using System.Collections;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;
using UnityEngine.Networking;

public sealed partial class ExamClientDemo
{
    private bool exportingGradeReport;

    private static string RejudgePath(TeacherAttemptDto attempt, ReviewAnswerDto answer) =>
        $"/api/teacher/attempts/{attempt.id}/answers/{answer.questionId}/rejudges";

    private IEnumerator LoadRejudgeHistory(TeacherExamDto exam, TeacherAttemptDto attempt, ReviewAnswerDto[] answers, ReviewAnswerDto answer)
    {
        var version = pageVersion;
        yield return Send(RejudgePath(attempt, answer), null, "GET", token, response =>
        {
            var history = JsonUtility.FromJson<RejudgeEnvelope>($"{{\"items\":{response}}}");
            QueueUi(() =>
            {
                if (version != pageVersion || currentPage != UiPage.Exams || role != "Teacher") return;
                var list = uiRoot.View.teacherExamList;
                list.Clear();
                list.Add(exam.title, $"第 {answer.questionNumber} 题重判记录", "返回", () => ShowTeacherAnswers(exam, attempt, answers));
                foreach (var row in history?.items ?? Array.Empty<RejudgeDto>())
                {
                    var outcome = string.IsNullOrEmpty(row.nextStatus) ? "待完成" : $"{JudgeLabel(row.nextStatus)} {row.nextPoints} 分";
                    list.AddExpanded($"{JudgeLabel(row.previousStatus)} {row.previousPoints} 分 → {outcome}",
                        $"教师 #{row.teacherId} · {row.queuedAt.Replace('T', ' ')} UTC\n{row.reason}", null, null);
                }
                if ((history?.items?.Length ?? 0) == 0) list.Add("暂无重判记录", "");
            });
        });
    }

    private void ShowRejudgeEditor(TeacherExamDto exam, TeacherAttemptDto attempt, ReviewAnswerDto[] answers, ReviewAnswerDto answer)
    {
        foreach (var view in uiRoot.Views)
        {
            view.gradePoints.gameObject.SetActive(false);
            view.gradeHint.text = "填写自动重判原因（1–500 字）";
            view.gradeFeedback.SetTextWithoutNotify("");
            view.saveGrade.onClick.RemoveAllListeners();
            view.saveGrade.onClick.AddListener(() =>
            {
                var reason = view.gradeFeedback.text.Trim();
                if (reason.Length is < 1 or > 500) SetStatus("请填写 1–500 字的重判原因。");
                else StartCoroutine(QueueRejudge(exam, attempt, answer, reason));
            });
            view.closeGradeEditor.onClick.RemoveAllListeners();
            view.closeGradeEditor.onClick.AddListener(() => QueueUi(() => ShowTeacherAnswers(exam, attempt, answers)));
            view.gradeEditor.SetActive(true);
        }
    }

    private IEnumerator QueueRejudge(TeacherExamDto exam, TeacherAttemptDto attempt, ReviewAnswerDto answer, string reason)
    {
        if (reviewMutationPending) yield break;
        reviewMutationPending = true;
        var version = pageVersion;
        yield return Send(RejudgePath(attempt, answer), JsonUtility.ToJson(new RejudgeDto { reason = reason }), "POST", token, _ =>
        {
            if (version != pageVersion || currentPage != UiPage.Exams || role != "Teacher") return;
            foreach (var view in uiRoot.Views) view.gradeEditor.SetActive(false);
            SetStatus("重判已排队。");
            StartCoroutine(LoadTeacherAnswers(exam, attempt));
        });
        reviewMutationPending = false;
    }

    private IEnumerator LoadGradeTrend()
    {
        var version = pageVersion;
        yield return Send("/api/teacher/grade-trend", null, "GET", token, response =>
        {
            var trend = JsonUtility.FromJson<ExamTrendEnvelope>($"{{\"items\":{response}}}");
            QueueUi(() =>
            {
                if (version != pageVersion || currentPage != UiPage.Exams || role != "Teacher") return;
                var list = uiRoot.View.teacherExamList;
                list.Clear();
                list.Add("跨考试成绩趋势", "最近 100 场已发布成绩的考试", "返回", RenderTeacherExams);
                foreach (var row in trend?.items ?? Array.Empty<ExamTrendDto>())
                {
                    var score = row.count == 0 ? "暂无有效成绩" :
                        $"平均 {row.average:0.##} / {row.maxScore} 分 · {row.count} 人";
                    var date = DateTime.TryParse(row.endAt, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var end)
                        ? end.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + " UTC · " : "";
                    list.Add(row.title, date + score);
                }
                if ((trend?.items?.Length ?? 0) == 0) list.Add("暂无已发布成绩的考试", "");
            });
        });
    }

    private IEnumerator LoadQuestionStats(TeacherExamDto exam, TeacherGradeReportDto report)
    {
        var version = pageVersion;
        yield return Send($"/api/teacher/exams/{exam.id}/question-stats", null, "GET", token, response =>
        {
            var stats = JsonUtility.FromJson<QuestionStatsEnvelope>($"{{\"items\":{response}}}");
            QueueUi(() =>
            {
                if (version != pageVersion || currentPage != UiPage.Exams || role != "Teacher") return;
                var list = uiRoot.View.teacherExamList;
                list.Clear();
                list.Add(exam.title, "逐题得分与作答人数", "返回", () => ShowTeacherGradeReport(exam, report));
                foreach (var row in stats?.items ?? Array.Empty<QuestionStatsDto>())
                {
                    var score = row.count == 0 ? "暂无有效答卷" :
                        $"平均 {row.average:0.##} / {row.maxScore} 分 · 作答 {row.answered} / {row.count} 人";
                    list.AddExpanded($"题目 #{row.questionId} · {score}", row.stem, null, null);
                }
            });
        });
    }

    private IEnumerator LoadClassStats(TeacherExamDto exam, TeacherGradeReportDto report)
    {
        var version = pageVersion;
        yield return Send($"/api/teacher/exams/{exam.id}/class-stats", null, "GET", token, response =>
        {
            var stats = JsonUtility.FromJson<ClassStatsEnvelope>($"{{\"items\":{response}}}");
            QueueUi(() =>
            {
                if (version != pageVersion || currentPage != UiPage.Exams || role != "Teacher") return;
                var list = uiRoot.View.teacherExamList;
                list.Clear();
                list.Add(exam.title, "按发布时的班级分配统计", "返回", () => ShowTeacherGradeReport(exam, report));
                foreach (var row in stats?.items ?? Array.Empty<ClassStatsDto>())
                    list.Add(row.name, $"应考 {row.assigned} 人 · 有效成绩 {row.count} 人" +
                        (row.count > 0 ? $" · 平均 {row.average:0.##} 分" : ""));
                if ((stats?.items?.Length ?? 0) == 0) list.Add("暂无班级分配记录", "");
            });
        });
    }

    private IEnumerator LoadTeacherGradeReport(TeacherExamDto exam)
    {
        var source = uiRoot.View.pages[(int)UiPage.Exams];
        yield return Send($"/api/teacher/exams/{exam.id}/grade-report", null, "GET", token, response =>
        {
            var report = JsonUtility.FromJson<TeacherGradeReportDto>(response);
            if (report == null) return;
            QueueUi(() =>
            {
                if (source.activeInHierarchy && role == "Teacher") ShowTeacherGradeReport(exam, report);
            });
        });
    }

    private void ShowTeacherGradeReport(TeacherExamDto exam, TeacherGradeReportDto report)
    {
        var list = uiRoot.View.teacherExamList;
        list.Clear();
        list.Add(exam.title, "成绩汇总", "返回答卷", () => StartCoroutine(LoadTeacherAttempts(exam)));
        if (exam.gradesPublished && !report.isVoided)
        {
            list.Add("按题统计", "", "查看", () => StartCoroutine(LoadQuestionStats(exam, report)));
            list.Add("按班级统计", "", "查看", () => StartCoroutine(LoadClassStats(exam, report)));
        }
        var average = report.publishedCount > 0 ? report.averageScore.ToString("0.00", CultureInfo.InvariantCulture) + " 分" : "暂无";
        list.AddExpanded("单场考试汇总",
            report.isVoided ? "考试已作废\n参考率 —" :
            $"原分配 {report.originalAssignedCount} 人 · 应考 {report.assignedCount} 人 · 已交 {report.submittedCount} 人\n有效答卷 {report.validSubmittedCount} 人 · 无效 {report.invalidCount} 人 · 待评分 {report.pendingCount} 人 · 访问已撤销 {report.revokedCount} 人\n已发布 {report.publishedCount} 人 · 平均分 {average} · 参考率 {(report.assignedCount == 0 ? "—" : report.attendanceRate.ToString("0.##", CultureInfo.InvariantCulture) + "%")}{(report.attendanceFinal ? "" : "（暂计）")}",
            "导出 CSV", () => ShowGradeExportForm(exam.id));
        foreach (var row in report.rows ?? Array.Empty<TeacherGradeRowDto>())
        {
            var details = row.status;
            if (row.status == "已发布") details += $" · {row.score} 分";
            if (!string.IsNullOrEmpty(row.submittedAt)) details += $" · {row.submittedAt.Replace('T', ' ')} UTC";
            list.Add(row.studentUsername, details);
        }
        if (report.assignedCount == 0) list.Add("暂无应考学生", "");
    }

    private void ShowGradeExportForm(long examId)
    {
        var view = uiRoot.View;
        view.gradePoints.gameObject.SetActive(false);
        view.gradeHint.text = "填写同校接收方账号，每行一个。留空时登记自己。";
        view.gradeFeedback.SetTextWithoutNotify("");
        view.saveGrade.onClick.RemoveAllListeners();
        view.closeGradeEditor.onClick.RemoveAllListeners();
        view.saveGrade.onClick.AddListener(() => StartCoroutine(ExportTeacherGradeReport(examId, view)));
        view.closeGradeEditor.onClick.AddListener(() => view.gradeEditor.SetActive(false));
        view.gradeEditor.SetActive(true);
    }

    private IEnumerator ExportTeacherGradeReport(long examId, UiLayoutView view)
    {
        if (exportingGradeReport) yield break;
        exportingGradeReport = true;
        var recipients = view.gradeFeedback.text.Split(new[] { '\r', '\n', ',' }, StringSplitOptions.RemoveEmptyEntries);
        var version = pageVersion;
        var payload = JsonUtility.ToJson(new GradeExportRequest { recipients = recipients });
        using var request = new UnityWebRequest(baseUrl.TrimEnd('/') + $"/api/teacher/exams/{examId}/grade-report.csv", "POST");
        request.uploadHandler = new UploadHandlerRaw(Encoding.UTF8.GetBytes(payload));
        request.downloadHandler = new DownloadHandlerBuffer();
        request.SetRequestHeader("Content-Type", "application/json");
        yield return SendRequest(request, token, response =>
        {
            try
            {
                var folder = Path.Combine(Application.persistentDataPath, "Exports");
                Directory.CreateDirectory(folder);
                var name = request.GetResponseHeader("X-Grade-Export-File");
                if (string.IsNullOrEmpty(name) || name != Path.GetFileName(name) ||
                    !name.StartsWith($"exam-{examId}-grades-", StringComparison.Ordinal) || !name.EndsWith(".csv", StringComparison.Ordinal))
                    throw new IOException("无法读取导出文件名。");
                var file = Path.Combine(folder, name);
                File.WriteAllText(file, response.TrimStart('\uFEFF'), new UTF8Encoding(true));
                if (version == pageVersion) view.gradeEditor.SetActive(false);
                SetStatus("已导出至 " + file);
                if (!Application.isBatchMode && (Application.platform == RuntimePlatform.WindowsPlayer || Application.platform == RuntimePlatform.WindowsEditor))
                    Application.OpenURL(new Uri(folder).AbsoluteUri);
            }
            catch (IOException exception) { SetStatus("CSV 导出失败：" + exception.Message); }
            catch (UnauthorizedAccessException exception) { SetStatus("CSV 导出失败：" + exception.Message); }
        });
        exportingGradeReport = false;
    }

    private IEnumerator LoadGradeExportNotices()
    {
        var version = pageVersion;
        yield return Send("/api/grade-export-notices", null, "GET", token, response =>
        {
            if (version != pageVersion || currentPage != UiPage.Exams) return;
            var notices = JsonUtility.FromJson<GradeExportNoticeEnvelope>(WrapItems(response))?.items ?? Array.Empty<GradeExportNotice>();
            var list = uiRoot.View.teacherExamList;
            list.Clear();
            list.Add("成绩导出通知", "", "返回", RenderTeacherExams);
            foreach (var notice in notices)
            {
                var message = notice.action switch
                {
                    "Remove" => "账号已删除，请清理此副本。",
                    "Expire" => "成绩保留期已满，请清理此副本。",
                    _ => "成绩已更正，请替换此副本。"
                };
                list.AddExpanded(message, notice.fileName + "\n" + (notice.read ? "已读" : "未读"),
                    notice.read ? null : "标记已读", notice.read ? null : () => StartCoroutine(ReadGradeExportNotice(notice.id)));
            }
            if (notices.Length == 0) list.Add("暂无通知", "");
        });
    }

    private IEnumerator ReadGradeExportNotice(long id)
    {
        var version = pageVersion;
        yield return Send($"/api/grade-export-notices/{id}/read", null, "PUT", token, _ =>
        {
            if (version == pageVersion && currentPage == UiPage.Exams) StartCoroutine(LoadGradeExportNotices());
        });
    }

    [Serializable] private sealed class GradeExportRequest { public string[] recipients; }
    [Serializable] private sealed class GradeExportNoticeEnvelope { public GradeExportNotice[] items; }
    [Serializable] private sealed class GradeExportNotice
    {
        public long id;
        public string fileName, action;
        public bool read;
    }

    [Serializable] private sealed class TeacherGradeReportDto
    {
        public int originalAssignedCount, assignedCount, submittedCount, pendingCount, publishedCount, invalidCount, revokedCount, validSubmittedCount;
        public float averageScore, attendanceRate;
        public bool isVoided, attendanceFinal;
        public TeacherGradeRowDto[] rows;
    }

    [Serializable] private sealed class TeacherGradeRowDto
    {
        public string studentUsername, status, submittedAt;
        public int score;
    }

    [Serializable] private sealed class ExamTrendEnvelope { public ExamTrendDto[] items; }
    [Serializable] private sealed class ExamTrendDto
    {
        public string title, endAt;
        public int maxScore, count;
        public float average;
    }
    [Serializable] private sealed class QuestionStatsEnvelope { public QuestionStatsDto[] items; }
    [Serializable] private sealed class QuestionStatsDto
    {
        public long questionId;
        public string stem;
        public int maxScore, count, answered;
        public float average;
    }
    [Serializable] private sealed class ClassStatsEnvelope { public ClassStatsDto[] items; }
    [Serializable] private sealed class ClassStatsDto
    {
        public string name;
        public int assigned, count;
        public float average;
    }
    [Serializable] private sealed class RejudgeEnvelope { public RejudgeDto[] items; }
    [Serializable] private sealed class RejudgeDto
    {
        public long teacherId;
        public string reason, previousStatus, nextStatus, queuedAt;
        public int previousPoints, nextPoints;
    }
}
