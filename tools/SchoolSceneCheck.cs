#if UNITY_EDITOR
using System;
using System.IO;
using System.Threading.Tasks;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Networking;
using UnityEngine.UI;

internal static partial class ExamEndpoint
{
    internal static void TestNetwork(bool online) =>
        cached = Environment.GetEnvironmentVariable(online ? "TEST_URL" : "TEST_OFFLINE");
}

public sealed partial class ExamClientDemo
{
    public static void RunSchoolScene()
    {
        EditorSceneManager.OpenScene("Assets/Scenes/" + Environment.GetEnvironmentVariable("TEST_SCENE") + ".unity");
        EditorApplication.EnterPlaymode();
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static async void RunSchoolChecks()
    {
        string Env(string name) => Environment.GetEnvironmentVariable(name);
        if (Env("TEST_SCENE") == null) return;
        void Check(bool ok, string step) { if (!ok) throw new Exception(step); }
        async Task Until(Func<bool> ready, string step)
        {
            var end = DateTime.UtcNow.AddSeconds(18);
            while (!ready())
            {
                Check(DateTime.UtcNow < end, step);
                await Task.Delay(50);
            }
        }
        void Click(Button button)
        {
            Check(button.isActiveAndEnabled && button.IsInteractable(), "disabled " + button.name);
            button.onClick.Invoke();
        }
        try
        {
            ExamEndpoint.TestNetwork(true);
            await Task.Delay(500);
            var c = FindObjectOfType<ExamClientDemo>();
            var v = c.uiRoot.View;
            var p = v.practice;
            async Task Login(string user, string pass, UiPage home)
            {
                v.username.text = user;
                v.password.text = pass;
                Click(v.login);
                await Until(() => c.currentPage == home, "login " + user);
                await Task.Delay(500);
            }
            async Task Share(bool enable)
            {
                using var req = UnityWebRequest.Put(Env("TEST_URL")+Env("TEST_SHARE"),
                    Env(enable ? "TEST_GRANT" : "TEST_REVOKE"));
                req.SetRequestHeader("Content-Type","application/json");
                req.SetRequestHeader("Authorization","Bearer "+Env("TEST_TEACHER"));
                var op = req.SendWebRequest();
                await Until(() => op.isDone, "share request");
                Check(req.responseCode == 204, "share status "+req.responseCode);
            }
            async Task Download()
            {
                Click(c.downloadPracticePack);
                await Until(() => c.practicePhase == PracticePhase.History, "history");
                Click(p.retry);
                await Until(() => c.activeClassPack != null && !c.downloadingPracticePack, "download");
                Check(File.Exists(c.classPackPath) && p.stem.text.Contains("Sample"), "visible pack");
            }
            await Login("publisher","teacher123",UiPage.TeacherHome);
            Click(v.navigationButtons[5]);
            await Until(() => c.currentPage == UiPage.Settings && v.logout.isActiveAndEnabled, "settings");
            Click(v.logout);
            await Until(() => c.currentPage == UiPage.Login && c.token == null, "logout");
            await Login("student","student123",UiPage.StudentHome);
            Check(!File.Exists(c.classPackPath), "unexpected cached pack on startup");
            Click(v.shortcuts[1]);
            await Until(() => c.currentPage == UiPage.Practice && c.practicePhase == PracticePhase.Selecting, "practice");
            await Download();
            ExamEndpoint.TestNetwork(false);
            Click(p.home);
            await Until(() => c.currentPage == UiPage.StudentHome, "leave practice");
            Click(v.shortcuts[1]);
            await Until(() => c.activeClassPack != null && c.practicePhase == PracticePhase.Selecting, "offline fallback");
            await Share(false);
            Click(p.options[0]);
            Click(p.confirm);
            await Until(() => c.practicePhase == PracticePhase.Correct, "offline answer");
            ExamEndpoint.TestNetwork(true);
            c.nextClassPackCheck = 0;
            await Until(() => c.practicePhase == PracticePhase.Unavailable, "revoke refresh");
            Check(!File.Exists(c.classPackPath) && c.activeClassPack == null && c.practiceGroup.Length == 0 &&
                  c.practicePool.Length == 0 && !p.stem.text.Contains("Sample") && !p.options[0].gameObject.activeInHierarchy,
                  "revoked data visible");
            await Share(true);
            await Download();
            c.activeClassPack.expiresAtUnix = 0;
            await Until(() => c.activeClassPack == null && c.practicePhase == PracticePhase.Unavailable, "expiry");
            await Download();
            await Share(false);
            c.nextClassPackCheck = 0;
            await Until(() => c.practicePhase == PracticePhase.Unavailable && !File.Exists(c.classPackPath), "final revoke");
            Debug.Log("SchoolScene PASS " + Env("TEST_SCENE"));
            EditorApplication.Exit(0);
        }
        catch (Exception error)
        {
            Debug.LogException(error);
            EditorApplication.Exit(1);
        }
    }
}
#endif
