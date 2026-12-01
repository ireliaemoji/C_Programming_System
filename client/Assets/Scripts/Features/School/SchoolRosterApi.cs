using System;
using System.Collections;
using UnityEngine;

internal sealed class SchoolRosterApi
{
    private readonly Func<string, string, Action<string>, Action<long>, IEnumerator> send;

    internal SchoolRosterApi(Func<string, string, Action<string>, Action<long>, IEnumerator> send)
    {
        this.send = send;
    }

    internal IEnumerator Preview(string csv, string mode, Action<Result> success, Action<long> failure) =>
        Request("preview", csv, mode, null, success, failure);

    internal IEnumerator Commit(string csv, string mode, string review, Action<Result> success, Action<long> failure) =>
        Request("commit", csv, mode, review, success, failure);

    private IEnumerator Request(string action, string csv, string mode, string review, Action<Result> success, Action<long> failure) =>
        send("/api/teacher/school-roster/" + action, JsonUtility.ToJson(new RequestBody { csv = csv, mode = mode, review = review }),
            response =>
            {
                Result result;
                try { result = JsonUtility.FromJson<Result>(response); }
                catch (ArgumentException) { failure(0); return; }
                if (result?.rows == null) failure(0);
                else success(result);
            }, failure);

    [Serializable] private sealed class RequestBody { public string csv, mode, review; }
    [Serializable] internal sealed class Result { public string school, review; public bool canCommit; public Row[] rows; }
    [Serializable] internal sealed class Row { public int line; public string studentNumber, studentName, administrativeClass, status, activationCode; }
}
