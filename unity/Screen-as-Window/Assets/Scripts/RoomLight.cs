using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Rendering;

// Virtual lighting that follows the real room (O key toggles, to compare with the fixed light).
// Normal light = the brightest room seen since the light was switched on; press O twice to start again.
// Mean colour of the camera pixels outside the screen quad -> colour and strength of the scene's
// directional light, ambient light and reflections. Seen in the aquarium (the calibration scene is unlit).
// ponytail: one mean colour, no light direction; and the phone's auto-exposure / white balance hide part
// of a change in the room, so lock them for the full effect.
[RequireComponent(typeof(EyeTracker))]
public class RoomLight : MonoBehaviour
{
    public bool matchRoom = true;
    public Vector2 levelRange = new Vector2(0.15f, 2f);
    public float smoothSeconds = 0.5f;

    EyeTracker tracker;
    Light sun;
    float sunIntensity, reflections;
    Color sunColor, ambient;
    long lastFrame = -1;
    float lastTime = -1;
    Color room;
    float reference = -1;  // room brightness that gives the scene its normal light, -1 = take the next one
    public string Status { get; private set; } = "";

    void Start()
    {
        tracker = GetComponent<EyeTracker>();
        foreach (Light l in FindObjectsByType<Light>(FindObjectsSortMode.None))
            if (l.type == LightType.Directional) sun = l;
        sunIntensity = sun.intensity; sunColor = sun.color; reflections = RenderSettings.reflectionIntensity;
        // Mean light of the sky (constant term of the ambient probe, linear), so the scene keeps its brightness with a flat ambient.
        SphericalHarmonicsL2 sky = RenderSettings.ambientProbe;
        ambient = new Color(sky[0, 0], sky[1, 0], sky[2, 0]);
        RenderSettings.ambientMode = AmbientMode.Flat;
        Apply(Color.white, 1);
    }

    // LateUpdate, not Update: EyeTracker.Update must have handled this frame first, and Unity does not guarantee
    // the order of two Updates.
    void LateUpdate()
    {
        if (Keyboard.current != null && Keyboard.current.oKey.wasPressedThisFrame)
        {
            matchRoom = !matchRoom;
            lastTime = -1; reference = -1;
            if (!matchRoom) { Apply(Color.white, 1); Status = "room light off (O)"; }
        }
        // Only with a fresh pose: otherwise the screen's own light would be measured as room light.
        if (!matchRoom || tracker.Frame == null || tracker.FrameId == lastFrame || tracker.ScreenCornersTime != Time.time) return;
        lastFrame = tracker.FrameId;
        if (!RoomColour(tracker.Frame, tracker.FrameWidth, tracker.FrameHeight, tracker.ScreenCornersPx, out Color measured)) return;
        float sinceLast = Time.time - lastTime;
        float k = lastTime < 0 ? 1 : 1 - Mathf.Exp(-sinceLast / smoothSeconds);
        lastTime = Time.time;
        room = Color.Lerp(room, measured, k);
        // A dark first frame must not stay the reference: follow a brighter room, slowly (10 s) so that a short
        // flash of the phone's auto-exposure hardly counts. It never falls, otherwise the dark room would become normal.
        if (reference >= 0) reference = Mathf.Max(reference, Mathf.Lerp(reference, Grey(room), 1 - Mathf.Exp(-sinceLast / 10)));
        ApplyRoom(room);
    }

    static float Grey(Color c) => 0.2126f * c.r + 0.7152f * c.g + 0.0722f * c.b;

    public void ApplyRoom(Color linear)
    {
        float grey = Grey(linear);
        if (reference < 0) reference = Mathf.Max(grey, 0.005f);
        float max = Mathf.Max(linear.r, linear.g, linear.b, 1e-4f);
        float level = Mathf.Clamp(grey / reference, levelRange.x, levelRange.y);
        Apply(new Color(linear.r / max, linear.g / max, linear.b / max), level);
        Status = $"room light {level:F2} (room {grey:F3}, normal {reference:F3})";
    }

    // tint: linear colour, largest channel 1.
    void Apply(Color tint, float level)
    {
        sun.color = sunColor * tint.gamma;
        sun.intensity = sunIntensity * level;
        RenderSettings.ambientLight = (ambient * tint * level).gamma;
        RenderSettings.reflectionIntensity = Mathf.Clamp01(reflections * level);
    }

    // Mean linear colour of every 16th pixel outside the screen quad (grown 15% to skip the bezel glow).
    public static bool RoomColour(byte[] px, int w, int h, float[] quad, out Color mean)
    {
        var q = new Vector2[4];
        Vector2 centre = Vector2.zero;
        for (int i = 0; i < 4; i++) { q[i] = new Vector2(quad[2 * i], quad[2 * i + 1]); centre += q[i] / 4; }
        for (int i = 0; i < 4; i++) q[i] = centre + (q[i] - centre) * 1.15f;
        Vector3 sum = Vector3.zero; int n = 0, total = 0;
        for (int y = 8; y < h; y += 16)
            for (int x = 8; x < w; x += 16)
            {
                total++;
                bool inside = true;  // corners are clockwise on the image: inside = right of all 4 edges
                for (int e = 0; e < 4 && inside; e++)
                {
                    Vector2 a = q[e], d = q[(e + 1) % 4] - a;
                    inside = d.x * (y - a.y) - d.y * (x - a.x) >= 0;
                }
                if (inside) continue;
                int i = (y * w + x) * 4;
                sum += new Vector3(Mathf.GammaToLinearSpace(px[i] / 255f), Mathf.GammaToLinearSpace(px[i + 1] / 255f), Mathf.GammaToLinearSpace(px[i + 2] / 255f));
                n++;
            }
        mean = n > 0 ? new Color(sum.x / n, sum.y / n, sum.z / n) : Color.black;
        return n > total / 20;  // the screen fills the picture: too little room visible
    }
}
