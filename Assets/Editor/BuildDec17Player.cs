using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEngine;

public static class BuildDec17Player
{
    public static void Build()
    {
        string destination = System.Environment.GetEnvironmentVariable("DEMO_PLAYER");
        if (string.IsNullOrWhiteSpace(destination)) throw new System.ArgumentException("Set DEMO_PLAYER to an .exe path.");
        PlayerSettings.fullScreenMode = FullScreenMode.Windowed;
        PlayerSettings.defaultScreenWidth = 1280;
        PlayerSettings.defaultScreenHeight = 720;
        PlayerSettings.resizableWindow = true;
        var report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
        {
            scenes = new[] { PcgTourDemoSetup.ScenePath },
            locationPathName = destination,
            target = BuildTarget.StandaloneWindows64,
            options = BuildOptions.None
        });
        Debug.Log("Dec17FinalDemo build " + report.summary.result);
        if (report.summary.result != BuildResult.Succeeded) EditorApplication.Exit(1);
    }
}