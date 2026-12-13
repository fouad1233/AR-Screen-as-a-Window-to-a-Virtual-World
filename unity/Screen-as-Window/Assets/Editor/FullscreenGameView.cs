using System;
using System.Reflection;
using UnityEditor;
using UnityEngine;

// Unity 6 has no built-in "true fullscreen" Game view (Play Maximized only fills
// the Editor window). This opens a second Game view as a borderless popup
// covering the whole display, with its toolbar hidden.
// Toggle: Window > Fullscreen Game View (Cmd+Shift+Alt+F).
//
// ponytail: uses Unity's internal GameView type through reflection; if a Unity
// update renames it, the menu logs an error instead of opening the window.
// For a clean result set macOS "Automatically hide and show the menu bar" to Always.
public static class FullscreenGameView
{
    const string Title = "Fullscreen Game View";

    [MenuItem("Window/Fullscreen Game View %#&f")]
    static void Toggle()
    {
        Type gameViewType = typeof(EditorWindow).Assembly.GetType("UnityEditor.GameView");
        if (gameViewType == null)
        {
            Debug.LogError("FullscreenGameView: UnityEditor.GameView not found in this Unity version.");
            return;
        }

        // Close any fullscreen view that is open, found by its title, so the shortcut also
        // closes one left over from before a script reload (a static field would forget it).
        // A hidden toolbar also marks one, since only this tool hides it.
        const BindingFlags any = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        PropertyInfo showToolbar = gameViewType.GetProperty("showToolbar", any);
        bool closed = false;
        foreach (EditorWindow w in Resources.FindObjectsOfTypeAll(gameViewType))
            if (w.titleContent.text == Title || (showToolbar != null && !(bool)showToolbar.GetValue(w)))
            { w.Close(); closed = true; }
        if (closed) return;

        var window = (EditorWindow)ScriptableObject.CreateInstance(gameViewType);
        window.titleContent = new GUIContent(Title);
        showToolbar?.SetValue(window, false);

        window.ShowPopup();
        window.position = DesktopRect();
        window.Focus();
    }

    // Bounds of the main display in points (what EditorWindow.position uses),
    // e.g. 1440 x 900 on a MacBook Air at the default "looks like" scaling.
    static Rect DesktopRect()
    {
        Rect rect = Application.platform == RuntimePlatform.OSXEditor ? MacDesktopRect() : OtherDesktopRect();
        Debug.Log($"FullscreenGameView: using {rect}");
        return rect;
    }

    // Unity's GetBoundsOfDesktopAtPoint throws "Not implemented on OSX", so ask
    // Finder for the desktop bounds instead ("0, 0, 1440, 900").
    static Rect MacDesktopRect()
    {
        try
        {
            var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = "/usr/bin/osascript",
                Arguments = "-e \"tell application \\\"Finder\\\" to get bounds of window of desktop\"",
                RedirectStandardOutput = true,
                UseShellExecute = false,
            });
            string output = process.StandardOutput.ReadToEnd();
            process.WaitForExit();
            string[] v = output.Split(',');
            float x0 = float.Parse(v[0]), y0 = float.Parse(v[1]), x1 = float.Parse(v[2]), y1 = float.Parse(v[3]);
            return new Rect(x0, y0, x1 - x0, y1 - y0);
        }
        catch (Exception e)
        {
            Debug.LogWarning($"FullscreenGameView: could not read the macOS desktop size ({e.Message}).");
            return OtherDesktopRect();
        }
    }

    static Rect OtherDesktopRect()
    {
        Vector2 editorCentre = EditorGUIUtility.GetMainWindowPosition().center;
        MethodInfo bounds = typeof(UnityEditorInternal.InternalEditorUtility).GetMethod(
            "GetBoundsOfDesktopAtPoint", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
        try
        {
            if (bounds != null)
                return (Rect)bounds.Invoke(null, new object[] { editorCentre });
        }
        catch (Exception) { }

        Resolution r = Screen.currentResolution;
        float scale = EditorGUIUtility.pixelsPerPoint;
        return new Rect(0, 0, r.width / scale, r.height / scale);
    }
}
