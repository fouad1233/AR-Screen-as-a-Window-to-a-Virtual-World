using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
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
    // OBS Virtual Camera offers only 1920x1080 @ 60 fps; asking for 30 fps gives no frames at all.
    public int requestWidth = 1920, requestHeight = 1080, requestFps = 60;
    // Relative to the Unity project folder.
    public string calibrationPath = "../../camera_calibration/camera_calibration.json";
    public bool showStatus = true;

    WebCamTexture webcam;
    ScreenMarkerOverlay overlay;
    Dictionary<int, Vector3[]> markerCornersW;
    double[] K = new double[9], dist = new double[5];
    int calWidth, calHeight;
    bool kScaled;

    Color32[] pixels;
    readonly int[] ids = new int[64];
    readonly float[] corners = new float[64 * 8];
    readonly double[] rvec = new double[3], tvec = new double[3], R = new double[9];
    string status = "waiting for camera";

    void Start()
    {
        overlay = GetComponent<ScreenMarkerOverlay>();
        markerCornersW = overlay.MarkerCornersW();
        LoadCalibration(Path.Combine(Directory.GetCurrentDirectory(), calibrationPath));

        string device = null;
        foreach (WebCamDevice d in WebCamTexture.devices)
        {
            Debug.Log($"EyeTracker: camera found: {d.name}");
            if (device == null && d.name.Contains(cameraName)) device = d.name;
        }
        if (device == null) { status = $"no camera named \"{cameraName}\""; Debug.LogError(status); return; }
        Debug.Log($"EyeTracker: using {device}");
        webcam = new WebCamTexture(device, requestWidth, requestHeight, requestFps);
        webcam.Play();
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
        if (webcam == null) return;
        if (!webcam.didUpdateThisFrame || webcam.width < 100)
        {
            // No frames: playing=False -> camera permission / device busy; 16x16 -> no frame has arrived yet.
            if (webcam.width < 100)
                status = $"waiting for {webcam.deviceName}: playing={webcam.isPlaying}, {webcam.width}x{webcam.height}, {Time.time:F0} s";
            return;
        }
        int w = webcam.width, h = webcam.height;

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

        if (pixels == null || pixels.Length != w * h) pixels = new Color32[w * h];
        webcam.GetPixels32(pixels);
        GCHandle handle = GCHandle.Alloc(pixels, GCHandleType.Pinned);
        int n = ArucoBridge.ab_detect_markers(handle.AddrOfPinnedObject(), w, h, 1, ids, corners, ids.Length);
        handle.Free();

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
        if (markers < 2) { status = $"{markers} screen markers visible"; return; }  // ponytail: 2+ markers for a stable pose
        if (ArucoBridge.ab_solve_pnp(obj.ToArray(), img.ToArray(), obj.Count / 3, K, dist, rvec, tvec) == 0)
        { status = "solvePnP failed"; return; }

        // solvePnP gives W -> C: X_C = R X_W + t. The camera (eye) in W is C_W = -R^T t.
        ArucoBridge.ab_rodrigues(rvec, R);
        var eyeW = new Vector3(
            (float)-(R[0] * tvec[0] + R[3] * tvec[1] + R[6] * tvec[2]),
            (float)-(R[1] * tvec[0] + R[4] * tvec[1] + R[7] * tvec[2]),
            (float)-(R[2] * tvec[0] + R[5] * tvec[1] + R[8] * tvec[2]));
        if (eyeW.z <= 0) { status = $"eye behind screen ({eyeW.z:F0} mm), ignored"; return; }

        transform.position = new Vector3(eyeW.x, eyeW.y, -eyeW.z);  // W -> Unity: flip z
        status = $"{markers} markers, eye W = ({eyeW.x:F0}, {eyeW.y:F0}, {eyeW.z:F0}) mm";
    }

    void OnGUI()
    {
        if (!showStatus) return;
        // Middle of the screen, away from the markers so it can't disturb detection.
        GUI.Label(new Rect(Screen.width / 2 - 200, Screen.height / 2 - 10, 400, 20), status);
    }

    void OnDisable()
    {
        if (webcam != null) webcam.Stop();
    }
}
