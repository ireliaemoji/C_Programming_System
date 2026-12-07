using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq; 
using System.Text;
using PrimeTween;
using UnityEngine;
using UnityEngine.Networking;
using UnityEngine.UI;

public sealed partial class ExamClientDemo : MonoBehaviour
{
    [SerializeField] private string baseUrl = "http://localhost:5000";
    [SerializeField] private UiRoot uiRoot;
    [SerializeField] private UiRoot alternateExamLayout;
    private readonly ClientSession session = new();
    private string token { get => session.Token; set => session.Token = value; }
    private string role { get => session.Role; set => session.Role = value; }
    private string signedInName { get => session.Username; set => session.Username = value; }
    private readonly List<ExamDto> exams = new();
    private readonly TeacherWorkspace teacherWorkspace = new();
    private QuestionDto[] teacherQuestions => teacherWorkspace.Questions;
    private UiPage currentPage;
    private int pageVersion;
    private long selectedClassId { get => teacherWorkspace.SelectedClassId; set => teacherWorkspace.SelectedClassId = value; }
    private readonly ExamSession examSession = new();
    private bool submitting;
    private bool publishingExam;
    private Tween blockedActionTween;
    private AudioSource blockedActionAudio;
    private AudioClip blockedActionClip;
    private float nextBlockedActionSound;
    private bool startingExam;
    private AccountPresenter accounts;
    private bool sessionEnding;
    private bool reviewMutationPending;
    private Coroutine autoSave;
    private bool refreshingExpiredAttempt;
    private float nextExpiredRefresh;
    private bool DeadlineReached => examSession.Deadline.HasValue && CurrentServerTime >= examSession.Deadline.Value;

    private void Awake() { BuildCanvas(); ShowLogin(); }

    private void Update()
    {
        FitActiveExamLayout(Screen.safeArea);
        TickExamEvents();
        TickPracticeSync();
        TickClassPack();
        if (examSession.Exam == null || submitting) return;
        if (DeadlineReached)
        {
            StopAutoSave();
            foreach (var v in uiRoot.Views)
            {
                v.timer.text = "考试时间已结束";
                v.submitExam.interactable = false;
                v.examAnswerText.interactable = false;
                v.submitDialog.SetActive(false);
                v.markReview.interactable = false;
                foreach (var option in v.options) option.interactable = false;
            }
            if (!refreshingExpiredAttempt && Time.realtimeSinceStartup >= nextExpiredRefresh)
            {
                refreshingExpiredAttempt = true;
                nextExpiredRefresh = Time.realtimeSinceStartup + 2f;
                StartCoroutine(RefreshExpiredAttempt());
            }
            return;
        }
        if (autoSave == null && examSession.Draft != null) autoSave = StartCoroutine(AutoSaveLoop());
        HandleExamInput();
        if (!examSession.Deadline.HasValue) return;
        var remaining = examSession.Deadline.Value - CurrentServerTime;
        foreach (var v in uiRoot.Views) v.timer.text = $"剩余 {remaining.Hours:00}:{remaining.Minutes:00}:{remaining.Seconds:00}";
    }

    private void BuildCanvas()
    {
        if (uiRoot == null) throw new InvalidOperationException("The scene must assign its UI root.");
        Bind(uiRoot.View);
        var alternate = uiRoot.AddAlternateExam(alternateExamLayout);
        if (alternate != null)
        {
            alternate.examAnswerText.onValueChanged.AddListener(value => ChangeTextAnswer(alternate, value));
            BindExamNavigation(alternate);
            BindExamControls(alternate);
        }
    }

    private void Bind(UiLayoutView v)
    {
        BindTypedControls(v);
        accounts = new AccountPresenter(uiRoot, (path, json, success, failure) => Send(path, json, "POST", null, success, failure),
            request => StartCoroutine(request), SetStatus, auth =>
            {
                token = auth.token;
                role = auth.role;
                signedInName = auth.username;
                OpenPracticeSync(auth.userId);
                QueueUi(() => { if (role == "Teacher") ShowTeacherHome(); else ShowStudentHome(); });
            });
        v.logout.onClick.AddListener(() => StartCoroutine(Logout()));
        v.logout.transform.parent.Find("DeletionRequest").GetComponent<Button>().onClick.AddListener(() => StartCoroutine(OpenDeletionRequest()));
        v.heroAction.onClick.AddListener(() => QueueUi(ShowExamList));
        v.refreshExams.onClick.AddListener(() => { if (role == "Teacher") RefreshTeacherPage(UiPage.Exams); else StartCoroutine(LoadExams()); });
        for (var i = 0; i < v.navigationButtons.Length; i++)
        {
            var index = i;
            v.navigationButtons[i].onClick.AddListener(() => Navigate(index));
        }
        v.shortcuts[0].onClick.AddListener(() => QueueUi(ShowExamList));
        v.shortcuts[1].onClick.AddListener(() => QueueUi(OpenPractice));
        BindSchoolIdentity(v);
        BindPractice(v.practice);
        v.loginCard.transform.Find("GuestPractice").GetComponent<Button>().onClick.AddListener(() =>
        {
            if (!accounts.Busy) QueueUi(OpenGuestPractice);
        });
        v.shortcuts[3].onClick.AddListener(() => StartCoroutine(LoadGrades()));
        var teacherPages = new[] { UiPage.Classes, UiPage.Questions, UiPage.Publish, UiPage.Exams };
        for (var i = 0; i < v.teacherShortcuts.Length; i++)
        {
            var page = teacherPages[i];
            v.teacherShortcuts[i].onClick.AddListener(() => QueueUi(() => OpenTeacherPage(page)));
        }
        v.refreshTeacher.onClick.AddListener(() => RefreshTeacherPage(currentPage));
        v.createClass.onClick.AddListener(() => StartCoroutine(CreateClass(v.className.text)));
        v.addMembers.onClick.AddListener(() =>
        {
            if (browsingClassMembers) SearchClassMembers();
            else StartCoroutine(AddMembers(v.members.text));
        });
        BindSchoolRoster(v);
        v.importQuestions.onClick.AddListener(() => StartCoroutine(ImportQuestions(v.importPath.text)));
        BindPublishPreview(v);
        BindExamNavigation(v);
        BindExamControls(v);
        v.environment.text = "请使用教师分配的账号参加考试。";
    }

    private void BindExamControls(UiLayoutView v)
    {
        for (var i = 0; i < v.options.Length; i++)
        {
            var option = i + 1;
            v.options[i].onClick.AddListener(() => SelectOption(option));
        }
        v.previousQuestion.onClick.AddListener(() => ChangeQuestion(-1));
        v.nextQuestion.onClick.AddListener(() => ChangeQuestion(1));
        v.submitExam.onClick.AddListener(() =>
        {
            if (submitting || DeadlineReached || examSession.Draft == null) return;
            var unanswered = examSession.Questions.Count(question => !IsAnswered(question));
            var summary = $"未答 {unanswered} 题 · 待复查 {reviewQuestions.Count} 题\n交卷后本次作答将结束。";
            SetSubmitDialog(summary, true);
            v.cancelSubmit.Select();
        });
        var cancelNavigation = new Navigation { mode = Navigation.Mode.Explicit, selectOnRight = v.confirmSubmit };
        v.cancelSubmit.navigation = cancelNavigation;
        v.confirmSubmit.navigation = new Navigation { mode = Navigation.Mode.Explicit, selectOnLeft = v.cancelSubmit };
        v.cancelSubmit.onClick.AddListener(() =>
        {
            if (submitting) return;
            foreach (var view in uiRoot.Views) view.submitDialog.SetActive(false);
            var unanswered = Array.FindIndex(examSession.Questions, question => !IsAnswered(question));
            if (unanswered < 0) unanswered = Array.FindIndex(examSession.Questions, question => reviewQuestions.Contains(question.id));
            if (unanswered >= 0) GoToQuestion(unanswered);
            else QueueUi(ShowExam);
        });
        v.confirmSubmit.onClick.AddListener(() => StartCoroutine(SubmitExam()));
        v.leaveExam.onClick.AddListener(() => { if (!submitting) QueueUi(() => { examSession.Exam = null; ShowStudentHome(); }); });

    }

