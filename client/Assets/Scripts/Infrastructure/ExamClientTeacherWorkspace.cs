using System;
using System.Collections;
using System.Linq;
using UnityEngine;
using UnityEngine.UI;

public sealed partial class ExamClientDemo
{
    private bool browsingClassMembers;
    private string memberQuery, memberAddInput, memberAddPlaceholder, memberAddLabel;
    private int memberPage, memberRequest, memberAddLimit;
    private ClassMemberExam[] memberExams = Array.Empty<ClassMemberExam>();
    private long memberExamId;
    private int memberStatus;
    private static readonly string[] MemberStatuses = { "", "NotStarted", "InProgress", "Submitted", "Absent", "NotAssigned" };
    private static readonly string[] MemberStatusLabels = { "全部状态", "未开考", "作答中", "已交", "缺考", "未分配或访问已撤销" };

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
        if (page == UiPage.Classes && browsingClassMembers)
        {
            LoadClassMembers(memberPage);
            return;
        }
        var overview = page == UiPage.TeacherHome;
        if (page == UiPage.Publish) StartCoroutine(LoadExamTemplates());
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
        if (browsingClassMembers) return;
        var view = uiRoot.View;
        view.classList.Clear();
        var selected = teacherWorkspace.Classes.FirstOrDefault(item => item.id == selectedClassId);
        view.selectedClass.text = selected == null ? "请选择下方班级" : "当前班级：" + selected.name;
        if (selected != null)
            view.classList.Add(selected.name, $"成员：{selected.memberCount}", "查看成员",
                () => QueueUi(() => OpenClassMembers(selected)));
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

    private void OpenClassMembers(ClassDto selected)
    {
        if (currentPage != UiPage.Classes || selected.id != selectedClassId || browsingClassMembers) return;
        browsingClassMembers = true;
        var view = uiRoot.View;
        var placeholder = (Text)view.members.placeholder;
        var label = view.addMembers.GetComponentInChildren<Text>();
        memberAddInput = view.members.text;
        memberAddPlaceholder = placeholder.text;
        memberAddLabel = label.text;
        memberAddLimit = view.members.characterLimit;
        view.members.SetTextWithoutNotify("");
        view.members.characterLimit = 120;
        placeholder.text = "姓名、学号或行政班";
        label.text = "搜索成员";
        view.selectedClass.text = selected.name + " · 班级成员";
        memberQuery = "";
        memberExams = Array.Empty<ClassMemberExam>();
        memberExamId = 0;
        memberStatus = 0;
        LoadClassMembers(1);
    }

    private void ExitClassMembers()
    {
        if (!browsingClassMembers) return;
        browsingClassMembers = false;
        var view = uiRoot.View;
        view.members.characterLimit = memberAddLimit;
        view.members.SetTextWithoutNotify(memberAddInput);
        ((Text)view.members.placeholder).text = memberAddPlaceholder;
        view.addMembers.GetComponentInChildren<Text>().text = memberAddLabel;
        RenderTeacherClasses();
    }

    private void SearchClassMembers()
    {
        memberQuery = uiRoot.View.members.text.Trim();
        LoadClassMembers(1);
    }

