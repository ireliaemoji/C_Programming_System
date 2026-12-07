using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.EventSystems;

public enum UiLayoutMode { Desktop, Mobile }

public sealed class UiRoot : MonoBehaviour
{
    [SerializeField] private Canvas rootCanvas;
    [SerializeField] private CanvasScaler scaler;
    [SerializeField] private UiAssets assets;
    [SerializeField] private UiSafeArea safeArea;
    [SerializeField] private UiLayoutView view;
    [SerializeField] private UiLayoutMode layoutMode;

    private UiLayoutView[] views;
    private UiRoot alternateExamRoot;
    private bool showingAlternateExam;

    public Canvas Canvas => rootCanvas;
    public UiAssets Assets => assets;
    public UiLayoutView View => showingAlternateExam ? alternateExamRoot.view : view;
    public UiLayoutMode LayoutMode => showingAlternateExam ? alternateExamRoot.layoutMode : layoutMode;
    public IReadOnlyList<UiLayoutView> Views => views ??= new[] { View };

    private void Awake()
    {
        if (layoutMode == UiLayoutMode.Mobile && Application.isMobilePlatform)
            Screen.orientation = ScreenOrientation.Portrait;

        scaler.referenceResolution = layoutMode == UiLayoutMode.Mobile
            ? UiTheme.MobileReferenceResolution : UiTheme.DesktopReferenceResolution;
        scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.Expand;
        safeArea.Apply();
        view.GetComponent<UiDesignFit>().Apply();
    }

    public void Show(UiPage page, bool teacher, string username)
    {
        if (page != UiPage.Exam) UseAlternateExam(false);
        View.Show(page, teacher, username, teacher ? assets.TeacherAvatar : assets.StudentAvatar);
    }

    public UiLayoutView AddAlternateExam(UiRoot prefab)
    {
        if (prefab == null || prefab.layoutMode == layoutMode) return null;
        var staging = new GameObject("Inactive layout staging");
        staging.SetActive(false);
        alternateExamRoot = Instantiate(prefab, staging.transform, false);
        alternateExamRoot.gameObject.SetActive(false);
        foreach (var events in alternateExamRoot.GetComponentsInChildren<EventSystem>(true))
            events.gameObject.SetActive(false);
        alternateExamRoot.transform.SetParent(transform.parent, false);
        Destroy(staging);
        return alternateExamRoot.view;
    }

    internal static UiLayoutMode ChooseExamLayout(float width, float height, UiLayoutMode current)
    {
        if (width <= 0 || height <= 0) return current;
        var referenceWidth = width * 900f / height;
        if (referenceWidth < 1120f) return UiLayoutMode.Mobile;
        if (referenceWidth > 1200f) return UiLayoutMode.Desktop;
        return current;
    }

    public bool FitExamToWindow(Rect available)
    {
        if (alternateExamRoot == null) return false;
        return UseAlternateExam(ChooseExamLayout(available.width, available.height, LayoutMode) != layoutMode);
    }

    private bool UseAlternateExam(bool alternate)
    {
        if (alternate == showingAlternateExam) return false;
        var status = View.status.text;
        View.examAnswerText.DeactivateInputField();
        showingAlternateExam = alternate;
        views = null;
        alternateExamRoot.gameObject.SetActive(alternate);
        view.gameObject.SetActive(!alternate);
        rootCanvas.enabled = !alternate;
        View.status.text = status;
        return true;
    }

    public void SetStatus(string value) => View.status.text = value;
}
