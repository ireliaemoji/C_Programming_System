using System;
using System.Collections;
using System.Linq;
using UnityEngine;
using UnityEngine.UI;

public sealed partial class ExamClientDemo
{
    private InputField templateName, templateInstructions, templatePoints;
    private Button previousTemplate, nextTemplate, newTemplate, saveTemplate;
    private TemplateDto[] templates = Array.Empty<TemplateDto>();
    private TemplateDto selectedTemplate;
    private bool templateBusy;
    private bool templateDraft;

    private void BindExamTemplates(UiLayoutView view)
    {
        var publish = (RectTransform)view.publishExam.transform;
        var form = (RectTransform)publish.parent;
        var originalY = publish.anchoredPosition.y;
        var width = publish.sizeDelta.x;
        var height = publish.sizeDelta.y;
        var column = (width - 20f) / 2f;
        previousTemplate = TemplateButton(view.publishExam, form, "上一个模板", 0f, originalY, column);
        nextTemplate = TemplateButton(view.publishExam, form, "下一个模板", column + 20f, originalY, column);
        newTemplate = TemplateButton(view.publishExam, form, "新建模板", 0f, originalY - height - 16f, column);
        saveTemplate = TemplateButton(view.publishExam, form, "保存模板", column + 20f, originalY - height - 16f, column);
        var top = originalY - 2f * (height + 16f);
        templateName = TemplateField(view.examName, form, "模板名称", "模板名称", top, 200);
        templatePoints = TemplateField(view.examName, form, "模板题目分值", "按题目顺序输入分值，以逗号分隔", top - 170f, 2200);
        templateInstructions = TemplateField(view.examName, form, "考前说明", "输入给学生看的考前说明", top - 340f, 2000);
        templateInstructions.lineType = InputField.LineType.MultiLineNewline;
        templateInstructions.textComponent.supportRichText = false;
        publish.anchoredPosition = new Vector2(publish.anchoredPosition.x, top - 510f);
        form.sizeDelta = new Vector2(form.sizeDelta.x,
            Mathf.Max(form.sizeDelta.y, -publish.anchoredPosition.y + height + 26f));

        previousTemplate.onClick.AddListener(() => SwitchExamTemplate(-1));
        nextTemplate.onClick.AddListener(() => SwitchExamTemplate(1));
        newTemplate.onClick.AddListener(() => ApplyExamTemplate(null, !templateDraft && selectedTemplate == null));
        saveTemplate.onClick.AddListener(() => StartCoroutine(SaveExamTemplate()));
        RenderTemplateButtons();
    }

    private static Button TemplateButton(Button source, RectTransform parent, string label, float x, float y, float width)
    {
        var button = Instantiate(source, parent, false);
        button.name = label;
        button.onClick = new Button.ButtonClickedEvent();
        button.GetComponentInChildren<Text>(true).text = label;
        var rect = (RectTransform)button.transform;
        rect.anchoredPosition = new Vector2(x, y);
        rect.sizeDelta = new Vector2(width, rect.sizeDelta.y);
        return button;
    }

    private static InputField TemplateField(InputField source, RectTransform parent, string label, string hint, float y, int limit)
    {
        var field = Instantiate((RectTransform)source.transform.parent, parent, false);
        field.name = label;
        field.anchoredPosition = new Vector2(0, y);
        var input = field.GetComponentInChildren<InputField>(true);
        foreach (var text in field.GetComponentsInChildren<Text>(true))
            if (text != input.textComponent && text != input.placeholder) text.text = label;
        ((Text)input.placeholder).text = hint;
        input.characterLimit = limit;
        input.SetTextWithoutNotify("");
        return input;
    }

    private IEnumerator LoadExamTemplates()
    {
        var version = pageVersion;
        yield return Send("/api/teacher/exam-templates", null, "GET", token, response =>
        {
            if (version != pageVersion) return;
            templates = JsonUtility.FromJson<TemplateEnvelope>(WrapItems(response)).items ?? Array.Empty<TemplateDto>();
            RenderTemplateButtons();
        });
    }

    private void SwitchExamTemplate(int delta)
    {
        if (templateBusy || publishingExam || pendingPublication != null) return;
        var index = Array.FindIndex(templates, item => item.id == selectedTemplate?.id);
        index = index < 0 && delta < 0 ? templates.Length - 1 : index + delta;
        if (index < 0 || index >= templates.Length) ApplyExamTemplate(null, false);
        else ApplyExamTemplate(templates[index], false);
    }

