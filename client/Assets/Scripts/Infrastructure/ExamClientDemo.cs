using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq; 
using System.Text;
using UnityEngine;
using UnityEngine.Networking;
using UnityEngine.UI;

public sealed partial class ExamClientDemo : MonoBehaviour
{
    [SerializeField] private string baseUrl = "http://localhost:5000";
    private UiRoot uiRoot;
    private string token;
    private string role;
    private string signedInName;
    private readonly List<ExamDto> exams = new();
    private readonly List<ClassDto> classes = new();
    private QuestionDto[] teacherQuestions = Array.Empty<QuestionDto>();
    private TeacherExamDto[] teacherExams = Array.Empty<TeacherExamDto>();
    private AttemptQuestionDto[] attemptQuestions = Array.Empty<AttemptQuestionDto>();
    private AttemptDto attempt;
    private ExamDto activeExam;
    private DateTimeOffset? activeEnd;
    private int activeQuestion;
    private long selectedClassId;
    private bool submitting;
    private bool startingExam;
    private bool accountBusy, resetPassword, emailCodeRequested, sessionEnding;
    private bool reviewMutationPending;
    private Coroutine autoSave;
    private ExamDraftFile examDraft;
    private long nextAnswerRevision;
    private readonly ExamClock examClock = new();
    private bool refreshingExpiredAttempt;
    private float nextExpiredRefresh;
    private bool DeadlineReached => activeEnd.HasValue && CurrentServerTime >= activeEnd.Value;
    private readonly Dictionary<long, PendingExamAnswer> pendingAnswers = new();

    private void Awake() { BuildCanvas(); ShowLogin(); }

