using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using UnityEngine;
using UnityEngine.UI;

public sealed partial class ExamClientDemo
{
    private string eventQueuePath;
    private readonly List<QueuedExamEvent> examEvents = new();
    private readonly HashSet<long> blockedEventAttempts = new();
    private long eventAttempt, eventSequence;
    private string eventClientSession;
    private bool eventUploadBusy, eventQueueDirty, examNetworkLost, examPaused, examFocusLost;
    private float nextEventUpload;
    private uint timelineRequest;

    private void StartExamEventCapture(long attemptId)
    {
        LoadExamEventQueue();
        blockedEventAttempts.Remove(attemptId);
        eventAttempt = attemptId;
        eventClientSession = Guid.NewGuid().ToString("N");
        eventSequence = 0;
        nextEventUpload = 0;
        examNetworkLost = examPaused = examFocusLost = false;
    }

    private void OnApplicationFocus(bool focused)
    {
        if (!CanCaptureExamEvent() || examFocusLost == !focused) return;
        examFocusLost = !focused;
        AddExamEvent(focused ? "focus_restored" : "focus_lost");
    }

    private void OnApplicationPause(bool paused)
    {
        if (!CanCaptureExamEvent() || examPaused == paused) return;
        examPaused = paused;
        AddExamEvent(paused ? "background" : "foreground");
    }

    private bool CanCaptureExamEvent() =>
        role == "Student" && !sessionEnding && eventAttempt != 0 && examSession.Exam != null &&
        examSession.Attempt?.id == eventAttempt && currentPage == UiPage.Exam && !DeadlineReached;

    private void AddExamEvent(string kind)
    {
        examEvents.Add(new QueuedExamEvent
        {
            attemptId = eventAttempt,
            eventId = Guid.NewGuid().ToString("N"),
            clientSession = eventClientSession,
            sequence = ++eventSequence,
            kind = kind,
            occurredAt = DateTimeOffset.UtcNow.ToString("O")
        });
        eventQueueDirty = true;
        SaveExamEventQueue();
    }

    private void LoadExamEventQueue()
    {
        if (eventQueuePath != null) return;
        using var hash = SHA256.Create();
        var scope = Encoding.UTF8.GetBytes(baseUrl.TrimEnd('/') + "\n" + signedInName);
        var key = BitConverter.ToString(hash.ComputeHash(scope)).Replace("-", "");
        eventQueuePath = Path.Combine(Application.persistentDataPath, "ExamEvents", key + ".json");
        try
        {
            if (File.Exists(eventQueuePath))
                examEvents.AddRange(JsonUtility.FromJson<ExamEventBatch>(File.ReadAllText(eventQueuePath))?.events ??
                    Array.Empty<QueuedExamEvent>());
        }
        catch (Exception ex) { Debug.LogWarning("考试事件队列读取失败：" + ex.Message); }
    }

    private void SaveExamEventQueue()
    {
        if (!eventQueueDirty || eventQueuePath == null) return;
        try
        {
            if (examEvents.Count == 0) File.Delete(eventQueuePath);
            else
            {
                Directory.CreateDirectory(Path.GetDirectoryName(eventQueuePath));
                var temporary = eventQueuePath + ".tmp";
                File.WriteAllText(temporary, JsonUtility.ToJson(new ExamEventBatch { events = examEvents.ToArray() }));
                if (File.Exists(eventQueuePath)) File.Replace(temporary, eventQueuePath, null);
                else File.Move(temporary, eventQueuePath);
            }
            eventQueueDirty = false;
        }
        catch (Exception ex) { Debug.LogWarning("考试事件队列保存失败：" + ex.Message); }
    }

    private void ResetExamEventQueue()
    {
        SaveExamEventQueue();
        examEvents.Clear();
        blockedEventAttempts.Clear();
        eventQueuePath = null;
        eventQueueDirty = eventUploadBusy = false;
        eventAttempt = 0;
        nextEventUpload = 0;
    }

    private void TickExamEvents()
    {
        if (role != "Student" || string.IsNullOrEmpty(token) || sessionEnding || eventUploadBusy ||
            Time.realtimeSinceStartup < nextEventUpload) return;
        LoadExamEventQueue();
        nextEventUpload = Time.realtimeSinceStartup + 5f;
        SaveExamEventQueue();

        var active = CanCaptureExamEvent() && !blockedEventAttempts.Contains(eventAttempt);
        var activeHasEvents = active && examEvents.Any(item => item.attemptId == eventAttempt);
        var queued = examEvents.FirstOrDefault(item => !blockedEventAttempts.Contains(item.attemptId));
        var requested = activeHasEvents ? eventAttempt : queued?.attemptId ?? (active ? eventAttempt : 0);
        if (requested != 0) StartCoroutine(UploadExamEvents(requested));
    }

