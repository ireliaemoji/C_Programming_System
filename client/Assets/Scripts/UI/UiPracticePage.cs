using UnityEngine;
using UnityEngine.UI;

public sealed class UiPracticePage : MonoBehaviour
{
    public Text progress, stem, feedback;
    public Button[] options;
    public Text[] optionLabels;
    public Button confirm, retry, next, home;
    public Text confirmLabel, retryLabel, nextLabel;
    public Button review;
    public Text reviewLabel, details;
    public ScrollRect detailsScroll;
}
