using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Rendering;

// The aquarium's light follows the light of the real room. O key: on / off.
//
// IDEA  The camera pixels outside the screen show the room: their mean gives its brightness and colour.
//
//   Step 1  IsInside       leave out the screen, it has its own light
//   Step 2  MeasureRoom    mean linear colour of the other pixels       m = sum L(I) / N
//   Step 3  FollowRoom     smooth it over time                          room += k (m - room)
//   Step 4  Brightness     one number for how bright it is              g = 0.2126 r + 0.7152 g + 0.0722 b
//   Step 5  FollowRoom     compare with the normal room                 level = g / normal
//   Step 6  FollowRoom     colour without brightness                    tint = room / max(r, g, b)
//   Step 7  SetLights      multiply the scene's lights by level and tint
//
// ponytail: no light direction, and the colour of walls and tables counts as light colour.
// The phone's auto-exposure and white balance hide part of a change: lock them for the full effect.
[RequireComponent(typeof(EyeTracker))]
public class RoomLight : MonoBehaviour
{
    public bool matchRoom = true;
    public Vector2 levelRange = new Vector2(0.15f, 2f);  // darkest and brightest light level
    public float smoothSeconds = 0.5f;

    const float NormalSeconds = 10;       // slow, so a short flash of the auto-exposure hardly changes the normal room
    const float ScreenMargin = 1.15f;     // the screen is left out 15 % larger, because of the glow around it
    const int PixelStep = 16;             // every 16th pixel in x and y is enough for a mean

    public string Status { get; private set; } = "";

    EyeTracker tracker;
    Light sun;
    float sunIntensity, reflections;      // the scene's own light: what level 1 and a white tint give
    Color sunColor, ambient;

    Color room;                           // smoothed colour of the room (linear)
    float normal;                         // brightness of the normal room, 0 = not measured yet
    float lastTime;

    void Start()
    {
        tracker = GetComponent<EyeTracker>();
        sun = FindAnyObjectByType<Light>();  // the scene has one light
        sunIntensity = sun.intensity;
        sunColor = sun.color;
        reflections = RenderSettings.reflectionIntensity;

        // Mean colour of the sky, used as one flat ambient light that can be dimmed.
        SphericalHarmonicsL2 sky = RenderSettings.ambientProbe;
        ambient = new Color(sky[0, 0], sky[1, 0], sky[2, 0]);
        RenderSettings.ambientMode = AmbientMode.Flat;
        SetLights(1, Color.white);
    }

    // LateUpdate: runs after EyeTracker.Update has handled the new camera frame.
    void LateUpdate()
    {
        if (Keyboard.current != null && Keyboard.current.oKey.wasPressedThisFrame) Toggle();

        // Without a pose from this very frame we do not know which pixels are the screen.
        bool screenFound = tracker.ScreenCornersTime == Time.time;
        if (matchRoom && screenFound &&
            MeasureRoom(tracker.Frame, tracker.FrameWidth, tracker.FrameHeight, tracker.ScreenCornersPx, out Color measured))
            FollowRoom(measured, Time.time);
    }

    void Toggle()
    {
        matchRoom = !matchRoom;
        normal = 0;  // measure the normal room again
        SetLights(1, Color.white);
        Status = matchRoom ? "" : "room light off (O)";
    }

    // STEP 1: is the pixel inside the screen?
    // The corners go clockwise in the image, so an inside point is on the right of all 4 sides:
    //     (q[i+1] - q[i]) x (p - q[i]) >= 0
    static bool IsInside(Vector2 p, Vector2[] q)
    {
        for (int i = 0; i < 4; i++)
        {
            Vector2 side = q[(i + 1) % 4] - q[i], toPoint = p - q[i];
            if (side.x * toPoint.y - side.y * toPoint.x < 0) return false;
        }
        return true;
    }

    // STEP 2: mean colour of the pixels outside the screen.
    // Pixel values are gamma coded. Only linear values are proportional to light, so convert first:
    //     L(p) = about (p / 255)^2.2        m = sum L(I) / N
    // Returns false if the screen fills the picture (less than 5 % of the pixels show the room).
    static bool MeasureRoom(byte[] rgba, int width, int height, float[] cornersPx, out Color mean)
    {
        var screen = new Vector2[4];
        for (int i = 0; i < 4; i++) screen[i] = new Vector2(cornersPx[2 * i], cornersPx[2 * i + 1]);
        Vector2 centre = (screen[0] + screen[1] + screen[2] + screen[3]) / 4;
        for (int i = 0; i < 4; i++) screen[i] = centre + (screen[i] - centre) * ScreenMargin;

        Color sum = Color.clear;
        int outside = 0, all = 0;
        for (int y = PixelStep / 2; y < height; y += PixelStep)
            for (int x = PixelStep / 2; x < width; x += PixelStep)
            {
                all++;
                if (IsInside(new Vector2(x, y), screen)) continue;
                int i = (y * width + x) * 4;
                Color pixel = new Color32(rgba[i], rgba[i + 1], rgba[i + 2], 255);
                sum += pixel.linear;
                outside++;
            }
        mean = sum / Mathf.Max(outside, 1);
        return outside > all / 20;
    }

    void FollowRoom(Color measured, float time)
    {
        float dt = time - lastTime;
        lastTime = time;

        if (normal == 0)
        {
            // First measurement: this room is the normal one.
            room = measured;
            normal = Mathf.Max(Brightness(room), 0.005f);
        }

        // STEP 3: move a part k of the way to the new value, so the light does not flicker.
        //     room += k (m - room)        k = 1 - e^(-dt / smoothSeconds)
        room = Color.Lerp(room, measured, 1 - Mathf.Exp(-dt / smoothSeconds));

        // STEP 5: level = brightness / normal.
        // The normal room is the brightest one so far. It never gets darker: a dark room would become normal.
        float brightness = Brightness(room);
        if (brightness > normal) normal = Mathf.Lerp(normal, brightness, 1 - Mathf.Exp(-dt / NormalSeconds));
        float level = Mathf.Clamp(brightness / normal, levelRange.x, levelRange.y);

        // STEP 6: only the colour; the largest channel becomes 1.
        Color tint = room / Mathf.Max(room.maxColorComponent, 1e-4f);

        SetLights(level, tint);
        Status = $"room light {level:F2} (room {brightness:F3}, normal {normal:F3})";
    }

    // STEP 4: relative luminance (standard ITU-R BT.709). The eye is most sensitive to green, least to blue.
    static float Brightness(Color linear) => 0.2126f * linear.r + 0.7152f * linear.g + 0.0722f * linear.b;

    // STEP 7: scene light = its own light * level * tint. Unity wants its colours gamma coded.
    void SetLights(float level, Color tint)
    {
        sun.intensity = sunIntensity * level;
        sun.color = sunColor * tint.gamma;
        RenderSettings.ambientLight = (ambient * tint * level).gamma;
        RenderSettings.reflectionIntensity = Mathf.Clamp01(reflections * level);
    }
}