    private IEnumerator UploadExamEvents(long attempt)
    {
        eventUploadBusy = true;
        var batch = examEvents.Where(item => item.attemptId == attempt).Take(50).ToArray();
        var body = JsonUtility.ToJson(new ExamEventBatch { events = batch });
        yield return Send($"/api/exam-attempts/{attempt}/events", body, "POST", token, response =>
        {
            foreach (var item in batch) examEvents.Remove(item);
            if (batch.Length != 0) eventQueueDirty = true;
            if (attempt == eventAttempt && examNetworkLost && CanCaptureExamEvent())
            {
                examNetworkLost = false;
                AddExamEvent("network_restored");
            }
            if (attempt == eventAttempt && JsonUtility.FromJson<EventUploadResult>(response).ended)
                eventAttempt = 0;
            SaveExamEventQueue();
        }, failure: code =>
        {
            if (code == 0 && attempt == eventAttempt && !examNetworkLost && CanCaptureExamEvent())
            {
                examNetworkLost = true;
                AddExamEvent("network_lost");
            }
            if (code == 409) blockedEventAttempts.Add(attempt);
            if (code == 404 || code == 410)
            {
                eventQueueDirty |= examEvents.RemoveAll(item => item.attemptId == attempt) != 0;
                if (attempt == eventAttempt) eventAttempt = 0;
                SaveExamEventQueue();
            }
        }, showError: false);
        eventUploadBusy = false;
    }

    private IEnumerator LoadExamTimeline(TeacherExamDto exam, TeacherAttemptDto[] attempts, TeacherAttemptDto attempt, long after = 0)
    {
        var page = pageVersion;
        var request = ++timelineRequest;
        yield return Send($"/api/teacher/attempts/{attempt.id}/events?after={after}", null, "GET", token, response =>
        {
            var timeline = JsonUtility.FromJson<ExamTimeline>(response);
            QueueUi(() =>
            {
                if (page != pageVersion || request != timelineRequest) return;
                var list = uiRoot.View.teacherExamList;
                list.Clear();
                list.Add(attempt.studentUsername, "考试事件时间线", "返回答卷", () => QueueUi(() => ShowTeacherAttempts(exam, attempts)));
                list.Add("考试事件", "按服务器接收顺序显示", "从头刷新",
                    () => StartCoroutine(LoadExamTimeline(exam, attempts, attempt)));
                if (timeline.items == null || timeline.items.Length == 0)
                    list.Add("暂无考试事件", "");
                else foreach (var item in timeline.items)
                {
                    var source = item.clientSession.Substring(0, 8);
                    var late = item.receivedAfterClose ? " · 交卷或截止后收到" : "";
                    var detail = $"发生 {EventTime(item.occurredAt)}（客户端）\n接收 {EventTime(item.receivedAt)}（服务器）{late}\n会话 {source} · 第 {item.sequence} 条";
                    list.AddExpanded(EventLabel(item.kind), detail, null, null);
                }
                if (timeline.next > 0)
                    list.Add("更多考试事件", "", "下一页",
                        () => StartCoroutine(LoadExamTimeline(exam, attempts, attempt, timeline.next)));
                var scroll = list.GetComponentInParent<ScrollRect>();
                if (scroll != null)
                {
                    Canvas.ForceUpdateCanvases();
                    scroll.verticalNormalizedPosition = 1;
                }
            });
        });
    }

    private static string EventTime(string value) =>
        ParseDate(value)?.ToLocalTime().ToString("MM-dd HH:mm:ss") ?? "时间未知";

    private static string EventLabel(string kind) => kind switch
    {
        "focus_lost" => "窗口失焦",
        "focus_restored" => "恢复焦点",
        "background" => "进入后台",
        "foreground" => "返回前台",
        "network_lost" => "考试服务连接中断",
        "network_restored" => "考试服务连接恢复",
        _ => "未知考试事件"
    };

    [Serializable] private sealed class QueuedExamEvent
    {
        public long attemptId, sequence;
        public string eventId, clientSession, kind, occurredAt;
    }
    [Serializable] private sealed class ExamEventBatch { public QueuedExamEvent[] events; }
    [Serializable] private sealed class EventUploadResult { public bool ended; }
    [Serializable] private sealed class ExamTimeline { public TimelineItem[] items; public long next; }
    [Serializable] private sealed class TimelineItem
    {
        public long sequence;
        public string clientSession, kind, occurredAt, receivedAt;
        public bool receivedAfterClose;
    }
}
