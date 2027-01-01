using System;
using System.Collections;
using System.IO;
using UnityEngine;
using UnityEngine.InputSystem;

// V key: record the project video into recordings/video_<date>.mp4, V again: stop.
//   fish-tank mode: the frames of the tracked camera, exactly as the tracker gets them
//   composite mode: the composite picture (camera frame + warped window), at camera resolution
// One file can contain both modes. Sound: the default microphone of the Mac.
[RequireComponent(typeof(EyeTracker), typeof(Compositor))]
public class VideoRecorder : MonoBehaviour
{
    // The camera films the screen, so a "recording" text would be in the video: show it first, start when it is gone.
    const float MessageSeconds = 1f, StartDelay = 1.5f;

    public float soundDelay = 0.13f;  // s, the camera picture arrives this late (latency test L minus the screen's own delay)

    EyeTracker tracker;
    Compositor compositor;
    IntPtr video;
    string path, message;
    byte[] picture;
    int width, height, skipped;
    long lastFrame;
    bool on;
    float startTime, messageUntil;

    void OnEnable()
    {
        tracker = GetComponent<EyeTracker>();
        compositor = GetComponent<Compositor>();
        ArucoBridge.ab_microphone_access();  // the first start asks for permission, before anything is filmed
        StartCoroutine(Record());
    }

    void Update()
    {
        if (Keyboard.current != null && Keyboard.current.vKey.wasPressedThisFrame) Toggle();
    }

    public void Toggle()
    {
        if (on) { Stop(); return; }
        if (tracker.Frame == null) { Show("no camera picture, nothing to record", 3); return; }
        bool sound = ArucoBridge.ab_microphone_access() == 1;
        if (!Open(sound)) return;  // now, so that the microphone is running when the first frame comes
        on = true;
        startTime = Time.realtimeSinceStartup + StartDelay;
        Show(sound ? "video starts now, V stops it" : "video starts WITHOUT SOUND (no microphone access)", MessageSeconds);
    }

    // At the end of every rendered frame (then the composite is up to date): add the camera frame if it is a new one.
    IEnumerator Record()
    {
        var endOfFrame = new WaitForEndOfFrame();
        while (true)
        {
            yield return endOfFrame;
            if (!on || Time.realtimeSinceStartup < startTime || tracker.FrameId == lastFrame) continue;
            lastFrame = tracker.FrameId;
            if (tracker.FrameWidth != width || tracker.FrameHeight != height) { Stop(); continue; }

            bool composite = compositor.ReadOutput(picture);  // rows bottom to top; the camera frame has the top row first
            if (ArucoBridge.ab_video_write(video, composite ? picture : tracker.Frame, composite ? 1 : 0, Time.realtimeSinceStartupAsDouble) == 0) skipped++;
        }
    }

    bool Open(bool sound)
    {
        string folder = Path.GetFullPath(tracker.RecordFolder());
        Directory.CreateDirectory(folder);
        path = Path.Combine(folder, $"video_{DateTime.Now:yyyyMMdd_HHmmss}.mp4");
        width = tracker.FrameWidth; height = tracker.FrameHeight; skipped = 0;
        picture = new byte[width * height * 4];
        video = ArucoBridge.ab_video_open(path, width, height, sound ? 1 : 0, soundDelay);
        if (video != IntPtr.Zero) return true;
        Show("can't create the video file", 3);
        return false;
    }

    void Stop()
    {
        on = false;
        int frames = ArucoBridge.ab_video_close(video, out float peak);
        video = IntPtr.Zero;
        string sound = peak > 0.001f ? "with sound" : "NO SOUND";
        Show(frames < 0 ? "video failed" : frames == 0 ? "video cancelled"
             : $"saved {Path.GetFileName(path)} ({frames} frames, {skipped} skipped, {sound})", 3);
    }

    void Show(string text, float seconds)
    {
        message = text;
        messageUntil = Time.realtimeSinceStartup + seconds;
        Debug.Log("VideoRecorder: " + text);
    }

    void OnGUI()
    {
        if (Time.realtimeSinceStartup < messageUntil)
            GUI.Box(new Rect(Screen.width / 2 - 220, Screen.height / 2 + 40, 440, 25), message);
    }

    // Also when the app quits: without closing, the file can't be played.
    void OnDisable()
    {
        if (on) Stop();
    }
}
