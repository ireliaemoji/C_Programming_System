using UnityEditor;
using UnityEditor.Build.Reporting;

public static class ExamClientBuild
{
    public const string DesktopScene = "Assets/Scenes/SampleScene.unity";
    public const string MobileScene = "Assets/Scenes/MobileScene.unity";

    [MenuItem("CExam/Build/Windows")]
    private static void BuildWindows()
    {
        var path = EditorUtility.SaveFilePanel("Build Windows player", "", "CExam.exe", "exe");
        if (!string.IsNullOrEmpty(path)) BuildWindows(path);
    }

    [MenuItem("CExam/Build/Android")]
    private static void BuildAndroid()
    {
        var bundle = EditorUserBuildSettings.buildAppBundle;
        var extension = bundle ? "aab" : "apk";
        var path = EditorUtility.SaveFilePanel("Build Android player", "", "CExam." + extension, extension);
        if (!string.IsNullOrEmpty(path)) BuildAndroid(path);
    }

    public static BuildReport BuildWindows(string path) => Build(DesktopScene, BuildTarget.StandaloneWindows64, path);
    public static BuildReport BuildAndroid(string path) => Build(MobileScene, BuildTarget.Android, path);

    private static BuildReport Build(string scene, BuildTarget target, string path)
    {
        var report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
        {
            scenes = new[] { scene },
            target = target,
            locationPathName = path,
            options = BuildOptions.DetailedBuildReport
        });
        if (report.summary.result != BuildResult.Succeeded)
            throw new System.InvalidOperationException($"{target} build result: {report.summary.result}");
        return report;
    }
}
