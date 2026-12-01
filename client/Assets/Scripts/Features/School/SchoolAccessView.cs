using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

internal sealed class SchoolAccessView
{
    internal GameObject Root { get; }
    internal InputField accountUsername { get; }
    internal InputField accountPassword { get; }
    internal Text accountTitle { get; }
    internal Text accountSendLabel { get; }
    internal Text accountConfirmLabel { get; }
    internal Button accountSendCode { get; }
    internal Button accountConfirm { get; }
    internal Button accountBack { get; }

    internal SchoolAccessView(UiLayoutView layout)
    {
        var template = layout.accountCard.transform;
        Root = Object.Instantiate(layout.accountCard, template.parent, false);
        Root.name = "SchoolAccessCard";
        Root.SetActive(false);
        accountUsername = Find(layout.accountUsername, template);
        accountPassword = Find(layout.accountPassword, template);
        accountTitle = Find(layout.accountTitle, template);
        accountSendLabel = Find(layout.accountSendLabel, template);
        accountConfirmLabel = Find(layout.accountConfirmLabel, template);
        accountSendCode = Find(layout.accountSendCode, template);
        accountConfirm = Find(layout.accountConfirm, template);
        accountBack = Find(layout.accountBack, template);
        Find(layout.accountEmail, template).transform.parent.gameObject.SetActive(false);
        Find(layout.accountCode, template).transform.parent.gameObject.SetActive(false);
    }

    private T Find<T>(T original, Transform template) where T : Component
    {
        var childIndices = new Stack<int>();
        var node = original.transform;
        while (node != template)
        {
            childIndices.Push(node.GetSiblingIndex());
            node = node.parent;
        }
        node = Root.transform;
        while (childIndices.Count != 0) node = node.GetChild(childIndices.Pop());
        return node.GetComponent<T>();
    }
}
