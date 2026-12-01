using System;
using System.Collections;
using UnityEngine;
using UnityEngine.UI;

internal sealed class SchoolAccessPresenter
{
    internal delegate IEnumerator SendRequest(string path, string json, string method,
        Action<string> success, Action<long> failure, bool showError);

    private readonly SchoolAccessView view;
    private readonly SendRequest send;
    private readonly Action<IEnumerator> run;
    private readonly Action<string> setTitle, setStatus;
    private readonly Action back, teacherAuthorized;
    private int version;
    internal bool Active { get; private set; }
    private const string SchoolIdentityPath = "/api/student/school-identity";
    private bool teacherInviteForm, busy;
    private bool classMembershipForm;
    private bool schoolIdentityBound;
    private const string ClassMembershipPath = "/api/student/class-membership";
    private bool schoolPreviewReady;


    internal SchoolAccessPresenter(UiLayoutView layout, SendRequest send, Action<IEnumerator> run,
        Action<string> setStatus, Action back, Action teacherAuthorized)
    {
        view = new SchoolAccessView(layout);
        this.send = send;
        this.run = run;
        setTitle = value => layout.title.text = value;
        this.setStatus = setStatus;
        this.back = back;
        this.teacherAuthorized = teacherAuthorized;
        view.accountBack.onClick.AddListener(() => { if (!busy) this.back(); });
        view.accountUsername.onValueChanged.AddListener(_ => InvalidateSchoolPreview(view));
        view.accountPassword.onValueChanged.AddListener(_ => InvalidateSchoolPreview(view));
        view.accountSendCode.onClick.AddListener(() => run(HandleSchoolPreview(view)));
        view.accountConfirm.onClick.AddListener(() => run(teacherInviteForm ? RedeemTeacherInvite(view) :
            classMembershipForm ? SubmitClassCode(view, true) : ActivateSchoolIdentity(view, true)));
    }

    internal void Open(bool invite)
    {
        Exit();
        version++;
        Active = true;
        teacherInviteForm = invite;
        view.Root.SetActive(true);
        view.accountBack.GetComponentInChildren<Text>().text = "返回首页";
        view.accountUsername.transform.parent.gameObject.SetActive(!invite);
        view.accountPassword.transform.parent.gameObject.SetActive(true);
        view.accountPassword.contentType = InputField.ContentType.Password;
        view.accountSendCode.gameObject.SetActive(!invite);
        view.accountSendLabel.text = "核对身份";
        view.accountConfirmLabel.text = invite ? "兑换邀请码" : "确认绑定";
        view.accountConfirm.interactable = invite;
        SetFieldLabel(view.accountUsername, "学号");
        SetFieldLabel(view.accountPassword, invite ? "教师邀请码" : "激活码");
        view.accountTitle.text = invite ? "教师学校授权" : "绑定学校身份";
        setTitle(invite ? "教师学校授权" : "学校身份");
        SetStatus(invite ? "请输入学校发放给当前账号的邀请码。" : "请输入学号和学校发放的激活码。");
        if (!invite) run(LoadSchoolIdentity(view));
    }

    internal void Exit()
    {
        version++;
        Active = busy = teacherInviteForm = classMembershipForm = schoolIdentityBound = schoolPreviewReady = false;
        view.accountUsername.SetTextWithoutNotify("");
        view.accountPassword.SetTextWithoutNotify("");
        view.Root.SetActive(false);
    }

    private IEnumerator Request(string path, string json, string method,
        Action<string> success, Action<long> failure = null, bool showError = false)
    {
        var activeVersion = version;
        yield return send(path, json, method, value =>
        {
            if (Active && version == activeVersion) success(value);
        }, code =>
        {
            if (Active && version == activeVersion) failure?.Invoke(code);
        }, showError);
    }

    private void SetStatus(string value) => setStatus(value);

