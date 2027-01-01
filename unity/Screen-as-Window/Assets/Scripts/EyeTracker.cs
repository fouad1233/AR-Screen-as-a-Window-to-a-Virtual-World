using System.Collections.Generic;
using System.IO;
using System;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.InputSystem;

// Fish-tank mode: the (phone) camera sits at the viewer's eye and looks at the screen.
// Each new frame: find the markers (on the screen, or on the printed paper frame around it: P key) -> solvePnP,
// or without markers the screen's black frame (M key) -> eye position in W ->
// move this camera there, so OffAxisProjection renders the view from that eye.
[RequireComponent(typeof(ScreenMarkerOverlay))]
public class EyeTracker : MonoBehaviour
{
    // PhoneCam sends the phone's picture into "OBS Virtual Camera". Part of the name is enough;
    // all camera names are printed in the Console. Without it: an iPhone (Continuity Camera), else the first camera. N key: next one.
    public string cameraName = "OBS Virtual Camera";
    public int requestWidth = 1920, requestHeight = 1080;
    // Relative to the Unity project folder.
    public string calibrationPath = "../../camera_calibration/camera_calibration.json";  // Editor only; a build reads StreamingAssets
    public string paperPath = "../../print_markers/print_markers.json";  // same; written by helper_tools/make_print_markers.py
    public bool showStatus = true;  // H key toggles (hide it for the video)

    [Header("Marker-less tracking (M key): the black frame around the picture, mm")]
    public float bezelSideMm = 8.1f;  // picture edge to the metal rim, left and right (MacBook Air 13", fitted to the 2026-12 snapshots)
    public float bezelTopMm = 13.4f;

    [Header("Kalman filter (see KalmanFilter3D.cs)")]
    public bool useKalman = true;
    public float sigmaAcceleration = 1000f;                   // mm/s^2: smaller = smoother, more lag
    public Vector3 sigmaMeasurement = new Vector3(3, 3, 8);   // mm per PnP measurement, up to noiseDistanceMm from the screen
    public float noiseDistanceMm = 300f;                      // farther away the sideways noise grows, see MeasurementNoise

    [Header("Outlier rejection")]
    public float foreignMarkerPx = 5f;    // worse fit than this: look for a marker that is not ours (e.g. on the calibration board) and drop it. Good frames stay below 3 px
    public float maxReprojectionPx = 4f;  // RMS reprojection error of the marker corners; worse poses are dropped (0 = off). ponytail: 4 px measured worst good case (Game view strip), lower if a true-fullscreen build fixes it
    // Kalman innovation gate, chi-square 3 dof (16 = ~0.1% false rejections), 0 = off.
    // ponytail: off until sigmaMeasurement is measured (still recording); with a guessed sigma it drops good measurements.
    public float gate = 0f;
    public int maxRejectedInARow = 10;    // then it's real fast motion: restart the filter there

    [Header("Recording (R key toggles, S key saves one camera frame for diagnosis)")]
    public bool record;
    public string recordFolder = "../../recordings";  // relative to the Unity project folder (Editor); a build: see RecordFolder()

    // Captured by our plugin (camera.mm): Unity's WebCamTexture got no frames from OBS Virtual Camera.
    IntPtr capture;
    int cameraIndex;
    string cameraLabel = "";
    ScreenMarkerOverlay overlay;
    Dictionary<int, Vector3[]> markerCornersW, paperCornersW;
    // Screen: markers drawn on the screen (IDs 10-17). Paper: printed frame (IDs 0-7). None: marker-less. The last two draw nothing.
    enum Target { Screen, Paper, None }
    Target target;
    // Marker-less: the pose is followed from frame to frame. A search of the whole picture runs in the background
    // when it is lost, and once a second to catch a lock on the wrong edges.
    class Found { public bool ok; public double[] r = new double[3], t = new double[3]; public float[] info = new float[4]; }
    Task<Found> search;
    float searchTime;
    bool locked;
    readonly float[] info = new float[4];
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
    int rejectedReprojection, rejectedGate;
    StreamWriter csv;
    bool saveSnapshot;
    // Timing for the report: app (render) fps and processing time of one camera frame
    // (detection + PnP + reprojection + filter), from the new frame to the camera update.
    float appFps, procMs;
    long procStart;

