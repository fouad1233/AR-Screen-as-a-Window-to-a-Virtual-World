using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;

// "Own virtual world" for the assignment: an aquarium behind the screen, built at start-up from
// primitives (no scene editing). Tab switches between it and the calibration scene (object "Calibration").
// Depth cues: tank walls glued to the screen edges, fish at many depths (two swim out through the
// glass, z_W > 0), rocks and plants from 5 cm to 85 cm, rising bubbles, colours fading with depth.
// Unity frame: x right, y up, z = -z_W (into the tank), mm; screen = the tank's front glass at z = 0.
[RequireComponent(typeof(Camera))]
public class FishTankWorld : MonoBehaviour
{
    public float screenWidthMm = 286.5f;
    public float depthMm = 900f;
    public Color water = new Color(0.02f, 0.12f, 0.22f);

    GameObject root, calibration;
    Camera cam;
    Color calibrationBackground;
    Material baseMaterial;

    class Fish { public Transform t, tail; public Vector3 centre, radius; public float speed, phase; }
    readonly List<Fish> fish = new List<Fish>();
    readonly List<Transform> bubbles = new List<Transform>(), plants = new List<Transform>();

    void Start()
    {
        cam = GetComponent<Camera>();
        calibrationBackground = cam.backgroundColor;
        calibration = GameObject.Find("Calibration");
        Build();
        root.SetActive(false);
    }

    void Update()
    {
        if (Keyboard.current != null && Keyboard.current.tabKey.wasPressedThisFrame)
        {
            bool tank = !root.activeSelf;
            root.SetActive(tank);
            if (calibration != null) calibration.SetActive(!tank);
            cam.backgroundColor = tank ? water : calibrationBackground;
        }
        if (!root.activeSelf) return;

        float t = Time.time;
        foreach (Fish f in fish)
        {
            float a = f.phase + t * f.speed;
            Vector3 p = f.centre + new Vector3(f.radius.x * Mathf.Cos(a), f.radius.y * Mathf.Sin(2 * a), f.radius.z * Mathf.Sin(a));
            Vector3 v = new Vector3(-f.radius.x * Mathf.Sin(a), 2 * f.radius.y * Mathf.Cos(2 * a), f.radius.z * Mathf.Cos(a)) * Mathf.Sign(f.speed);
            f.t.localPosition = p;
            if (v.sqrMagnitude > 1e-6f) f.t.localRotation = Quaternion.LookRotation(v);
            f.tail.localRotation = Quaternion.Euler(0, 25 * Mathf.Sin(t * 9 + f.phase), 0);
        }
        float h = ScreenHeight() / 2;
        foreach (Transform b in bubbles)
        {
            Vector3 p = b.localPosition;
            p.y += 45 * Time.deltaTime;
            if (p.y > h) p.y = -h;
            p.x += 3 * Mathf.Sin(t * 3 + p.z) * Time.deltaTime;
            b.localPosition = p;
        }
        for (int i = 0; i < plants.Count; i++)
            plants[i].localRotation = Quaternion.Euler(8 * Mathf.Sin(t * 1.3f + i), 0, 10 * Mathf.Sin(t * 0.9f + i * 1.7f));
    }

    // Same rule as ScreenMarkerOverlay.WindowHeightMm: the window is the Game view.
    float ScreenHeight() => screenWidthMm * cam.pixelHeight / cam.pixelWidth;

