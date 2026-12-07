using System.Collections.Generic;
using PrimeTween;
using UnityEngine;
using UnityEngine.UI;

public enum UiPage { Login, StudentHome, Exams, Exam, Grades, TeacherHome, Classes, Questions, Publish, Settings, Practice, SchoolRoster }

// Every reference below is authored in UiRoot.prefab. Fixed page controls are
// never rebuilt at runtime; only list templates are cloned for server data.
public sealed class UiLayoutView : MonoBehaviour
{
    public GameObject[] pages;
    public UiPracticePage practice;
    public SchoolRosterView schoolRoster;
    public Button openSchoolRoster;
    public GameObject navigation;
    public Button[] navigationButtons;
    public Image[] navigationIcons;
    public Sprite[] studentIcons, teacherIcons;
    public Text title, userName, status;
    public Image avatar;
    public GameObject loginCard, accountCard;
    public InputField username, password, accountUsername, accountEmail, accountPassword, accountCode;
    public InputField examAnswerText, questionEditStem, questionEditPoints, questionEditAnswers, testInput, testOutput, gradePoints, gradeFeedback;
    public GameObject questionEditor, programCaseEditor, gradeEditor;
    public Button openQuestionEditor, chooseBlank, chooseProgram, previousCase, nextCase, addCase, removeCase, saveQuestion, closeQuestionEditor;
    public Button saveGrade, closeGradeEditor;
    public Text questionEditorTitle, caseCounter, gradeHint;
    public Button accountBack, forgotPassword, accountSendCode, accountConfirm;
    public Text accountTitle, accountSendLabel, accountConfirmLabel;
    public Button login, register, logout, refreshExams, heroAction;
    public Button refreshPublished;
    public Button[] shortcuts;
    public Text heroTitle, heroDescription;
    public UiList examList, gradeList, classList, questionList, teacherExamList;
    public Text examTitle, timer, questionProgress, questionStem;
    public Button[] options;
    public Text[] optionLabels;
    public Button previousQuestion, nextQuestion, submitExam, leaveExam;
    public UiList questionNumbers;
    public GameObject questionDrawer;
    public Button openQuestionNumbers, closeQuestionNumbers, markReview, filterQuestions, toggleFeedbackSound;
    public GameObject publishDialog;
    public Text publishSummary;
    public Button confirmPublish, cancelPublish;
    public GameObject submitDialog;
    public Text submitSummary;
    public Button confirmSubmit, cancelSubmit;
    public Text classCount, questionCount, teacherExamCount;
    public Button[] teacherShortcuts;
    public Button refreshTeacher, createClass, addMembers, importQuestions, publishExam;
    public InputField className, members, importPath;
    public InputField examName, questionIds, studentIds, classIds, delayMinutes, durationMinutes;
    public Text selectedClass, environment;

    private Tween drawerTween;
    private Vector2 drawerRestPosition;
    private Vector2 answerRestPosition, answerRestSize;
    private bool drawerPositionKnown, keyboardAdjusted;
    public const string MotionKey = "Ui.InterfaceMotion";
    public static bool MotionEnabled => PlayerPrefs.GetInt(MotionKey, 1) != 0;

    public void OpenQuestionDrawer()
    {
        var drawer = (RectTransform)questionDrawer.transform;
        if (!drawerPositionKnown)
        {
            drawerRestPosition = drawer.anchoredPosition;
            drawerPositionKnown = true;
        }
        if (questionDrawer.activeSelf) return;
        questionDrawer.SetActive(true);
        if (!MotionEnabled)
        {
            drawer.anchoredPosition = drawerRestPosition;
            return;
        }
        drawerTween = Tween.UIAnchoredPosition(drawer, drawerRestPosition + new Vector2(36, 0),
            drawerRestPosition, .16f, Ease.OutCubic, useUnscaledTime: true);
    }

    public void CloseQuestionDrawer()
    {
        if (drawerTween.isAlive) drawerTween.Stop();
        if (drawerPositionKnown) ((RectTransform)questionDrawer.transform).anchoredPosition = drawerRestPosition;
        questionDrawer.SetActive(false);
    }

    public void MoveExamFocus(GameObject selected, bool backwards)
    {
        var candidates = new List<Selectable>(12) { openQuestionNumbers, markReview };
        candidates.AddRange(options);
        candidates.Add(examAnswerText);
        candidates.AddRange(new[] { previousQuestion, nextQuestion, submitExam, leaveExam });
        candidates.RemoveAll(control => !control.isActiveAndEnabled || !control.IsInteractable());
        if (candidates.Count == 0) return;
        var index = candidates.FindIndex(control => control.gameObject == selected);
        var next = index < 0 ? (backwards ? candidates.Count - 1 : 0)
            : (index + (backwards ? -1 : 1) + candidates.Count) % candidates.Count;
        if (selected == examAnswerText.gameObject) examAnswerText.DeactivateInputField();
        candidates[next].Select();
    }

