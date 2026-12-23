using System;
using UnityEngine;

internal static partial class ExamEndpoint
{
    internal static string Read()
    {
        var text = Resources.Load<TextAsset>("CExamEndpoint");
        var parts = (text == null ? "" : text.text.Trim()).Split(' ');
        if (parts.Length != 2 || !Uri.TryCreate(parts[1], UriKind.Absolute, out var uri)
            || uri.UserInfo.Length != 0 || uri.AbsolutePath != "/" || uri.Query.Length != 0
            || uri.Fragment.Length != 0 || uri.Port <= 0
            || !(parts[0] == "Local" && uri.IsLoopback && uri.Scheme == "http"
                || parts[0] == "Pilot" && uri.Scheme == "https" && !uri.IsLoopback
                    && uri.HostNameType == UriHostNameType.Dns))
            throw new InvalidOperationException("Invalid Resources/CExamEndpoint.txt. Expected Local http://localhost:5000 or Pilot https://exam.example.edu");
        return uri.GetLeftPart(UriPartial.Authority);
    }

    private static string cached;
    internal static string Url => cached ??= Read();

#if UNITY_EDITOR
    [UnityEditor.InitializeOnEnterPlayMode]
    private static void ClearCache(UnityEditor.EnterPlayModeOptions options) => cached = null;

    internal sealed class BuildCheck : UnityEditor.Build.IPreprocessBuildWithReport
    {
        public int callbackOrder => 0;
        public void OnPreprocessBuild(UnityEditor.Build.Reporting.BuildReport report) => Read();
    }
#endif
}