    private void ShowPage(UiPage page)
    {
        if (browsingClassMembers) ExitClassMembers();
        schoolAccess?.Exit();
        currentPage = page;
        RefreshBackgroundMusic();
        pageVersion++;
        if (page != UiPage.Practice && uiRoot.View.practice.gameObject.activeInHierarchy) LeavePractice();
        if (page != UiPage.SchoolRoster) schoolRosterPresenter?.Exit();
        pendingPublication = null;
        if (page == UiPage.Exam) uiRoot.FitExamToWindow(Screen.safeArea);
        uiRoot.Show(page, role == "Teacher", signedInName);
        CloseQuestionEditor();
        foreach (var v in uiRoot.Views)
        {
            v.examList.gameObject.SetActive(role != "Teacher");
            v.teacherExamList.gameObject.SetActive(role == "Teacher");
        }
    }

    private void ShowLogin()
    {
        StopAutoSave();
        examSession.Reset();
        startingExam = refreshingExpiredAttempt = false;
        token = role = signedInName = null;
        ShowPage(UiPage.Login);
        accounts.Reset();
    }

    private void ShowTeacherHome()
    {
        StopAutoSave(); OpenTeacherPage(UiPage.TeacherHome);
    }

    private void ShowStudentHome()
    {
        StopAutoSave(); ShowPage(UiPage.StudentHome); StartCoroutine(LoadExams());
    }

    private void ShowExamList() { ShowPage(UiPage.Exams); ShowStudentHomeWithoutReload(); }

    private string WindowText(ExamDto exam) => string.IsNullOrEmpty(exam.startAt) && string.IsNullOrEmpty(exam.endAt) ? "开放时间不限" : $"{exam.startAt ?? "立即"} 至 {exam.endAt ?? "不限"}";

    private string ExamActionLabel(ExamDto exam)
    {
        if (exam.attemptStatus == "Voided") return "考试已作废";
        if (string.Equals(exam.attemptStatus, "Submitted", StringComparison.OrdinalIgnoreCase)) return "已完成";
        if (ParseDate(exam.endAt).HasValue && ParseDate(exam.endAt).Value <= CurrentServerTime) return "已结束";
        if (ParseDate(exam.startAt).HasValue && ParseDate(exam.startAt).Value > CurrentServerTime) return "未开始";
        return exam.attemptStatus == "InProgress" ? "继续考试" : "开始考试";
    }

    private bool CanStartExam(ExamDto exam) => ExamActionLabel(exam) is "开始考试" or "继续考试";

    private void FitActiveExamLayout(Rect available)
    {
        if (currentPage != UiPage.Exam || examSession.Exam == null) return;
        var previous = uiRoot.View;
        var dialogOpen = previous.submitDialog.activeSelf;
        var drawerOpen = previous.questionDrawer.activeSelf;
        var summary = previous.submitSummary.text;
        var canConfirm = previous.confirmSubmit.interactable;
        if (!uiRoot.FitExamToWindow(available)) return;
        uiRoot.Show(UiPage.Exam, false, signedInName);
        ShowExam();
        if (drawerOpen) uiRoot.View.OpenQuestionDrawer();
        if (dialogOpen) SetSubmitDialog(summary, canConfirm);
    }

    private void ShowExam()
    {
        if (examSession.Exam == null) return;
        if (!uiRoot.View.pages[(int)UiPage.Exam].activeSelf) ShowPage(UiPage.Exam);
        foreach (var v in uiRoot.Views)
        {
            v.examTitle.text = examSession.Exam.title;
            v.timer.text = examSession.Deadline.HasValue ? "计算剩余时间…" : "不限时";
            v.previousQuestion.interactable = !submitting && examSession.QuestionIndex > 0;
            v.nextQuestion.interactable = !submitting && examSession.QuestionIndex + 1 < examSession.Questions.Length;
            v.submitExam.interactable = !submitting && !DeadlineReached;

            if (examSession.Questions.Length == 0)
            {
                v.questionStem.text = "暂无题目或考试已结束。";
                v.examAnswerText.transform.parent.gameObject.SetActive(false);
                foreach (var b in v.options) b.gameObject.SetActive(false);
                continue;
            }
            var q = examSession.Questions[examSession.QuestionIndex];
            var textQuestion = IsTextQuestion(q);
            var bodySize = ReadFontSize(BodyFontKey);
            ApplyFontSize(v.questionStem, bodySize);
            foreach (var label in v.optionLabels) ApplyFontSize(label, bodySize);
            v.questionStem.text = textQuestion ? $"{QuestionTypeName(q.questionType)}　{q.stem}" : q.stem;
            v.examAnswerText.transform.parent.gameObject.SetActive(textQuestion);
            v.examAnswerText.characterLimit = q.questionType == FillBlank ? 500 : 16384;
            v.examAnswerText.lineType = q.questionType == FillBlank ? InputField.LineType.SingleLine : InputField.LineType.MultiLineNewline;
            ApplyFontSize(v.examAnswerText.textComponent, ReadFontSize(q.questionType == ProgramQuestion ? CodeFontKey : BodyFontKey));
            v.examAnswerText.interactable = !submitting && !DeadlineReached;
            v.examAnswerText.SetTextWithoutNotify(q.answerText ?? "");
            var labels = new[] { q.optionA, q.optionB, q.optionC, q.optionD };
            for (var i = 0; i < 4; i++)
            {
                v.options[i].gameObject.SetActive(!textQuestion);
                v.options[i].interactable = !submitting && !DeadlineReached;
                v.optionLabels[i].text = $"{(char)('A' + i)}. {labels[i]}" + (q.selectedOption == i + 1 ? "  ✓" : "");
                v.options[i].GetComponent<Image>().color = q.selectedOption == i + 1 ? new Color(.78f, .9f, 1f) : Color.white;
            }
        }
        RefreshQuestionNumbers();
        RefreshReviewButton();
        RefreshAnswerProgress();
    }

    private void ChangeQuestion(int offset)
    {
        GoToQuestion(examSession.QuestionIndex + offset);
    }

    private void SelectOption(int option)
    {
        if (submitting || DeadlineReached || examSession.Draft == null || examSession.QuestionIndex >= examSession.Questions.Length ||
            uiRoot.View.submitDialog.activeInHierarchy) return;
        var question = examSession.Questions[examSession.QuestionIndex];
        if (IsTextQuestion(question)) return;
        RecordAnswer(question, option, null);
        QueueUi(ShowExam);
    }

    private IEnumerator AutoSaveLoop()
    {
        var retryDelay = 1f;
        while (examSession.Exam != null && !submitting && !DeadlineReached)
        {
            yield return new WaitForSecondsRealtime(retryDelay);
            if (examSession.Exam == null || submitting || DeadlineReached) break;
            var hadPendingAnswers = examSession.Pending.Count != 0;
            var synced = false;
            yield return SyncPendingAnswers(result => synced = result);
            if (synced && hadPendingAnswers && examSession.Pending.Count == 0) SetStatus("答案同步完成。");
            retryDelay = synced || examSession.Pending.Count == 0 ? 1f : retryDelay >= 60f ? 60f : retryDelay >= 10f ? 30f : retryDelay >= 5f ? 10f : retryDelay >= 2f ? 5f : 2f;
        }
        autoSave = null;
    }

    private void SetSubmitDialog(string message, bool canConfirm)
    {
        var returnLabel = "继续答题";
        if (Array.Exists(examSession.Questions, question => !IsAnswered(question))) returnLabel = "查看未答题";
        else if (reviewQuestions.Count > 0) returnLabel = "查看待复查";
        foreach (var view in uiRoot.Views)
        {
            view.submitSummary.text = message;
            view.cancelSubmit.GetComponentInChildren<Text>().text = returnLabel;
            view.confirmSubmit.interactable = canConfirm;
            view.cancelSubmit.interactable = canConfirm;
            view.submitDialog.SetActive(true);
        }
    }

