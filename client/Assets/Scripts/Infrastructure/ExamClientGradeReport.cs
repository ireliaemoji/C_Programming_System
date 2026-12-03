using System;
using System.Collections;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;

public sealed partial class ExamClientDemo
{
    private bool exportingGradeReport;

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
        var average = report.publishedCount > 0 ? report.averageScore.ToString("0.00", CultureInfo.InvariantCulture) + " 分" : "暂无";
        list.AddExpanded("单场考试汇总",
            report.isVoided ? "考试已作废\n参考率 —" :
            $"原分配 {report.originalAssignedCount} 人 · 应考 {report.assignedCount} 人 · 已交 {report.submittedCount} 人\n有效答卷 {report.validSubmittedCount} 人 · 无效 {report.invalidCount} 人 · 待评分 {report.pendingCount} 人 · 访问已撤销 {report.revokedCount} 人\n已发布 {report.publishedCount} 人 · 平均分 {average} · 参考率 {(report.assignedCount == 0 ? "—" : report.attendanceRate.ToString("0.##", CultureInfo.InvariantCulture) + "%")}{(report.attendanceFinal ? "" : "（暂计）")}",
            "导出 CSV", () => StartCoroutine(ExportTeacherGradeReport(exam.id)));
        foreach (var row in report.rows ?? Array.Empty<TeacherGradeRowDto>())
        {
            var details = row.status;
            if (row.status == "已发布") details += $" · {row.score} 分";
            if (!string.IsNullOrEmpty(row.submittedAt)) details += $" · {row.submittedAt.Replace('T', ' ')} UTC";
            list.Add(row.studentUsername, details);
        }
        if (report.assignedCount == 0) list.Add("暂无应考学生", "");
    }

    private IEnumerator ExportTeacherGradeReport(long examId)
    {
        if (exportingGradeReport) yield break;
        exportingGradeReport = true;
        yield return Send($"/api/teacher/exams/{examId}/grade-report.csv", null, "GET", token, response =>
        {
            try
            {
                var folder = Path.Combine(Application.persistentDataPath, "Exports");
                Directory.CreateDirectory(folder);
                var file = Path.Combine(folder, $"exam-{examId}-grades-{DateTime.UtcNow:yyyyMMdd-HHmmss-fffffff}.csv");
                File.WriteAllText(file, response.TrimStart('\uFEFF'), new UTF8Encoding(true));
                SetStatus("已导出至 " + file);
                if (!Application.isBatchMode && (Application.platform == RuntimePlatform.WindowsPlayer || Application.platform == RuntimePlatform.WindowsEditor))
                    Application.OpenURL(new Uri(folder).AbsoluteUri);
            }
            catch (IOException exception) { SetStatus("CSV 导出失败：" + exception.Message); }
            catch (UnauthorizedAccessException exception) { SetStatus("CSV 导出失败：" + exception.Message); }
        });
        exportingGradeReport = false;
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
}
