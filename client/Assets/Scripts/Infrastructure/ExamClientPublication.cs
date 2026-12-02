using System.Linq;
using UnityEngine;
using UnityEngine.UI;

public sealed partial class ExamClientDemo
{
    private ExamCreateRequest pendingPublication;

    private void BindPublishPreview(UiLayoutView view)
    {
        BindExamTemplates(view);
        view.publishExam.onClick.AddListener(() => PreviewExam(view));
        view.confirmPublish.onClick.AddListener(() => StartCoroutine(PublishExam()));
        view.cancelPublish.onClick.AddListener(() =>
        {
            if (publishingExam) return;
            ClosePublishDialog();
            view.publishExam.Select();
        });
        view.cancelPublish.navigation = new Navigation { mode = Navigation.Mode.Explicit, selectOnRight = view.confirmPublish };
        view.confirmPublish.navigation = new Navigation { mode = Navigation.Mode.Explicit, selectOnLeft = view.cancelPublish };
    }

    private string DescribePublication(ExamCreateRequest request, int? templateTotal = null)
    {
        var questions = request.questionIds.Select(id => teacherQuestions.FirstOrDefault(question => question.id == id)).ToArray();
        var score = templateTotal.HasValue ? $"{templateTotal} 分"
            : questions.All(question => question != null && question.isPublished)
                ? $"{questions.Sum(question => (long)question.points)} 分（按当前题库）" : "以发布时题库为准";
        var classNames = (request.classIds ?? System.Array.Empty<long>())
            .Select(id => System.Array.Find(teacherWorkspace.Classes, item => item.id == id) is ClassDto item ? $"{item.name}（#{id}）" : $"#{id}")
            .ToArray();
        var audience = classNames.Length > 0 ? "班级：" + string.Join("、", classNames) : "";
        if (request.studentIds != null)
        {
            if (audience.Length > 0) audience += "\n";
            audience += "学生 ID：" + string.Join("、", request.studentIds);
        }
        var start = request.startDelayMinutes == 0 ? "发布后立即开始" : $"发布后 {request.startDelayMinutes} 分钟开始";
        var duration = request.durationMinutes == 0 ? "不限时" : $"{request.durationMinutes} 分钟";
        return $"考试：{request.title}\n开考：{start}\n时长：{duration}\n题量：{request.questionIds.Length} 题　总分：{score}\n{audience}";
    }

    private void SetPublishDialog(string summary, bool canConfirm)
    {
        foreach (var view in uiRoot.Views)
        {
            view.publishSummary.text = summary;
            view.cancelPublish.interactable = canConfirm;
            view.confirmPublish.interactable = canConfirm;
            view.publishDialog.SetActive(true);
            var scroll = view.publishSummary.GetComponentInParent<ScrollRect>(true);
            Canvas.ForceUpdateCanvases();
            scroll.verticalNormalizedPosition = 1;
        }
    }

    private void ClosePublishDialog()
    {
        pendingPublication = null;
        foreach (var view in uiRoot.Views) view.publishDialog.SetActive(false);
    }
}