    private void ApplyExamTemplate(TemplateDto template, bool draft)
    {
        selectedTemplate = template;
        templateDraft = draft;
        templateName.SetTextWithoutNotify(template?.name ?? "");
        templatePoints.SetTextWithoutNotify(template == null ? "" : string.Join(",", template.items.Select(item => item.points)));
        templateInstructions.SetTextWithoutNotify(template?.instructions ?? "");
        if (template != null)
        {
            var view = uiRoot.View;
            view.questionIds.SetTextWithoutNotify(string.Join(",", template.items.Select(item => item.questionId)));
            view.examName.SetTextWithoutNotify(template.name);
        }
        RenderTemplateButtons();
        SetStatus(template != null ? $"已选模板「{template.name}」· 版本 {template.version}"
            : draft ? "填写模板名称和题目后保存。" : "直接组卷");
    }

    private void RenderTemplateButtons()
    {
        previousTemplate.interactable = nextTemplate.interactable = templates.Length > 0 && !templateBusy;
        newTemplate.interactable = !templateBusy;
        newTemplate.GetComponentInChildren<Text>(true).text = templateDraft || selectedTemplate != null ? "退出模板" : "新建模板";
        saveTemplate.interactable = (templateDraft || selectedTemplate != null) && !templateBusy;
        templateName.interactable = templatePoints.interactable = templateInstructions.interactable = saveTemplate.interactable;
    }

    private IEnumerator SaveExamTemplate()
    {
        if (templateBusy || publishingExam || pendingPublication != null) yield break;
        var ids = ParseIds(uiRoot.View.questionIds.text);
        var scores = templatePoints.text.Trim();
        var parts = scores.Length == 0 ? Array.Empty<string>() : scores.Split(',');
        if (ids.Length == 0 || string.IsNullOrWhiteSpace(templateName.text) ||
            (parts.Length > 0 && (parts.Length != ids.Length || parts.Any(p => !int.TryParse(p, out var n) || n <= 0))))
        {
            SetStatus("请填写模板名称和题目。自定义分值须与题目一一对应。");
            yield break;
        }

        var current = selectedTemplate;
        var body = new TemplateDto
        {
            name = templateName.text,
            instructions = templateInstructions.text,
            version = current?.version ?? 0,
            items = ids.Select((id, index) => new TemplateItemDto
            {
                questionId = id,
                points = parts.Length == 0 ? -1 : int.Parse(parts[index])
            }).ToArray()
        };
        // Unity's JSON serializer does not support nullable fields.
        var json = JsonUtility.ToJson(body).Replace("\"points\":-1", "\"points\":null");
        templateBusy = true;
        RenderTemplateButtons();
        var version = pageVersion;
        var route = current == null ? "/api/teacher/exam-templates" : $"/api/teacher/exam-templates/{current.id}";
        yield return Send(route, json, current == null ? "POST" : "PUT", token, response =>
        {
            if (version != pageVersion) return;
            var saved = JsonUtility.FromJson<TemplateDto>(response);
            templates = new[] { saved }.Concat(templates.Where(item => item.id != saved.id)).OrderByDescending(item => item.id).ToArray();
            ApplyExamTemplate(saved, false);
        });
        templateBusy = false;
        RenderTemplateButtons();
    }

    private bool TemplateHasChanges(UiLayoutView view)
    {
        return templateDraft || (selectedTemplate != null &&
            (templateName.text.Trim() != selectedTemplate.name ||
             templateInstructions.text.Trim() != selectedTemplate.instructions ||
             !ParseIds(view.questionIds.text).SequenceEqual(selectedTemplate.items.Select(item => item.questionId)) ||
             templatePoints.text.Replace(" ", "") != string.Join(",", selectedTemplate.items.Select(item => item.points))));
    }

    private IEnumerator PreviewExamTemplate(ExamCreateRequest request, TemplateDto template)
    {
        templateBusy = true;
        RenderTemplateButtons();
        var version = pageVersion;
        yield return Send($"/api/teacher/exam-templates/{template.id}/preview", null, "GET", token, response =>
        {
            if (version != pageVersion) return;
            var result = JsonUtility.FromJson<TemplatePreviewDto>(response);
            if (template.version != result.template.version)
            {
                SetStatus("模板已更新，请重新选择模板。");
                StartCoroutine(LoadExamTemplates());
                return;
            }
            request.templateId = template.id;
            request.templatePreview = result.preview;
            pendingPublication = request;
            SetPublishDialog(DescribePublication(request, result.totalPoints) + $"\n模板：{template.name} · 版本 {template.version}", true);
            uiRoot.View.cancelPublish.Select();
        });
        templateBusy = false;
        RenderTemplateButtons();
    }

    [Serializable] private sealed class TemplateItemDto { public long questionId; public int points; }
    [Serializable] private sealed class TemplateDto
    {
        public long id;
        public string name, instructions;
        public int version;
        public TemplateItemDto[] items;
    }
    [Serializable] private sealed class TemplateEnvelope { public TemplateDto[] items; }
    [Serializable] private sealed class TemplatePreviewDto { public TemplateDto template; public string preview; public int totalPoints; }
}
