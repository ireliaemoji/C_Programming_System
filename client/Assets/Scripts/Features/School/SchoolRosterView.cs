using System;
using UnityEngine;
using UnityEngine.UI;

public sealed class SchoolRosterView : MonoBehaviour
{
    [SerializeField] private Button import, reissue, correct, preview, confirm, back;
    [SerializeField] private InputField csv, output;
    [SerializeField] private Text message, outputTitle, previewLabel, confirmLabel;

    internal event Action<string> ModeChanged;
    internal event Action InputChanged, Preview, Confirm, Back;
    internal string Csv => csv.text;

    private void Awake()
    {
        import.onClick.AddListener(() => ModeChanged?.Invoke("import"));
        reissue.onClick.AddListener(() => ModeChanged?.Invoke("reissue"));
        correct.onClick.AddListener(() => ModeChanged?.Invoke("correct"));
        csv.onValueChanged.AddListener(_ => InputChanged?.Invoke());
        preview.onClick.AddListener(() => Preview?.Invoke());
        confirm.onClick.AddListener(() => Confirm?.Invoke());
        back.onClick.AddListener(() => Back?.Invoke());
    }

    internal void ClearInput() => csv.SetTextWithoutNotify("");
    internal void CopyOutput() => GUIUtility.systemCopyBuffer = output.text;

    internal void Render(string mode, bool busy, bool canConfirm, bool issued, string detail, string status)
    {
        import.interactable = !busy && !issued && mode != "import";
        reissue.interactable = !busy && !issued && mode != "reissue";
        correct.interactable = !busy && !issued && mode != "correct";
        csv.interactable = !busy && !issued;
        preview.interactable = !busy;
        confirm.interactable = !busy && (canConfirm || issued);
        back.interactable = !busy;
        outputTitle.text = issued ? "学号与激活码" : "预览结果";
        output.SetTextWithoutNotify(detail);
        previewLabel.text = issued ? "处理另一份名单" : "预览名单";
        confirmLabel.text = issued ? "复制发码清单" : "确认发码";
        message.text = status;
    }
}