    private IEnumerator SubmitExam()
    {
        if (submitting || DeadlineReached || examSession.Exam == null || examSession.Draft == null) yield break;
        submitting = true;
        SetSubmitDialog("正在同步答案…", false);
        foreach (var view in uiRoot.Views) view.examAnswerText.interactable = false;
        StopAutoSave();
        var synced = false;
        yield return SyncPendingAnswers(result => synced = result);

        var retryMessage = "答案同步未完成。请核对答案或检查网络后再交卷。";
        if (synced && examSession.Exam != null && !DeadlineReached)
        {
            SetSubmitDialog("正在交卷…", false);
            yield return Send($"/api/exam-attempts/{examSession.Attempt.id}/submit", null, "POST", token,
                _ => FinishSubmission("交卷成功。成绩将在教师开放后显示。"),
                code => { if (code == 409) LeaveTakenOverAttempt(); });
            if (examSession.Exam != null) yield return CheckAttemptStatus();
            retryMessage = "暂未收到交卷确认，可以重试。";
        }

        submitting = false;
        if (examSession.Exam == null || DeadlineReached) yield break;
        foreach (var view in uiRoot.Views) view.examAnswerText.interactable = true;
        SetSubmitDialog(retryMessage, true);
        uiRoot.View.cancelSubmit.Select();
    }

    private void FinishSubmission(string message)
    {
        examSession.Exam.attemptStatus = "Submitted";
        ClearDraft();
        examSession.Exam = null;
        SetStatus(message);
        QueueUi(() =>
        {
            ShowExamList();
            ShowStudentHomeWithoutReload();
        });
    }

    private void RefreshAnswerProgress()
    {
        if (examSession.Exam == null || examSession.Draft == null) return;
        var saveStatus = examSession.DraftWriteFailed ? "本地保存失败" : "暂无待同步";
        if (examSession.Pending.Count > 0)
        {
            var localStatus = examSession.DraftWriteFailed ? "本地保存失败" : "已存本机";
            saveStatus = $"{localStatus} · {examSession.Pending.Count} 题待同步";
        }
        else if (!examSession.DraftWriteFailed && Array.Exists(examSession.Questions, question => question.revision > 0))
        {
            saveStatus = "已同步";
        }
        foreach (var view in uiRoot.Views)
            view.questionProgress.text = $"第 {Math.Min(examSession.QuestionIndex + 1, examSession.Questions.Length)} / {examSession.Questions.Length} 题　{saveStatus}";
    }

    private void ClearDraft()
    {
        examSession.Pending.Clear();
        WriteDraft();
        try { examSession.Draft?.DeleteNavigation(); }
        catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
        {
            Debug.LogWarning("无法删除本机考试导航。");
        }
        reviewQuestions.Clear();
        examSession.Draft = null;
    }

    private void StopAutoSave() { if (autoSave != null) StopCoroutine(autoSave); autoSave = null; }

    private IEnumerator Logout()
    {
        if (sessionEnding || token == null) yield break;
        yield return Send("/api/auth/logout", null, "POST", token, _ => EndSession("已退出登录。"));
    }

    private void EndSession(string status)
    {
        if (sessionEnding) return;
        sessionEnding = true;
        StartCoroutine(ReturnToLogin(status));
    }

    private IEnumerator ReturnToLogin(string status)
    {
        yield return null;
        StopAllCoroutines();
        pendingUiActions.Clear();
        uiTransitionQueued = false;
        submitting = publishingExam = reviewMutationPending = questionSaving = sessionEnding = false;
        exportingGradeReport = false;
        teacherWorkspace.Clear();
        ResetExamEventQueue();
        ResetPracticeSync();
        templates = Array.Empty<TemplateDto>();
        templateBusy = false;
        ApplyExamTemplate(null, false);
        foreach (var view in uiRoot.Views)
        {
            view.publishExam.interactable = true;
            view.classIds.SetTextWithoutNotify("");
            view.studentIds.SetTextWithoutNotify("");
            view.questionIds.SetTextWithoutNotify("");
        }
        ShowLogin();
        SetStatus(status);
    }

    private IEnumerator LoadTeacherAttempts(TeacherExamDto exam)
    {
        var session = token;
        var refreshed = false;
        yield return Send("/api/teacher/exams", null, "GET", session, response =>
        {
            if (session != token) return;
            var current = JsonUtility.FromJson<TeacherExamEnvelope>($"{{\"items\":{response}}}").items;
            var updated = current?.FirstOrDefault(item => item.id == exam.id);
            if (updated == null) return;
            exam = updated;
            teacherWorkspace.Exams = current;
            refreshed = true;
        });
        if (!refreshed || session != token) yield break;
        yield return Send($"/api/teacher/exams/{exam.id}/attempts", null, "GET", session, response =>
        {
            var attempts = JsonUtility.FromJson<TeacherAttemptEnvelope>($"{{\"items\":{response}}}").items ?? Array.Empty<TeacherAttemptDto>();
            QueueUi(() => { if (session == token) ShowTeacherAttempts(exam, attempts); });
        });
    }

    private void ShowTeacherAttempts(TeacherExamDto exam, TeacherAttemptDto[] attempts)
    {
        timelineRequest++;
        foreach (var v in uiRoot.Views)
        {
            v.teacherExamList.Clear();
            v.teacherExamList.Add(exam.title, "学生答卷", "返回", () => QueueUi(RenderTeacherExams));
            v.teacherExamList.Add("成绩汇总", "应考、交卷、待评分及已发布成绩。", "查看汇总",
                () => StartCoroutine(LoadTeacherGradeReport(exam)));
            if (!exam.isVoided)
                v.teacherExamList.Add("整场作废", exam.gradesPublished ? "提交校方复核" : "学生将停止作答，原答卷保留",
                    "填写原因", () => ShowVoidEditor(exam, attempts));
            v.teacherExamList.Add("考场日志保留", "", "设置", () => ShowRetentionControls(exam, attempts));
            if (exam.isVoided)
                v.teacherExamList.Add("考试已作废", "原答卷供复核。");
            else if (exam.gradesPublished)
                v.teacherExamList.Add("已开放学生查看", "学生可以在成绩页查看自己的答卷。");
            else if (exam.hasEnded)
                v.teacherExamList.Add("批阅完成后开放", "开放后学生可查看答卷，分值将锁定。", "开放查看", () => QueueUi(() => ShowExamActionConfirmation(exam, false, attempts)));
            else if (string.IsNullOrEmpty(exam.endAt))
                v.teacherExamList.Add("考试未设置截止时间", "结束考试后可以确认批阅完成并开放查看。", "结束考试", () => QueueUi(() => ShowExamActionConfirmation(exam, true, attempts)));
            else
                v.teacherExamList.Add("等待考试结束", "考试结束后可开放学生查看。");

            foreach (var attemptItem in attempts)
            {
                var submitted = attemptItem.status == "Submitted";
                var detail = submitted
                    ? $"{DescribeTeacherAttempt(attemptItem)}　已答 {attemptItem.answeredCount}/{attemptItem.questionCount} 题　提交于 {attemptItem.submittedAt}"
                    : $"未交卷　已答 {attemptItem.answeredCount}/{attemptItem.questionCount} 题";
                if (!submitted && attemptItem.accessRevoked) detail = "访问已撤销　" + detail;
                v.teacherExamList.Add(attemptItem.studentUsername, detail, submitted ? "查看答卷" : null,
                    submitted ? () => StartCoroutine(LoadTeacherAnswers(exam, attemptItem)) : (Action)null);
                v.teacherExamList.Add("考试事件", attemptItem.studentUsername, "查看时间线",
                    () => StartCoroutine(LoadExamTimeline(exam, attempts, attemptItem)));
            }
            if (attempts.Length == 0) v.teacherExamList.Add("暂无学生答卷", "学生尚未开始这场考试。");
        }
    }

