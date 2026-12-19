using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using UnityEngine;

public sealed partial class ExamClientDemo
{
    private readonly List<PendingPracticeAnswer> pendingPractice = new();
    private string practiceSyncPath;
    private long practiceAccountId;
    private string classPackPath;
    private bool practiceSyncBusy;
    private float nextPracticeSync;
    private long practiceHistoryBefore;
    private PracticeHistoryPage practiceHistory;
    private string practiceSyncNotice;

    private void OpenPracticeSync(long userId)
    {
        // A new login owns only its persisted queue, even without a preceding logout.
        ResetPracticeSync();
        if (role != "Student" || userId <= 0) return;
        using var hash = SHA256.Create();
        var scope = Encoding.UTF8.GetBytes(baseUrl.TrimEnd('/') + "\n" + userId.ToString(CultureInfo.InvariantCulture));
        var key = BitConverter.ToString(hash.ComputeHash(scope)).Replace("-", "");
        practiceAccountId = userId;
        classPackPath = Path.Combine(Application.persistentDataPath, "PracticePacks", "class-" + key + ".json");
        practiceSyncPath = Path.Combine(Application.persistentDataPath, "PracticeSync", key + ".json");
        try
        {
            if (File.Exists(practiceSyncPath))
            {
                var queue = JsonUtility.FromJson<PracticeSyncQueue>(File.ReadAllText(practiceSyncPath));
                if (queue?.items == null || queue.items.Any(item => item == null || item.questionId <= 0 ||
                    (string.IsNullOrEmpty(item.answer) ? item.selectedOption is < 1 or > 4 :
                        string.IsNullOrWhiteSpace(item.answer) || item.answer.Length > 16384) ||
                    !Guid.TryParseExact(item.submissionId, "D", out _)))
                    throw new ArgumentException("Invalid practice queue.");
                pendingPractice.AddRange(queue.items);
            }
        }
        catch (Exception error) when (error is IOException || error is UnauthorizedAccessException || error is ArgumentException)
        {
            practiceSyncPath = null;
            practiceSyncNotice = "本机待同步练习记录无法读取。";
        }
    }

    private bool SavePracticeSync()
    {
        if (practiceSyncPath == null) return false;
        try
        {
            if (pendingPractice.Count == 0) File.Delete(practiceSyncPath);
            else
            {
                Directory.CreateDirectory(Path.GetDirectoryName(practiceSyncPath));
                var temporary = practiceSyncPath + ".tmp";
                File.WriteAllText(temporary, JsonUtility.ToJson(new PracticeSyncQueue { items = pendingPractice.ToArray() }));
                if (File.Exists(practiceSyncPath)) File.Replace(temporary, practiceSyncPath, null);
                else File.Move(temporary, practiceSyncPath);
            }
            return true;
        }
        catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
        {
            return false;
        }
    }

    private void ResetPracticeSync()
    {
        pendingPractice.Clear();
        practiceSyncPath = null;
        practiceAccountId = 0;
        classPackPath = null;
        practiceSyncBusy = false;
        nextPracticeSync = 0;
        practiceSyncNotice = null;
        practiceHistory = null;
        practiceHistoryBefore = 0;
    }

    private void TickPracticeSync()
    {
        if (pendingPractice.Count == 0 || practiceSyncBusy || sessionEnding || string.IsNullOrEmpty(token) ||
            Time.realtimeSinceStartup < nextPracticeSync) return;
        StartCoroutine(SyncPracticeAnswer());
    }

