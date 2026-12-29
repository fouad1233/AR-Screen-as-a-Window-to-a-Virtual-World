using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Rendering;

// Virtual lighting that follows the real room (O key toggles, to compare with the fixed light).
// The room at the moment it is switched on counts as normal light; press O twice to take a new reference.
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

    void Update()
    {
        if (Keyboard.current != null && Keyboard.current.oKey.wasPressedThisFrame)
        {
            matchRoom = !matchRoom;
            lastTime = -1; reference = -1;
            if (!matchRoom) Apply(Color.white, 1);
        }
        // Only with a fresh pose: otherwise the screen's own light would be measured as room light.
        if (!matchRoom || tracker.Frame == null || tracker.FrameId == lastFrame || tracker.ScreenCornersTime != Time.time) return;
        lastFrame = tracker.FrameId;
        if (!RoomColour(tracker.Frame, tracker.FrameWidth, tracker.FrameHeight, tracker.ScreenCornersPx, out Color measured)) return;
        float k = lastTime < 0 ? 1 : 1 - Mathf.Exp(-(Time.time - lastTime) / smoothSeconds);
        lastTime = Time.time;
        room = Color.Lerp(room, measured, k);
        ApplyRoom(room);
    }

    public void ApplyRoom(Color linear)
    {
        float grey = 0.2126f * linear.r + 0.7152f * linear.g + 0.0722f * linear.b;
        if (reference < 0) reference = Mathf.Max(grey, 0.005f);
        float max = Mathf.Max(linear.r, linear.g, linear.b, 1e-4f);
        Apply(new Color(linear.r / max, linear.g / max, linear.b / max), Mathf.Clamp(grey / reference, levelRange.x, levelRange.y));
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