    private void LoadClassMembers(int page)
    {
        if (!browsingClassMembers) return;
        var version = pageVersion;
        var request = ++memberRequest;
        var classId = selectedClassId;
        memberPage = page;
        RenderMemberNavigation($"第 {page} 页 · 加载中");
        var examFilter = memberExamId == 0 ? "" : $"&examId={memberExamId}";
        var statusFilter = memberStatus == 0 ? "" : $"&status={MemberStatuses[memberStatus]}";
        StartCoroutine(Send($"/api/teacher/classes/{classId}/members?page={page}&query={Uri.EscapeDataString(memberQuery)}{examFilter}{statusFilter}",
            null, "GET", token, response =>
            {
                if (!browsingClassMembers || version != pageVersion || request != memberRequest) return;
                var result = JsonUtility.FromJson<ClassMemberPage>(response);
                var rows = result.items ?? Array.Empty<ClassMemberRow>();
                memberExams = result.exams ?? Array.Empty<ClassMemberExam>();
                RenderMemberNavigation($"第 {result.page} 页 · {rows.Length} 人");
                var list = uiRoot.View.classList;
                if (page > 1) list.Add("翻页", $"第 {page - 1} 页", "上一页",
                    () => QueueUi(() => LoadClassMembers(page - 1)));
                if (result.hasNext) list.Add("翻页", $"第 {page + 1} 页", "下一页",
                    () => QueueUi(() => LoadClassMembers(page + 1)));
                foreach (var row in rows)
                {
                    var detail = string.IsNullOrEmpty(row.studentNumber) ? "账号 " + row.username
                        : $"学号 {row.studentNumber} · 行政班 {row.administrativeClass}";
                    var status = Array.IndexOf(MemberStatuses, row.examStatus);
                    if (status > 0) detail += " · " + MemberStatusLabels[status];
                    list.AddExpanded(string.IsNullOrEmpty(row.studentName) ? row.username : row.studentName, detail, null, null);
                }
                if (rows.Length == 0) list.Add("没有符合条件的成员", "", null, null);
            }, _ =>
            {
                if (browsingClassMembers && version == pageVersion && request == memberRequest)
                    RenderMemberNavigation("加载失败，请重新搜索或刷新");
            }, showError: false));
    }

    private void RenderMemberNavigation(string detail)
    {
        var list = uiRoot.View.classList;
        list.Clear();
        list.Add("班级成员", detail, "返回班级", () => QueueUi(ExitClassMembers));
        if (memberExams.Length == 0) return;
        var exam = Array.FindIndex(memberExams, item => item.id == memberExamId);
        list.Add("考试范围", exam < 0 ? "未选择考试" : memberExams[exam].title, "切换", () =>
        {
            memberExamId = exam + 1 < memberExams.Length ? memberExams[exam + 1].id : 0;
            memberStatus = 0;
            LoadClassMembers(1);
        });
        if (memberExamId != 0)
            list.Add("作答状态", MemberStatusLabels[memberStatus], "切换", () =>
            {
                memberStatus = (memberStatus + 1) % MemberStatuses.Length;
                LoadClassMembers(1);
            });
    }

    [Serializable] private sealed class ClassMemberPage
    {
        public int page;
        public bool hasNext;
        public ClassMemberRow[] items;
        public ClassMemberExam[] exams;
    }

    [Serializable] private sealed class ClassMemberRow
    {
        public string username, studentNumber, studentName, administrativeClass, examStatus;
    }

    [Serializable] private sealed class ClassMemberExam { public long id; public string title; }

    private void RenderTeacherQuestions()
    {
        var view = uiRoot.View;
        view.questionList.Clear();
        foreach (var question in teacherWorkspace.Questions)
        {
            var editable = question.canEdit;
            var action = question.questionType == "SingleChoice" ? "编辑解析" : "编辑";
            var metadata = string.IsNullOrWhiteSpace(question.practiceTopic) ? "" : $" · {question.practiceTopic}";
            if (question.practiceDifficulty > 0 && question.practiceDifficulty < DifficultyLabels.Length)
                metadata += " · " + DifficultyLabels[question.practiceDifficulty];
            if (question.visibility == "PublicPractice") metadata += " · 公开练习";
            view.questionList.Add($"#{question.id}　{question.stem}", $"{QuestionTypeName(question.questionType)} · {question.points} 分{metadata}",
                editable ? action : null, editable ? () => OpenQuestionEditor(question) : (Action)null);
            if (editable)
                view.questionList.Add($"题目 #{question.id} 的练习设置", "", "编辑", () => OpenPracticeMetadataEditor(question));
            if (question.visibility != "PublicPractice" && (question.canEdit || question.sharedSchoolId > 0))
                view.questionList.Add($"题目 #{question.id} 的共享",
                    question.sharedClassId > 0 ? $"班级 #{question.sharedClassId}" :
                    question.sharedSchoolId > 0 ? "学校题库" : "未共享", "管理", () => ShowQuestionSharing(question));
        }
    }