    private IEnumerator RedeemTeacherInvite(SchoolAccessView view)
    {
        if (busy) yield break;
        var inviteCode = view.accountPassword.text.Trim();
        if (string.IsNullOrEmpty(inviteCode))
        {
            SetStatus("请输入教师邀请码。");
            yield break;
        }

        var activeAtStart = version;
        busy = true;
        yield return Request("/api/teacher-school/redeem", JsonUtility.ToJson(new TeacherInviteRequest { inviteCode = inviteCode }),
            "POST", response =>
            {
                var school = JsonUtility.FromJson<SchoolIdentitySummary>(response).school;
                busy = false;
                Exit();
                teacherAuthorized();
                SetStatus($"已获得 {school} 的教师授权。");
            }, code =>
            {
                if (code == 400) SetStatus("邀请码无效，或当前账号不符合兑换条件。");
                else if (code == 429) SetStatus("尝试过于频繁，请稍后再试。");
                else if (code != 401) SetStatus("教师授权请求失败，请重试。");
            }, showError: false);
        if (activeAtStart == version) busy = false;
    }

    private IEnumerator LoadSchoolIdentity(SchoolAccessView view)
    {
        var activeAtStart = version;
        busy = true;
        yield return Request(SchoolIdentityPath, null, "GET", response =>
        {
            var identity = JsonUtility.FromJson<SchoolIdentityState>(response)?.identity;
            if (identity != null && !string.IsNullOrEmpty(identity.school)) ShowBoundIdentity(view, identity);
        });
        if (activeAtStart == version) busy = false;
    }

    private static void SetFieldLabel(InputField field, string label)
    {
        if (field.transform.parent.Find("Caption") is Transform caption)
            caption.GetComponent<Text>().text = label;
        if (field.placeholder is Text placeholder) placeholder.text = label;
    }

    private void InvalidateSchoolPreview(SchoolAccessView view)
    {
        if (!Active || !schoolPreviewReady) return;
        schoolPreviewReady = false;
        view.accountConfirm.interactable = false;
        SetStatus("输入已更改，请重新核对身份。");
    }

    private IEnumerator HandleSchoolPreview(SchoolAccessView view)
    {
        if (schoolIdentityBound && !classMembershipForm)
            yield return OpenClassMembership(view);
        else if (classMembershipForm)
            yield return SubmitClassCode(view, false);
        else
            yield return ActivateSchoolIdentity(view, false);
    }

    private IEnumerator OpenClassMembership(SchoolAccessView view)
    {
        if (busy) yield break;
        classMembershipForm = true;
        setTitle("我的班级");
        view.accountTitle.text = "我的班级";
        view.accountPassword.SetTextWithoutNotify("");
        SetFieldLabel(view.accountPassword, "班级码");
        view.accountPassword.contentType = InputField.ContentType.Standard;
        view.accountPassword.transform.parent.gameObject.SetActive(true);
        view.accountSendLabel.text = "预览班级";
        view.accountConfirmLabel.text = "确认加入";
        view.accountConfirm.interactable = false;
        SetStatus("输入老师提供的班级码。");

        var activeAtStart = version;
        busy = true;
        yield return Request(ClassMembershipPath, null, "GET", response =>
        {
            var current = JsonUtility.FromJson<ClassMembershipState>(response)?.membership;
            if (current != null && current.id > 0) ShowCurrentClass(view, current);
        }, code =>
        {
            if (code == 409) SetStatus("已有多条课程班记录，请联系学校核对。");
            else if (code != 401) SetStatus("暂时无法查询当前班级。");
        }, showError: false);
        if (activeAtStart == version) busy = false;
    }

    private IEnumerator SubmitClassCode(SchoolAccessView view, bool confirm)
    {
        if (busy || (confirm && !schoolPreviewReady)) yield break;
        var joinCode = view.accountPassword.text.Trim();
        if (string.IsNullOrEmpty(joinCode))
        {
            SetStatus("请输入班级码。");
            yield break;
        }

        var activeAtStart = version;
        busy = true;
        yield return Request(ClassMembershipPath + (confirm ? "/confirm" : "/preview"),
            JsonUtility.ToJson(new ClassCodeRequest { joinCode = joinCode }), "POST", response =>
            {
                var item = JsonUtility.FromJson<ClassMembershipState>(response)?.membership;
                if (item == null || item.id <= 0) return;
                if (confirm) ShowCurrentClass(view, item);
                else if (joinCode == view.accountPassword.text.Trim())
                {
                    schoolPreviewReady = true;
                    view.accountConfirm.interactable = true;
                    SetStatus($"请核对 {item.name} · {item.teacher} 老师 · {item.school}，然后确认加入。");
                }
            }, code =>
            {
                if (code == 401) return;
                schoolPreviewReady = false;
                view.accountConfirm.interactable = false;
                SetStatus(code switch
                {
                    400 => "无法加入，请核对班级码、学校身份和班级开放状态。",
                    409 => "已有课程班记录，请重新打开我的班级或联系学校。",
                    429 => "尝试过于频繁，请稍后再试。",
                    _ => "班级请求失败，请重试。"
                });
            }, showError: false);
        if (activeAtStart == version) busy = false;
    }