    // For Compositor: the latest camera frame (RGBA, top row first) and where the 4 screen corners
    // (TL, TR, BR, BL) are in it, from this frame's raw pose (no filter lag, so the warp sticks to the bezel).
    public byte[] Frame => pixels;
    public int FrameWidth { get; private set; }
    public int FrameHeight { get; private set; }
    public long FrameId { get; private set; }
    public readonly float[] ScreenCornersPx = new float[8];
    public float ScreenCornersTime { get; private set; } = -1;
    int gameViewW, gameViewH;

    System.Collections.IEnumerator Start()
    {
        overlay = GetComponent<ScreenMarkerOverlay>();
        paperCornersW = LoadPaperFrame(Application.isEditor ? Path.Combine(Directory.GetCurrentDirectory(), paperPath)
                                                            : Path.Combine(Application.streamingAssetsPath, "print_markers.json"));
        SetTarget(Target.Screen);
        // First start: macOS asks for the camera. Wait for the answer; OpenCV would give up at once.
        status = "allow camera access (macOS asks once)";
        yield return Application.RequestUserAuthorization(UserAuthorization.WebCam);
        string[] cameras = Cameras(out int index);
        Debug.Log("EyeTracker: cameras (OpenCV index, name):\n" + string.Join("\n", cameras));
        if (index < 0) index = Array.FindIndex(cameras, c => c.Contains("iPhone"));
        OpenCamera(Mathf.Max(index, 0));
    }

    // "index name" of every camera; `preferred` = the one called cameraName, or -1.
    string[] Cameras(out int preferred)
    {
        var names = new byte[2048];
        preferred = ArucoBridge.ab_camera_find(cameraName, names, names.Length);
        return System.Text.Encoding.UTF8.GetString(names).TrimEnd('\0').Split('\n', StringSplitOptions.RemoveEmptyEntries);
    }

    void OpenCamera(int index)
    {
        if (capture != IntPtr.Zero) ArucoBridge.ab_camera_close(capture);
        capture = IntPtr.Zero;
        string[] cameras = Cameras(out _);
        if (cameras.Length == 0) { cameraLabel = ""; status = "no camera found: connect one, then press N"; Debug.LogError(status); return; }
        cameraIndex = index % cameras.Length;
        cameraLabel = $"camera {cameras[cameraIndex]} ({cameras.Length} found, N: next)";
        // The picture size can change, so start again from the unscaled calibration.
        LoadCalibration(CalibrationFile());
        kScaled = locked = false;
        fpsFrames = 0; fpsTime = Time.time;
        capture = ArucoBridge.ab_camera_open(cameraIndex, requestWidth, requestHeight);
        if (capture == IntPtr.Zero)
        {
            status = "can't open this camera: allow the app in System Settings > Privacy & Security > Camera, then press N or start it again";
            Debug.LogError(status);
            return;
        }
        Debug.Log($"EyeTracker: opened {cameraLabel}");
    }

    // The macOS build (Build > macOS Fullscreen App) has the calibration of our phone in StreamingAssets.
    // Another phone: put its camera_calibration.json into the recordings folder.
    string CalibrationFile()
    {
        if (Application.isEditor) return Path.Combine(Directory.GetCurrentDirectory(), calibrationPath);
        string own = Path.Combine(RecordFolder(), "camera_calibration.json");
        return File.Exists(own) ? own : Path.Combine(Application.streamingAssetsPath, "camera_calibration.json");
    }

    // Both layouts are in W, so the pose, the projection and the composite work the same with either.
    void SetTarget(Target to)
    {
        if (target != to) locked = false;
        target = to;
        overlay.show = target == Target.Screen;
        markerCornersW = target == Target.Paper ? paperCornersW : overlay.MarkerCornersW();
    }

