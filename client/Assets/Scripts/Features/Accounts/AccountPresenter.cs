using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;

internal sealed class AccountPresenter
{
    internal delegate IEnumerator SendRequest(string path, string json, Action<string> success, Action<long> failure = null);
    private readonly UiLayoutView view;
    private readonly IReadOnlyList<UiLayoutView> views;
    private readonly SendRequest send;
    private readonly Action<string> setStatus;
    private readonly Action<AuthDto> authenticated;
    private bool resetPassword, emailCodeRequested;
    private Action deletionBack;
    private Action<string> deletionSubmit;
    internal bool Busy { get; private set; }

    internal AccountPresenter(UiRoot root, SendRequest send, Action<IEnumerator> run, Action<string> setStatus, Action<AuthDto> authenticated)
    {
        view = root.View;
        views = root.Views;
        this.send = send;
        this.setStatus = setStatus;
        this.authenticated = authenticated;
        view.login.onClick.AddListener(() => run(Login()));
        view.register.onClick.AddListener(() => ShowAccountForm(reset: false));
        view.forgotPassword.onClick.AddListener(() => ShowAccountForm(reset: true));
        view.accountBack.onClick.AddListener(() =>
        {
            if (deletionBack == null) ShowAccountForm(reset: false, visible: false);
            else
            {
                var back = deletionBack;
                ShowAccountForm(reset: false, visible: false);
                back();
            }
        });
        view.accountSendCode.onClick.AddListener(() => run(RequestEmailCode(view)));
        view.accountConfirm.onClick.AddListener(() =>
        {
            if (deletionSubmit == null) run(ConfirmEmailCode(view));
            else deletionSubmit(view.accountPassword.text);
        });
    }

    internal void Reset()
    {
        Busy = false;
        ShowAccountForm(reset: false, visible: false);
    }

    private IEnumerator Login()
    {
        if (Busy) yield break;
        Busy = true;
        var credentials = new AccountRequest { username = view.username.text, password = view.password.text };
        yield return send("/api/auth/login", JsonUtility.ToJson(credentials), response =>
        {
            var auth = JsonUtility.FromJson<AuthDto>(response);
            foreach (var layout in views) layout.password.SetTextWithoutNotify("");
            setStatus($"已登录：{auth.username}（{auth.role}）");
            authenticated(auth);
        }, code =>
        {
            if (code == 401) setStatus("用户名或密码错误。");
            if (code == 409)
            {
                Busy = false;
                ShowAccountForm(reset: false, verification: true);
                setStatus("请填写注册邮箱，再获取或输入验证码。");
            }
        });
        Busy = false;
    }

    internal void ShowAccountForm(bool reset, bool visible = true, bool verification = false)
    {
        if (Busy) return;
        deletionBack = null;
        deletionSubmit = null;
        resetPassword = reset;
        emailCodeRequested = verification;
        foreach (var view in views)
        {
            view.loginCard.SetActive(!visible);
            view.accountCard.SetActive(visible);
            view.accountUsername.SetTextWithoutNotify("");
            view.accountEmail.SetTextWithoutNotify("");
            view.accountPassword.SetTextWithoutNotify("");
            view.accountCode.SetTextWithoutNotify("");
            view.accountEmail.transform.parent.gameObject.SetActive(true);
            view.accountCode.transform.parent.gameObject.SetActive(true);
            view.accountSendCode.gameObject.SetActive(true);
        }
        UpdateAccountForm();
        setStatus(!visible ? "请输入账号和密码。" : reset ? "填写已验证的邮箱。" : "填写账号、密码和邮箱。");
    }

    internal void ShowDeletionForm(string title, bool pending, Action back, Action<string> submit)
    {
        ShowAccountForm(false);
        deletionBack = back;
        deletionSubmit = submit;
        view.accountTitle.text = title;
        view.accountUsername.transform.parent.gameObject.SetActive(false);
        view.accountEmail.transform.parent.gameObject.SetActive(false);
        view.accountCode.transform.parent.gameObject.SetActive(false);
        view.accountPassword.transform.parent.gameObject.SetActive(!pending);
        view.accountSendCode.gameObject.SetActive(false);
        view.accountConfirm.interactable = !pending;
        view.accountConfirmLabel.text = "提交删除申请";
        setStatus(pending ? "处理进度见当前页面。" : "请输入当前密码。提交后由管理员核对数据保留范围。");
    }

    private void UpdateAccountForm()
    {
        foreach (var view in views)
        {
            view.accountTitle.text = resetPassword ? "找回密码" : emailCodeRequested ? "验证注册邮箱" : "注册学生账号";
            view.accountUsername.transform.parent.gameObject.SetActive(!resetPassword && !emailCodeRequested);
            view.accountPassword.transform.parent.gameObject.SetActive(!emailCodeRequested || resetPassword);
            view.accountSendLabel.text = resetPassword || emailCodeRequested ? "获取验证码" : "注册并发送";
            view.accountConfirmLabel.text = resetPassword ? "重置密码" : "验证邮箱";
            view.accountConfirm.interactable = resetPassword || emailCodeRequested;
        }
    }

    private IEnumerator RequestEmailCode(UiLayoutView view)
    {
        if (Busy) yield break;
        Busy = true;
        var email = view.accountEmail.text.Trim();
        if (!resetPassword && !emailCodeRequested)
        {
            var request = new AccountRequest { username = view.accountUsername.text, password = view.accountPassword.text, email = email };
            yield return send("/api/auth/register", JsonUtility.ToJson(request), _ =>
            {
                emailCodeRequested = true;
                UpdateAccountForm();
                foreach (var layout in views) layout.accountPassword.SetTextWithoutNotify("");
                setStatus("请查看邮箱中的验证码。");
            });
        }
        else
        {
            var request = new AccountRequest { email = email, purpose = resetPassword ? "reset" : "verify" };
            yield return send("/api/auth/email-code", JsonUtility.ToJson(request),
                _ => setStatus("若邮箱符合条件，请查看邮箱中的验证码。"));
        }
        Busy = false;
    }

    private IEnumerator ConfirmEmailCode(UiLayoutView view)
    {
        if (Busy) yield break;
        Busy = true;
        var request = new AccountRequest { email = view.accountEmail.text, code = view.accountCode.text, newPassword = view.accountPassword.text };
        var path = resetPassword ? "/api/auth/reset-password" : "/api/auth/verify-email";
        yield return send(path, JsonUtility.ToJson(request), _ =>
        {
            Busy = false;
            ShowAccountForm(reset: false, visible: false);
            setStatus("操作成功，请登录。");
        });
        Busy = false;
    }

    [Serializable] private sealed class AccountRequest { public string username, password, email, purpose, code, newPassword; }
    [Serializable] internal sealed class AuthDto { public string token; public string username; public string role; public long userId; }
}
