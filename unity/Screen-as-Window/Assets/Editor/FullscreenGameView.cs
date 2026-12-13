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
    static EditorWindow window;

    [MenuItem("Window/Fullscreen Game View %#&f")]
    static void Toggle()
    {
        if (window != null)
        {
            window.Close();
            window = null;
            return;
        }

        Type gameViewType = typeof(EditorWindow).Assembly.GetType("UnityEditor.GameView");
        if (gameViewType == null)
        {
            Debug.LogError("FullscreenGameView: UnityEditor.GameView not found in this Unity version.");
            return;
        }

        window = (EditorWindow)ScriptableObject.CreateInstance(gameViewType);
        const BindingFlags any = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        gameViewType.GetProperty("showToolbar", any)?.SetValue(window, false);

        window.ShowPopup();
        window.position = DesktopRect();
        window.Focus();
    }

    // Bounds of the display the Editor is on, in points (what EditorWindow.position uses).
    static Rect DesktopRect()
    {
        Vector2 editorCentre = EditorGUIUtility.GetMainWindowPosition().center;
        MethodInfo bounds = typeof(UnityEditorInternal.InternalEditorUtility).GetMethod(
            "GetBoundsOfDesktopAtPoint", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
        if (bounds != null)
            return (Rect)bounds.Invoke(null, new object[] { editorCentre });

        Resolution r = Screen.currentResolution;
        float scale = EditorGUIUtility.pixelsPerPoint;
        return new Rect(0, 0, r.width / scale, r.height / scale);
    }
}
