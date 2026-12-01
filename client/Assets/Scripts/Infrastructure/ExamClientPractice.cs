using System;
using System.Collections;
using System.Linq;
using PrimeTween;
using UnityEngine;

public sealed partial class ExamClientDemo
{
    private const int PracticeGroupSize = 5;
    private enum PracticePhase { Loading, Unavailable, Selecting, Checking, RetryRequest, Incorrect, Correct, Finished, ReviewBook }

    private PracticeQuestion[] practicePool = Array.Empty<PracticeQuestion>();
    private PracticeQuestion[] reviewBook = Array.Empty<PracticeQuestion>();
    private string practiceExplanation;
    private bool showingReviewBook;
    private PracticeItem[] practiceGroup = Array.Empty<PracticeItem>();
    private int practiceOffset, practiceIndex, practiceSelection, practiceGeneration;
    private PracticePhase practicePhase = PracticePhase.Unavailable;
    private string practiceNotice;
    private AudioClip practiceSuccessClip;

    private void BindPractice(UiPracticePage view)
    {
        for (var i = 0; i < view.options.Length; i++)
        {
            var option = i + 1;
            view.options[i].onClick.AddListener(() =>
            {
                if (practicePhase != PracticePhase.Selecting && practicePhase != PracticePhase.RetryRequest) return;
                practiceSelection = option;
                practicePhase = PracticePhase.Selecting;
                practiceNotice = "";
                RenderPractice();
            });
        }
        view.confirm.onClick.AddListener(() =>
        {
            if (practicePhase == PracticePhase.Unavailable)
                StartCoroutine(showingReviewBook ? LoadReviewBook() : LoadPractice());
            else
                StartCoroutine(CheckPracticeAnswer());
        });
        view.review.onClick.AddListener(() =>
        {
            if (showingReviewBook)
                StartCoroutine(LoadPractice());
            else
                StartCoroutine(LoadReviewBook());
        });
        view.retry.onClick.AddListener(RetryPractice);
        view.next.onClick.AddListener(AdvancePractice);
        view.home.onClick.AddListener(() => QueueUi(ShowStudentHome));
    }

    private void OpenPractice()
    {
        if (role != "Student" || examSession.Exam != null || startingExam) return;
        if (uiRoot.View.practice.gameObject.activeInHierarchy) return;
        ShowPage(UiPage.Practice);
        StartCoroutine(LoadPractice());
    }

    private IEnumerator LoadPractice()
    {
        if (practicePhase == PracticePhase.Loading) yield break;
        showingReviewBook = false;
        var generation = ++practiceGeneration;
        practicePhase = PracticePhase.Loading;
        practiceNotice = "正在加载公开练习题…";
        RenderPractice();

        yield return Send("/api/questions", null, "GET", token, response =>
        {
            if (generation != practiceGeneration) return;
            var data = JsonUtility.FromJson<PracticeEnvelope>($"{{\"items\":{response}}}");
            practicePool = data?.items ?? Array.Empty<PracticeQuestion>();
            if (practicePool.Length == 0)
            {
                ShowPracticeUnavailable("暂无公开练习题。");
                return;
            }

            for (var index = practicePool.Length - 1; index > 0; index--)
            {
                var next = UnityEngine.Random.Range(0, index + 1);
                (practicePool[index], practicePool[next]) = (practicePool[next], practicePool[index]);
            }
            practiceOffset = 0;
            StartNextPracticeGroup();
        }, code =>
        {
            if (generation == practiceGeneration && code != 401)
                ShowPracticeUnavailable("加载失败，请检查网络后重试。");
        }, showError: false);
    }

    private IEnumerator LoadReviewBook()
    {
        if (practicePhase == PracticePhase.Loading || practicePhase == PracticePhase.Checking) yield break;
        showingReviewBook = true;
        var generation = ++practiceGeneration;
        practicePhase = PracticePhase.Loading;
        practiceNotice = "正在加载错题本…";
        RenderPractice();
        yield return Send("/api/practice-review", null, "GET", token, response =>
        {
            if (generation != practiceGeneration) return;
            reviewBook = JsonUtility.FromJson<PracticeEnvelope>($"{{\"items\":{response}}}")?.items
                ?? Array.Empty<PracticeQuestion>();
            practicePhase = PracticePhase.ReviewBook;
            practiceNotice = "";
            RenderPractice();
        }, code =>
        {
            if (generation == practiceGeneration && code != 401)
                ShowPracticeUnavailable("错题本加载失败，请重试。");
        }, showError: false);
    }

    private void ShowPracticeUnavailable(string message)
    {
        practicePhase = PracticePhase.Unavailable;
        practiceNotice = message;
        RenderPractice();
    }

    private void StartNextPracticeGroup()
    {
        if (practiceOffset >= practicePool.Length) practiceOffset = 0;
        var questions = practicePool.Skip(practiceOffset).Take(PracticeGroupSize).ToArray();
        practiceOffset += questions.Length;
        StartPracticeGroup(questions);
    }