    static Dictionary<int, Vector3[]> LoadPaperFrame(string path)
    {
        var frame = new Dictionary<int, Vector3[]>();
        foreach (Match m in Regex.Matches(File.ReadAllText(path), "\"id\"\\s*:\\s*(\\d+)\\s*,\\s*\"corners_mm\"\\s*:\\s*([-\\d.eE,\\s\\[\\]]+)"))
        {
            MatchCollection v = Regex.Matches(m.Groups[2].Value, @"-?\d+(\.\d+)?([eE][-+]?\d+)?");  // 4 corners x (x, y, z)
            float F(int i) => float.Parse(v[i].Value, System.Globalization.CultureInfo.InvariantCulture);
            frame[int.Parse(m.Groups[1].Value)] = new[] { new Vector3(F(0), F(1), F(2)), new Vector3(F(3), F(4), F(5)), new Vector3(F(6), F(7), F(8)), new Vector3(F(9), F(10), F(11)) };
        }
        Debug.Log($"EyeTracker: paper frame, {frame.Count} markers");
        return frame;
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
        if (!Application.isEditor && Keyboard.current != null && Keyboard.current.escapeKey.wasPressedThisFrame) Application.Quit();
        if (Keyboard.current != null && Keyboard.current.rKey.wasPressedThisFrame) record = !record;
        if (Keyboard.current != null && Keyboard.current.sKey.wasPressedThisFrame) saveSnapshot = true;
        if (Keyboard.current != null && Keyboard.current.pKey.wasPressedThisFrame) SetTarget(target == Target.Paper ? Target.Screen : Target.Paper);
        if (Keyboard.current != null && Keyboard.current.mKey.wasPressedThisFrame) SetTarget(target == Target.None ? Target.Screen : Target.None);
        if (Keyboard.current != null && Keyboard.current.hKey.wasPressedThisFrame) showStatus = !showStatus;
        if (Keyboard.current != null && Keyboard.current.nKey.wasPressedThisFrame) OpenCamera(cameraIndex + 1);
        appFps = Mathf.Lerp(appFps, 1f / Mathf.Max(Time.unscaledDeltaTime, 1e-4f), 0.05f);
        if (record && csv == null) StartRecording();
        if (!record && csv != null) StopRecording();

        if (capture == IntPtr.Zero) return;
        if (Screen.width != gameViewW || Screen.height != gameViewH)  // e.g. fullscreen toggled during Play
        {
            gameViewW = Screen.width; gameViewH = Screen.height;
            SetTarget(target);
        }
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
        FrameWidth = w; FrameHeight = h; FrameId++;
        procStart = System.Diagnostics.Stopwatch.GetTimestamp();
        int n = target == Target.None ? 0 : ArucoBridge.ab_detect_markers(pixels, w, h, 0, ids, corners, ids.Length);
        if (saveSnapshot) { saveSnapshot = false; SaveSnapshot(w, h, n); }

        float now = Time.realtimeSinceStartup, reproj;
        int markers = 0;
        string what;
        if (target == Target.None)
        {
            if (!FollowFrame(w, h, now)) { status = $"looking for the screen's black frame, camera {w}x{h} @ {fps:F0} fps"; Log(now, 0, "frame"); return; }
            reproj = info[1];
            what = $"no markers, black frame {info[0] * 100:F0} % seen";
        }
        else if (!PoseFromMarkers(n, w, h, now, out markers, out reproj)) return;
        else what = $"{markers} {(target == Target.Paper ? "paper" : "screen")} markers";

        // The pose is W -> C: X_C = R X_W + t. The camera (eye) in W is C_W = -R^T t.
        ArucoBridge.ab_rodrigues(rvec, R);
        var eyeW = new Vector3(
            (float)-(R[0] * tvec[0] + R[3] * tvec[1] + R[6] * tvec[2]),
            (float)-(R[1] * tvec[0] + R[4] * tvec[1] + R[7] * tvec[2]),
            (float)-(R[2] * tvec[0] + R[5] * tvec[1] + R[8] * tvec[2]));

        if (eyeW.z <= 0) { status = $"eye behind screen ({eyeW.z:F0} mm), ignored"; Log(now, markers, "behind", eyeW, reproj); return; }
        if (maxReprojectionPx > 0 && reproj > maxReprojectionPx)
        {
            rejectedReprojection++;
            status = $"pose rejected: reprojection {reproj:F2} px > {maxReprojectionPx} px";
            Log(now, markers, "reprojection", eyeW, reproj);
            return;
        }

        float hw = overlay.screenWidthMm / 2, hh = overlay.WindowHeightMm / 2;
        ArucoBridge.ab_project_points(new[] { -hw, hh, 0, hw, hh, 0, hw, -hh, 0, -hw, -hh, 0f }, 4, rvec, tvec, K, dist, ScreenCornersPx);
        ScreenCornersTime = Time.time;

        // Kalman filter on the eye position (with the innovation gate). After a tracking gap, restart.
        float dt = now - lastMeasurement;
        if (lastMeasurement < 0 || dt > 0.5f) kalman.Reset();
        lastMeasurement = now;
        Vector3 filtered = eyeW;
        bool used = true;
        if (useKalman)
        {
            used = kalman.Update(eyeW, dt, sigmaAcceleration, MeasurementNoise(eyeW.z), gate, maxRejectedInARow, out filtered);
            if (!used) rejectedGate++;
        }
        Log(now, markers, used ? "ok" : "gate", eyeW, reproj, filtered);

        transform.position = new Vector3(filtered.x, filtered.y, -filtered.z);  // W -> Unity: flip z
        status = $"{what}, eye W = ({filtered.x:F0}, {filtered.y:F0}, {filtered.z:F0}) mm, reprojection {reproj:F2} px, camera {w}x{h} @ {fps:F0} fps, app {appFps:F0} fps, processing {procMs:F1} ms\n" +
                 $"jitter (last 60): raw {Jitter(rawHistory, eyeW):F1} mm, filtered {Jitter(filteredHistory, filtered):F1} mm | " +
                 $"rejected: reprojection {rejectedReprojection}, gate {rejectedGate}" + (csv != null ? " | REC" : "");
    }

