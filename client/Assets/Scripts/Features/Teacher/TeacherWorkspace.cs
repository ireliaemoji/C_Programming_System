using System;
using System.Collections.Generic;

internal sealed class TeacherWorkspace
{
    private readonly Dictionary<UiPage, int> loads = new();
    private int nextLoad;
    internal ClassDto[] Classes { get; set; } = Array.Empty<ClassDto>();
    internal QuestionDto[] Questions { get; set; } = Array.Empty<QuestionDto>();
    internal TeacherExamDto[] Exams { get; set; } = Array.Empty<TeacherExamDto>();
    internal long SelectedClassId { get; set; }
    internal bool ApplySelectedClassOnPublish { get; set; }

    internal int BeginLoad(UiPage target) => loads[target] = ++nextLoad;

    internal bool IsCurrentLoad(UiPage target, int load) =>
        loads.TryGetValue(target, out var current) && current == load;

    internal void Clear()
    {
        Classes = Array.Empty<ClassDto>();
        Questions = Array.Empty<QuestionDto>();
        Exams = Array.Empty<TeacherExamDto>();
        SelectedClassId = 0;
        ApplySelectedClassOnPublish = false;
        loads.Clear();
    }
}

[Serializable] internal sealed class QuestionDto { public long id, sharedSchoolId, sharedClassId; public string stem, questionType, visibility, practiceExplanation, practiceTopic, source, template; public int points, practiceDifficulty; public bool isPublished, canEdit; public ExamClientDemo.DefinitionDto definition; }
[Serializable] internal sealed class ClassDto { public long id; public string name, school, joinCode; public int memberCount; public bool isOpen; }
[Serializable] internal sealed class TeacherExamDto { public long id; public string title; public int questionCount; public int assignmentCount; public string endAt; public bool gradesPublished; public bool hasEnded; public bool isVoided; }
[Serializable] internal sealed class QuestionEnvelope { public QuestionDto[] items; }
[Serializable] internal sealed class ClassEnvelope { public ClassDto[] items; }
[Serializable] internal sealed class TeacherExamEnvelope { public TeacherExamDto[] items; }
