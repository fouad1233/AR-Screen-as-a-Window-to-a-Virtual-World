using UnityEngine;
using UnityEngine.InputSystem;

// Project stage 6, compositing. C toggles between:
//   fish-tank: Eye Camera draws the off-axis view on the monitor (bonus mode), and
//   composite: the monitor shows the camera video with the screen area replaced by the off-axis view,
//              warped by a homography from the 4 screen corners (Resources/Composite.shader).
// The on-screen markers stay drawn on top in both modes, so tracking keeps working.
[RequireComponent(typeof(EyeTracker), typeof(Camera))]
public class Compositor : MonoBehaviour
{
    public bool composite;
    public float featherUv = 0.004f;    // soft edge, fraction of the window
    public float holdSeconds = 0.3f;    // keep the last screen quad this long when the pose is lost

    EyeTracker tracker;
    Camera cam;
    RenderTexture window;
    Texture2D cameraFrame, output;
    Material material;
    Camera screenCamera;  // composite mode: clears the screen black (Eye Camera draws into `window`)
    long uploadedFrame = -1;
    readonly double[] H = new double[9];
    static readonly float[] WindowUv = { 0, 1, 1, 1, 1, 0, 0, 0 };  // TL, TR, BR, BL

    void Awake()
    {
        tracker = GetComponent<EyeTracker>();
        cam = GetComponent<Camera>();
        material = new Material(Shader.Find("Hidden/Composite"));
        screenCamera = new GameObject("Composite Screen Camera").AddComponent<Camera>();
        screenCamera.cullingMask = 0;
        screenCamera.clearFlags = CameraClearFlags.SolidColor;
        screenCamera.backgroundColor = Color.black;
        screenCamera.enabled = false;
    }

    // LateUpdate: after EyeTracker.Update, so frame and corners belong together.
    void LateUpdate()
    {
        if (Keyboard.current != null && Keyboard.current.cKey.wasPressedThisFrame) composite = !composite;
        screenCamera.enabled = composite;
        if (!composite) { cam.targetTexture = null; return; }

        // Window render at the Game view's size, so OffAxisProjection keeps the same aspect.
        if (window == null || window.width != Screen.width || window.height != Screen.height)
        {
            if (window != null) { cam.targetTexture = null; window.Release(); }
            window = new RenderTexture(Screen.width, Screen.height, 24);
            material.SetTexture("_WinTex", window);
        }
        cam.targetTexture = window;

        if (tracker.Frame == null || tracker.FrameWidth == 0) return;
        if (tracker.FrameId != uploadedFrame)
        {
            if (cameraFrame == null || cameraFrame.width != tracker.FrameWidth || cameraFrame.height != tracker.FrameHeight)
                cameraFrame = new Texture2D(tracker.FrameWidth, tracker.FrameHeight, TextureFormat.RGBA32, false);
            cameraFrame.LoadRawTextureData(tracker.Frame);
            cameraFrame.Apply(false);
            uploadedFrame = tracker.FrameId;
        }

        bool valid = tracker.ScreenCornersTime >= 0 && Time.time - tracker.ScreenCornersTime < holdSeconds &&
                     ArucoBridge.ab_find_homography(tracker.ScreenCornersPx, WindowUv, 4, H) == 1;
        var m = Matrix4x4.identity;
        for (int r = 0; r < 3; r++) for (int c = 0; c < 3; c++) m[r, c] = (float)H[r * 3 + c];
        material.SetMatrix("_H", m);
        material.SetVector("_CamSize", new Vector4(cameraFrame.width, cameraFrame.height));
        material.SetFloat("_Feather", featherUv);
        material.SetFloat("_Valid", valid ? 1 : 0);
    }

    void OnGUI()
    {
        GUI.depth = 10;  // behind the markers (-10); set on every event, Unity sorts scripts by it
        if (!composite || cameraFrame == null || Event.current.type != EventType.Repaint) return;
        GUI.DrawTexture(new Rect(0, 0, Screen.width, Screen.height), Texture2D.blackTexture);
        // Camera video fills the whole screen; the 16:9 video loses 5 % on the left and right of a 16:10 screen.
        // No black bars: the marker-less tracker would take the edge of a bar for the edge of the screen.
        float scale = Mathf.Max((float)Screen.width / cameraFrame.width, (float)Screen.height / cameraFrame.height);
        float w = cameraFrame.width * scale, h = cameraFrame.height * scale;
        Graphics.DrawTexture(new Rect((Screen.width - w) / 2, (Screen.height - h) / 2, w, h), cameraFrame, material);
    }

    // For VideoRecorder: the composite picture at camera resolution, RGBA, bottom row first. False in fish-tank mode.
    // `rgba` must hold one camera frame.
    public bool ReadOutput(byte[] rgba)
    {
        if (!composite || cameraFrame == null) return false;
        int w = cameraFrame.width, h = cameraFrame.height;
        RenderTexture before = RenderTexture.active, target = RenderTexture.GetTemporary(w, h, 0, RenderTextureFormat.ARGB32);
        Graphics.Blit(cameraFrame, target, material);  // same shader as on the screen
        RenderTexture.active = target;
        if (output == null || output.width != w || output.height != h) output = new Texture2D(w, h, TextureFormat.RGBA32, false);
        output.ReadPixels(new Rect(0, 0, w, h), 0, 0, false);
        output.GetRawTextureData<byte>().CopyTo(rgba);
        RenderTexture.active = before;
        RenderTexture.ReleaseTemporary(target);
        return true;
    }

    void OnDisable()
    {
        cam.targetTexture = null;
        if (window != null) window.Release();
    }
}