    private void ShowExamActionConfirmation(TeacherExamDto exam, bool closeExam, TeacherAttemptDto[] attempts)
    {
        foreach (var v in uiRoot.Views)
        {
            v.teacherExamList.Clear();
            v.teacherExamList.Add(exam.title, closeExam ? "结束后学生将无法继续作答。" : "确认已完成批阅。开放后学生可以查看答卷，分值将锁定。",
                closeExam ? "确认结束" : "确认开放", () => StartCoroutine(ApplyExamAction(exam, closeExam)));
            v.teacherExamList.Add("返回学生列表", "", "取消", () => QueueUi(() => ShowTeacherAttempts(exam, attempts)));
        }
    }

    private IEnumerator ApplyExamAction(TeacherExamDto exam, bool closeExam)
    {
        if (reviewMutationPending) yield break;
        reviewMutationPending = true;
        var session = token;
        var action = closeExam ? "close" : "publish-grades";
        yield return Send($"/api/teacher/exams/{exam.id}/{action}", null, "POST", session, _ =>
        {
            if (session != token) return;
            SetStatus(closeExam ? "考试已结束。" : "学生答卷已开放查看。");
            StartCoroutine(LoadTeacherAttempts(exam));
        });
        reviewMutationPending = false;
    }

    private IEnumerator LoadTeacherAnswers(TeacherExamDto exam, TeacherAttemptDto attemptItem)
    {
        var session = token;
        yield return Send($"/api/teacher/attempts/{attemptItem.id}/answers", null, "GET", session, response =>
        {
            var answers = ParseReviewAnswers(response);
            QueueUi(() => { if (session == token) ShowTeacherAnswers(exam, attemptItem, answers); });
        });
    }

    private void ShowTeacherAnswers(TeacherExamDto exam, TeacherAttemptDto attemptItem, ReviewAnswerDto[] answers)
    {
        timelineRequest++;
        foreach (var v in uiRoot.Views)
        {
            v.gradeEditor.SetActive(false);
            v.teacherExamList.Clear();
            var pending = answers.Any(a => a.gradingPending);
            var excluded = attemptItem.accessRevoked || !string.IsNullOrEmpty(attemptItem.invalidReason);
            var total = excluded ? DescribeTeacherAttempt(attemptItem)
                : pending && !exam.gradesPublished ? "待评分" : $"总分 {attemptItem.totalScore}/{answers.Sum(a => (long)a.maxPoints)}";
            v.teacherExamList.Add(attemptItem.studentUsername, $"{exam.title}　{total}",
                "返回", () => StartCoroutine(LoadTeacherAttempts(exam)));
            var hasInvalidReason = !string.IsNullOrEmpty(attemptItem.invalidReason);
            if (hasInvalidReason)
                v.teacherExamList.AddExpanded("无效判定原因", attemptItem.invalidReason, null, null);
            if (!exam.isVoided && exam.hasEnded && !exam.gradesPublished && !attemptItem.accessRevoked)
                v.teacherExamList.Add("答卷有效性", "", hasInvalidReason ? "撤回判定" : "判为无效",
                    () => QueueUi(() => ShowAttemptValidityEditor(exam, attemptItem, answers, !hasInvalidReason)));
            if (!exam.isVoided && exam.gradesPublished && !attemptItem.accessRevoked)
            {
                v.teacherExamList.Add("成绩更正", "", "更正分数",
                    () => ShowCorrectionEditor(exam, attemptItem, answers, null));
                v.teacherExamList.Add("有效状态更正", "", hasInvalidReason ? "申请恢复有效" : "申请判为无效",
                    () => ShowCorrectionEditor(exam, attemptItem, answers, !hasInvalidReason));
            }
            v.teacherExamList.Add("评测和批改结果", "", "刷新", () => StartCoroutine(LoadTeacherAnswers(exam, attemptItem)));
            foreach (var answer in answers)
            {
                Action edit = exam.isVoided || exam.gradesPublished || excluded || !answer.canGrade ? null : () => QueueUi(() => ShowScoreChoices(exam, attemptItem, answers, answer));
                AddReviewAnswer(v.teacherExamList, answer, edit);
                if (answer.questionType == ProgramQuestion && !string.IsNullOrWhiteSpace(answer.answerText))
                {
                    v.teacherExamList.Add($"第 {answer.questionNumber} 题重判记录", "", "查看记录",
                        () => StartCoroutine(LoadRejudgeHistory(exam, attemptItem, answers, answer)));
                    if (!exam.isVoided && !exam.gradesPublished && !excluded && !answer.manuallyGraded &&
                        !string.IsNullOrEmpty(answer.judgeStatus) && answer.judgeStatus is not ("Pending" or "AwaitingManual"))
                        v.teacherExamList.Add($"第 {answer.questionNumber} 题自动评测", "", "申请重判",
                            () => ShowRejudgeEditor(exam, attemptItem, answers, answer));
                }
            }
        }
    }

    private static string DescribeTeacherAttempt(TeacherAttemptDto attempt)
    {
        if (attempt.accessRevoked) return "访问已撤销";
        if (!string.IsNullOrEmpty(attempt.invalidReason)) return "答卷无效";
        return attempt.gradingPending ? "待评分" : $"{attempt.totalScore} 分";
    }

    private void ShowAttemptValidityEditor(TeacherExamDto exam, TeacherAttemptDto attempt, ReviewAnswerDto[] answers, bool isInvalid)
    {
        foreach (var view in uiRoot.Views)
        {
            view.gradePoints.gameObject.SetActive(false);
            view.gradeHint.text = isInvalid ? "每行填写一项：公开分类、公开说明、内部原因" : "确认撤回无效判定，请填写内部原因";
            view.gradeFeedback.SetTextWithoutNotify("");
            view.saveGrade.onClick.RemoveAllListeners();
            view.saveGrade.onClick.AddListener(() =>
            {
                var reason = view.gradeFeedback.text.Trim();
                string category = null, note = null;
                if (isInvalid && !ReadValidityText(reason, out category, out note, out reason)) return;
                if (reason.Length == 0 || reason.Length > 1000)
                {
                    SetStatus("请填写 1–1000 字的原因。");
                    return;
                }
                StartCoroutine(SaveAttemptValidity(exam, attempt, isInvalid, reason, category, note));
            });
            view.closeGradeEditor.onClick.RemoveAllListeners();
            view.closeGradeEditor.onClick.AddListener(() => QueueUi(() => ShowTeacherAnswers(exam, attempt, answers)));
            view.gradeEditor.SetActive(true);
        }
    }

    private IEnumerator SaveAttemptValidity(TeacherExamDto exam, TeacherAttemptDto attempt, bool isInvalid, string reason, string category, string note)
    {
        if (reviewMutationPending) yield break;
        reviewMutationPending = true;
        var session = token;
        var request = JsonUtility.ToJson(new AttemptValidityRequest { isInvalid = isInvalid, reason = reason, publicCategory = category, publicNote = note });
        yield return Send($"/api/teacher/exams/{exam.id}/attempts/{attempt.id}/validity", request, "PUT", session, _ =>
        {
            if (session != token) return;
            foreach (var view in uiRoot.Views) view.gradeEditor.SetActive(false);
            SetStatus(isInvalid ? "已将答卷判为无效。" : "已撤回无效判定。");
            StartCoroutine(LoadTeacherAttempts(exam));
        });
        reviewMutationPending = false;
    }

