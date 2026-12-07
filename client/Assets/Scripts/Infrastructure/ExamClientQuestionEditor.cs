using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using UnityEngine;
using UnityEngine.UI;

public sealed partial class ExamClientDemo
{
    private const string FillBlank = "FillBlank";
    private const string ProgramQuestion = "Program";
    private readonly List<ProgramTestDto> editorCases = new();
    private string editorQuestionType;
    private string editorScoringMode;
    private long editorQuestionId;
    private int editorCaseIndex;
    private bool questionSaving;
    private QuestionDto practiceMetadataQuestion;
    private string editorVisibility;

    private static bool IsTextQuestion(AttemptQuestionDto question) =>
        question.questionType == FillBlank || question.questionType == ProgramQuestion;

    private static bool IsAnswered(AttemptQuestionDto question) =>
        IsTextQuestion(question) ? !string.IsNullOrWhiteSpace(question.answerText) : question.selectedOption > 0;

    private static string QuestionTypeName(string type) => type == ProgramQuestion ? "程序设计题" : type == FillBlank ? "填空题" : "单选题";

    private void BindTypedControls(UiLayoutView view)
    {
        view.examAnswerText.onValueChanged.AddListener(value => ChangeTextAnswer(view, value));
        view.openQuestionEditor.onClick.AddListener(() => OpenQuestionEditor(null));
        view.chooseBlank.onClick.AddListener(() => ChangeQuestionEditorType(FillBlank));
        view.chooseProgram.onClick.AddListener(() =>
        {
            if (editorQuestionType != ProgramQuestion)
            {
                ChangeQuestionEditorType(ProgramQuestion);
                return;
            }
            if (questionSaving) return;
            CaptureTestCase();
            editorScoringMode = editorScoringMode switch
            {
                "Automatic" => "Manual",
                "Manual" => "Mixed",
                _ => "Automatic"
            };
            RefreshQuestionEditor();
        });
        view.previousCase.onClick.AddListener(() => MoveTestCase(-1));
        view.nextCase.onClick.AddListener(() => MoveTestCase(1));
        view.addCase.onClick.AddListener(() =>
        {
            if (editorCases.Count >= 8) return;
            CaptureTestCase();
            editorCases.Add(new ProgramTestDto());
            editorCaseIndex = editorCases.Count - 1;
            RefreshQuestionEditor();
        });
        view.removeCase.onClick.AddListener(() =>
        {
            if (editorCases.Count <= 1) return;
            editorCases.RemoveAt(editorCaseIndex);
            editorCaseIndex = Math.Min(editorCaseIndex, editorCases.Count - 1);
            RefreshQuestionEditor();
        });
        view.saveQuestion.onClick.AddListener(() => StartCoroutine(SaveTypedQuestion(view)));
        view.closeQuestionEditor.onClick.AddListener(() => { if (!questionSaving) CloseQuestionEditor(); });
    }

    private void OpenQuestionEditor(QuestionDto question)
    {
        practiceMetadataQuestion = null;
        editorVisibility = question?.visibility ?? "TeacherPrivate";
        editorQuestionId = question?.id ?? 0;
        editorQuestionType = question?.questionType ?? FillBlank;
        editorScoringMode = question?.questionType == ProgramQuestion ? question.definition?.scoringMode : "Automatic";
        editorCases.Clear();
        if (question?.definition?.testCases is { } tests)
            editorCases.AddRange(tests.Select(test => new ProgramTestDto { input = test.input, expectedOutput = test.expectedOutput }));
        if (editorCases.Count == 0) editorCases.Add(new ProgramTestDto());
        editorCaseIndex = 0;
        foreach (var view in uiRoot.Views)
        {
            view.questionEditor.SetActive(true);
            view.questionEditStem.SetTextWithoutNotify(question?.stem ?? "");
            view.questionEditPoints.SetTextWithoutNotify((question?.points ?? 1).ToString(CultureInfo.InvariantCulture));
            view.questionEditAnswers.SetTextWithoutNotify(editorQuestionType == "SingleChoice" ? question?.practiceExplanation ?? ""
                : string.Join("\n", question?.definition?.acceptedAnswers ?? Array.Empty<string>()));
        }
        RefreshQuestionEditor();
    }