    private void ShowQuestionSharing(QuestionDto question)
    {
        var list = uiRoot.View.questionList;
        list.Clear();
        list.Add($"题目 #{question.id}", question.stem, "返回题库", RenderTeacherQuestions);
        if (question.sharedSchoolId > 0)
            list.Add("撤回共享", "", "撤回", () => StartCoroutine(SaveQuestionSharing(question.id, "Remove", 0, false, false)));
        if (question.sharedClassId == 0)
        {
            list.Add("学校题库", "同校教师可引用", "仅供教师", () =>
                StartCoroutine(SaveQuestionSharing(question.id, "School", 0, false, false)));
            list.Add("学校题库", "允许已绑定本校的学生在线练习", "开放练习", () =>
                StartCoroutine(SaveQuestionSharing(question.id, "School", 0, true, false)));
        }
        if (question.sharedSchoolId > 0 && question.sharedClassId == 0) return;
        foreach (var item in teacherWorkspace.Classes.Where(c => c.isOpen &&
                     (question.sharedClassId == 0 || question.sharedClassId == c.id)))
        {
            list.Add(item.name, "班级在线练习", "共享", () =>
                StartCoroutine(SaveQuestionSharing(question.id, "Class", item.id, true, false)));
            if (question.questionType == "SingleChoice")
                list.Add(item.name, "班级在线练习及七天题包", "允许下载", () =>
                    StartCoroutine(SaveQuestionSharing(question.id, "Class", item.id, true, true)));
        }
    }

    private IEnumerator SaveQuestionSharing(long id, string scope, long classId, bool practice, bool download)
    {
        var body = classId == 0
            ? $"{{\"scope\":\"{scope}\",\"studentPractice\":{(practice ? "true" : "false")}}}"
            : JsonUtility.ToJson(new QuestionShareRequest
        {
            scope = scope, classId = classId, studentPractice = practice, offlineDownload = download
        });
        var version = pageVersion;
        yield return Send($"/api/teacher/questions/{id}/sharing", body, "PUT", token, _ =>
        {
            if (version == pageVersion && currentPage == UiPage.Questions) RefreshTeacherPage(UiPage.Questions);
        });
    }

    [Serializable] private sealed class QuestionShareRequest
    {
        public string scope;
        public long classId;
        public bool studentPractice, offlineDownload;
    }

    private static void FillDefaultQuestions(UiLayoutView view, QuestionDto[] questions)
    {
        if (string.IsNullOrWhiteSpace(view.questionIds.text))
            view.questionIds.text = string.Join(",", questions.Take(3).Select(question => question.id));
    }

    private void FillDefaultQuestions(UiLayoutView view) => FillDefaultQuestions(view, teacherWorkspace.Questions);

    private void RenderTeacherExams()
    {
        timelineRequest++;
        var view = uiRoot.View;
        view.teacherExamList.Clear();
        view.teacherExamList.Add("作废与成绩更正", "", "查看复核申请", () => StartCoroutine(LoadResultReviews()));
        view.teacherExamList.Add("跨考试成绩趋势", "", "查看趋势", () => StartCoroutine(LoadGradeTrend()));
        view.teacherExamList.Add("成绩导出通知", "", "查看", () => StartCoroutine(LoadGradeExportNotices()));
        foreach (var exam in teacherWorkspace.Exams)
            view.teacherExamList.Add(exam.title, $"#{exam.id}　{exam.questionCount} 题　分配 {exam.assignmentCount} 人",
                "查看答卷", () => StartCoroutine(LoadTeacherAttempts(exam)));
    }
}
