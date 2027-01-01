using System.Diagnostics;
using System.IO;
using UnityEditor;
using UnityEngine;
using Debug = UnityEngine.Debug;

// Build > macOS Fullscreen App: a real fullscreen player (the Editor's Game view loses the menu bar strip).
// Output: <repo>/build/Screen-as-Window.app. Esc quits the app.
// Also runs headless when the Editor is closed:
//   Unity -batchmode -quit -projectPath <project> -executeMethod MacBuild.Build
public static class MacBuild
{
    const string AppPath = "../../build/Screen-as-Window.app";  // relative to the Unity project folder

    [MenuItem("Build/macOS Fullscreen App")]
    public static void Build()
    {
        PlayerSettings.fullScreenMode = FullScreenMode.FullScreenWindow;  // native fullscreen, no menu bar
        PlayerSettings.defaultIsNativeResolution = true;
        PlayerSettings.macRetinaSupport = true;
        PlayerSettings.resizableWindow = false;
        PlayerSettings.runInBackground = true;
        EditorUserBuildSettings.SetPlatformSettings("Standalone", "OSXUniversal", "Architecture", "ARM64");  // arucobridge.dylib is arm64 only

        var report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
        {
            scenes = new[] { "Assets/Scenes/WindowScene.unity" },
            locationPathName = AppPath,
            target = BuildTarget.StandaloneOSX,
        });
        if (report.summary.result != UnityEditor.Build.Reporting.BuildResult.Succeeded)
        {
            Debug.LogError($"MacBuild: build failed ({report.summary.result})");
            if (Application.isBatchMode) EditorApplication.Exit(1);
            return;
        }

        string app = Path.GetFullPath(AppPath);
        // EyeTracker reads the calibration from StreamingAssets in a build.
        string streaming = Path.Combine(app, "Contents/Resources/Data/StreamingAssets");
        Directory.CreateDirectory(streaming);
        File.Copy(Path.GetFullPath("../../camera_calibration/camera_calibration.json"),
                  Path.Combine(streaming, "camera_calibration.json"), true);
        File.Copy(Path.GetFullPath("../../print_markers/print_markers.json"),
                  Path.Combine(streaming, "print_markers.json"), true);

        // macOS silently denies the camera (and microphone) to an app without a usage description. Editing Info.plist
        // breaks the signature, so sign again (ad hoc).
        string plist = Path.Combine(app, "Contents/Info.plist");
        Run("/usr/libexec/PlistBuddy", $"-c \"Delete :NSCameraUsageDescription\" \"{plist}\"", true);
        Run("/usr/libexec/PlistBuddy", $"-c \"Add :NSCameraUsageDescription string 'Tracks the phone camera to find the screen and your eye position.'\" \"{plist}\"");
        Run("/usr/libexec/PlistBuddy", $"-c \"Delete :NSMicrophoneUsageDescription\" \"{plist}\"", true);
        Run("/usr/libexec/PlistBuddy", $"-c \"Add :NSMicrophoneUsageDescription string 'Records your voice in the demo video (V key).'\" \"{plist}\"");
        Run("/usr/bin/codesign", $"--force --deep --sign - \"{app}\"");

        Debug.Log($"MacBuild: built {app} — open it from Finder (first start asks for camera access). Esc quits.");
        if (!Application.isBatchMode) EditorUtility.RevealInFinder(app);
    }

    static void Run(string file, string args, bool mayFail = false)
    {
        var p = Process.Start(new ProcessStartInfo(file, args)
        { UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true });
        string err = p.StandardError.ReadToEnd();
        p.WaitForExit();
        if (p.ExitCode != 0 && !mayFail) Debug.LogError($"MacBuild: {file} {args} failed: {err}");
    }
}