    private void CloseQuestionEditor()
    {
        practiceMetadataQuestion = null;
        foreach (var view in uiRoot.Views) view.questionEditor.SetActive(false);
    }

    private void OpenPracticeMetadataEditor(QuestionDto question)
    {
        if (questionSaving) return;
        practiceMetadataQuestion = question;
        foreach (var view in uiRoot.Views)
        {
            view.questionEditor.SetActive(true);
            view.questionEditorTitle.text = $"题目 #{question.id} 的练习设置";
            view.chooseProgram.gameObject.SetActive(false);
            view.chooseBlank.gameObject.SetActive(false);
            view.programCaseEditor.SetActive(false);
            view.questionEditStem.transform.parent.gameObject.SetActive(false);
            view.questionEditPoints.transform.parent.gameObject.SetActive(false);
            view.questionEditAnswers.transform.parent.gameObject.SetActive(true);
            view.questionEditAnswers.transform.parent.Find("Caption").GetComponent<Text>().text = "各行依次填写知识点、难度 0–3、可见性、来源、模板";
            if (view.questionEditAnswers.placeholder is Text placeholder) placeholder.text = "可见性填公开、私有或留空。模板可跨行。";
            var visibility = question.sharedSchoolId > 0 ? "" : question.visibility == "PublicPractice" ? "公开" : "私有";
            view.questionEditAnswers.SetTextWithoutNotify($"{question.practiceTopic}\n{question.practiceDifficulty}\n{visibility}\n{question.source}\n{question.template}");
        }
    }

    private IEnumerator SavePracticeMetadata(string input, long questionId)
    {
        var parts = input.Split(new[] { '\n' }, 5);
        var visibility = parts.Length > 2 ? parts[2].Trim() : "";
        if (parts.Length < 2 || !int.TryParse(parts[1], out var difficulty) || difficulty is < 0 or > 3 ||
            visibility is not ("" or "公开" or "私有") || parts[0].Trim().Length > 64)
        {
            SetStatus("请填写知识点（最多 64 字）、难度（0 至 3）和可见性（公开、私有或留空）。");
            yield break;
        }
        questionSaving = true;
        var request = new PracticeMetadataRequest
        {
            topic = parts[0].Trim(), difficulty = difficulty,
            source = parts.Length > 3 ? parts[3].Trim() : "",
            template = parts.Length > 4 ? parts[4].Trim() : "",
            visibility = visibility == "公开" ? "PublicPractice" : visibility == "私有" ? "TeacherPrivate" : ""
        };
        yield return Send($"/api/teacher/questions/{questionId}/practice-metadata", JsonUtility.ToJson(request), "PATCH", token, _ =>
        {
            CloseQuestionEditor();
            RefreshTeacherPage(UiPage.Questions);
            SetStatus("练习设置已保存。");
        });
        questionSaving = false;
    }

    private void ChangeQuestionEditorType(string type)
    {
        if (editorQuestionType == ProgramQuestion) CaptureTestCase();
        editorQuestionType = type;
        RefreshQuestionEditor();
    }

    private void MoveTestCase(int direction)
    {
        CaptureTestCase();
        editorCaseIndex = Math.Clamp(editorCaseIndex + direction, 0, editorCases.Count - 1);
        RefreshQuestionEditor();
    }

    private void CaptureTestCase()
    {
        var view = uiRoot.View;
        editorCases[editorCaseIndex] = new ProgramTestDto { input = view.testInput.text, expectedOutput = view.testOutput.text };
    }

