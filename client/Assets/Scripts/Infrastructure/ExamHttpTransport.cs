using System.Collections;
using UnityEngine.Networking;

internal static class ExamHttpTransport
{
    public static IEnumerator Send(UnityWebRequest request, string bearer)
    {
        if (request.timeout == 0) request.timeout = 5;
        if (!string.IsNullOrEmpty(bearer)) request.SetRequestHeader("Authorization", "Bearer " + bearer);
        yield return request.SendWebRequest();
    }
}