    void Build()
    {
        root = new GameObject("FishTankWorld");
        // The primitive's default material (URP Lit) is always in the build; Shader.Find might not be.
        var probe = GameObject.CreatePrimitive(PrimitiveType.Cube);
        baseMaterial = probe.GetComponent<Renderer>().sharedMaterial;
        Destroy(probe);

        float w = screenWidthMm / 2, h = ScreenHeight() / 2, d = depthMm;
        var sand = new Color(0.76f, 0.66f, 0.45f);
        var glass = new Color(0.08f, 0.25f, 0.35f);

        // Tank: floor, back and side walls start exactly at the screen edges (like the tunnel).
        Box("Sand", new Vector3(0, -h - 5, d / 2), new Vector3(2 * w + 20, 10, d), sand, true);
        Box("Back", new Vector3(0, 0, d + 5), new Vector3(2 * w, 2 * h, 10), glass, false);
        Box("Left", new Vector3(-w - 5, 0, d / 2), new Vector3(10, 2 * h, d), glass * 1.2f, false);
        Box("Right", new Vector3(w + 5, 0, d / 2), new Vector3(10, 2 * h, d), glass * 1.2f, false);
        Box("Top", new Vector3(0, h + 5, d / 2), new Vector3(2 * w, 10, d), glass * 0.7f, false);

        // Rocks and plants on the sand at known depths.
        var rocks = new[] { new Vector4(-90, 0, 60, 45), new Vector4(70, 0, 250, 60), new Vector4(-40, 0, 520, 80), new Vector4(100, 0, 820, 90) };
        foreach (Vector4 r in rocks)
            Sphere("Rock", new Vector3(r.x, -h + r.w * 0.25f, r.z), new Vector3(r.w * 1.3f, r.w * 0.6f, r.w), new Color(0.35f, 0.33f, 0.32f));
        var plantSpots = new[] { new Vector3(-120, 0, 120), new Vector3(-60, 0, 380), new Vector3(120, 0, 450), new Vector3(20, 0, 700), new Vector3(-110, 0, 800) };
        foreach (Vector3 s in plantSpots)
        {
            var pivot = new GameObject("Plant").transform;
            pivot.SetParent(root.transform, false);
            pivot.localPosition = new Vector3(s.x, -h, s.z);
            float tall = 90 + s.z * 0.08f;
            var leaf = Make(PrimitiveType.Cube, "Leaf", new Vector3(0, tall / 2, 0), new Vector3(7, tall, 3), Tint(new Color(0.15f, 0.6f, 0.25f), s.z));
            leaf.SetParent(pivot, false);
            plants.Add(pivot);
        }

        // Fish: (centre, radius of the loop, colour, size). The first two cross the glass into the room.
        AddFish(new Vector3(0, 10, 0), new Vector3(110, 6, 90), new Color(1f, 0.45f, 0.05f), 1.0f, 0.5f);
        AddFish(new Vector3(30, -30, 20), new Vector3(80, 8, 70), new Color(1f, 0.85f, 0.1f), 0.7f, -0.7f);
        AddFish(new Vector3(-20, 30, 250), new Vector3(100, 12, 80), new Color(0.2f, 0.6f, 1f), 1.1f, 0.4f);
        AddFish(new Vector3(40, -10, 450), new Vector3(90, 10, 120), new Color(0.9f, 0.2f, 0.3f), 1.4f, -0.3f);
        AddFish(new Vector3(-30, 20, 650), new Vector3(100, 15, 100), new Color(0.6f, 0.9f, 0.9f), 1.8f, 0.25f);
        AddFish(new Vector3(0, 0, 800), new Vector3(110, 20, 60), new Color(1f, 0.6f, 0.8f), 2.2f, -0.2f);

        // Bubble columns at three depths.
        foreach (Vector3 c in new[] { new Vector3(-100, 0, 60), new Vector3(90, 0, 300), new Vector3(-50, 0, 600) })
            for (int i = 0; i < 8; i++)
                bubbles.Add(Sphere("Bubble", new Vector3(c.x, -h + i * 2 * h / 8, c.z), Vector3.one * (5 + i % 3), new Color(0.8f, 0.95f, 1f)));
    }

    void AddFish(Vector3 centre, Vector3 radius, Color colour, float size, float speed)
    {
        var body = Make(PrimitiveType.Sphere, "Fish", centre, new Vector3(12, 20, 40) * size, Tint(colour, centre.z));
        // Children of a scaled body would stretch; keep the tail under a pivot at the body's back instead.
        var fishRoot = new GameObject("FishRoot").transform;
        fishRoot.SetParent(root.transform, false);
        body.SetParent(fishRoot, false);
        body.localPosition = Vector3.zero;
        var tailPivot = new GameObject("TailPivot").transform;
        tailPivot.SetParent(fishRoot, false);
        tailPivot.localPosition = new Vector3(0, 0, -18 * size);
        var tail = Make(PrimitiveType.Cube, "Tail", new Vector3(0, 0, -7 * size), new Vector3(2, 16, 14) * size, Tint(colour * 0.8f, centre.z));
        tail.SetParent(tailPivot, false);
        fish.Add(new Fish { t = fishRoot, tail = tailPivot, centre = centre, radius = radius, speed = speed, phase = fish.Count * 1.3f });
    }

    // Colours fade toward the water colour with depth (a hand-made fog; URP strips fog variants in builds).
    Color Tint(Color c, float z) => Color.Lerp(c, water, Mathf.Clamp01(z / 1400f) * 0.7f);

    Transform Box(string name, Vector3 pos, Vector3 size, Color c, bool tintByDepth) =>
        Make(PrimitiveType.Cube, name, pos, size, tintByDepth ? Tint(c, pos.z * 0.5f) : c);

    Transform Sphere(string name, Vector3 pos, Vector3 size, Color c) => Make(PrimitiveType.Sphere, name, pos, size, Tint(c, pos.z));

    Transform Make(PrimitiveType type, string name, Vector3 pos, Vector3 size, Color c)
    {
        var go = GameObject.CreatePrimitive(type);
        go.name = name;
        Destroy(go.GetComponent<Collider>());
        go.transform.SetParent(root.transform, false);
        go.transform.localPosition = pos;
        go.transform.localScale = size;
        var m = new Material(baseMaterial);
        m.SetColor("_BaseColor", c);
        go.GetComponent<Renderer>().sharedMaterial = m;
        return go.transform;
    }
}