    private void RefreshQuestionEditor()
    {
        var program = editorQuestionType == ProgramQuestion;
        var explanation = editorQuestionType == "SingleChoice";
        var test = editorCases[editorCaseIndex];
        foreach (var view in uiRoot.Views)
        {
            view.questionEditorTitle.text = explanation ? $"编辑单选题 #{editorQuestionId} 的解析"
                : (editorQuestionId == 0 ? "新建" : "编辑") + QuestionTypeName(editorQuestionType);
            view.chooseProgram.gameObject.SetActive(!explanation);
            view.chooseBlank.gameObject.SetActive(!explanation);
            view.questionEditStem.transform.parent.gameObject.SetActive(!explanation);
            view.questionEditPoints.transform.parent.gameObject.SetActive(!explanation);
            view.questionEditAnswers.transform.parent.Find("Caption").GetComponent<Text>().text =
                explanation ? "练习解析（最多 500 字）" : "可接受答案（每行一个）";
            if (view.questionEditAnswers.placeholder is Text placeholder)
                placeholder.text = explanation ? "留空可清除解析" : "每行一个答案";
            view.chooseProgram.GetComponentInChildren<Text>(true).text = program ? ScoringModeLabel(editorScoringMode) + " ↻" : "程序设计题";
            view.chooseProgram.interactable = true;
            view.chooseBlank.interactable = program;
            view.questionEditAnswers.transform.parent.gameObject.SetActive(!program);
            view.programCaseEditor.SetActive(program && editorScoringMode != "Manual");
            view.caseCounter.text = $"用例 {editorCaseIndex + 1} / {editorCases.Count}";
            view.previousCase.interactable = editorCaseIndex > 0;
            view.nextCase.interactable = editorCaseIndex + 1 < editorCases.Count;
            view.addCase.interactable = editorCases.Count < 8;
            view.removeCase.interactable = editorCases.Count > 1;
            view.testInput.SetTextWithoutNotify(test.input);
            view.testOutput.SetTextWithoutNotify(test.expectedOutput);
        }
    }

    private IEnumerator SaveTypedQuestion(UiLayoutView view)
    {
        if (questionSaving) yield break;
        if (practiceMetadataQuestion != null)
        {
            yield return SavePracticeMetadata(view.questionEditAnswers.text, practiceMetadataQuestion.id);
            yield break;
        }
        if (editorQuestionType == "SingleChoice")
        {
            var explanation = view.questionEditAnswers.text.Trim();
            if (explanation.Length > 500)
            {
                SetStatus("解析最多 500 字。");
                yield break;
            }
            questionSaving = true;
            var body = JsonUtility.ToJson(new PracticeExplanationRequest { practiceExplanation = explanation });
            yield return Send($"/api/teacher/questions/{editorQuestionId}/practice-explanation", body, "PATCH", token, _ =>
            {
                CloseQuestionEditor();
                RefreshTeacherPage(UiPage.Questions);
                SetStatus("练习解析已保存。");
            });
            questionSaving = false;
            yield break;
        }
        if (!int.TryParse(view.questionEditPoints.text, out var points) || points <= 0)
        {
            SetStatus("请输入正整数分值。");
            yield break;
        }
        questionSaving = true;
        var request = new QuestionDto
        {
            stem = view.questionEditStem.text, points = points, questionType = editorQuestionType,
            isPublished = true, visibility = editorVisibility, definition = new DefinitionDto()
        };
        if (editorQuestionType == ProgramQuestion)
        {
            CaptureTestCase();
            request.definition.scoringMode = editorScoringMode;
            if (editorScoringMode != "Manual") request.definition.testCases = editorCases.ToArray();
        }
        else
        {
            request.definition.acceptedAnswers = view.questionEditAnswers.text.Split('\n')
                .Select(value => value.Trim()).Where(value => value.Length > 0).ToArray();
        }
        // Unity's JsonUtility serializes missing array fields as empty arrays. The API
        // accepts either empty or absent lists for fields belonging to the other type.
        var id = editorQuestionId;
        var path = id == 0 ? "/api/teacher/questions" : $"/api/teacher/questions/{id}";
        yield return Send(path, JsonUtility.ToJson(request), id == 0 ? "POST" : "PUT", token, response =>
        {
            var savedId = id == 0 ? JsonUtility.FromJson<QuestionDto>(response).id : id;
            CloseQuestionEditor();
            RefreshTeacherPage(UiPage.Questions);
            SetStatus($"题目 #{savedId} 已保存，可在组卷时填写此编号。");
        });
        questionSaving = false;
    }

