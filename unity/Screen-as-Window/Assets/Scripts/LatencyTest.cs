using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.InputSystem;

// End-to-end latency for the report (L key): the screen flashes white, and we time how long until a
// camera frame gets brighter. That is display + camera exposure + PhoneCam/USB transfer + frame read,
// i.e. how old the picture is that tracking works on. Point the camera at the screen; 10 flashes;
// result in the status text, the Console and <recordings>/latency.csv.
[RequireComponent(typeof(EyeTracker))]
public class LatencyTest : MonoBehaviour
{
    public int flashes = 10;
    public float brightnessJump = 20f;  // mean grey level rise (0-255) that counts as "seen"

    EyeTracker tracker;
    enum State { Idle, Dark, Flash }
    State state = State.Idle;
    float stateStart, baseline, flashStart;
    long lastFrame = -1;
    int attempts;
    readonly List<float> results = new List<float>();
    string result = "";

    void Awake() => tracker = GetComponent<EyeTracker>();

    void LateUpdate()
    {
        if (Keyboard.current != null && Keyboard.current.lKey.wasPressedThisFrame && state == State.Idle)
        {
            results.Clear(); attempts = 0;
            Enter(State.Dark);
        }
        if (state == State.Idle || tracker.Frame == null || tracker.FrameId == lastFrame) return;
        lastFrame = tracker.FrameId;
        float now = Time.realtimeSinceStartup, b = MeanGrey();

        if (state == State.Dark)
        {
            baseline = Mathf.Lerp(baseline, b, 0.3f);
            if (now - stateStart > 0.7f) { Enter(State.Flash); flashStart = now; attempts++; }  // shown at the next screen refresh
        }
        else if (b > baseline + brightnessJump || now - flashStart > 1f)
        {
            if (b > baseline + brightnessJump) results.Add((now - flashStart) * 1000f);
            if (results.Count >= flashes || attempts >= 2 * flashes) Finish();  // give up on flashes never seen
            else Enter(State.Dark);
        }
    }

    void Enter(State s) { state = s; stateStart = Time.realtimeSinceStartup; }

    // Mean grey level of every 16th pixel in every 16th row.
    float MeanGrey()
    {
        byte[] px = tracker.Frame;
        int w = tracker.FrameWidth, h = tracker.FrameHeight;
        long sum = 0; int n = 0;
        for (int y = 0; y < h; y += 16)
            for (int x = 0; x < w; x += 16)
            {
                int i = (y * w + x) * 4;
                sum += px[i] + px[i + 1] + px[i + 2]; n += 3;
            }
        return (float)sum / n;
    }

    void Finish()
    {
        state = State.Idle;
        if (results.Count == 0) { result = "latency test: flash not seen (point the camera at the screen)"; Debug.LogWarning(result); return; }
        results.Sort();
        float mean = 0; foreach (float r in results) mean += r; mean /= results.Count;
        result = $"latency: mean {mean:F0} ms, median {results[results.Count / 2]:F0} ms, min {results[0]:F0}, max {results[results.Count - 1]:F0} ({results.Count} flashes)";
        Debug.Log(result);
        string folder = Application.isEditor ? Path.Combine(Directory.GetCurrentDirectory(), "../../recordings")
                                             : Path.Combine(Application.dataPath, "../../recordings");
        Directory.CreateDirectory(folder);
        File.AppendAllText(Path.Combine(folder, "latency.csv"),
            $"{System.DateTime.Now:yyyy-MM-dd HH:mm:ss},{string.Join(" ", results.ConvertAll(r => r.ToString("F0")))},{mean:F1}\n");
    }

    void OnGUI()
    {
        GUI.depth = -20;  // above everything, flash included
        if (state == State.Flash) GUI.DrawTexture(new Rect(0, 0, Screen.width, Screen.height), Texture2D.whiteTexture);
        if (state != State.Idle) GUI.Label(new Rect(20, Screen.height / 2 + 40, 600, 20), $"latency test {results.Count}/{flashes}");
        else if (result != "") GUI.Label(new Rect(Screen.width / 2 - 350, Screen.height / 2 + 30, 700, 20), result);
    }
}
