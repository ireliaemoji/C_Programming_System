using System;
using System.Collections.Generic;
using System.Linq;
using PrimeTween;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

public sealed partial class ExamClientDemo
{
    private enum QuestionFilter { All, Unanswered, Review }
    private const string FeedbackSoundKey = "Ui.FeedbackSound";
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
            RefreshSoundSetting();
        });
        RefreshSoundSetting();
    }

    private void RefreshSoundSetting()
    {
        var label = FeedbackSoundEnabled ? "提示音：开启" : "提示音：关闭";
        foreach (var view in uiRoot.Views)
            view.toggleFeedbackSound.GetComponentInChildren<Text>().text = label;
    }

    private void GoToQuestion(int index)
    {
        if (activeExam == null || examDraft == null || submitting || uiRoot.View.submitDialog.activeInHierarchy ||
            attemptQuestions.Length == 0) return;
        index = Mathf.Clamp(index, 0, attemptQuestions.Length - 1);
        if (index != activeQuestion)
        {
            uiRoot.View.examAnswerText.DeactivateInputField();
            activeQuestion = index;
            SaveExamNavigation();
        }
        QueueUi(ShowExam);
    }

    private void ToggleReview(UiLayoutView view)
    {
        if (activeExam == null || examDraft == null || DeadlineReached || submitting ||
            view.submitDialog.activeInHierarchy || attemptQuestions.Length == 0) return;
        var id = attemptQuestions[activeQuestion].id;
        if (!reviewQuestions.Remove(id)) reviewQuestions.Add(id);
        SaveExamNavigation();
        RefreshReviewButton();
        RefreshQuestionNumbers();
        var label = view.markReview.GetComponentInChildren<Text>().rectTransform;
        Tween.StopAll(onTarget: label);
        label.localScale = Vector3.one;
        Tween.PunchScale(label, new Vector3(.06f, .06f, 0), duration: .16f, frequency: 8, useUnscaledTime: true);
    }

    private void RefreshReviewButton()
    {
        var hasQuestion = attemptQuestions.Length > 0;
        var marked = hasQuestion && reviewQuestions.Contains(attemptQuestions[activeQuestion].id);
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
        activeQuestion = 0;
        var json = PlayerPrefs.GetString(examDraft.NavigationKey, "");
        if (string.IsNullOrEmpty(json) || attemptQuestions.Length == 0) return;
        ExamNavigationState saved;
        try { saved = JsonUtility.FromJson<ExamNavigationState>(json); }
        catch (ArgumentException) { return; }
        if (saved == null) return;
        var validIds = new HashSet<long>(attemptQuestions.Select(question => question.id));
        if (saved.reviewQuestionIds != null)
            reviewQuestions.UnionWith(saved.reviewQuestionIds.Where(validIds.Contains));
        var index = Array.FindIndex(attemptQuestions, question => question.id == saved.lastQuestionId);
        if (index < 0) return;
        activeQuestion = index;
        if (!draftWriteFailed)
            SetStatus($"已恢复作答 · 第 {activeQuestion + 1} / {attemptQuestions.Length} 题");
    }

    private void SaveExamNavigation()
    {
        var state = new ExamNavigationState
        {
            lastQuestionId = attemptQuestions[activeQuestion].id,
            reviewQuestionIds = reviewQuestions.ToArray()
        };
        PlayerPrefs.SetString(examDraft.NavigationKey, JsonUtility.ToJson(state));
        PlayerPrefs.Save();
    }

    private void HandleExamInput()
    {
        var view = uiRoot.View;
        if (examDraft == null || !view.pages[(int)UiPage.Exam].activeInHierarchy) return;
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
