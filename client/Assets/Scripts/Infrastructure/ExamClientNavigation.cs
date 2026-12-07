using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using PrimeTween;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

public sealed partial class ExamClientDemo
{
    private enum QuestionFilter { All, Unanswered, Review }
    private const string FeedbackSoundKey = "Ui.FeedbackSound";
    private const string MusicKey = "Ui.BackgroundMusic";
    private const string BodyFontKey = "Ui.BodyFontSize";
    private const string CodeFontKey = "Ui.CodeFontSize";
    private static readonly string[] FontSizeNames = { "标准", "大", "小" };
    private static readonly float[] FontScales = { 1f, 1.15f, .9f };
    private readonly Dictionary<Text, int> originalFontSizes = new();
    private AudioSource backgroundMusic;
    private readonly HashSet<long> reviewQuestions = new();
    private QuestionFilter questionFilter;

    private bool FeedbackSoundEnabled => PlayerPrefs.GetInt(FeedbackSoundKey, 1) != 0;

    private void BindExamNavigation(UiLayoutView view)
    {
        view.openQuestionNumbers.onClick.AddListener(view.OpenQuestionDrawer);
        view.closeQuestionNumbers.onClick.AddListener(view.CloseQuestionDrawer);
        view.markReview.onClick.AddListener(() => ToggleReview(view));
        view.filterQuestions.onClick.AddListener(() =>
        {
            questionFilter = (QuestionFilter)(((int)questionFilter + 1) % 3);
            RefreshQuestionNumbers();
        });
        view.toggleFeedbackSound.onClick.AddListener(() =>
        {
            PlayerPrefs.SetInt(FeedbackSoundKey, FeedbackSoundEnabled ? 0 : 1);
            PlayerPrefs.Save();
            if (!FeedbackSoundEnabled && blockedActionAudio != null) blockedActionAudio.Stop();
            RefreshClientSettings();
        });
        var settings = view.toggleFeedbackSound.transform.parent;
        settings.Find("ToggleMusic").GetComponent<Button>().onClick.AddListener(() =>
            SetClientSetting(MusicKey, PlayerPrefs.GetInt(MusicKey) == 0 ? 1 : 0));
        settings.Find("BodyFontSize").GetComponent<Button>().onClick.AddListener(() =>
            SetClientSetting(BodyFontKey, (ReadFontSize(BodyFontKey) + 1) % FontScales.Length));
        settings.Find("CodeFontSize").GetComponent<Button>().onClick.AddListener(() =>
            SetClientSetting(CodeFontKey, (ReadFontSize(CodeFontKey) + 1) % FontScales.Length));
        settings.Find("ToggleMotion").GetComponent<Button>().onClick.AddListener(() =>
            SetClientSetting(UiLayoutView.MotionKey, UiLayoutView.MotionEnabled ? 0 : 1));
        RefreshClientSettings();
    }

    private void SetClientSetting(string key, int value)
    {
        PlayerPrefs.SetInt(key, value);
        PlayerPrefs.Save();
        RefreshClientSettings();
        RefreshBackgroundMusic();
    }

    private static int ReadFontSize(string key) => Mathf.Clamp(PlayerPrefs.GetInt(key), 0, FontScales.Length - 1);

    private void RefreshClientSettings()
    {
        var bodySize = ReadFontSize(BodyFontKey);
        var codeSize = ReadFontSize(CodeFontKey);
        foreach (var view in uiRoot.Views)
        {
            var settings = view.toggleFeedbackSound.transform.parent;
            view.toggleFeedbackSound.GetComponentInChildren<Text>(true).text = "提示音：" + (FeedbackSoundEnabled ? "开启" : "关闭");
            settings.Find("ToggleMusic").GetComponentInChildren<Text>(true).text = "背景音乐：" + (PlayerPrefs.GetInt(MusicKey) != 0 ? "开启" : "关闭");
            settings.Find("BodyFontSize").GetComponentInChildren<Text>(true).text = "正文字号：" + FontSizeNames[bodySize];
            settings.Find("CodeFontSize").GetComponentInChildren<Text>(true).text = "代码字号：" + FontSizeNames[codeSize];
            settings.Find("ToggleMotion").GetComponentInChildren<Text>(true).text = "界面动效：" + (UiLayoutView.MotionEnabled ? "开启" : "关闭");
            ApplyFontSize(view.questionStem, bodySize);
            ApplyFontSize(view.practice.stem, bodySize);
            ApplyFontSize(view.practice.details, bodySize);
            foreach (var label in view.optionLabels) ApplyFontSize(label, bodySize);
            foreach (var label in view.practice.optionLabels) ApplyFontSize(label, bodySize);
            ApplyFontSize(view.testInput.textComponent, codeSize);
            ApplyFontSize(view.testOutput.textComponent, codeSize);
        }
    }

    private void ApplyFontSize(Text label, int size)
    {
        if (!originalFontSizes.TryGetValue(label, out var original))
        {
            original = label.fontSize;
            originalFontSizes.Add(label, original);
        }
        label.fontSize = Mathf.RoundToInt(original * FontScales[size]);
    }

