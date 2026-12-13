using System.Collections.Generic;
using System.IO;
using System;
using System.Text.RegularExpressions;
using UnityEngine;

// Fish-tank mode: the (phone) camera sits at the viewer's eye and looks at the screen.
// Each new frame: find the on-screen markers -> solvePnP -> eye position in W ->
// move this camera there, so OffAxisProjection renders the view from that eye.
[RequireComponent(typeof(ScreenMarkerOverlay))]
public class EyeTracker : MonoBehaviour
{
    // PhoneCam sends the phone's picture into "OBS Virtual Camera". Part of the name is enough;
    // all camera names are printed in the Console.
    public string cameraName = "OBS Virtual Camera";
    public int requestWidth = 1920, requestHeight = 1080;
    // Relative to the Unity project folder.
    public string calibrationPath = "../../camera_calibration/camera_calibration.json";
    public bool showStatus = true;

    [Header("Kalman filter (see KalmanFilter3D.cs)")]
    public bool useKalman = true;
    public float sigmaAcceleration = 1000f;                   // mm/s^2: smaller = smoother, more lag
    public Vector3 sigmaMeasurement = new Vector3(3, 3, 8);   // mm per PnP measurement (depth is noisier)

    // Captured by our plugin (camera.mm): Unity's WebCamTexture got no frames from OBS Virtual Camera.
    IntPtr capture;
    ScreenMarkerOverlay overlay;
    Dictionary<int, Vector3[]> markerCornersW;
    double[] K = new double[9], dist = new double[5];
    int calWidth, calHeight;
    bool kScaled;

    byte[] pixels;
    float fpsTime; long fpsFrames; float fps;
    readonly int[] ids = new int[64];
    readonly float[] corners = new float[64 * 8];
    readonly double[] rvec = new double[3], tvec = new double[3], R = new double[9];
    string status = "waiting for camera";

    readonly KalmanFilter3D kalman = new KalmanFilter3D();
    float lastMeasurement = -1;
    // Last second of raw and filtered eye positions, for the jitter readout (hold the phone still).
    readonly Queue<Vector3> rawHistory = new Queue<Vector3>(), filteredHistory = new Queue<Vector3>();

    void Start()
    {
        overlay = GetComponent<ScreenMarkerOverlay>();
        markerCornersW = overlay.MarkerCornersW();
        LoadCalibration(Path.Combine(Directory.GetCurrentDirectory(), calibrationPath));

        var names = new byte[2048];
        int index = ArucoBridge.ab_camera_find(cameraName, names, names.Length);
        Debug.Log("EyeTracker: cameras (OpenCV index, name):\n" + System.Text.Encoding.UTF8.GetString(names).TrimEnd('\0'));
        if (index < 0) { status = $"no camera named \"{cameraName}\""; Debug.LogError(status); return; }
        capture = ArucoBridge.ab_camera_open(index, requestWidth, requestHeight);
        if (capture == IntPtr.Zero)
        {
            status = $"can't open camera {index}: allow Unity in System Settings > Privacy & Security > Camera, then restart Unity";
            Debug.LogError(status);
            return;
        }
        Debug.Log($"EyeTracker: opened camera {index} ({cameraName})");
    }

    // The JSON has nested arrays, which JsonUtility can't read, so pull the numbers out with a regex.
    void LoadCalibration(string path)
    {
        string json = File.ReadAllText(path);
        double[] Numbers(string key, int count)
        {
            // Everything after "key": made of numbers, brackets, commas and spaces (stops at the next key's quote).
            string block = Regex.Match(json, $"\"{key}\"\\s*:\\s*([-+\\d.eE,\\s\\[\\]]+)").Groups[1].Value;
            var values = new List<double>();
            foreach (Match m in Regex.Matches(block, @"-?\d+(\.\d+)?([eE][-+]?\d+)?"))
                values.Add(double.Parse(m.Value, System.Globalization.CultureInfo.InvariantCulture));
            if (values.Count != count) throw new System.Exception($"{key}: expected {count} numbers, got {values.Count}");
            return values.ToArray();
        }
        K = Numbers("camera_matrix", 9);
        dist = Numbers("distortion_coefficients", 5);
        calWidth = (int)Numbers("width", 1)[0];
        calHeight = (int)Numbers("height", 1)[0];
        Debug.Log($"EyeTracker: calibration {calWidth}x{calHeight}, fx={K[0]:F1} fy={K[4]:F1} cx={K[2]:F1} cy={K[5]:F1}");
    }

