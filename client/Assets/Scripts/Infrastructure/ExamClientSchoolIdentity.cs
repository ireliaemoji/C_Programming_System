using UnityEngine.UI;

public sealed partial class ExamClientDemo
{
    private SchoolAccessPresenter schoolAccess;

    private void BindSchoolIdentity(UiLayoutView view)
    {
        schoolAccess = new SchoolAccessPresenter(view, (path, json, method, success, failure, showError) =>
            Send(path, json, method, token, success, failure, showError),
            request => StartCoroutine(request), SetStatus,
            () => QueueUi(() => { if (role == "Teacher") ShowTeacherHome(); else ShowStudentHome(); }),
            () => { role = "Teacher"; ShowTeacherHome(); });
        var shortcut = view.shortcuts[2];
        shortcut.GetComponentInChildren<Text>().text = "学校身份";
        shortcut.onClick.AddListener(() => QueueUi(() => OpenSchoolAccess(false)));
    }

    private void OpenTeacherInvite() => OpenSchoolAccess(true);

    private void OpenSchoolAccess(bool invite)
    {
        if (accounts.Busy || sessionEnding || (role != "Student" && (!invite || role != "Teacher"))) return;
        ShowPage(UiPage.Login);
        uiRoot.View.loginCard.SetActive(false);
        uiRoot.View.accountCard.SetActive(false);
        schoolAccess.Open(invite);
    }
}