    // Kalman measurement noise at distance d from the screen:  sigma_xy(d) = sigma_xy * (d / d0)^3,  d0 = noiseDistanceMm.
    // Why cubed: the markers shrink with 1/d, the tilt they show gets less certain with 1/d^2, and the eye sits d away from the
    // screen, so sideways error = tilt error * d. Depth comes from the marker size and stays accurate: sigma_z is not scaled.
    // Not below d0 (nothing to gain) and not above 2 d0 (the filter would get too slow).
    Vector3 MeasurementNoise(float distance)
    {
        float s = Mathf.Pow(Mathf.Clamp(distance / noiseDistanceMm, 1f, 2f), 3);
        return new Vector3(sigmaMeasurement.x * s, sigmaMeasurement.y * s, sigmaMeasurement.z);
    }

    // Marker-less pose into rvec/tvec. False while the screen is not found.
    bool FollowFrame(int w, int h, float now)
    {
        float[] size = { overlay.screenWidthMm, overlay.WindowHeightMm, bezelSideMm, bezelTopMm };
        if (locked) locked = ArucoBridge.ab_find_screen(pixels, w, h, size, K, dist, 1, rvec, tvec, info) != 0;
        if (search != null && search.IsCompleted)
        {
            Found f = search.Result;
            search = null;
            // The search saw a picture ~3 frames old: follow it into this one, keep whichever pose fits better.
            if (f.ok && ArucoBridge.ab_find_screen(pixels, w, h, size, K, dist, 1, f.r, f.t, f.info) != 0 && (!locked || f.info[0] > info[0] + 0.05f))
            {
                f.r.CopyTo(rvec, 0); f.t.CopyTo(tvec, 0); f.info.CopyTo(info, 0);
                locked = true;
            }
        }
        if (search == null && (!locked || now - searchTime > 1f))
        {
            searchTime = now;
            var frame = (byte[])pixels.Clone();
            search = Task.Run(() =>
            {
                var f = new Found();
                f.ok = ArucoBridge.ab_find_screen(frame, w, h, size, K, dist, 0, f.r, f.t, f.info) != 0;
                return f;
            });
        }
        return locked;
    }