    void Update()
    {
        if (capture == IntPtr.Zero) return;
        ArucoBridge.ab_camera_size(capture, out int w, out int h);
        if (w == 0) { status = $"camera open, waiting for the first frame ({Time.time:F0} s)"; return; }

        // Camera fps over the last second, shown in the status text.
        if (Time.time - fpsTime >= 1f)
        {
            long frames = ArucoBridge.ab_camera_frames(capture);
            fps = (frames - fpsFrames) / (Time.time - fpsTime);
            fpsFrames = frames; fpsTime = Time.time;
        }

        // A portrait picture (phone held upright) doesn't match the landscape calibration.
        if ((w > h) != (calWidth > calHeight))
        { status = $"camera picture is {w}x{h}: hold the phone sideways or turn off Follow phone orientation"; return; }

        // K was calibrated at calWidth x calHeight; scale it once if the camera delivers another size.
        if (!kScaled)
        {
            kScaled = true;
            if (w != calWidth || h != calHeight)
            {
                double sx = (double)w / calWidth, sy = (double)h / calHeight;
                K[0] *= sx; K[2] *= sx; K[4] *= sy; K[5] *= sy;
                Debug.LogWarning($"EyeTracker: camera gives {w}x{h}, calibration is {calWidth}x{calHeight}; K scaled.");
            }
        }

        if (pixels == null || pixels.Length != w * h * 4) pixels = new byte[w * h * 4];
        if (ArucoBridge.ab_camera_read(capture, pixels, pixels.Length) == 0) return;  // no new frame yet
        int n = ArucoBridge.ab_detect_markers(pixels, w, h, 0, ids, corners, ids.Length);

        // Pair each detected corner (pixels) with its known position on the screen (mm, W).
        var obj = new List<float>();
        var img = new List<float>();
        for (int i = 0; i < n; i++)
        {
            if (!markerCornersW.TryGetValue(ids[i], out Vector3[] cw)) continue;
            for (int c = 0; c < 4; c++)
            {
                obj.Add(cw[c].x); obj.Add(cw[c].y); obj.Add(cw[c].z);
                img.Add(corners[i * 8 + c * 2]); img.Add(corners[i * 8 + c * 2 + 1]);
            }
        }
        int markers = obj.Count / 12;
        if (markers < 2) { status = $"{markers} screen markers visible, camera {w}x{h} @ {fps:F0} fps"; return; }  // ponytail: 2+ markers for a stable pose
        if (ArucoBridge.ab_solve_pnp(obj.ToArray(), img.ToArray(), obj.Count / 3, K, dist, rvec, tvec) == 0)
        { status = "solvePnP failed"; return; }

        // solvePnP gives W -> C: X_C = R X_W + t. The camera (eye) in W is C_W = -R^T t.
        ArucoBridge.ab_rodrigues(rvec, R);
        var eyeW = new Vector3(
            (float)-(R[0] * tvec[0] + R[3] * tvec[1] + R[6] * tvec[2]),
            (float)-(R[1] * tvec[0] + R[4] * tvec[1] + R[7] * tvec[2]),
            (float)-(R[2] * tvec[0] + R[5] * tvec[1] + R[8] * tvec[2]));
        if (eyeW.z <= 0) { status = $"eye behind screen ({eyeW.z:F0} mm), ignored"; return; }

        // Kalman filter on the eye position. After a tracking gap, start again from the new measurement.
        float now = Time.realtimeSinceStartup, dt = now - lastMeasurement;
        if (lastMeasurement < 0 || dt > 0.5f) kalman.Reset();
        lastMeasurement = now;
        Vector3 filtered = useKalman ? kalman.Update(eyeW, dt, sigmaAcceleration, sigmaMeasurement) : eyeW;

        transform.position = new Vector3(filtered.x, filtered.y, -filtered.z);  // W -> Unity: flip z
        status = $"{markers} markers, eye W = ({filtered.x:F0}, {filtered.y:F0}, {filtered.z:F0}) mm, camera {w}x{h} @ {fps:F0} fps\n" +
                 $"jitter (last 60 frames): raw {Jitter(rawHistory, eyeW):F1} mm, filtered {Jitter(filteredHistory, filtered):F1} mm";
    }

    // RMS distance of the last 60 positions from their mean (meaningful while the phone is held still).
    static float Jitter(Queue<Vector3> history, Vector3 latest)
    {
        history.Enqueue(latest);
        if (history.Count > 60) history.Dequeue();
        Vector3 mean = Vector3.zero;
        foreach (Vector3 p in history) mean += p;
        mean /= history.Count;
        float sum = 0;
        foreach (Vector3 p in history) sum += (p - mean).sqrMagnitude;
        return Mathf.Sqrt(sum / history.Count);
    }

    void OnGUI()
    {
        if (!showStatus) return;
        // Middle of the screen, away from the markers so it can't disturb detection.
        GUI.Label(new Rect(Screen.width / 2 - 250, Screen.height / 2 - 20, 500, 40), status);
    }

    void OnDisable()
    {
        if (capture != IntPtr.Zero) ArucoBridge.ab_camera_close(capture);
        capture = IntPtr.Zero;
    }
}