    private void ShowScoreChoices(TeacherExamDto exam, TeacherAttemptDto attemptItem, ReviewAnswerDto[] answers, ReviewAnswerDto answer)
    {
        if (answer.questionType == FillBlank || answer.questionType == ProgramQuestion)
        {
            foreach (var view in uiRoot.Views)
            {
                view.gradeEditor.SetActive(true);
                view.gradePoints.gameObject.SetActive(true);
                view.gradeHint.text = $"第 {answer.questionNumber} 题 · 人工批改（0–{answer.maxPoints} 分）";
                view.gradePoints.SetTextWithoutNotify(answer.points.ToString(CultureInfo.InvariantCulture));
                view.gradeFeedback.SetTextWithoutNotify(answer.feedback ?? "");
                view.saveGrade.onClick.RemoveAllListeners();
                view.saveGrade.onClick.AddListener(() =>
                {
                    if (!int.TryParse(view.gradePoints.text, out var points)) { SetStatus("请输入有效整数分值。"); return; }
                    StartCoroutine(SaveTeacherScore(exam, attemptItem, answer, points, view.gradeFeedback.text));
                });
                view.closeGradeEditor.onClick.RemoveAllListeners();
                view.closeGradeEditor.onClick.AddListener(() => QueueUi(() => ShowTeacherAnswers(exam, attemptItem, answers)));
            }
            return;
        }
        foreach (var v in uiRoot.Views)
        {
            v.teacherExamList.Clear();
            AddReviewAnswer(v.teacherExamList, answer);
            v.teacherExamList.Add("给 0 分", "", "确定", () => StartCoroutine(SaveTeacherScore(exam, attemptItem, answer, 0)));
            v.teacherExamList.Add($"给 {answer.maxPoints} 分", "", "确定", () => StartCoroutine(SaveTeacherScore(exam, attemptItem, answer, answer.maxPoints)));
            v.teacherExamList.Add("返回答卷", "", "取消", () => QueueUi(() => ShowTeacherAnswers(exam, attemptItem, answers)));
        }
    }

    private IEnumerator SaveTeacherScore(TeacherExamDto exam, TeacherAttemptDto attemptItem, ReviewAnswerDto answer, int points, string feedback = null)
    {
        if (reviewMutationPending) yield break;
        reviewMutationPending = true;
        var session = token;
        var request = JsonUtility.ToJson(new GradeAnswerRequest { points = points, feedback = feedback });
        yield return Send($"/api/teacher/attempts/{attemptItem.id}/answers/{answer.questionId}/grade", request, "POST", session, _ =>
        {
            if (session != token) return;
            SetStatus("分值已保存。");
            StartCoroutine(LoadTeacherAnswers(exam, attemptItem));
        });
        reviewMutationPending = false;
    }

    private static ReviewAnswerDto[] ParseReviewAnswers(string json) =>
        JsonUtility.FromJson<ReviewAnswerEnvelope>($"{{\"items\":{json}}}").items ?? Array.Empty<ReviewAnswerDto>();

    private static void AddReviewAnswer(UiList list, ReviewAnswerDto answer, Action edit = null)
    {
        if (answer.questionType == FillBlank || answer.questionType == ProgramQuestion)
        {
            var detailText = new StringBuilder(answer.stem);
            detailText.Append("\n").Append(answer.questionType == ProgramQuestion ? "提交代码" : "作答").Append("\n")
                .Append(string.IsNullOrWhiteSpace(answer.answerText) ? "未作答" : answer.answerText);
            if (answer.questionType == ProgramQuestion)
            {
                detailText.Append("\n").Append(ScoringModeLabel(answer.scoringMode));
                if (answer.scoringMode != "Manual")
                {
                    detailText.Append(" · ").Append(JudgeLabel(answer.judgeStatus));
                    if (answer.judgeStatus is not (null or "" or "Pending" or "SystemError"))
                        detailText.Append(" · 自动得分 ").Append(answer.automaticPoints);
                }
                foreach (var item in answer.testResults ?? Array.Empty<CaseResultDto>())
                    detailText.Append("\n用例 ").Append(item.number).Append(" · ").Append(JudgeLabel(item.status)).Append(" · ").Append(item.points).Append(" 分");
            }
            else if (answer.acceptedAnswers is { Length: > 0 })
                detailText.Append("\n可接受答案 ").Append(string.Join(" / ", answer.acceptedAnswers));
            if (answer.manuallyGraded) detailText.Append("\n教师评分 ").Append(answer.points).Append(" 分");
            if (!string.IsNullOrWhiteSpace(answer.feedback)) detailText.Append("\n评语 ").Append(answer.feedback);
            var scoreText = answer.gradingPending
                ? "待评分" : $"{answer.points}/{answer.maxPoints}";
            list.AddExpanded($"第 {answer.questionNumber:00} 题　{QuestionTypeName(answer.questionType)}　{scoreText}",
                detailText.ToString(), edit == null ? null : "人工批改", edit);
            return;
        }
        var options = new[] { answer.optionA, answer.optionB, answer.optionC, answer.optionD };
        var selected = answer.selectedOption is >= 1 and <= 4 ? ((char)('A' + answer.selectedOption - 1)).ToString() : "未答";
        var key = answer.correctOption is >= 1 and <= 4 ? $"　预设答案 {(char)('A' + answer.correctOption - 1)}" : "";
        var graded = answer.manuallyGraded ? "　人工给分" : "";
        var detail = $"{answer.stem}\n{string.Join("\n", options.Select((option, index) => $"{(char)('A' + index)}. {option}"))}\n作答 {selected}{key}{graded}";
        var score = answer.points < answer.maxPoints ? "失分" : "满分";
        list.AddExpanded($"第 {answer.questionNumber:00} 题　{score} {answer.points}/{answer.maxPoints}", detail, edit == null ? null : "修改分值", edit);
    }