    private void ShowCurrentClass(SchoolAccessView view, StudentClassMembership item)
    {
        schoolPreviewReady = false;
        view.accountPassword.SetTextWithoutNotify("");
        view.accountPassword.transform.parent.gameObject.SetActive(false);
        view.accountSendCode.gameObject.SetActive(false);
        view.accountConfirm.interactable = false;
        view.accountTitle.text = item.isOpen ? "当前课程班" : "当前课程班已关闭";
        SetStatus($"{item.name} · {item.teacher} 老师 · {item.school}");
    }

    private IEnumerator ActivateSchoolIdentity(SchoolAccessView view, bool confirm)
    {
        if (busy || (confirm && !schoolPreviewReady)) yield break;
        var request = new SchoolActivation
        {
            studentNumber = view.accountUsername.text,
            activationCode = view.accountPassword.text
        };
        if (string.IsNullOrWhiteSpace(request.studentNumber) || string.IsNullOrWhiteSpace(request.activationCode))
        {
            SetStatus("请输入学号和激活码。");
            yield break;
        }

        var activeAtStart = version;
        busy = true;
        var path = SchoolIdentityPath + (confirm ? "/confirm" : "/preview");
        yield return Request(path, JsonUtility.ToJson(request), "POST", response =>
        {
            var identity = JsonUtility.FromJson<SchoolIdentitySummary>(response);
            if (confirm) ShowBoundIdentity(view, identity);
            else if (request.studentNumber == view.accountUsername.text && request.activationCode == view.accountPassword.text)
            {
                schoolPreviewReady = true;
                view.accountConfirm.interactable = true;
                SetStatus($"请核对 {identity.school} · {identity.studentName} · {identity.studentNumber}，然后确认绑定。");
            }
        }, code =>
        {
            if (code == 400)
            {
                schoolPreviewReady = false;
                view.accountConfirm.interactable = false;
                SetStatus("无法激活，请检查学号、激活码和当前账号，或联系学校管理员。");
            }
            else if (code == 429) SetStatus("尝试过于频繁，请稍后再试。");
            else if (code != 401) SetStatus("学校身份请求失败，请重试。");
        }, showError: false);
        if (activeAtStart == version) busy = false;
    }

    private void ShowBoundIdentity(SchoolAccessView view, SchoolIdentitySummary identity)
    {
        schoolPreviewReady = false;
        view.accountUsername.SetTextWithoutNotify("");
        view.accountPassword.SetTextWithoutNotify("");
        view.accountUsername.transform.parent.gameObject.SetActive(false);
        view.accountPassword.transform.parent.gameObject.SetActive(false);
        schoolIdentityBound = true;
        view.accountSendCode.gameObject.SetActive(true);
        view.accountSendLabel.text = "我的班级";
        view.accountConfirm.interactable = false;
        view.accountTitle.text = "学校身份已绑定";
        SetStatus($"{identity.school} · {identity.studentName} · {identity.studentNumber}");
    }

    [Serializable] private sealed class ClassCodeRequest { public string joinCode; }
    [Serializable] private sealed class StudentClassMembership { public long id; public string name, school, teacher; public bool isOpen; }
    [Serializable] private sealed class ClassMembershipState { public StudentClassMembership membership; }
    [Serializable] private sealed class TeacherInviteRequest { public string inviteCode; }
    [Serializable] private sealed class SchoolActivation { public string studentNumber, activationCode; }
    [Serializable] private sealed class SchoolIdentitySummary { public string school, studentNumber, studentName; }
    [Serializable] private sealed class SchoolIdentityState { public SchoolIdentitySummary identity; }
}