    private void Update()
    {
        if (activeExam == null || submitting) return;
        if (DeadlineReached)
        {
            StopAutoSave();
            foreach (var v in uiRoot.Views)
            {
                v.timer.text = "考试时间已结束";
                v.submitExam.interactable = false;
                v.examAnswerText.interactable = false;
                v.submitDialog.SetActive(false);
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
        if (autoSave == null && examDraft != null) autoSave = StartCoroutine(AutoSaveLoop());
        if (!activeEnd.HasValue) return;
        var remaining = activeEnd.Value - CurrentServerTime;
        foreach (var v in uiRoot.Views) v.timer.text = $"剩余 {remaining.Hours:00}:{remaining.Minutes:00}:{remaining.Seconds:00}";
    }

    private void BuildCanvas()
    {
        uiRoot = UiRoot.Create();
        foreach (var view in uiRoot.Views) Bind(view);
        uiRoot.LayoutChanged += CopyFormValues;
    }

    private void Bind(UiLayoutView v)
    {
        BindTypedControls(v);
        v.login.onClick.AddListener(() => StartCoroutine(Login()));
        v.register.onClick.AddListener(() => ShowAccountForm(reset: false));
        v.forgotPassword.onClick.AddListener(() => ShowAccountForm(reset: true));
        v.accountBack.onClick.AddListener(() => ShowAccountForm(reset: false, visible: false));
        v.accountSendCode.onClick.AddListener(() => StartCoroutine(RequestEmailCode(v)));
        v.accountConfirm.onClick.AddListener(() => StartCoroutine(ConfirmEmailCode(v)));
        v.logout.onClick.AddListener(() => StartCoroutine(Logout()));
        v.heroAction.onClick.AddListener(() => QueueUi(ShowExamList));
        v.refreshExams.onClick.AddListener(() => { if (role == "Teacher") StartCoroutine(LoadTeacherData()); else StartCoroutine(LoadExams()); });
        for (var i = 0; i < v.navigationButtons.Length; i++)
        {
            var index = i;
            v.navigationButtons[i].onClick.AddListener(() => Navigate(index));
        }
        v.shortcuts[0].onClick.AddListener(() => QueueUi(ShowExamList));
        v.shortcuts[1].interactable = v.shortcuts[2].interactable = false;
        v.shortcuts[3].onClick.AddListener(() => StartCoroutine(LoadGrades()));
        var teacherPages = new[] { UiPage.Classes, UiPage.Questions, UiPage.Publish, UiPage.Exams };
        for (var i = 0; i < v.teacherShortcuts.Length; i++)
        {
            var page = teacherPages[i];
            v.teacherShortcuts[i].onClick.AddListener(() => QueueUi(() => ShowPage(page)));
        }
        v.refreshTeacher.onClick.AddListener(() => StartCoroutine(LoadTeacherData()));
        v.createClass.onClick.AddListener(() => StartCoroutine(CreateClass(v.className.text)));
        v.addMembers.onClick.AddListener(() => StartCoroutine(AddMembers(v.members.text)));
        v.importQuestions.onClick.AddListener(() => StartCoroutine(ImportQuestions(v.importPath.text)));
        v.publishExam.onClick.AddListener(() => StartCoroutine(CreateExam(v.examName.text, v.questionIds.text, v.studentIds.text, v.classIds.text, v.delayMinutes.text, v.durationMinutes.text)));
        for (var i = 0; i < v.options.Length; i++)
        {
            var option = i + 1;
            v.options[i].onClick.AddListener(() => SelectOption(option));
        }
        v.previousQuestion.onClick.AddListener(() => ChangeQuestion(-1));
        v.nextQuestion.onClick.AddListener(() => ChangeQuestion(1));
        v.submitExam.onClick.AddListener(() =>
        {
            if (submitting || DeadlineReached) return;
            v.submitSummary.text = $"已答 {attemptQuestions.Count(IsAnswered)} / {attemptQuestions.Length} 题。交卷后本次作答将结束。";
            v.submitDialog.SetActive(true);
        });
        v.cancelSubmit.onClick.AddListener(() => v.submitDialog.SetActive(false));
        v.confirmSubmit.onClick.AddListener(() => { v.submitDialog.SetActive(false); StartCoroutine(SubmitExam()); });
        v.leaveExam.onClick.AddListener(() => { if (!submitting) QueueUi(() => { activeExam = null; ShowStudentHome(); }); });
        v.openQuestionNumbers.onClick.AddListener(() => v.questionDrawer.SetActive(true));
        v.closeQuestionNumbers.onClick.AddListener(() => v.questionDrawer.SetActive(false));
        v.environment.text = "请使用教师分配的账号参加考试。";
    }

    private static void CopyFormValues(UiLayoutView from, UiLayoutView to)
    {
        var source = new[] { from.username, from.password, from.accountUsername, from.accountEmail, from.accountPassword, from.accountCode, from.className, from.members, from.importPath, from.examName, from.questionIds, from.studentIds, from.classIds, from.delayMinutes, from.durationMinutes, from.questionEditStem, from.questionEditPoints, from.questionEditAnswers, from.testInput, from.testOutput, from.gradePoints, from.gradeFeedback };
        to.examAnswerText.SetTextWithoutNotify(from.examAnswerText.text);
        var target = new[] { to.username, to.password, to.accountUsername, to.accountEmail, to.accountPassword, to.accountCode, to.className, to.members, to.importPath, to.examName, to.questionIds, to.studentIds, to.classIds, to.delayMinutes, to.durationMinutes, to.questionEditStem, to.questionEditPoints, to.questionEditAnswers, to.testInput, to.testOutput, to.gradePoints, to.gradeFeedback };
        for (var i = 0; i < source.Length; i++) target[i].SetTextWithoutNotify(source[i].text);
    }

    private void ShowPage(UiPage page)
    {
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
        activeExam = null; attempt = null; activeEnd = null; startingExam = false; examDraft = null; examClock.Reset(); refreshingExpiredAttempt = false;
        token = role = signedInName = null;
        ShowPage(UiPage.Login);
        ShowAccountForm(reset: false, visible: false);
    }

    private void ShowTeacherHome()
    {
        StopAutoSave(); ShowPage(UiPage.TeacherHome); StartCoroutine(LoadTeacherData());
    }

    private void ShowStudentHome()
    {
        StopAutoSave(); ShowPage(UiPage.StudentHome); StartCoroutine(LoadExams());
    }

    private void ShowExamList() { ShowPage(UiPage.Exams); }

    private string WindowText(ExamDto exam) => string.IsNullOrEmpty(exam.startAt) && string.IsNullOrEmpty(exam.endAt) ? "开放时间不限" : $"{exam.startAt ?? "立即"} 至 {exam.endAt ?? "不限"}";

    private string ExamActionLabel(ExamDto exam)
    {
        if (string.Equals(exam.attemptStatus, "Submitted", StringComparison.OrdinalIgnoreCase)) return "已完成";
        if (ParseDate(exam.endAt).HasValue && ParseDate(exam.endAt).Value <= CurrentServerTime) return "已结束";
        if (ParseDate(exam.startAt).HasValue && ParseDate(exam.startAt).Value > CurrentServerTime) return "未开始";
        return "开始考试";
    }

    private bool CanStartExam(ExamDto exam) => ExamActionLabel(exam) == "开始考试";

    private void ShowExam()
    {
        if (activeExam == null) return;
        ShowPage(UiPage.Exam);
        foreach (var v in uiRoot.Views)
        {
            v.examTitle.text = activeExam.title;
            v.timer.text = activeEnd.HasValue ? "计算剩余时间…" : "不限时";
            v.previousQuestion.interactable = !submitting && activeQuestion > 0;
            v.nextQuestion.interactable = !submitting && activeQuestion + 1 < attemptQuestions.Length;
            v.submitExam.interactable = !submitting && !DeadlineReached;
            v.questionProgress.text = $"第 {(attemptQuestions.Length == 0 ? 0 : activeQuestion + 1)} / {attemptQuestions.Length} 题";
            if (attemptQuestions.Length == 0)
            {
                v.questionStem.text = "暂无题目或考试已结束。";
                v.examAnswerText.transform.parent.gameObject.SetActive(false);
                foreach (var b in v.options) b.gameObject.SetActive(false);
                continue;
            }
            var q = attemptQuestions[activeQuestion];
            var textQuestion = IsTextQuestion(q);
            v.questionStem.text = textQuestion ? $"{QuestionTypeName(q.questionType)}　{q.stem}" : q.stem;
            v.examAnswerText.transform.parent.gameObject.SetActive(textQuestion);
            v.examAnswerText.characterLimit = q.questionType == FillBlank ? 500 : 16384;
            v.examAnswerText.lineType = q.questionType == FillBlank ? InputField.LineType.SingleLine : InputField.LineType.MultiLineNewline;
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
    }

    private void ChangeQuestion(int offset)
    {
        if (submitting) return;
        activeQuestion = Mathf.Clamp(activeQuestion + offset, 0, Mathf.Max(0, attemptQuestions.Length - 1));
        QueueUi(ShowExam);
    }

    private void SelectOption(int option)
    {
        if (submitting || DeadlineReached || examDraft == null || activeQuestion >= attemptQuestions.Length) return;
        var question = attemptQuestions[activeQuestion];
        if (IsTextQuestion(question)) return;
        RecordAnswer(question, option, null);
        QueueUi(ShowExam);
    }

    private IEnumerator AutoSaveLoop()
    {
        var retryDelay = 1f;
        while (activeExam != null && !submitting && !DeadlineReached)
        {
            yield return new WaitForSecondsRealtime(retryDelay);
            if (activeExam == null || submitting || DeadlineReached) break;
            var hadPendingAnswers = pendingAnswers.Count != 0;
            var synced = false;
            yield return SyncPendingAnswers(result => synced = result);
            if (synced && hadPendingAnswers && pendingAnswers.Count == 0) SetStatus("答案同步完成。");
            retryDelay = synced || pendingAnswers.Count == 0 ? 1f : retryDelay >= 60f ? 60f : retryDelay >= 10f ? 30f : retryDelay >= 5f ? 10f : retryDelay >= 2f ? 5f : 2f;
        }
        autoSave = null;
    }

    private IEnumerator SubmitExam()
    {
        if (submitting || DeadlineReached || activeExam == null || examDraft == null) yield break;
        submitting = true;
        foreach (var view in uiRoot.Views) view.examAnswerText.interactable = false;
        StopAutoSave();
        var synced = false;
        yield return SyncPendingAnswers(result => synced = result);
        if (synced && activeExam != null && !DeadlineReached)
        {
            yield return Send($"/api/exam-attempts/{attempt.id}/submit", null, "POST", token, _ =>
            {
                ClearDraft();
                SetStatus("交卷成功，成绩将在教师开放后显示。");
                activeExam = null;
                QueueUi(ShowStudentHome);
            }, code => { if (code == 409) LeaveTakenOverAttempt(); });
        }
        else if (activeExam != null && !DeadlineReached && pendingAnswers.Count != 0)
        {
            SetStatus("还有答案未同步。请检查网络后重新交卷。");
        }
        submitting = false;
        if (activeExam != null && !DeadlineReached)
            foreach (var view in uiRoot.Views) view.examAnswerText.interactable = true;
    }

    private void ClearDraft()
    {
        pendingAnswers.Clear();
        WriteDraft();
        examDraft = null;
    }

    private void StopAutoSave() { if (autoSave != null) StopCoroutine(autoSave); autoSave = null; }

    private IEnumerator Login()
    {
        if (accountBusy) yield break;
        accountBusy = true;
        var credentials = new AccountRequest { username = uiRoot.View.username.text, password = uiRoot.View.password.text };
        yield return Send("/api/auth/login", JsonUtility.ToJson(credentials), "POST", null, response =>
        {
            var auth = JsonUtility.FromJson<AuthDto>(response);
            token = auth.token;
            role = auth.role;
            signedInName = auth.username;
            foreach (var view in uiRoot.Views) view.password.SetTextWithoutNotify("");
            SetStatus($"已登录：{auth.username}（{role}）");
            QueueUi(() => { if (role == "Teacher") ShowTeacherHome(); else ShowStudentHome(); });
        }, code =>
        {
            if (code == 401) SetStatus("用户名或密码错误。");
            if (code == 409)
            {
                accountBusy = false;
                ShowAccountForm(reset: false, verification: true);
                SetStatus("请填写注册邮箱，再获取或输入验证码。");
            }
        });
        accountBusy = false;
    }

    private void ShowAccountForm(bool reset, bool visible = true, bool verification = false)
    {
        if (accountBusy) return;
        resetPassword = reset;
        emailCodeRequested = verification;
        foreach (var view in uiRoot.Views)
        {
            view.loginCard.SetActive(!visible);
            view.accountCard.SetActive(visible);
            view.accountUsername.SetTextWithoutNotify("");
            view.accountEmail.SetTextWithoutNotify("");
            view.accountPassword.SetTextWithoutNotify("");
            view.accountCode.SetTextWithoutNotify("");
        }
        UpdateAccountForm();
        SetStatus(!visible ? "请输入账号和密码。" : reset ? "填写已验证的邮箱。" : "填写账号、密码和邮箱。");
    }

    private void UpdateAccountForm()
    {
        foreach (var view in uiRoot.Views)
        {
            view.accountTitle.text = resetPassword ? "找回密码" : emailCodeRequested ? "验证注册邮箱" : "注册学生账号";
            view.accountUsername.transform.parent.gameObject.SetActive(!resetPassword && !emailCodeRequested);
            view.accountPassword.transform.parent.gameObject.SetActive(!emailCodeRequested || resetPassword);
            view.accountSendLabel.text = resetPassword || emailCodeRequested ? "获取验证码" : "注册并发送";
            view.accountConfirmLabel.text = resetPassword ? "重置密码" : "验证邮箱";
            view.accountConfirm.interactable = resetPassword || emailCodeRequested;
        }
    }

    private IEnumerator RequestEmailCode(UiLayoutView view)
    {
        if (accountBusy) yield break;
        accountBusy = true;
        var email = view.accountEmail.text.Trim();
        if (!resetPassword && !emailCodeRequested)
        {
            var request = new AccountRequest { username = view.accountUsername.text, password = view.accountPassword.text, email = email };
            yield return Send("/api/auth/register", JsonUtility.ToJson(request), "POST", null, _ =>
            {
                emailCodeRequested = true;
                UpdateAccountForm();
                foreach (var layout in uiRoot.Views) layout.accountPassword.SetTextWithoutNotify("");
                SetStatus("请从本地开发收件箱读取验证码。");
            });
        }
        else
        {
            var request = new AccountRequest { email = email, purpose = resetPassword ? "reset" : "verify" };
            yield return Send("/api/auth/email-code", JsonUtility.ToJson(request), "POST", null,
                _ => SetStatus("若邮箱符合条件，请查看本地开发收件箱。"));
        }
        accountBusy = false;
    }

    private IEnumerator ConfirmEmailCode(UiLayoutView view)
    {
        if (accountBusy) yield break;
        accountBusy = true;
        var request = new AccountRequest { email = view.accountEmail.text, code = view.accountCode.text, newPassword = view.accountPassword.text };
        var path = resetPassword ? "/api/auth/reset-password" : "/api/auth/verify-email";
        yield return Send(path, JsonUtility.ToJson(request), "POST", null, _ =>
        {
            accountBusy = false;
            ShowAccountForm(reset: false, visible: false);
            SetStatus("操作成功，请登录。");
        });
        accountBusy = false;
    }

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
        accountBusy = submitting = reviewMutationPending = questionSaving = sessionEnding = false;
        ShowLogin();
        SetStatus(status);
    }

    private IEnumerator LoadTeacherData()
    {
        yield return Send("/api/teacher/classes", null, "GET", token, response => { classes.Clear(); classes.AddRange(JsonUtility.FromJson<ClassEnvelope>($"{{\"items\":{response}}}").items ?? Array.Empty<ClassDto>()); });
        yield return Send("/api/teacher/questions", null, "GET", token, response => teacherQuestions = JsonUtility.FromJson<QuestionEnvelope>($"{{\"items\":{response}}}").items ?? Array.Empty<QuestionDto>());
        yield return Send("/api/teacher/exams", null, "GET", token, response => teacherExams = JsonUtility.FromJson<TeacherExamEnvelope>($"{{\"items\":{response}}}").items ?? Array.Empty<TeacherExamDto>());
        QueueUi(ShowTeacherHomeWithoutReload);
    }
    private void ShowTeacherHomeWithoutReload()
    {
        foreach (var v in uiRoot.Views)
        {
            v.classCount.text = classes.Count.ToString();
            v.questionCount.text = teacherQuestions.Length.ToString();
            v.teacherExamCount.text = teacherExams.Length.ToString();
            v.classList.Clear(); v.questionList.Clear(); v.teacherExamList.Clear();
            var selected = classes.FirstOrDefault(c => c.id == selectedClassId);
            v.selectedClass.text = selected == null ? "请选择下方班级" : "当前班级：" + selected.name;
            foreach (var item in classes)
            {
                var id = item.id;
                v.classList.Add(item.name, $"班级 ID：{id}　成员：{item.memberCount}", id == selectedClassId ? "已选择" : "选择班级", () =>
                {
                    selectedClassId = id;
                    foreach (var view in uiRoot.Views) view.classIds.text = id.ToString();
                    QueueUi(ShowTeacherHomeWithoutReload);
                });
            }
            foreach (var q in teacherQuestions)
            {
                var editable = q.canEdit && (q.questionType == FillBlank || q.questionType == ProgramQuestion);
                v.questionList.Add($"#{q.id}　{q.stem}", $"{QuestionTypeName(q.questionType)} · {q.points} 分",
                    editable ? "编辑" : null, editable ? () => OpenQuestionEditor(q) : (Action)null);
            }
            foreach (var exam in teacherExams)
            {
                var selectedExam = exam;
                v.teacherExamList.Add(exam.title, $"#{exam.id}　{exam.questionCount} 题　分配 {exam.assignmentCount} 人", "查看答卷", () => StartCoroutine(LoadTeacherAttempts(selectedExam)));
            }
            if (string.IsNullOrWhiteSpace(v.questionIds.text)) v.questionIds.text = string.Join(",", teacherQuestions.Take(3).Select(q => q.id));
        }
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
            teacherExams = current;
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
        foreach (var v in uiRoot.Views)
        {
            v.teacherExamList.Clear();
            v.teacherExamList.Add(exam.title, "学生答卷", "返回", () => QueueUi(ShowTeacherHomeWithoutReload));
            if (exam.gradesPublished)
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
                    ? $"{(attemptItem.gradingPending ? "待评分" : $"{attemptItem.totalScore} 分")}　已答 {attemptItem.answeredCount}/{attemptItem.questionCount} 题　提交于 {attemptItem.submittedAt}"
                    : $"未交卷　已答 {attemptItem.answeredCount}/{attemptItem.questionCount} 题";
                v.teacherExamList.Add(attemptItem.studentUsername, detail, submitted ? "查看答卷" : null,
                    submitted ? () => StartCoroutine(LoadTeacherAnswers(exam, attemptItem)) : (Action)null);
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
        foreach (var v in uiRoot.Views)
        {
            v.gradeEditor.SetActive(false);
            v.teacherExamList.Clear();
            var pending = answers.Any(a => a.judgeStatus == "Pending" || (a.judgeStatus == "SystemError" && !a.manuallyGraded));
            var total = pending ? "待评分" : $"总分 {answers.Sum(a => (long)a.points)}/{answers.Sum(a => (long)a.maxPoints)}";
            v.teacherExamList.Add(attemptItem.studentUsername, $"{exam.title}　{total}",
                "返回", () => StartCoroutine(LoadTeacherAttempts(exam)));
            v.teacherExamList.Add("评测和批改结果", "", "刷新", () => StartCoroutine(LoadTeacherAnswers(exam, attemptItem)));
            foreach (var answer in answers)
            {
                Action edit = exam.gradesPublished || answer.judgeStatus == "Pending" ? null : () => QueueUi(() => ShowScoreChoices(exam, attemptItem, answers, answer));
                AddReviewAnswer(v.teacherExamList, answer, edit);
            }
        }
    }

    private void ShowScoreChoices(TeacherExamDto exam, TeacherAttemptDto attemptItem, ReviewAnswerDto[] answers, ReviewAnswerDto answer)
    {
        if (answer.questionType == FillBlank || answer.questionType == ProgramQuestion)
        {
            foreach (var view in uiRoot.Views)
            {
                view.gradeEditor.SetActive(true);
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
                detailText.Append("\n评测结果 ").Append(JudgeLabel(answer.judgeStatus));
                if (answer.judgeStatus is not (null or "" or "Pending" or "SystemError"))
                    detailText.Append(" · 自动得分 ").Append(answer.automaticPoints);
                foreach (var item in answer.testResults ?? Array.Empty<CaseResultDto>())
                    detailText.Append("\n用例 ").Append(item.number).Append(" · ").Append(JudgeLabel(item.status)).Append(" · ").Append(item.points).Append(" 分");
            }
            else if (answer.acceptedAnswers is { Length: > 0 })
                detailText.Append("\n可接受答案 ").Append(string.Join(" / ", answer.acceptedAnswers));
            if (answer.manuallyGraded) detailText.Append("\n教师评分 ").Append(answer.points).Append(" 分");
            if (!string.IsNullOrWhiteSpace(answer.feedback)) detailText.Append("\n评语 ").Append(answer.feedback);
            var scoreText = answer.judgeStatus == "Pending" || (answer.judgeStatus == "SystemError" && !answer.manuallyGraded)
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
        if (uploaded) yield return LoadTeacherData();
    }

    private IEnumerator CreateClass(string name) { yield return Send("/api/teacher/classes", JsonUtility.ToJson(new ClassCreateRequest { name = name }), "POST", token, _ => { SetStatus("班级创建成功。"); StartCoroutine(LoadTeacherData()); }); }
    private IEnumerator AddMembers(string usernames) { if (selectedClassId <= 0) { SetStatus("请先点击选择班级。"); yield break; } yield return Send($"/api/teacher/classes/{selectedClassId}/members", JsonUtility.ToJson(new ClassMemberRequest { usernames = usernames.Split(',').Select(x => x.Trim()).Where(x => x.Length > 0).ToArray() }), "POST", token, _ => { SetStatus("班级成员已更新。"); StartCoroutine(LoadTeacherData()); }); }
    private IEnumerator CreateExam(string title, string questionText, string studentText, string classText, string delayText, string durationText)
    {
        var questionIds = ParseIds(questionText);
        var classIds = ParseIdsOrNull(classText);
        if (classIds == null && selectedClassId > 0) classIds = new[] { selectedClassId };
        if (string.IsNullOrWhiteSpace(title)) { SetStatus("请输入考试名称。"); yield break; }
        if (questionIds.Length == 0) { SetStatus("请至少填写一道题目 ID。"); yield break; }
        if (classIds == null && ParseIdsOrNull(studentText) == null) { SetStatus("请先选择班级，或填写学生 ID。"); yield break; }
        var delay = ParseInt(delayText);
        var request = new ExamCreateRequest
        {
            title = title.Trim(), questionIds = questionIds, studentIds = ParseIdsOrNull(studentText), classIds = classIds,
            startDelayMinutes = delay, durationMinutes = ParseInt(durationText)
        };
        SetStatus(delay == 0 ? "正在发布考试，立即开放…" : $"正在发布考试，{delay} 分钟后开放…");
        yield return Send("/api/teacher/exams", JsonUtility.ToJson(request), "POST", token, _ => { SetStatus("考试创建成功。"); StartCoroutine(LoadTeacherData()); });
    }

    private IEnumerator LoadExams() { yield return Send("/api/exams", null, "GET", token, response => { exams.Clear(); exams.AddRange(JsonUtility.FromJson<ExamEnvelope>($"{{\"items\":{response}}}").items ?? Array.Empty<ExamDto>()); examClock.Calibrate(ParseDate(exams.FirstOrDefault()?.serverNow)); SetStatus($"已获取 {exams.Count} 场考试。"); QueueUi(ShowStudentHomeWithoutReload); }); }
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
                v.examList.Add(exam.title, $"#{exam.id}　{exam.questionCount} 题　{WindowText(exam)}", actionLabel, CanStartExam(exam) ? () => BeginExam(selected) : null);
            }
        }
    }
    private void BeginExam(ExamDto exam)
    {
        if (startingExam || activeExam != null) return;
        startingExam = true;
        SetStatus($"正在打开“{exam.title}”…");
        StartCoroutine(StartExam(exam));
    }

    private IEnumerator StartExam(ExamDto exam)
    {
        activeExam = exam;
        activeEnd = null;
        examDraft = null;
        nextExpiredRefresh = 0;
        refreshingExpiredAttempt = false;
        attempt = null;
        yield return Send($"/api/exams/{exam.id}/start", null, "POST", token, response =>
        {
            startingExam = false;
            attempt = JsonUtility.FromJson<AttemptDto>(response);
            examClock.Calibrate(ParseDate(attempt.serverNow));
            if (string.Equals(attempt.status, "Submitted", StringComparison.OrdinalIgnoreCase))
            {
                examDraft = new ExamDraftFile(baseUrl, signedInName, activeExam.id, attempt.id);
                ClearDraft();
                SetStatus("本场考试已交卷。教师开放后可在成绩页查看。");
                activeExam = null;
                QueueUi(() => ShowPage(UiPage.Exams));
            }
            else if (attempt.canWrite) StartCoroutine(LoadAttemptQuestions());
            else LeaveTakenOverAttempt();
        });
        // Send reports API failures through the status label. Clear the
        // transient state so the user can retry another exam.
        if (attempt == null)
        {
            activeExam = null;
            startingExam = false;
        }
    }
    private IEnumerator LoadAttemptQuestions()
    {
        var requestedAttempt = attempt;
        var opened = false;
        yield return Send($"/api/exam-attempts/{requestedAttempt.id}/questions", null, "GET", token, response =>
        {
            if (attempt != requestedAttempt || activeExam == null) return;
            attemptQuestions = JsonUtility.FromJson<AttemptQuestionEnvelope>($"{{\"items\":{response}}}").items ?? Array.Empty<AttemptQuestionDto>();
            activeQuestion = 0;
            activeEnd = ParseDate(requestedAttempt.endAt) ?? ParseDate(activeExam.endAt);
            LoadDraft();
            opened = true;
            QueueUi(ShowExam);
        });
        if (!opened && attempt == requestedAttempt) activeExam = null;
    }
    private IEnumerator LoadGrades() { yield return Send("/api/grades", null, "GET", token, response => { var grades = JsonUtility.FromJson<GradeEnvelope>($"{{\"items\":{response}}}").items ?? Array.Empty<GradeDto>(); QueueUi(() => ShowGrades(grades)); }); }
    private void ShowGrades(GradeDto[] grades)
    {
        ShowPage(UiPage.Grades);
        foreach (var v in uiRoot.Views)
        {
            v.gradeList.Clear();
            foreach (var grade in grades)
                v.gradeList.Add(grade.examTitle, $"{grade.totalScore} 分", "查看答卷", () => StartCoroutine(LoadStudentReview(grade)));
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
                    v.gradeList.Add(grade.examTitle, $"总分 {grade.totalScore}/{answers.Sum(a => (long)a.maxPoints)}　失分题 {answers.Count(a => a.points < a.maxPoints)} 道",
                        "返回", () => StartCoroutine(LoadGrades()));
                    foreach (var answer in answers) AddReviewAnswer(v.gradeList, answer);
                }
            });
        });
    }

    private IEnumerator Send(string path, string json, string method, string bearer, Action<string> success, Action<long> failure = null)
    {
        using var request = new UnityWebRequest(baseUrl.TrimEnd('/') + path, method);
        if (json != null)
        {
            request.uploadHandler = new UploadHandlerRaw(Encoding.UTF8.GetBytes(json));
            request.SetRequestHeader("Content-Type", "application/json");
        }
        request.downloadHandler = new DownloadHandlerBuffer();
        yield return SendRequest(request, bearer, success, failure);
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
        if (role == "Teacher")
        {
            var pages = new[] { UiPage.TeacherHome, UiPage.Classes, UiPage.Questions, UiPage.Publish, UiPage.Exams, UiPage.Settings };
            QueueUi(() => ShowPage(pages[index]));
        }
        else if (index == 4) StartCoroutine(LoadGrades());
        else
        {
            var pages = new[] { UiPage.StudentHome, UiPage.StudentHome, UiPage.StudentHome, UiPage.Exams, UiPage.Grades, UiPage.Settings };
            QueueUi(() => ShowPage(pages[index]));
        }
    }

    private static int ParseInt(string value) => int.TryParse(value, out var result) ? Mathf.Max(0, result) : 0;
    private static long[] ParseIds(string value) => value.Split(',').Select(x => long.TryParse(x.Trim(), out var id) ? id : 0).Where(x => x > 0).Distinct().ToArray();
    private static long[] ParseIdsOrNull(string value) { var ids = ParseIds(value); return ids.Length == 0 ? null : ids; }
    private DateTimeOffset CurrentServerTime => examClock.Now;

    private void LoadDraft()
    {
        examDraft = new ExamDraftFile(baseUrl, signedInName, activeExam.id, attempt.id);
        nextAnswerRevision = attemptQuestions.Length == 0 ? 0 : attemptQuestions.Max(question => question.revision);
        pendingAnswers.Clear();
        var hadConflict = false;
        try
        {
            foreach (var pending in examDraft.Read())
            {
                var question = attemptQuestions.FirstOrDefault(item => item.id == pending.questionId);
                if (question == null || (IsTextQuestion(question) ? pending.selectedOption != 0 : pending.selectedOption is < 1 or > 4)) continue;
                nextAnswerRevision = Math.Max(nextAnswerRevision, Math.Max(pending.revision, question.revision));
                if (pending.revision > question.revision)
                {
                    question.selectedOption = pending.selectedOption;
                    question.answerText = pending.answerText;
                    question.revision = pending.revision;
                    pendingAnswers[pending.questionId] = pending;
                }
                else if (pending.selectedOption != question.selectedOption ||
                    (IsTextQuestion(question) && !string.Equals(pending.answerText ?? "", question.answerText ?? "", StringComparison.Ordinal) &&
                     !(string.IsNullOrWhiteSpace(pending.answerText) && string.IsNullOrWhiteSpace(question.answerText)))) hadConflict = true;
            }
            if (hadConflict) SetStatus("草稿与服务器答案冲突，已显示服务器答案，请核对后再交卷。");
            WriteDraft();
        }
        catch (Exception exception) { SetStatus("本地答案草稿损坏，已忽略：" + exception.Message); }
    }

    private void WriteDraft()
    {
        if (examDraft == null) return;
        var pending = pendingAnswers.Values.ToArray();
        try { examDraft.Write(pending); } catch (Exception exception) { SetStatus("本地答案保存失败：" + exception.Message); }
    }

    private IEnumerator SyncPendingAnswers(Action<bool> completed)
    {
        if (pendingAnswers.Count == 0) { completed?.Invoke(true); yield break; }
        var canWrite = false;
        yield return CheckAttemptStatus(result => canWrite = result);
        if (!canWrite) { completed?.Invoke(false); yield break; }
        foreach (var pending in pendingAnswers.Values.ToArray())
        {
            var synced = false;
            yield return UploadPendingAnswer(pending, result => synced = result);
            if (!synced) { completed?.Invoke(false); yield break; }
            if (pendingAnswers.TryGetValue(pending.questionId, out var current) && current.revision == pending.revision)
            {
                pendingAnswers.Remove(pending.questionId);
                WriteDraft();
            }
        }
        completed?.Invoke(true);
    }

    private IEnumerator UploadPendingAnswer(PendingExamAnswer pending, Action<bool> completed)
    {
        if (DeadlineReached || activeExam == null || attempt == null)
        {
            completed?.Invoke(false);
            yield break;
        }
        using var request = new UnityWebRequest(baseUrl.TrimEnd('/') + $"/api/exam-attempts/{attempt.id}/answers", "POST");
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
        var requestedAttempt = attempt;
        yield return Send($"/api/exam-attempts/{requestedAttempt.id}/questions", null, "GET", token, response =>
        {
            if (attempt != requestedAttempt || activeExam == null) return;
            var questions = JsonUtility.FromJson<AttemptQuestionEnvelope>($"{{\"items\":{response}}}").items;
            var latest = questions?.FirstOrDefault(item => item.id == pending.questionId);
            var index = Array.FindIndex(attemptQuestions, item => item.id == pending.questionId);
            if (latest == null || index < 0) return;
            nextAnswerRevision = Math.Max(nextAnswerRevision, latest.revision);
            if (!pendingAnswers.TryGetValue(pending.questionId, out var current) || current.revision != pending.revision) return;
            attemptQuestions[index] = latest;
            pendingAnswers.Remove(pending.questionId);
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
        var requestedAttempt = attempt;
        if (requestedAttempt == null || activeExam == null) yield break;
        yield return Send($"/api/exam-attempts/{requestedAttempt.id}", null, "GET", token, response =>
        {
            if (attempt != requestedAttempt || activeExam == null) return;
            var latest = JsonUtility.FromJson<AttemptDto>(response);
            examClock.Calibrate(ParseDate(latest.serverNow));
            activeEnd = ParseDate(latest.endAt) ?? activeEnd;
            if (latest.status == "Submitted")
            {
                var hadPendingAnswers = pendingAnswers.Count != 0;
                ClearDraft();
                activeExam = null;
                SetStatus(hadPendingAnswers ? "考试已结束，本地未同步修改未计入答卷。" : "考试已结束，服务器已交卷。");
                QueueUi(ShowStudentHome);
            }
            else if (DeadlineReached) SetStatus("考试已到截止时间，服务器正在完成交卷。");
            else if (!latest.canWrite) LeaveTakenOverAttempt();
            else canWrite?.Invoke(latest.status == "InProgress");
        });
    }

    private void LeaveTakenOverAttempt()
    {
        if (activeExam == null) return;
        activeExam = null;
        examDraft = null;
        SetStatus("当前会话已失去答卷写入权限。本地未同步草稿已保留。");
        QueueUi(ShowExamList);
    }

    private static DateTimeOffset? ParseDate(string value) => DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date) ? date : null;

    [Serializable] private sealed class ApiErrorDto { public string code; }
    [Serializable] private sealed class AccountRequest { public string username, password, email, purpose, code, newPassword; }
    [Serializable] private sealed class AuthDto { public string token; public string username; public string role; }
    [Serializable] private sealed class ClassCreateRequest { public string name; }
    [Serializable] private sealed class ClassMemberRequest { public string[] usernames; }
    [Serializable] private sealed class ExamCreateRequest { public string title; public long[] questionIds; public long[] studentIds; public long[] classIds; public int startDelayMinutes; public int durationMinutes; }
    [Serializable] private sealed class AnswerRequest { public long questionId; public int selectedOption; public long revision; public string answerText; }
    [Serializable] private sealed class AttemptDto { public long id; public long examId; public string status; public int totalScore; public string endAt; public string serverNow; public bool canWrite; }
    [Serializable] private sealed class QuestionDto { public long id; public string stem, questionType, visibility; public int points; public bool isPublished, canEdit; public DefinitionDto definition; }
    [Serializable] private sealed class AttemptQuestionDto { public long id; public string stem; public string optionA; public string optionB; public string optionC; public string optionD, questionType; public int selectedOption; public long revision; public string answerText; }
    [Serializable] private sealed class ExamDto { public long id; public string title; public int questionCount; public string startAt; public string endAt; public string attemptStatus; public string serverNow; public long attemptId; }
    [Serializable] private sealed class ClassDto { public long id; public string name; public int memberCount; }
    [Serializable] private sealed class TeacherExamDto { public long id; public string title; public int questionCount; public int assignmentCount; public string endAt; public bool gradesPublished; public bool hasEnded; }
    [Serializable] private sealed class TeacherAttemptDto { public long id; public long examId; public string studentUsername; public string status; public int totalScore; public string submittedAt; public int answeredCount; public int questionCount; public bool gradingPending; }
    [Serializable] private sealed class GradeAnswerRequest { public int points; public string feedback; }
    [Serializable] private sealed class ReviewAnswerDto
    {
        public long questionId;
        public int questionNumber, selectedOption, correctOption, points, maxPoints;
        public string stem, optionA, optionB, optionC, optionD, questionType, answerText, feedback, judgeStatus;
        public int automaticPoints;
        public CaseResultDto[] testResults;
        public string[] acceptedAnswers;
        public bool manuallyGraded;
    }
    [Serializable] private sealed class GradeDto { public long attemptId; public string examTitle; public int totalScore; public string submittedAt; }
    [Serializable] private sealed class ImportResult { public int imported; }
    [Serializable] private sealed class QuestionEnvelope { public QuestionDto[] items; }
    [Serializable] private sealed class AttemptQuestionEnvelope { public AttemptQuestionDto[] items; }
    [Serializable] private sealed class ExamEnvelope { public ExamDto[] items; }
    [Serializable] private sealed class ClassEnvelope { public ClassDto[] items; }
    [Serializable] private sealed class TeacherExamEnvelope { public TeacherExamDto[] items; }
    [Serializable] private sealed class TeacherAttemptEnvelope { public TeacherAttemptDto[] items; }
    [Serializable] private sealed class ReviewAnswerEnvelope { public ReviewAnswerDto[] items; }
    [Serializable] private sealed class GradeEnvelope { public GradeDto[] items; }
}