    private void StartPracticeGroup(PracticeQuestion[] questions)
    {
        practiceGroup = questions.Select(question => new PracticeItem { question = question }).ToArray();
        practiceIndex = 0;
        SelectPracticeAnswer();
    }

    private void SelectPracticeAnswer()
    {
        practiceSelection = 0;
        practiceExplanation = "";
        practicePhase = PracticePhase.Selecting;
        practiceNotice = "";
        RenderPractice();
    }

    private IEnumerator CheckPracticeAnswer()
    {
        if ((practicePhase != PracticePhase.Selecting && practicePhase != PracticePhase.RetryRequest) ||
            practiceSelection == 0) yield break;
        var generation = practiceGeneration;
        var item = practiceGroup[practiceIndex];
        practicePhase = PracticePhase.Checking;
        practiceNotice = "正在判题…";
        RenderPractice();
        var request = new AnswerRequest { selectedOption = practiceSelection };
        yield return Send($"/api/questions/{item.question.id}/answer", JsonUtility.ToJson(request), "POST", token, response =>
        {
            if (generation != practiceGeneration) return;
            var answer = JsonUtility.FromJson<PracticeAnswer>(response);
            if (answer == null || answer.questionId != item.question.id)
            {
                ShowPracticeRetry();
                return;
            }

            if (answer.correctOption >= 1 && answer.correctOption <= 4)
            {
                var question = item.question;
                var options = new[] { question.optionA, question.optionB, question.optionC, question.optionD };
                practiceExplanation = $"正确答案  {(char)('A' + answer.correctOption - 1)}. {options[answer.correctOption - 1]}";
                if (!string.IsNullOrWhiteSpace(answer.explanation)) practiceExplanation += "\n\n" + answer.explanation;
            }
            item.firstCorrect ??= answer.isCorrect;
            item.correct = answer.isCorrect;
            practicePhase = item.correct ? PracticePhase.Correct : PracticePhase.Incorrect;
            practiceNotice = item.correct
                ? (item.firstCorrect == true ? "答对了" : "订正成功")
                : "这题可以再想想。";
            RenderPractice();
            if (item.correct) PlayPracticeFeedback();
        }, code =>
        {
            if (generation != practiceGeneration || code == 401) return;
            if (code == 404) ShowPracticeUnavailable("这道题已下架，请重新加载练习题。");
            else ShowPracticeRetry();
        }, showError: false);
    }

    private void ShowPracticeRetry()
    {
        practicePhase = PracticePhase.RetryRequest;
        practiceNotice = "暂未收到判题结果，已保留所选答案。";
        RenderPractice();
    }

    private void RetryPractice()
    {
        if (practicePhase == PracticePhase.ReviewBook)
            StartReviewGroup(true);
        else if (practicePhase == PracticePhase.Incorrect)
            SelectPracticeAnswer();
        else if (practicePhase == PracticePhase.Finished)
        {
            var missed = practiceGroup.Where(item => !item.correct).Select(item => item.question).ToArray();
            if (missed.Length > 0) StartPracticeGroup(missed);
        }
    }

    private void AdvancePractice()
    {
        if (practicePhase == PracticePhase.ReviewBook)
        {
            StartReviewGroup(false);
            return;
        }
        if (practicePhase == PracticePhase.Finished)
        {
            if (showingReviewBook) StartCoroutine(LoadReviewBook());
            else StartNextPracticeGroup();
            return;
        }
        if (practicePhase != PracticePhase.Correct && practicePhase != PracticePhase.Incorrect) return;
        if (practiceIndex + 1 < practiceGroup.Length)
        {
            practiceIndex++;
            SelectPracticeAnswer();
            return;
        }

        practicePhase = PracticePhase.Finished;
        practiceSelection = 0;
        practiceNotice = "";
        RenderPractice();
    }

    private void StartReviewGroup(bool corrected)
    {
        var questions = reviewBook.Where(question => question.corrected == corrected).Take(PracticeGroupSize).ToArray();
        if (questions.Length > 0) StartPracticeGroup(questions);
    }

