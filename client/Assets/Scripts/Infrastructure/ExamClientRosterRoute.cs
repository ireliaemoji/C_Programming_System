public sealed partial class ExamClientDemo
{
    private SchoolRosterPresenter schoolRosterPresenter;

    private void BindSchoolRoster(UiLayoutView view)
    {
        var api = new SchoolRosterApi((path, json, success, failure) =>
            Send(path, json, "POST", token, success, failure, showError: false));
        schoolRosterPresenter = new SchoolRosterPresenter(view.schoolRoster, api,
            request => StartCoroutine(request), () => QueueUi(() => ShowPage(UiPage.Classes)));
        view.openSchoolRoster.onClick.AddListener(() => QueueUi(() =>
        {
            if (role != "Teacher" || sessionEnding) return;
            ShowPage(UiPage.SchoolRoster);
            schoolRosterPresenter.Enter();
        }));
    }
}