    private IEnumerator SyncPracticeAnswer()
    {
        if (practiceSyncBusy || pendingPractice.Count == 0) yield break;
        practiceSyncBusy = true;
        var head = pendingPractice[0];
        var session = token;
        PracticeAnswer answer = null;
        long status = 0;
        var isText = !string.IsNullOrEmpty(head.answer);
        var path = !isText ? $"/api/questions/{head.questionId}/answer" :
            $"/api/practice-catalog/{head.questionId}/text-answer";
        yield return Send(path, JsonUtility.ToJson(head), "POST", session, json =>
        {
            try { answer = JsonUtility.FromJson<PracticeAnswer>(json); }
            catch (ArgumentException) { }
        }, code => status = code, showError: false, timeout: isText ? 240 : 5);
        // Reopening a queue replaces its entries while an earlier request may still finish.
        if (session != token || sessionEnding || pendingPractice.Count == 0 ||
            !ReferenceEquals(pendingPractice[0], head)) yield break;

        var accepted = !isText
            ? answer?.questionId == head.questionId && answer.correctOption is >= 1 and <= 4
            : answer?.questionType is FillBlank or ProgramQuestion;
        var rejected = status is 400 or 404 or 409;
        if (accepted || rejected)
        {
            pendingPractice.RemoveAt(0);
            practiceSyncNotice = status switch
            {
                404 => "有一条作答因题目下架未同步。",
                409 => "有一条作答因题目更新或编号冲突未同步。",
                400 => "有一条作答无效，未同步。",
                _ => null
            };
            if (!SavePracticeSync()) practiceSyncNotice = "本机待同步记录未能更新，下次会再次确认。";
        }
        nextPracticeSync = Time.realtimeSinceStartup + (accepted || rejected ? 0 : 5);
        practiceSyncBusy = false;
        if (currentPage != UiPage.Practice || guestPractice) yield break;

        var item = practiceGroup.FirstOrDefault(entry => entry.pendingId == head.submissionId);
        if (item != null)
        {
            var current = practiceIndex < practiceGroup.Length && practiceGroup[practiceIndex] == item;
            if (accepted || rejected) item.pendingId = null;
            if (current && (practicePhase == PracticePhase.Checking || practicePhase == PracticePhase.RetryRequest))
            {
                if (accepted) ApplyPracticeAnswer(item, answer);
                else if (rejected) ShowPracticeUnavailable(practiceSyncNotice ?? "作答未同步。");
                else ShowPracticeRetry();
                yield break;
            }
            if (accepted)
            {
                item.firstCorrect ??= answer.isCorrect;
                item.correct = answer.isCorrect;
            }
        }
        if (practicePhase == PracticePhase.Checking && pendingPractice.Count != 0)
            ShowPracticeRetry();
        else RenderPractice();
    }

    private IEnumerator LoadPracticeHistory(long before = 0)
    {
        if (guestPractice || role != "Student" || practicePhase is PracticePhase.Loading or PracticePhase.Checking) yield break;
        showingPracticeHistory = true;
        showingReviewBook = false;
        practiceHistoryBefore = before;
        practicePhase = PracticePhase.Loading;
        practiceNotice = "正在加载练习历史…";
        var generation = ++practiceGeneration;
        RenderPractice();
        var path = before > 0 ? $"/api/practice-history?beforeId={before}" : "/api/practice-history";
        yield return Send(path, null, "GET", token, json =>
        {
            if (generation != practiceGeneration) return;
            practiceHistory = JsonUtility.FromJson<PracticeHistoryPage>(json);
            practicePhase = PracticePhase.History;
            RenderPractice();
        }, code =>
        {
            if (generation == practiceGeneration && code != 401)
                ShowPracticeUnavailable("练习历史加载失败，请重试。");
        }, showError: false);
    }

    private static string DescribePracticeHistory(PracticeHistoryEntry item)
    {
        var recorded = ParseDate(item.recordedAt)?.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
        if (item.textResult is { } text)
            return $"{recorded} · {QuestionTypeName(text.questionType)} · {(text.questionType == ProgramQuestion ? JudgeLabel(text.judgeStatus) : item.isCorrect ? "答对" : "答错")}\n{item.stem}";
        return $"{recorded} · {(item.isCorrect ? "答对" : "答错")} · 选 {(char)('A' + item.selectedOption - 1)} · 正确 {(char)('A' + item.correctOption - 1)}\n{item.stem}";
    }

    [Serializable] private sealed class PendingPracticeAnswer
    {
        public long questionId;
        public int selectedOption;
        public string submissionId, revision, answer;
    }

    [Serializable] private sealed class PracticeSyncQueue { public PendingPracticeAnswer[] items; }
    [Serializable] private sealed class PracticeHistoryPage { public PracticeHistoryEntry[] items; public long nextBeforeId; }
    [Serializable] private sealed class PracticeHistoryEntry
    {
        public string stem, recordedAt;
        public int selectedOption, correctOption;
        public bool isCorrect;
        public PracticeHistoryTextResult textResult;
    }
    [Serializable] private sealed class PracticeHistoryTextResult { public string questionType, judgeStatus; }
}