    private void ChangeTextAnswer(UiLayoutView source, string value)
    {
        if (source != uiRoot.View || submitting || DeadlineReached || examSession.Draft == null || examSession.QuestionIndex >= examSession.Questions.Length) return;
        var question = examSession.Questions[examSession.QuestionIndex];
        if (!IsTextQuestion(question)) return;
        var wasAnswered = IsAnswered(question);
        RecordAnswer(question, 0, value);
        if (wasAnswered != IsAnswered(question)) RefreshQuestionNumbers();
    }

    private void RecordAnswer(AttemptQuestionDto question, int option, string text)
    {
        question.selectedOption = option;
        question.answerText = text;
        question.revision = ++examSession.NextRevision;
        examSession.Pending[question.id] = new PendingExamAnswer
        {
            questionId = question.id, selectedOption = option, answerText = text, revision = question.revision
        };
        WriteDraft();
    }

    private void RefreshQuestionNumbers()
    {
        foreach (var view in uiRoot.Views)
        {
            view.filterQuestions.GetComponentInChildren<Text>().text = questionFilter switch
            {
                QuestionFilter.Unanswered => "仅看未答",
                QuestionFilter.Review => "仅看待复查",
                _ => "全部题目"
            };
            view.questionNumbers.Clear();
            for (var index = 0; index < examSession.Questions.Length; index++)
            {
                var question = examSession.Questions[index];
                var answered = IsAnswered(question);
                var marked = reviewQuestions.Contains(question.id);
                if ((questionFilter == QuestionFilter.Unanswered && answered) ||
                    (questionFilter == QuestionFilter.Review && !marked)) continue;
                var target = index;
                var label = $"{index + 1:00}  {(answered ? "已答" : "未答")}{(marked ? " · 复查" : "")}";
                view.questionNumbers.Add(label, "", index == examSession.QuestionIndex ? "当前" : "选择", () =>
                {
                    if (submitting || view.submitDialog.activeInHierarchy) return;
                    view.CloseQuestionDrawer();
                    GoToQuestion(target);
                });
            }
        }
    }

    private static string JudgeLabel(string status) => status switch
    {
        "Accepted" => "通过", "Partial" => "部分通过", "Pending" => "等待评测",
        "CompileError" => "编译错误", "WrongAnswer" => "答案错误", "RuntimeError" => "运行错误",
        "TimeLimit" => "超时", "MemoryLimit" => "内存超限", "OutputLimit" => "输出超限",
        "SystemError" => "评测系统错误", _ => "未作答"
    };

    private static string ScoringModeLabel(string mode) => mode switch
    {
        "Automatic" => "自动评分",
        "Manual" => "人工评分",
        "Mixed" => "混合评分",
        _ => "旧版评测"
    };

    [Serializable] internal sealed class DefinitionDto { public string[] acceptedAnswers; public ProgramTestDto[] testCases; public string scoringMode; }
    [Serializable] internal sealed class ProgramTestDto { public string input = "", expectedOutput = ""; }
    [Serializable] private sealed class PracticeExplanationRequest { public string practiceExplanation; }
    [Serializable] private sealed class PracticeMetadataRequest { public string topic, visibility, source, template; public int difficulty; }
    [Serializable] private sealed class CaseResultDto { public int number, points; public string status; }
}
