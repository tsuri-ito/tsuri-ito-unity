using UnityEditor;
using UnityEngine;

/// <summary>メニュー TsuriIto > Build macOS、またはコマンドラインの -executeMethod BuildMac.Build で Builds/TsuriIto.app を作る</summary>
public static class BuildMac
{
    [MenuItem("TsuriIto/Build macOS")]
    public static void Build()
    {
        PlayerSettings.SetApiCompatibilityLevel(UnityEditor.Build.NamedBuildTarget.Standalone, ApiCompatibilityLevel.NET_Unity_4_8);
        PlayerSettings.fullScreenMode = FullScreenMode.Windowed;
        PlayerSettings.defaultScreenWidth = 1280;
        PlayerSettings.defaultScreenHeight = 720;
        var report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
        {
            scenes = new[] { "Assets/Scenes/SampleScene.unity" },
            locationPathName = "Builds/TsuriIto.app",
            target = BuildTarget.StandaloneOSX,
        });
        Debug.Log("Build result: " + report.summary.result);
        if (Application.isBatchMode) EditorApplication.Exit(report.summary.result == UnityEditor.Build.Reporting.BuildResult.Succeeded ? 0 : 1);
    }
}