    private void RefreshBackgroundMusic()
    {
        if (PlayerPrefs.GetInt(MusicKey) == 0 || currentPage == UiPage.Exam)
        {
            if (backgroundMusic != null) backgroundMusic.Stop();
            return;
        }
        if (backgroundMusic == null)
        {
            backgroundMusic = gameObject.AddComponent<AudioSource>();
            backgroundMusic.playOnAwake = false;
            backgroundMusic.loop = true;
            backgroundMusic.clip = Resources.Load<AudioClip>("SettingsMusic");
        }
        if (!backgroundMusic.isPlaying && backgroundMusic.clip != null) backgroundMusic.Play();
    }

    private void GoToQuestion(int index)
    {
        if (examSession.Exam == null || examSession.Draft == null || submitting || uiRoot.View.submitDialog.activeInHierarchy ||
            examSession.Questions.Length == 0) return;
        index = Mathf.Clamp(index, 0, examSession.Questions.Length - 1);
        if (index != examSession.QuestionIndex)
        {
            uiRoot.View.examAnswerText.DeactivateInputField();
            examSession.QuestionIndex = index;
            SaveExamNavigation();
        }
        QueueUi(ShowExam);
    }

    private void ToggleReview(UiLayoutView view)
    {
        if (examSession.Exam == null || examSession.Draft == null || DeadlineReached || submitting ||
            view.submitDialog.activeInHierarchy || examSession.Questions.Length == 0) return;
        var id = examSession.Questions[examSession.QuestionIndex].id;
        if (!reviewQuestions.Remove(id)) reviewQuestions.Add(id);
        SaveExamNavigation();
        RefreshReviewButton();
        RefreshQuestionNumbers();
        var label = view.markReview.GetComponentInChildren<Text>().rectTransform;
        Tween.StopAll(onTarget: label);
        label.localScale = Vector3.one;
        if (UiLayoutView.MotionEnabled)
            Tween.PunchScale(label, new Vector3(.06f, .06f, 0), duration: .16f, frequency: 8, useUnscaledTime: true);
    }

    private void RefreshReviewButton()
    {
        var hasQuestion = examSession.Questions.Length > 0;
        var marked = hasQuestion && reviewQuestions.Contains(examSession.Questions[examSession.QuestionIndex].id);
        foreach (var view in uiRoot.Views)
        {
            view.markReview.interactable = hasQuestion && !DeadlineReached && !submitting;
            view.markReview.GetComponentInChildren<Text>().text = marked ? "取消复查标记" : "标记待复查";
        }
    }

    private void RestoreExamNavigation()
    {
        questionFilter = QuestionFilter.All;
        reviewQuestions.Clear();
        examSession.QuestionIndex = 0;
        if (examSession.Questions.Length == 0) return;
        ExamNavigationState saved;
        try
        {
            var json = examSession.Draft.ReadNavigation();
            if (string.IsNullOrEmpty(json)) return;
            saved = JsonUtility.FromJson<ExamNavigationState>(json);
        }
        catch (Exception error) when (error is IOException || error is UnauthorizedAccessException || error is ArgumentException) { return; }
        if (saved == null) return;
        var validIds = new HashSet<long>(examSession.Questions.Select(question => question.id));
        if (saved.reviewQuestionIds != null)
            reviewQuestions.UnionWith(saved.reviewQuestionIds.Where(validIds.Contains));
        var index = Array.FindIndex(examSession.Questions, question => question.id == saved.lastQuestionId);
        if (index < 0) return;
        examSession.QuestionIndex = index;
        if (!examSession.DraftWriteFailed)
            SetStatus($"已恢复作答 · 第 {examSession.QuestionIndex + 1} / {examSession.Questions.Length} 题");
    }

    private void SaveExamNavigation()
    {
        var state = new ExamNavigationState
        {
            lastQuestionId = examSession.Questions[examSession.QuestionIndex].id,
            reviewQuestionIds = reviewQuestions.ToArray()
        };
        try { examSession.Draft.WriteNavigation(JsonUtility.ToJson(state)); }
        catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
        {
            SetStatus("本机无法保存题号与复查标记。");
        }
    }

    private void HandleExamInput()
    {
        var view = uiRoot.View;
        if (examSession.Draft == null || !view.pages[(int)UiPage.Exam].activeInHierarchy) return;
        if (Application.isMobilePlatform || view.submitDialog.activeInHierarchy ||
            (uiRoot.LayoutMode == UiLayoutMode.Mobile && view.questionDrawer.activeInHierarchy)) return;

        var selected = EventSystem.current?.currentSelectedGameObject;
        if (Input.GetKeyDown(KeyCode.Tab))
        {
            var previous = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
            view.MoveExamFocus(selected, previous);
            return;
        }
        if (selected != null && selected.GetComponent<InputField>() != null) return;
        if (Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl) ||
            Input.GetKey(KeyCode.LeftAlt) || Input.GetKey(KeyCode.RightAlt) ||
            Input.GetKey(KeyCode.LeftCommand) || Input.GetKey(KeyCode.RightCommand)) return;
        for (var index = 0; index < view.options.Length; index++)
        {
            if (!Input.GetKeyDown(KeyCode.Alpha1 + index) && !Input.GetKeyDown(KeyCode.Keypad1 + index)) continue;
            SelectOption(index + 1);
            break;
        }
    }

    [Serializable]
    private sealed class ExamNavigationState
    {
        public long lastQuestionId;
        public long[] reviewQuestionIds;
    }
}