    private void RenderPractice()
    {
        var view = uiRoot.View.practice;
        var finished = practicePhase == PracticePhase.Finished;
        var book = practicePhase == PracticePhase.ReviewBook;
        var showingQuestion = practicePhase != PracticePhase.Loading && practicePhase != PracticePhase.Unavailable && !finished && !book;
        var canSelect = practicePhase == PracticePhase.Selecting || practicePhase == PracticePhase.RetryRequest;
        var answered = practicePhase == PracticePhase.Correct || practicePhase == PracticePhase.Incorrect;
        view.progress.text = showingQuestion ? $"第 {practiceIndex + 1} / {practiceGroup.Length} 题" : "";
        view.feedback.text = practiceNotice;
        view.feedback.color = practicePhase == PracticePhase.Correct ? new Color(.10f, .47f, .28f) : UiTheme.TextPrimary;
        view.feedback.gameObject.SetActive(showingQuestion && !string.IsNullOrEmpty(practiceNotice));
        view.stem.text = showingQuestion ? practiceGroup[practiceIndex].question.stem
            : finished ? DescribePracticeResult() : book
                ? $"待复练 {reviewBook.Count(q => !q.corrected)} 题 · 已订正 {reviewBook.Count(q => q.corrected)} 题"
                : practiceNotice;
        view.review.interactable = practicePhase != PracticePhase.Loading && practicePhase != PracticePhase.Checking;
        view.reviewLabel.text = showingReviewBook ? "普通练习" : "错题本";
        var details = book ? string.Join("\n\n", reviewBook.Select(q => $"[{(q.corrected ? "已订正" : "待复练")}] {q.stem}"))
            : answered ? practiceExplanation : "";
        view.detailsScroll.gameObject.SetActive(!string.IsNullOrEmpty(details));
        view.details.text = details;
        view.detailsScroll.verticalNormalizedPosition = 1;
        var question = showingQuestion ? practiceGroup[practiceIndex].question : null;
        var labels = question == null ? null : new[] { question.optionA, question.optionB, question.optionC, question.optionD };
        for (var i = 0; i < view.options.Length; i++)
        {
            var button = view.options[i];
            var selected = i + 1 == practiceSelection;
            button.gameObject.SetActive(showingQuestion && !answered);
            button.interactable = canSelect;
            if (!showingQuestion) continue;
            view.optionLabels[i].text = $"{(char)('A' + i)}. {labels[i]}";
            var selectedColor = practicePhase == PracticePhase.Correct ? new Color(.76f, .93f, .80f) : new Color(.80f, .90f, 1f);
            button.targetGraphic.color = selected ? selectedColor : Color.white;
        }

        var canLoad = practicePhase == PracticePhase.Unavailable;
        view.confirm.gameObject.SetActive(canSelect || canLoad);
        view.confirm.interactable = canLoad || practiceSelection != 0;
        view.confirmLabel.text = canLoad ? "重新加载" : practicePhase == PracticePhase.RetryRequest ? "重试判题" : "确认答案";
        view.retry.gameObject.SetActive(practicePhase == PracticePhase.Incorrect || (finished && practiceGroup.Any(item => !item.correct)) ||
            (book && reviewBook.Any(question => question.corrected)));
        view.retryLabel.text = book ? "复练已订正" : finished ? "复练错题" : "再试一次";
        view.next.gameObject.SetActive(answered || finished || (book && reviewBook.Any(question => !question.corrected)));
        view.nextLabel.text = book ? "复练待复练" : finished ? (showingReviewBook ? "返回错题本" : "再练一组")
            : practiceIndex + 1 < practiceGroup.Length ? "下一题" : "查看结果";
    }

    private string DescribePracticeResult()
    {
        var firstCorrect = practiceGroup.Count(item => item.firstCorrect == true);
        var corrected = practiceGroup.Count(item => item.firstCorrect == false && item.correct);
        var missed = practiceGroup.Count(item => !item.correct);
        return $"本组练习完成\n首次答对 {firstCorrect} / {practiceGroup.Length} 题\n已订正 {corrected} 题 · 待复练 {missed} 题";
    }

    private void LeavePractice()
    {
        practiceGeneration++;
        practicePool = Array.Empty<PracticeQuestion>();
        practiceGroup = Array.Empty<PracticeItem>();
        reviewBook = Array.Empty<PracticeQuestion>();
        practicePhase = PracticePhase.Unavailable;
        var feedback = uiRoot.View.practice.feedback.rectTransform;
        Tween.StopAll(onTarget: feedback);
        feedback.localScale = Vector3.one;
    }

    private void PlayPracticeFeedback()
    {
        var feedback = uiRoot.View.practice.feedback.rectTransform;
        Tween.StopAll(onTarget: feedback);
        feedback.localScale = Vector3.one;
        Tween.PunchScale(feedback, new Vector3(.06f, .06f, 0), duration: .18f, frequency: 8, useUnscaledTime: true);
        if (!FeedbackSoundEnabled) return;
        if (practiceSuccessClip == null) practiceSuccessClip = CreateFeedbackTone("练习答对", 560, 820, .13f);
        PlayFeedbackTone(practiceSuccessClip);
    }

    [Serializable] private sealed class PracticeQuestion { public long id; public string stem, optionA, optionB, optionC, optionD; public bool corrected; }
    [Serializable] private sealed class PracticeEnvelope { public PracticeQuestion[] items; }
    [Serializable] private sealed class PracticeAnswer { public long questionId; public bool isCorrect; public int correctOption; public string explanation; }
    private sealed class PracticeItem { public PracticeQuestion question; public bool? firstCorrect; public bool correct; }
}