    bool PoseFromMarkers(int n, int w, int h, float now, out int markers, out float reproj)
    {
        reproj = 0;
        // In composite mode the monitor shows the camera video, so smaller copies of the markers can appear
        // in it. Keep only the largest detection of each ID (the real one).
        var best = new Dictionary<int, int>();
        for (int i = 0; i < n; i++)
            if (!best.TryGetValue(ids[i], out int j) || MarkerArea(i) > MarkerArea(j)) best[ids[i]] = i;

        // Pair each detected corner (pixels) with its known position on the screen (mm, W).
        var obj = new List<float>();
        var img = new List<float>();
        foreach (int i in best.Values)
        {
            if (!markerCornersW.TryGetValue(ids[i], out Vector3[] cw)) continue;
            for (int c = 0; c < 4; c++)
            {
                obj.Add(cw[c].x); obj.Add(cw[c].y); obj.Add(cw[c].z);
                img.Add(corners[i * 8 + c * 2]); img.Add(corners[i * 8 + c * 2 + 1]);
            }
        }
        markers = obj.Count / 12;
        if (markers < 2)  // ponytail: 2+ markers for a stable pose
        { status = $"{markers} {(target == Target.Paper ? "paper" : "screen")} markers visible, camera {w}x{h} @ {fps:F0} fps"; Log(now, markers, "markers"); return false; }
        float[] objArr = obj.ToArray(), imgArr = img.ToArray();
        // Pose and its reprojection error (px). Markers that don't fit the others are left out.
        var used = new int[markers];
        reproj = ArucoBridge.ab_solve_markers(objArr, imgArr, markers, foreignMarkerPx, K, dist, used, rvec, tvec);
        if (reproj < 0) { status = "solvePnP failed"; Log(now, markers, "pnp"); return false; }
        markers = System.Linq.Enumerable.Sum(used);
        return true;
    }

    // One CSV row per processed camera frame. Empty cells where there was no pose / no filter output.
    // Called once at the end of every processed frame, so it also stops the processing timer.
    void Log(float t, int markers, string reason, Vector3? raw = null, float reproj = float.NaN, Vector3? filtered = null)
    {
        procMs = (System.Diagnostics.Stopwatch.GetTimestamp() - procStart) * 1000f / System.Diagnostics.Stopwatch.Frequency;
        if (csv == null) return;
        string V(Vector3? v) => v.HasValue ? $"{v.Value.x:F2},{v.Value.y:F2},{v.Value.z:F2}" : ",,";
        csv.WriteLine(FormattableString.Invariant(
            $"{t:F4},{markers},{V(raw)},{(float.IsNaN(reproj) ? "" : reproj.ToString("F3", System.Globalization.CultureInfo.InvariantCulture))},{(reason == "ok" || reason == "gate" ? kalman.LastGateDistance.ToString("F2", System.Globalization.CultureInfo.InvariantCulture) : "")},{reason},{V(filtered)},{procMs:F2},{appFps:F1}"));
    }

