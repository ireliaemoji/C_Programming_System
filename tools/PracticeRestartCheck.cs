#if UNITY_EDITOR
using System;
using System.Collections;
using System.IO;
using UnityEditor;
using UnityEngine;

public sealed partial class ExamClientDemo
{
    // Run only in the isolated copy created by test-practice-restart.py.
    public static async void VerifyPracticeRestart()
    {
        try
        {
            string Env(string name) => Environment.GetEnvironmentVariable(name) ?? throw new Exception(name);
            void Check(bool ok, string step) { if (!ok) throw new Exception(step); }
            var go = new GameObject("PracticeRestart");
            go.SetActive(false);
            var client = go.AddComponent<ExamClientDemo>();
            client.baseUrl = "http://127.0.0.1:" + int.Parse(Env("TEST_PORT"));
            client.token = Env("TEST_TOKEN");
            client.role = "Student";
            var user = long.Parse(Env("TEST_USER"));
            var id = Env("TEST_SUBMISSION");
            var offline = Env("TEST_PHASE") == "offline";
            client.OpenPracticeSync(user);
            var path = client.practiceSyncPath;
            Check(path != null, "queue unavailable");
            if (offline)
            {
                Check(!File.Exists(path), "existing queue");
                client.pendingPractice.Add(new PendingPracticeAnswer {
                    questionId = long.Parse(Env("TEST_QUESTION")), answer = "42", submissionId = id
                });
                Check(client.SavePracticeSync(), "write");
            }
            else
            {
                Check(client.pendingPractice.Count == 1 && client.pendingPractice[0].submissionId == id, "restart");
                client.OpenPracticeSync(user);
                Check(client.pendingPractice.Count == 1, "duplicate open");
                client.OpenPracticeSync(long.Parse(Env("TEST_OTHER")));
                Check(client.pendingPractice.Count == 0 && client.practiceSyncPath != path, "account isolation");
                client.OpenPracticeSync(user);
                Check(client.pendingPractice.Count == 1 && client.pendingPractice[0].answer == "42", "return");
            }
            async System.Threading.Tasks.Task Run(IEnumerator routine)
            {
                while (routine.MoveNext())
                {
                    if (routine.Current is IEnumerator nested) await Run(nested);
                    else if (routine.Current is AsyncOperation op)
                        while (!op.isDone) await System.Threading.Tasks.Task.Delay(20);
                    else throw new Exception("unexpected yield");
                }
            }
            if (!offline)
            {
                var stale = client.SyncPracticeAnswer();
                Check(stale.MoveNext(), "start first send");
                await Run((IEnumerator)stale.Current);
                client.OpenPracticeSync(user);
                Check(!stale.MoveNext() && client.pendingPractice.Count == 1, "stale acknowledgement");
                client.role = "Teacher";
                client.OpenPracticeSync(user);
                Check(client.pendingPractice.Count == 0 && client.practiceSyncPath == null, "teacher isolation");
                client.role = "Student";
                client.OpenPracticeSync(user);
            }
            await Run(client.SyncPracticeAnswer());
            Check(client.pendingPractice.Count == (offline ? 1 : 0) && File.Exists(path) == offline, "receipt");
            UnityEngine.Object.DestroyImmediate(go);
            Debug.Log("PracticeRestart PASS " + Env("TEST_PHASE"));
            EditorApplication.delayCall += () => EditorApplication.Exit(0);
        }
        catch (Exception error)
        {
            Debug.LogException(error);
            EditorApplication.delayCall += () => EditorApplication.Exit(1);
        }
    }
}
#endif
