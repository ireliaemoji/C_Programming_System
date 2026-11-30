using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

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

    public Canvas Canvas => rootCanvas;
    public UiAssets Assets => assets;
    public UiLayoutView View => view;
    public UiLayoutMode LayoutMode => layoutMode;
    public IReadOnlyList<UiLayoutView> Views => views ??= new[] { view };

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
        view.Show(page, teacher, username, teacher ? assets.TeacherAvatar : assets.StudentAvatar);
    }

    public void SetStatus(string value) => view.status.text = value;
}
