using System;
using System.Collections;
using System.Linq;
using UnityEngine;

public sealed partial class ExamClientDemo
{
    private void OpenTeacherPage(UiPage page)
    {
        ShowPage(page);
        if (page == UiPage.Publish && teacherWorkspace.ApplySelectedClassOnPublish && selectedClassId > 0)
        {
            uiRoot.View.classIds.SetTextWithoutNotify(selectedClassId.ToString());
            teacherWorkspace.ApplySelectedClassOnPublish = false;
        }
        RefreshTeacherPage(page);
    }

    private void RefreshTeacherPage(UiPage page)
    {
        if (role != "Teacher" || sessionEnding) return;
        var overview = page == UiPage.TeacherHome;
        if (overview || page == UiPage.Classes)
            StartCoroutine(LoadTeacherCollection("/api/teacher/classes", response =>
                teacherWorkspace.Classes = JsonUtility.FromJson<ClassEnvelope>(WrapItems(response)).items ?? Array.Empty<ClassDto>(),
                UiPage.Classes, RenderTeacherClasses));
        if (overview || page is UiPage.Questions or UiPage.Publish)
            StartCoroutine(LoadTeacherCollection("/api/teacher/questions", response =>
                teacherWorkspace.Questions = JsonUtility.FromJson<QuestionEnvelope>(WrapItems(response)).items ?? Array.Empty<QuestionDto>(),
                UiPage.Questions, RenderTeacherQuestions));
        if (overview || page == UiPage.Exams)
            StartCoroutine(LoadTeacherCollection("/api/teacher/exams", response =>
                teacherWorkspace.Exams = JsonUtility.FromJson<TeacherExamEnvelope>(WrapItems(response)).items ?? Array.Empty<TeacherExamDto>(),
                UiPage.Exams, RenderTeacherExams));
    }

    private IEnumerator LoadTeacherCollection(string path, Action<string> update, UiPage owner, Action render)
    {
        var version = pageVersion;
        var request = teacherWorkspace.BeginLoad(owner);
        yield return Send(path, null, "GET", token, response =>
        {
            if (!teacherWorkspace.IsCurrentLoad(owner, request)) return;
            update(response);
            if (version != pageVersion) return;
            RenderTeacherCounts();
            if (currentPage == owner) render();
            if (owner == UiPage.Questions && currentPage == UiPage.Publish)
                FillDefaultQuestions(uiRoot.View);
        }, _ =>
        {
            if (version == pageVersion && teacherWorkspace.IsCurrentLoad(owner, request))
                SetStatus("教师数据加载失败，请刷新后重试。");
        }, showError: false);
    }

    private static string WrapItems(string response) => "{\"items\":" + response + "}";

    private void RenderTeacherCounts()
    {
        var view = uiRoot.View;
        view.classCount.text = teacherWorkspace.Classes.Length.ToString();
        view.questionCount.text = teacherWorkspace.Questions.Length.ToString();
        view.teacherExamCount.text = teacherWorkspace.Exams.Length.ToString();
    }

    private void RenderTeacherClasses()
    {
        var view = uiRoot.View;
        view.classList.Clear();
        var selected = teacherWorkspace.Classes.FirstOrDefault(item => item.id == selectedClassId);
        view.selectedClass.text = selected == null ? "请选择下方班级" : "当前班级：" + selected.name;
        foreach (var item in teacherWorkspace.Classes)
        {
            var id = item.id;
            var detail = $"班级 ID：{id}　成员：{item.memberCount}";
            if (!string.IsNullOrEmpty(item.school)) detail += $"　{item.school} · 班级码 {item.joinCode}";
            view.classList.Add(item.name, detail, id == selectedClassId ? "已选择" : "选择班级", () =>
            {
                selectedClassId = id;
                teacherWorkspace.ApplySelectedClassOnPublish = true;
                QueueUi(() => { if (currentPage == UiPage.Classes) RenderTeacherClasses(); });
            });
        }
    }

    private void RenderTeacherQuestions()
    {
        var view = uiRoot.View;
        view.questionList.Clear();
        foreach (var question in teacherWorkspace.Questions)
        {
            var editable = question.canEdit && (question.questionType == FillBlank || question.questionType == ProgramQuestion);
            view.questionList.Add($"#{question.id}　{question.stem}", $"{QuestionTypeName(question.questionType)} · {question.points} 分",
                editable ? "编辑" : null, editable ? () => OpenQuestionEditor(question) : (Action)null);
        }
    }

    private static void FillDefaultQuestions(UiLayoutView view, QuestionDto[] questions)
    {
        if (string.IsNullOrWhiteSpace(view.questionIds.text))
            view.questionIds.text = string.Join(",", questions.Take(3).Select(question => question.id));
    }

    private void FillDefaultQuestions(UiLayoutView view) => FillDefaultQuestions(view, teacherWorkspace.Questions);

    private void RenderTeacherExams()
    {
        var view = uiRoot.View;
        view.teacherExamList.Clear();
        foreach (var exam in teacherWorkspace.Exams)
            view.teacherExamList.Add(exam.title, $"#{exam.id}　{exam.questionCount} 题　分配 {exam.assignmentCount} 人",
                "查看答卷", () => StartCoroutine(LoadTeacherAttempts(exam)));
    }
}