    private void LateUpdate()
    {
        if (!Application.isMobilePlatform || name != "Mobile") return;
        if (!examAnswerText.isFocused || !TouchScreenKeyboard.visible ||
            examAnswerText.lineType != InputField.LineType.MultiLineNewline)
        {
            RestoreAnswerLayout();
            return;
        }

        var answer = (RectTransform)examAnswerText.transform;
        if (!keyboardAdjusted)
        {
            answerRestPosition = answer.anchoredPosition;
            answerRestSize = answer.sizeDelta;
            keyboardAdjusted = true;
        }
        var parent = (RectTransform)answer.parent;
        var keyboardHeight = TouchScreenKeyboard.area.height;
        // Some mobile platforms do not report the keyboard rectangle.
        if (keyboardHeight <= 0) keyboardHeight = Screen.height * .45f;
        if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(parent,
            new Vector2(Screen.width / 2f, keyboardHeight), null, out var keyboardTop)) return;
        var restingTop = parent.rect.yMax + answerRestPosition.y;
        var raise = Mathf.Max(0, keyboardTop.y + 104f - restingTop);
        var height = Mathf.Clamp(restingTop + raise - keyboardTop.y - 12f, 92f, answerRestSize.y);
        var position = answerRestPosition + new Vector2(0, raise);
        if (answer.anchoredPosition == position && Mathf.Approximately(answer.sizeDelta.y, height)) return;
        answer.anchoredPosition = position;
        answer.sizeDelta = new Vector2(answerRestSize.x, height);
        examAnswerText.ForceLabelUpdate();
    }

    private void OnDisable()
    {
        if (questionDrawer != null && name == "Mobile") CloseQuestionDrawer();
        RestoreAnswerLayout();
    }

    private void RestoreAnswerLayout()
    {
        if (!keyboardAdjusted) return;
        keyboardAdjusted = false;
        var answer = (RectTransform)examAnswerText.transform;
        answer.anchoredPosition = answerRestPosition;
        answer.sizeDelta = answerRestSize;
        examAnswerText.ForceLabelUpdate();
    }

    public void Show(UiPage page, bool teacher, string usernameValue, Sprite avatarSprite)
    {
        for (var i = 0; i < pages.Length; i++) pages[i].SetActive(i == (int)page);
        navigation.SetActive(page != UiPage.Login && page != UiPage.Exam);
        var labels = teacher
            ? new[] { "总览", "班级与成员", "题库管理", "组卷发布", "已发布考试", "设置" }
            : new[] { "首页", "教师授权", "练习", "考试", "成绩", "设置" };
        var titles = new[] { "C 语言考试系统", "学生首页", "我的考试", "正在考试", "我的成绩", "教师工作台", "班级与成员", "题库管理", "组卷与发布", "设置", "自主练习", "学校名单与激活码" };
        title.text = titles[(int)page];
        userName.text = string.IsNullOrEmpty(usernameValue) ? "欢迎使用" : usernameValue + (teacher ? " · 教师" : " · 学生");
        avatar.sprite = avatarSprite;
        avatar.gameObject.SetActive(page != UiPage.Login);
        for (var i = 0; i < navigationButtons.Length; i++)
        {
            navigationButtons[i].GetComponentInChildren<Text>().text = labels[i];
            navigationIcons[i].sprite = teacher ? teacherIcons[i] : studentIcons[i];
            navigationButtons[i].interactable = true;
            var selected = teacher
                ? (int)(page == UiPage.SchoolRoster ? UiPage.Classes : page) == new[] { 5, 6, 7, 8, 2, 9 }[i]
                : (int)page == new[] { 1, -1, (int)UiPage.Practice, 2, 4, 9 }[i];
            navigationButtons[i].GetComponent<Image>().color = selected ? new Color(.83f, .91f, 1f) : Color.white;
        }
        submitDialog.SetActive(false);
        publishDialog.SetActive(false);
        gradeEditor.SetActive(false);
        CloseQuestionDrawer();
        if (name == "Desktop")
        {
            openQuestionNumbers.gameObject.SetActive(page == UiPage.Exam);
            closeQuestionNumbers.gameObject.SetActive(true);
            ((RectTransform)openQuestionNumbers.transform).SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, 400f);
        }
    }
}