    private IEnumerator ImportQuestions(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) { SetStatus("题库导入是可选的；请输入文件路径后再上传。"); yield break; }
        if (!File.Exists(path)) { SetStatus("找不到题库文件：" + path); yield break; }
        byte[] bytes;
        try { bytes = File.ReadAllBytes(path); } catch (Exception exception) { SetStatus("读取题库文件失败：" + exception.Message); yield break; }
        var form = new List<IMultipartFormSection> { new MultipartFormFileSection("file", bytes, Path.GetFileName(path), "text/csv") };
        using var request = UnityWebRequest.Post(baseUrl.TrimEnd('/') + "/api/teacher/questions/import", form);
        var uploaded = false;
        yield return SendRequest(request, token, response =>
        {
            var result = JsonUtility.FromJson<ImportResult>(response);
            SetStatus($"题库导入成功：{result.imported} 道题。正在刷新题库…");
            uploaded = true;
        });
        if (uploaded) RefreshTeacherPage(UiPage.Questions);
    }

    private IEnumerator CreateClass(string name)
    {
        yield return Send("/api/teacher/classes", JsonUtility.ToJson(new ClassCreateRequest { name = name }), "POST", token,
            _ => { SetStatus("班级创建成功。"); RefreshTeacherPage(UiPage.Classes); },
            code => { if (code == 409) QueueUi(OpenTeacherInvite); });
    }
    private IEnumerator AddMembers(string usernames) { if (selectedClassId <= 0) { SetStatus("请先点击选择班级。"); yield break; } yield return Send($"/api/teacher/classes/{selectedClassId}/members", JsonUtility.ToJson(new ClassMemberRequest { usernames = usernames.Split(',').Select(x => x.Trim()).Where(x => x.Length > 0).ToArray() }), "POST", token, _ => { SetStatus("班级成员已更新。"); RefreshTeacherPage(UiPage.Classes); }); }
    private void PreviewExam(UiLayoutView view)
    {
        if (publishingExam || templateBusy || pendingPublication != null) return;
        var title = view.examName.text.Trim();
        var questionIds = ParseIds(view.questionIds.text);
        var studentIds = ParseIdsOrNull(view.studentIds.text);
        var classIds = ParseIdsOrNull(view.classIds.text);
        if (title.Length == 0)
        {
            RejectPublish(view, view.examName, "请输入考试名称。");
            return;
        }
        if (questionIds.Length == 0)
        {
            RejectPublish(view, view.questionIds, "请至少填写一道题目 ID。");
            return;
        }
        if (classIds == null && studentIds == null)
        {
            RejectPublish(view, view.classIds, "请先选择班级，或填写学生 ID。");
            return;
        }
        if (!TryReadMinutes(view.delayMinutes.text, out var delay))
        {
            RejectPublish(view, view.delayMinutes, "请输入非负的开考延迟分钟数。");
            return;
        }
        if (!TryReadMinutes(view.durationMinutes.text, out var duration))
        {
            RejectPublish(view, view.durationMinutes, "请输入非负的考试时长。");
            return;
        }

        if (TemplateHasChanges(view))
        {
            SetStatus("请先保存模板，或退出模板后直接组卷。");
            return;
        }
        var request = new ExamCreateRequest
        {
            title = title, questionIds = questionIds, studentIds = studentIds, classIds = classIds,
            startDelayMinutes = delay, durationMinutes = duration
        };
        if (selectedTemplate != null)
        {
            StartCoroutine(PreviewExamTemplate(request, selectedTemplate));
            return;
        }
        pendingPublication = request;
        SetPublishDialog(DescribePublication(pendingPublication), true);
        view.cancelPublish.Select();
    }

    private IEnumerator PublishExam()
    {
        if (publishingExam || pendingPublication == null) yield break;
        var request = pendingPublication;
        publishingExam = true;
        SetPublishDialog("正在发布考试…", false);
        foreach (var layout in uiRoot.Views) layout.publishExam.interactable = false;
        yield return Send("/api/teacher/exams", JsonUtility.ToJson(request), "POST", token, _ =>
        {
            ClosePublishDialog();
            SetStatus("考试创建成功。");
            RefreshTeacherPage(UiPage.Exams);
        }, showError: false, failure: code =>
        {
            if (code == 401) return;
            ClosePublishDialog();
            SetStatus(code == 0 || code >= 500
                ? "未收到发布结果。请先刷新已发布考试，再决定是否重新发布。"
                : code == 409 ? "模板或题目有更新，请重新预览。"
                : $"发布失败（{code}）。请核对题目与发放对象。");
        });
        publishingExam = false;
        foreach (var layout in uiRoot.Views) layout.publishExam.interactable = true;
    }

    private void RejectPublish(UiLayoutView view, InputField field, string message)
    {
        SetStatus(message);
        field.Select();
        if (UiLayoutView.MotionEnabled && !blockedActionTween.isAlive)
        {
            var label = view.publishExam.GetComponentInChildren<Text>();
            blockedActionTween = Tween.ShakeLocalPosition(label.rectTransform, new Vector3(12, 0, 0),
                duration: .14f, frequency: 18, useUnscaledTime: true);
        }
        if (!FeedbackSoundEnabled || Time.unscaledTime < nextBlockedActionSound) return;
        nextBlockedActionSound = Time.unscaledTime + .4f;
        if (blockedActionClip == null) blockedActionClip = CreateFeedbackTone("操作提示", 440, 440, .07f);
        PlayFeedbackTone(blockedActionClip);
    }

    private void PlayFeedbackTone(AudioClip clip)
    {
        if (blockedActionAudio == null)
        {
            blockedActionAudio = gameObject.AddComponent<AudioSource>();
            blockedActionAudio.playOnAwake = false;
        }
        blockedActionAudio.PlayOneShot(clip, .12f);
    }

    private static AudioClip CreateFeedbackTone(string name, float startPitch, float endPitch, float duration)
    {
        const int sampleRate = 22050;
        var samples = new float[Mathf.RoundToInt(sampleRate * duration)];
        var phase = 0f;
        for (var index = 0; index < samples.Length; index++)
        {
            var progress = (float)index / (samples.Length - 1);
            phase += 2 * Mathf.PI * Mathf.Lerp(startPitch, endPitch, progress) / sampleRate;
            samples[index] = Mathf.Sin(Mathf.PI * progress) * Mathf.Sin(phase);
        }
        var clip = AudioClip.Create(name, samples.Length, 1, sampleRate, false);
        clip.SetData(samples, 0);
        return clip;
    }

    private void OnDestroy()
    {
        if (blockedActionClip != null) Destroy(blockedActionClip);
        if (practiceSuccessClip != null) Destroy(practiceSuccessClip);
    }

    private IEnumerator LoadExams() { yield return Send("/api/exams", null, "GET", token, response => { exams.Clear(); exams.AddRange(JsonUtility.FromJson<ExamEnvelope>($"{{\"items\":{response}}}").items ?? Array.Empty<ExamDto>()); examSession.Clock.Calibrate(ParseDate(exams.FirstOrDefault()?.serverNow)); if (schoolAccess?.Active != true) SetStatus($"已获取 {exams.Count} 场考试。"); QueueUi(ShowStudentHomeWithoutReload); }); }
    private void ShowStudentHomeWithoutReload()
    {
        foreach (var v in uiRoot.Views)
        {
            v.heroTitle.text = exams.Count > 0 ? "已分配考试 · " + exams.Count + " 场" : "当前没有待考考试";
            v.heroDescription.text = exams.Count > 0 ? "查看考试安排，准备开始作答" : "教师发布并分配考试后，将在这里显示";
            v.examList.Clear();
            foreach (var exam in exams)
            {
                var selected = exam;
                var actionLabel = ExamActionLabel(exam);
                if (exam.attemptStatus == "Voided")
                    v.examList.AddExpanded(exam.title, $"考试已作废\n{exam.voidPublicNote}", null, null);
                else
                    v.examList.Add(exam.title, $"#{exam.id}　{exam.questionCount} 题　{WindowText(exam)}", actionLabel, CanStartExam(exam) ? () => BeginExam(selected) : null);
            }
        }
    }
    private void BeginExam(ExamDto exam)
    {
        if (startingExam || examSession.Exam != null) return;
        if (exam.attemptStatus == "InProgress") OpenExamAttempt(exam);
        else StartCoroutine(LoadExamInstructions(exam));
    }

    private IEnumerator LoadExamInstructions(ExamDto exam)
    {
        var version = pageVersion;
        startingExam = true;
        yield return Send($"/api/exams/{exam.id}/instructions", null, "GET", token, response =>
        {
            if (version != pageVersion || currentPage != UiPage.Exams) return;
            var instructions = JsonUtility.FromJson<ExamInstructionsDto>(response);
            examSession.Clock.Calibrate(ParseDate(instructions.serverNow));
            exam.startAt = instructions.startAt;
            exam.endAt = instructions.endAt;
            var list = uiRoot.View.examList;
            list.Clear();
            list.Add("考前说明", "", "返回考试列表", () => QueueUi(ShowExamList));
            var detail = $"{instructions.questionCount} 题 · 总分 {instructions.totalPoints}\n{WindowText(exam)}\n" +
                "截止时间以服务器为准，迟到只使用剩余时间。成绩由教师统一开放。\n" +
                "作答期间记录窗口焦点、前后台和考试服务连接状态，供负责教师核查。";
            if (!string.IsNullOrWhiteSpace(instructions.instructions)) detail += "\n\n" + instructions.instructions;
            list.AddExpanded(instructions.title, detail, instructions.canStart ? "确认开始" : ExamActionLabel(exam),
                instructions.canStart ? () => OpenExamAttempt(exam) : (Action)null);
            var scroll = list.GetComponentInParent<ScrollRect>();
            if (scroll != null)
            {
                Canvas.ForceUpdateCanvases();
                scroll.verticalNormalizedPosition = 1;
            }
        });
        startingExam = false;
    }

    private void OpenExamAttempt(ExamDto exam)
    {
        if (startingExam || examSession.Exam != null) return;
        startingExam = true;
        SetStatus($"正在打开“{exam.title}”…");
        StartCoroutine(StartExam(exam));
    }

    private IEnumerator StartExam(ExamDto exam)
    {
        examSession.Exam = exam;
        examSession.Deadline = null;
        examSession.Draft = null;
        nextExpiredRefresh = 0;
        refreshingExpiredAttempt = false;
        examSession.Attempt = null;
        yield return Send($"/api/exams/{exam.id}/start", null, "POST", token, response =>
        {
            startingExam = false;
            examSession.Attempt = JsonUtility.FromJson<AttemptDto>(response);
            examSession.Clock.Calibrate(ParseDate(examSession.Attempt.serverNow));
            if (string.Equals(examSession.Attempt.status, "Submitted", StringComparison.OrdinalIgnoreCase))
            {
                examSession.Draft = new ExamDraftFile(baseUrl, signedInName, examSession.Exam.id, examSession.Attempt.id);
                ClearDraft();
                SetStatus("本场考试已交卷。教师开放后可在成绩页查看。");
                examSession.Exam = null;
                QueueUi(() => ShowPage(UiPage.Exams));
            }
            else if (examSession.Attempt.canWrite)
            {
                exam.attemptStatus = "InProgress";
                StartCoroutine(LoadAttemptQuestions());
            }
            else LeaveTakenOverAttempt();
        });
        // Send reports API failures through the status label. Clear the
        // transient state so the user can retry another exam.
        if (examSession.Attempt == null)
        {
            examSession.Exam = null;
            startingExam = false;
        }
    }
    private IEnumerator LoadAttemptQuestions()
    {
        var requestedAttempt = examSession.Attempt;
        var opened = false;
        yield return Send($"/api/exam-attempts/{requestedAttempt.id}/questions", null, "GET", token, response =>
        {
            if (examSession.Attempt != requestedAttempt || examSession.Exam == null) return;
            examSession.Questions = JsonUtility.FromJson<AttemptQuestionEnvelope>($"{{\"items\":{response}}}").items ?? Array.Empty<AttemptQuestionDto>();
            examSession.Deadline = ParseDate(requestedAttempt.endAt) ?? ParseDate(examSession.Exam.endAt);
            LoadDraft();
            RestoreExamNavigation();
            StartExamEventCapture(requestedAttempt.id);
            opened = true;
            QueueUi(ShowExam);
        });
        if (!opened && examSession.Attempt == requestedAttempt) examSession.Exam = null;
    }
    private IEnumerator LoadGrades() { yield return Send("/api/grades", null, "GET", token, response => { var grades = JsonUtility.FromJson<GradeEnvelope>($"{{\"items\":{response}}}").items ?? Array.Empty<GradeDto>(); QueueUi(() => ShowGrades(grades)); }); }
    private void ShowGrades(GradeDto[] grades)
    {
        ShowPage(UiPage.Grades);
        foreach (var v in uiRoot.Views)
        {
            v.gradeList.Clear();
            foreach (var grade in grades)
            {
                var corrected = ParseDate(grade.correctedAt) is { } date ? $" · 已更正 {date.ToLocalTime():yyyy-MM-dd HH:mm}" : "";
                if (grade.isInvalid)
                    v.gradeList.AddExpanded(grade.examTitle, $"答卷无效{corrected}\n{grade.invalidCategory}\n{grade.invalidPublicNote}", null, null);
                else v.gradeList.Add(grade.examTitle, $"{grade.totalScore} 分{corrected}", "查看答卷", () => StartCoroutine(LoadStudentReview(grade)));
            }
        }
    }

    private IEnumerator LoadStudentReview(GradeDto grade)
    {
        var session = token;
        yield return Send($"/api/grades/{grade.attemptId}/answers", null, "GET", session, response =>
        {
            var answers = ParseReviewAnswers(response);
            QueueUi(() =>
            {
                if (session != token) return;
                ShowPage(UiPage.Grades);
                foreach (var v in uiRoot.Views)
                {
                    v.gradeList.Clear();
                    var detail = string.IsNullOrEmpty(grade.correctedAt)
                        ? $"失分题 {answers.Count(a => a.points < a.maxPoints)} 道" : "已更正 · 下方为原逐题记录";
                    v.gradeList.Add(grade.examTitle, $"总分 {grade.totalScore}/{answers.Sum(a => (long)a.maxPoints)}　{detail}",
                        "返回", () => StartCoroutine(LoadGrades()));
                    foreach (var answer in answers) AddReviewAnswer(v.gradeList, answer);
                }
            });
        });
    }

    private IEnumerator Send(string path, string json, string method, string bearer, Action<string> success, Action<long> failure = null, bool showError = true, int timeout = 5)
    {
        using var request = new UnityWebRequest(baseUrl.TrimEnd('/') + path, method);
        request.timeout = timeout;
        if (json != null)
        {
            request.uploadHandler = new UploadHandlerRaw(Encoding.UTF8.GetBytes(json));
            request.SetRequestHeader("Content-Type", "application/json");
        }
        request.downloadHandler = new DownloadHandlerBuffer();
        yield return SendRequest(request, bearer, success, failure, showError);
    }

    private IEnumerator SendRequest(UnityWebRequest request, string bearer, Action<string> success, Action<long> failure = null, bool showError = true)
    {
        yield return ExamHttpTransport.Send(request, bearer);
        if (bearer != null && (bearer != token || sessionEnding)) yield break;
        if (request.result == UnityWebRequest.Result.Success)
        {
            success?.Invoke(request.downloadHandler.text);
            yield break;
        }
        if (showError) SetStatus($"请求失败（{request.responseCode}）：{request.downloadHandler?.text ?? request.error}");
        if (request.responseCode == 401 && bearer != null) EndSession("登录已失效。请重新登录以恢复答卷。");
        failure?.Invoke(request.responseCode);
    }

    private readonly Queue<Action> pendingUiActions = new();
    private bool uiTransitionQueued;
    private void QueueUi(Action action)
    {
        pendingUiActions.Enqueue(action);
        if (uiTransitionQueued) return;
        uiTransitionQueued = true;
        StartCoroutine(ApplyUiNextFrame());
    }

    private IEnumerator ApplyUiNextFrame()
    {
        yield return null;
        var count = pendingUiActions.Count;
        for (var index = 0; index < count; index++) pendingUiActions.Dequeue()();
        uiTransitionQueued = pendingUiActions.Count > 0;
        if (uiTransitionQueued) StartCoroutine(ApplyUiNextFrame());
    }

    private void SetStatus(string value) => uiRoot.SetStatus(value);

    private void Navigate(int index)
    {
        if (uiRoot.View.submitDialog.activeInHierarchy || uiRoot.View.publishDialog.activeInHierarchy) return;
        if (role == "Teacher")
        {
            var pages = new[] { UiPage.TeacherHome, UiPage.Classes, UiPage.Questions, UiPage.Publish, UiPage.Exams, UiPage.Settings };
            QueueUi(() => OpenTeacherPage(pages[index]));
        }
        else if (index == 1) QueueUi(OpenTeacherInvite);
        else if (index == 2) QueueUi(OpenPractice);
        else if (index == 4) StartCoroutine(LoadGrades());
        else
        {
            var pages = new[] { UiPage.StudentHome, UiPage.StudentHome, UiPage.StudentHome, UiPage.Exams, UiPage.Grades, UiPage.Settings };
            QueueUi(() => ShowPage(pages[index]));
        }
    }

    private static bool TryReadMinutes(string value, out int minutes)
    {
        minutes = 0;
        return string.IsNullOrWhiteSpace(value) || (int.TryParse(value, out minutes) && minutes >= 0);
    }
    private static long[] ParseIds(string value) => value.Split(',').Select(x => long.TryParse(x.Trim(), out var id) ? id : 0).Where(x => x > 0).Distinct().ToArray();
    private static long[] ParseIdsOrNull(string value) { var ids = ParseIds(value); return ids.Length == 0 ? null : ids; }
    private DateTimeOffset CurrentServerTime => examSession.Clock.Now;

    private void LoadDraft()
    {
        var result = examSession.LoadDraft(baseUrl, signedInName);
        if (result.Error != null)
        {
            SetStatus("本地答案草稿损坏，已忽略：" + result.Error);
            return;
        }
        if (result.Conflict) SetStatus("草稿与服务器答案冲突，已显示服务器答案，请核对后再交卷。");
        WriteDraft();
    }

    private void WriteDraft()
    {
        if (examSession.Draft == null) return;
        var error = examSession.SaveDraft();
        if (error != null) SetStatus("本地答案保存失败：" + error);
        RefreshAnswerProgress();
    }

    private IEnumerator SyncPendingAnswers(Action<bool> completed)
    {
        if (examSession.Pending.Count == 0) { completed?.Invoke(true); yield break; }
        var canWrite = false;
        yield return CheckAttemptStatus(result => canWrite = result);
        if (!canWrite) { completed?.Invoke(false); yield break; }
        foreach (var pending in examSession.Pending.Values.ToArray())
        {
            var synced = false;
            yield return UploadPendingAnswer(pending, result => synced = result);
            if (!synced) { completed?.Invoke(false); yield break; }
            if (examSession.Pending.TryGetValue(pending.questionId, out var current) && current.revision == pending.revision)
            {
                examSession.Pending.Remove(pending.questionId);
                WriteDraft();
            }
        }
        completed?.Invoke(true);
    }

    private IEnumerator UploadPendingAnswer(PendingExamAnswer pending, Action<bool> completed)
    {
        if (DeadlineReached || examSession.Exam == null || examSession.Attempt == null)
        {
            completed?.Invoke(false);
            yield break;
        }
        using var request = new UnityWebRequest(baseUrl.TrimEnd('/') + $"/api/exam-attempts/{examSession.Attempt.id}/answers", "POST");
        request.uploadHandler = new UploadHandlerRaw(Encoding.UTF8.GetBytes(JsonUtility.ToJson(new AnswerRequest { questionId = pending.questionId, selectedOption = pending.selectedOption, revision = pending.revision, answerText = pending.answerText })));
        request.downloadHandler = new DownloadHandlerBuffer();
        request.SetRequestHeader("Content-Type", "application/json");
        var saved = false;
        long responseCode = 0;
        yield return SendRequest(request, token, _ => saved = true, code => responseCode = code, showError: false);
        if (responseCode == 409)
        {
            var error = JsonUtility.FromJson<ApiErrorDto>(request.downloadHandler.text);
            if (error?.code == "attempt_session_changed") LeaveTakenOverAttempt();
            else yield return RefreshConflictingAnswer(pending);
        }
        completed?.Invoke(saved);
    }

    private IEnumerator RefreshConflictingAnswer(PendingExamAnswer pending)
    {
        var requestedAttempt = examSession.Attempt;
        yield return Send($"/api/exam-attempts/{requestedAttempt.id}/questions", null, "GET", token, response =>
        {
            if (examSession.Attempt != requestedAttempt || examSession.Exam == null) return;
            var questions = JsonUtility.FromJson<AttemptQuestionEnvelope>($"{{\"items\":{response}}}").items;
            var latest = questions?.FirstOrDefault(item => item.id == pending.questionId);
            var index = Array.FindIndex(examSession.Questions, item => item.id == pending.questionId);
            if (latest == null || index < 0) return;
            examSession.NextRevision = Math.Max(examSession.NextRevision, latest.revision);
            if (!examSession.Pending.TryGetValue(pending.questionId, out var current) || current.revision != pending.revision) return;
            examSession.Questions[index] = latest;
            examSession.Pending.Remove(pending.questionId);
            WriteDraft();
            SetStatus("服务器已有更新的答案，请核对后再交卷。");
            QueueUi(ShowExam);
        });
    }

    private IEnumerator RefreshExpiredAttempt()
    {
        yield return CheckAttemptStatus();
        refreshingExpiredAttempt = false;
    }

    private IEnumerator CheckAttemptStatus(Action<bool> canWrite = null)
    {
        var requestedAttempt = examSession.Attempt;
        if (requestedAttempt == null || examSession.Exam == null) yield break;
        yield return Send($"/api/exam-attempts/{requestedAttempt.id}", null, "GET", token, response =>
        {
            if (examSession.Attempt != requestedAttempt || examSession.Exam == null) return;
            var latest = JsonUtility.FromJson<AttemptDto>(response);
            examSession.Clock.Calibrate(ParseDate(latest.serverNow));
            examSession.Deadline = ParseDate(latest.endAt) ?? examSession.Deadline;
            if (latest.status == "Voided")
            {
                StopAutoSave();
                examSession.Reset();
                ShowStudentHome();
                SetStatus("考试已作废，请查看考试列表中的补考说明。");
            }
            else if (latest.status == "Submitted")
            {
                var hadPendingAnswers = examSession.Pending.Count != 0;
                FinishSubmission(hadPendingAnswers ? "考试已结束，本地未同步修改未计入答卷。" : "服务器已确认交卷。");
            }
            else if (DeadlineReached) SetStatus("考试已到截止时间，服务器正在完成交卷。");
            else if (!latest.canWrite) LeaveTakenOverAttempt();
            else canWrite?.Invoke(latest.status == "InProgress");
        });
    }

    private void LeaveTakenOverAttempt()
    {
        if (examSession.Exam == null) return;
        examSession.Exam = null;
        examSession.Draft = null;
        SetStatus("当前会话已失去答卷写入权限。本地未同步草稿已保留。");
        QueueUi(ShowExamList);
    }

    private static DateTimeOffset? ParseDate(string value) => DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date) ? date : null;

    [Serializable] private sealed class ApiErrorDto { public string code; }
    [Serializable] private sealed class ClassCreateRequest { public string name; }
    [Serializable] private sealed class ClassMemberRequest { public string[] usernames; }
    [Serializable] private sealed class ExamCreateRequest { public string title; public long[] questionIds; public long[] studentIds; public long[] classIds; public int startDelayMinutes; public int durationMinutes; public long templateId; public string templatePreview; }
    [Serializable] private sealed class ExamInstructionsDto { public string title, instructions, startAt, endAt, serverNow; public int questionCount, totalPoints; public bool canStart; }
    [Serializable] private sealed class AnswerRequest { public long questionId; public int selectedOption; public long revision; public string answerText; }
    [Serializable] private sealed class TeacherAttemptDto { public long id; public long examId; public string studentUsername; public string status; public int totalScore; public string submittedAt; public int answeredCount; public int questionCount; public bool gradingPending; public string invalidReason; public bool accessRevoked; }
    [Serializable] private sealed class AttemptValidityRequest { public bool isInvalid; public string reason, publicCategory, publicNote; }
    [Serializable] private sealed class GradeAnswerRequest { public int points; public string feedback; }
    [Serializable] private sealed class ReviewAnswerDto
    {
        public long questionId;
        public int questionNumber, selectedOption, correctOption, points, maxPoints;
        public string stem, optionA, optionB, optionC, optionD, questionType, answerText, feedback, judgeStatus, scoringMode;
        public bool gradingPending, canGrade;
        public int automaticPoints;
        public CaseResultDto[] testResults;
        public string[] acceptedAnswers;
        public bool manuallyGraded;
    }
    [Serializable] private sealed class GradeDto { public long attemptId; public string examTitle; public int totalScore; public string submittedAt, correctedAt, invalidCategory, invalidPublicNote; public bool isInvalid; }
    [Serializable] private sealed class ImportResult { public int imported; }
    [Serializable] private sealed class AttemptQuestionEnvelope { public AttemptQuestionDto[] items; }
    [Serializable] private sealed class ExamEnvelope { public ExamDto[] items; }
    [Serializable] private sealed class TeacherAttemptEnvelope { public TeacherAttemptDto[] items; }
    [Serializable] private sealed class ReviewAnswerEnvelope { public ReviewAnswerDto[] items; }
    [Serializable] private sealed class GradeEnvelope { public GradeDto[] items; }
}