    // Saves the camera frame (PNG) and what the tracker used (JSON) next to the recordings.
    void SaveSnapshot(int w, int h, int n)
    {
        string folder = Path.GetFullPath(RecordFolder());
        Directory.CreateDirectory(folder);
        string name = Path.Combine(folder, $"snapshot_{DateTime.Now:yyyyMMdd_HHmmss}");

        var tex = new Texture2D(w, h, TextureFormat.RGBA32, false);
        var flipped = new byte[pixels.Length];  // Texture2D rows start at the bottom
        for (int y = 0; y < h; y++) Buffer.BlockCopy(pixels, y * w * 4, flipped, (h - 1 - y) * w * 4, w * 4);
        tex.LoadRawTextureData(flipped);
        File.WriteAllBytes(name + ".png", tex.EncodeToPNG());
        Destroy(tex);

        var inv = System.Globalization.CultureInfo.InvariantCulture;
        string Nums(IEnumerable<double> v) => string.Join(", ", System.Linq.Enumerable.Select(v, x => x.ToString("R", inv)));
        var markers = new List<string>();
        for (int i = 0; i < n; i++)
            markers.Add($"{{\"id\": {ids[i]}, \"corners_px\": [{Nums(System.Linq.Enumerable.Select(new ArraySegment<float>(corners, i * 8, 8), x => (double)x))}]}}");
        File.WriteAllText(name + ".json",
            $"{{\"image_size\": [{w}, {h}], \"game_view_px\": [{Screen.width}, {Screen.height}],\n" +
            $" \"overlay_mm\": [{overlay.screenWidthMm.ToString(inv)}, {overlay.WindowHeightMm.ToString(inv)}, {overlay.markerMm.ToString(inv)}, {overlay.quietMm.ToString(inv)}],\n" +
            $" \"K\": [{Nums(K)}], \"dist\": [{Nums(dist)}],\n \"markers\": [\n  {string.Join(",\n  ", markers)}]}}\n");
        Debug.Log($"EyeTracker: saved {name}.png/.json ({n} markers)");
    }

    // Editor: recordFolder relative to the project. Build: recordings/ next to the .app (dataPath = X.app/Contents) if it exists,
    // else ~/Movies/Screen-as-Window (macOS runs a downloaded app from a read-only place).
    public string RecordFolder()
    {
        if (Application.isEditor) return Path.Combine(Directory.GetCurrentDirectory(), recordFolder);
        string next = Path.Combine(Application.dataPath, "../../recordings");
        return Directory.Exists(next) ? next : Path.Combine(Environment.GetEnvironmentVariable("HOME"), "Movies/Screen-as-Window");
    }

    void StartRecording()
    {
        string folder = RecordFolder();
        Directory.CreateDirectory(folder);
        string path = Path.GetFullPath(Path.Combine(folder, $"eye_{DateTime.Now:yyyyMMdd_HHmmss}.csv"));
        csv = new StreamWriter(path);
        csv.WriteLine($"# sigmaA={sigmaAcceleration} sigmaM={sigmaMeasurement} noiseDistance={noiseDistanceMm} gate={gate} maxRejected={maxRejectedInARow} maxReprojPx={maxReprojectionPx} useKalman={useKalman}");
        csv.WriteLine("time_s,markers,raw_x,raw_y,raw_z,reproj_px,gate_d2,reason,filt_x,filt_y,filt_z,proc_ms,app_fps");
        Debug.Log($"EyeTracker: recording to {path}");
    }

    void StopRecording()
    {
        csv.Close();
        csv = null;
        Debug.Log("EyeTracker: recording stopped");
    }

    // Area of detected marker i in px^2 (shoelace formula over its 4 corners).
    float MarkerArea(int i)
    {
        float a = 0;
        for (int c = 0; c < 4; c++)
        {
            int k = i * 8 + c * 2, l = i * 8 + (c + 1) % 4 * 2;
            a += corners[k] * corners[l + 1] - corners[l] * corners[k + 1];
        }
        return Mathf.Abs(a) / 2;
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
        var light = GetComponent<RoomLight>();
        GUI.Label(new Rect(Screen.width / 2 - 350, Screen.height / 2 - 50, 700, 80), cameraLabel + "\n" + status + (light ? "\n" + light.Status : ""));
    }

    void OnDisable()
    {
        if (capture != IntPtr.Zero) ArucoBridge.ab_camera_close(capture);
        capture = IntPtr.Zero;
        if (csv != null) StopRecording();
        record = false;
    }
}
