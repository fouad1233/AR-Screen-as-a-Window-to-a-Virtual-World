using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;

// "Own virtual world" for the assignment: an aquarium behind the screen, put together at start-up.
// Tab switches between it and the calibration scene (object "Calibration").
// Animals and coral are CC0 models in Resources/Aquarium (see SOURCES.txt there); sand, walls, rocks and
// seaweed are parametric surfaces: position(u, v) and colour(u, v), see Surface().
// Depth cues: tank walls glued to the screen edges, fish at many depths (two swim out through the
// glass, z_W > 0), rocks, coral and seaweed from 5 cm to 85 cm, bubbles, colours fading with depth.
// Unity frame: x right, y up, z = -z_W (into the tank), mm; screen = the tank's front glass at z = 0.
[RequireComponent(typeof(Camera))]
public class FishTankWorld : MonoBehaviour
{
    public float screenWidthMm = 286.5f;
    public float depthMm = 900f;
    public Color water = new Color(0.02f, 0.16f, 0.28f);

    GameObject root, calibration;
    Camera cam;
    Color calibrationBackground;
    Material baseMaterial;

    // A mesh that is bent sideways every frame. slot = place along its length (0..255), so the wave is computed
    // once per slot and not once per vertex (the fish have 13000 each).
    class Soft { public Mesh mesh; public Vector3[] rest, now; public byte[] slot; }
    class Fish { public Transform t; public Soft body; public Vector3 centre, radius; public float speed, phase; }
    class Blade { public Soft soft; public float height, phase; }
    class Jelly { public Transform t; public Vector3 centre; public float scale, phase; }
    readonly List<Fish> fish = new List<Fish>();
    readonly List<Blade> blades = new List<Blade>();
    readonly List<Jelly> jellies = new List<Jelly>();
    readonly List<Transform> bubbles = new List<Transform>();
    readonly System.Random random = new System.Random(3);  // same tank every run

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
        if (root.activeSelf) Animate(Time.time);
    }

    void Animate(float t)
    {
        foreach (Fish f in fish)
        {
            float a = f.phase + t * f.speed;
            f.t.localPosition = f.centre + new Vector3(f.radius.x * Mathf.Cos(a), f.radius.y * Mathf.Sin(2 * a), f.radius.z * Mathf.Sin(a));
            Vector3 v = new Vector3(-f.radius.x * Mathf.Sin(a), 2 * f.radius.y * Mathf.Cos(2 * a), f.radius.z * Mathf.Cos(a)) * Mathf.Sign(f.speed);
            if (v.sqrMagnitude > 1e-6f) f.t.localRotation = Quaternion.LookRotation(v);
            // Swimming: a wave runs from nose to tail and grows toward the tail.
            Bend(f.body, back => ModelSize * 0.10f * back * back * Mathf.Sin(t * 8 + f.phase - back * 4));
        }
        foreach (Blade b in blades)
            Bend(b.soft, up => b.height * 0.16f * up * up * Mathf.Sin(t * 1.1f + b.phase + up * 2.5f));
        foreach (Jelly j in jellies)
        {
            float pulse = Mathf.Sin(t * 2.2f + j.phase);
            j.t.localPosition = j.centre + new Vector3(12 * Mathf.Sin(t * 0.3f + j.phase), 14 * Mathf.Sin(t * 0.5f + j.phase) - 2 * pulse, 0);
            j.t.localScale = j.scale * new Vector3(1 + 0.07f * pulse, 1 - 0.07f * pulse, 1 + 0.07f * pulse);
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
    }

    static readonly float[] wave = new float[256];
    static void Bend(Soft s, Func<float, float> sideways)
    {
        for (int i = 0; i < 256; i++) wave[i] = sideways(i / 255f);
        for (int i = 0; i < s.rest.Length; i++) s.now[i].x = s.rest[i].x + wave[s.slot[i]];
        s.mesh.vertices = s.now;
    }

    // Same rule as ScreenMarkerOverlay.WindowHeightMm: the window is the Game view.
    float ScreenHeight() => screenWidthMm * cam.pixelHeight / cam.pixelWidth;

    float Rand(float a, float b) => a + (b - a) * (float)random.NextDouble();
    static float Noise(float x, float y) => Mathf.PerlinNoise(x + 100, y + 100);
    // Bright web of lines, like sunlight through waves.
    static float Caustic(float x, float y) =>
        Mathf.Pow(1 - Mathf.Abs(2 * Noise(x + 1.5f * Noise(y, x), y) - 1), 7);

    void Build()
    {
        root = new GameObject("FishTankWorld");
        // The primitive's default material (URP Lit) is always in the build; Shader.Find might not be.
        var probe = GameObject.CreatePrimitive(PrimitiveType.Cube);
        baseMaterial = probe.GetComponent<Renderer>().sharedMaterial;
        Destroy(probe);

        float w = screenWidthMm / 2, h = ScreenHeight() / 2, d = depthMm;
        var rocks = new[] { new Vector4(-95, 0, 70, 45), new Vector4(80, 0, 250, 60), new Vector4(-45, 0, 520, 80), new Vector4(100, 0, 800, 100) };
        var corals = new (string model, float x, float z, float size, float yaw)[]
        {
            ("elkhorn-coral", 105, 95, 62, 20), ("sea-anemone", -28, 165, 38, 0), ("brain-coral", -108, 300, 58, 0),
            ("sea-fan-coral", 50, 480, 105, 15), ("elkhorn-coral", -85, 690, 95, 100), ("sea-anemone", 108, 610, 60, 0),
        };

        // Tank: every surface starts exactly at the screen edge (like the tunnel). Sand dunes (upwards only, no gap under the walls) start at the glass.
        float Dune(float x, float z) => 12 * Noise(x / 60, z / 90) * Mathf.Clamp01(z / 80);
        Color Sand(float u, float v)
        {
            float x = (2 * u - 1) * w, z = v * d;
            float grain = 0.88f + 0.24f * Noise(x * 1.7f, z * 1.7f) * Noise(x / 9, z / 5);
            Color c = new Color(0.80f, 0.68f, 0.46f) * grain + new Color(0.30f, 0.30f, 0.22f) * Caustic(x / 38, z / 38);
            foreach (Vector4 r in rocks)  // soft contact shadow
                c *= 1 - 0.55f * Mathf.Exp(-2.2f * (Sq((x - r.x) / r.w) + Sq((z - r.z) / r.w)));
            foreach (var r in corals)
                c *= 1 - 0.45f * Mathf.Exp(-6 * (Sq((x - r.x) / r.size) + Sq((z - r.z) / r.size)));
            return Fade(c, z);
        }
        Surface("Sand", root.transform, 40, 90, (u, v) => { float x = (2 * u - 1) * w, z = v * d; return new Vector3(x, -h + Dune(x, z), z); },
                Sand, 256, 768, Vector3.up, 0.05f);
        Color Wall(float up, float z) =>
            Fade(Color.Lerp(new Color(0.03f, 0.20f, 0.32f), new Color(0.16f, 0.52f, 0.66f), up * up) * (1 + 0.5f * up * Caustic(z / 60, up * 3)), z);
        Surface("Left", root.transform, 1, 1, (u, v) => new Vector3(-w, (2 * v - 1) * h, u * d), (u, v) => Wall(v, u * d), 256, 64, Vector3.right, 0.1f);
        Surface("Right", root.transform, 1, 1, (u, v) => new Vector3(w, (2 * v - 1) * h, u * d), (u, v) => Wall(v, u * d + 40), 256, 64, Vector3.left, 0.1f);
        Surface("Top", root.transform, 1, 1, (u, v) => new Vector3((2 * u - 1) * w, h, v * d),
                (u, v) => Fade(new Color(0.22f, 0.60f, 0.72f) + Color.white * 0.45f * Caustic(u * 7, v * 22), v * d), 128, 384, Vector3.down, 0.1f);
        // Back wall: water with two layers of far-away reef silhouettes.
        Surface("Back", root.transform, 1, 1, (u, v) => new Vector3((2 * u - 1) * w, (2 * v - 1) * h, d), (u, v) =>
        {
            Color c = Wall(v, d);
            if (v < 0.22f + 0.30f * Noise(u * 4, 7)) c = Color.Lerp(c, water * 0.8f, 0.45f);
            if (v < 0.08f + 0.30f * Noise(u * 6, 3)) c = Color.Lerp(c, water * 0.5f, 0.6f);
            return c;
        }, 256, 128, Vector3.back, 0.1f);

        foreach (Vector4 r in rocks) Rock(new Vector3(r.x, -h + r.w * 0.12f, r.z), new Vector3(r.w * 0.7f, r.w * 0.45f, r.w * 0.55f), 28);
        for (int i = 0; i < 45; i++)
        {
            float x = Rand(-w + 8, w - 8), z = Rand(25, d - 40), s = Rand(2, 6);
            Rock(new Vector3(x, -h + Dune(x, z) + s * 0.2f, z), new Vector3(s, s * 0.6f, s), 8);
        }

        foreach (var c in corals) Stand(Model(c.model, root.transform, c.size, c.z), c.x, -h + Dune(c.x, c.z) - c.size * (c.model == "brain-coral" ? 0.35f : 0.04f), c.z, Quaternion.Euler(0, c.yaw, 0));
        // Starfish are modelled upright: lay one on the sand and lean one on the second rock.
        Stand(Model("orange-starfish", root.transform, 34, 60), 25, -h + Dune(25, 60) - 6, 60, Quaternion.Euler(-90, 30, 0));
        Stand(Model("orange-starfish", root.transform, 34, 215), 80, -h + 8, 212, Quaternion.Euler(35, 0, 20));

        // Seaweed: tufts of tapered blades.
        foreach (Vector3 s in new[] { new Vector3(-122, 0, 130), new Vector3(-62, 0, 390), new Vector3(122, 0, 430), new Vector3(15, 0, 700), new Vector3(-105, 0, 800) })
            for (int i = 0; i < 8; i++)
                Seaweed(new Vector3(s.x + Rand(-11, 11), -h - 2, s.z + Rand(-11, 11)), Rand(55, 105) + s.z * 0.05f, Rand(2.5f, 4.5f));

        // Fish: loop centre and radii, length, speed. The first two cross the glass into the room.
        AddFish("clownfish", new Vector3(0, 12, 0), new Vector3(100, 6, 90), 48, 0.5f);
        AddFish("blue-tang-fish", new Vector3(30, -28, 20), new Vector3(80, 8, 70), 42, -0.6f);
        AddFish("cartoon-angelfish", new Vector3(-20, 25, 250), new Vector3(90, 12, 80), 55, 0.4f);
        AddFish("clownfish", new Vector3(-30, -20, 360), new Vector3(75, 8, 60), 46, -0.45f);
        AddFish("pufferfish", new Vector3(45, 5, 450), new Vector3(70, 10, 100), 62, -0.28f);
        AddFish("mahi-mahi-fish", new Vector3(-10, 20, 640), new Vector3(85, 15, 90), 110, 0.25f);
        AddFish("blue-tang-fish", new Vector3(0, -10, 780), new Vector3(95, 20, 55), 85, -0.22f);
        foreach (Vector4 j in new[] { new Vector4(-85, 38, 420, 60), new Vector4(70, 40, 700, 85) })
            jellies.Add(new Jelly { t = Model("pink-jellyfish", root.transform, j.w, j.z), centre = j, scale = j.w / ModelSize, phase = j.x });

        // Bubble columns at three depths.
        foreach (Vector3 c in new[] { new Vector3(-60, 0, 90), new Vector3(35, 0, 300), new Vector3(-20, 0, 600) })
            for (int i = 0; i < 9; i++)
                bubbles.Add(Bubble(new Vector3(c.x + Rand(-5, 5), -h + (i + Rand(0, 0.6f)) * 2 * h / 9, c.z), Rand(3, 7)));
    }

    static float Sq(float x) => x * x;

    void Rock(Vector3 pos, Vector3 size, int n)
    {
        float s = Rand(0, 50);
        float Bump(Vector3 p) => 0.7f + 0.6f * Noise(p.x * 1.6f + s, p.y * 1.6f + p.z * 1.3f) + 0.16f * Noise(p.z * 5 + s, p.x * 5 + p.y * 4);
        Transform t = Surface("Rock", root.transform, n, n, (u, v) => { Vector3 p = Ball(u, v); return Vector3.Scale(p * Bump(p), size); }, (u, v) =>
        {
            Vector3 p = Ball(u, v);
            Color c = Color.Lerp(new Color(0.30f, 0.27f, 0.27f), new Color(0.56f, 0.50f, 0.46f), Noise(p.x * 6 + s, p.y * 6 + p.z * 5));
            return Fade(Color.Lerp(c, new Color(0.28f, 0.45f, 0.24f), Mathf.Clamp01(p.y * 1.4f - 0.3f) * Noise(p.x * 3, p.z * 3 + s)), pos.z);  // algae on top
        }, n * 4, n * 4, null, 0.1f);
        t.localPosition = pos;
    }

    static Vector3 Ball(float u, float v)
    {
        float a = 2 * Mathf.PI * u, b = Mathf.PI * v;
        return new Vector3(Mathf.Cos(a) * Mathf.Sin(b), -Mathf.Cos(b), Mathf.Sin(a) * Mathf.Sin(b));
    }

    // Every model in Resources/Aquarium is centred and about this long along its longest side.
    const float ModelSize = 1.9f;

    Transform Model(string name, Transform parent, float sizeMm, float z)
    {
        var go = new GameObject(name, typeof(MeshFilter), typeof(MeshRenderer));
        go.transform.SetParent(parent, false);
        go.transform.localScale = Vector3.one * (sizeMm / ModelSize);
        go.GetComponent<MeshFilter>().sharedMesh = Resources.Load<GameObject>("Aquarium/" + name).GetComponentInChildren<MeshFilter>().sharedMesh;
        go.GetComponent<MeshRenderer>().sharedMaterial = NewMaterial(Fade(Color.white, z), Resources.Load<Texture2D>("Aquarium/" + name), 0.35f);
        return go.transform;
    }

    // Puts the model's lowest point at height y.
    static void Stand(Transform t, float x, float y, float z, Quaternion rotation)
    {
        t.localRotation = rotation;
        float lowest = float.MaxValue;
        foreach (Vector3 v in t.GetComponent<MeshFilter>().sharedMesh.vertices) lowest = Mathf.Min(lowest, (rotation * v).y);
        t.localPosition = new Vector3(x, y - lowest * t.localScale.y, z);
    }

    void Seaweed(Vector3 pos, float height, float width)
    {
        float lean = Rand(-0.15f, 0.15f), yaw = Rand(-50, 50);
        Color c = Color.Lerp(new Color(0.10f, 0.42f, 0.16f), new Color(0.45f, 0.70f, 0.20f), Rand(0, 1));
        Transform t = Surface("Seaweed", root.transform, 2, 14, (u, v) =>
            new Vector3((2 * u - 1) * width * Mathf.Sqrt(1 - v * v * 0.98f) + lean * height * v * v, height * v, width * 0.5f * Mathf.Abs(2 * u - 1)),
            (u, v) => Fade(c * (0.55f + 0.6f * v) * (Mathf.Abs(u - 0.5f) < 0.08f ? 1.25f : 1), pos.z), 16, 32, Vector3.back, 0.2f);
        t.localPosition = pos;
        t.localRotation = Quaternion.Euler(0, yaw, 0);
        blades.Add(new Blade { soft = MakeSoft(t, v => v.y / height), height = height, phase = pos.x * 0.05f + Rand(0, 1) });
    }

    // The models look along +z, nose at +ModelSize / 2.
    void AddFish(string model, Vector3 centre, Vector3 radius, float length, float speed)
    {
        Transform t = Model(model, root.transform, length, centre.z);
        fish.Add(new Fish { t = t, body = MakeSoft(t, v => 0.5f - v.z / ModelSize), centre = centre, radius = radius, speed = speed, phase = fish.Count * 1.3f });
    }

    static Soft MakeSoft(Transform t, Func<Vector3, float> along)
    {
        Mesh m = Instantiate(t.GetComponent<MeshFilter>().sharedMesh);  // own copy: two fish can share a model
        t.GetComponent<MeshFilter>().sharedMesh = m;
        m.MarkDynamic();
        Vector3[] rest = m.vertices;
        return new Soft { mesh = m, rest = rest, now = m.vertices, slot = Array.ConvertAll(rest, v => (byte)(255 * Mathf.Clamp01(along(v)))) };
    }

    // Colours fade toward the water colour with depth (a hand-made fog; URP strips fog variants in builds).
    Color Fade(Color c, float z) { c = Color.Lerp(c, water, Mathf.Clamp01(z / 1400f) * 0.75f); c.a = 1; return c; }

    // Mesh from position(u, v) and texture from colour(u, v), u and v in 0..1. The front side faces `facing`,
    // or away from the shape's centre when it is null (closed shapes).
    Transform Surface(string name, Transform parent, int nu, int nv, Func<float, float, Vector3> position, Func<float, float, Color> colour,
                      int texW, int texH, Vector3? facing, float smoothness)
    {
        var vertices = new Vector3[(nu + 1) * (nv + 1)];
        var uv = new Vector2[vertices.Length];
        Vector3 centre = Vector3.zero;
        for (int j = 0, k = 0; j <= nv; j++)
            for (int i = 0; i <= nu; i++, k++)
            {
                uv[k] = new Vector2((float)i / nu, (float)j / nv);
                vertices[k] = position(uv[k].x, uv[k].y);
                centre += vertices[k] / vertices.Length;
            }
        var triangles = new int[nu * nv * 6];
        for (int j = 0, k = 0; j < nv; j++)
            for (int i = 0; i < nu; i++)
            {
                int a = j * (nu + 1) + i, c = a + nu + 1;
                foreach (int x in new[] { a, c, a + 1, a + 1, c, c + 1 }) triangles[k++] = x;
            }
        var mesh = new Mesh { name = name, vertices = vertices, uv = uv, triangles = triangles };
        mesh.RecalculateNormals();
        Vector3[] normals = mesh.normals;
        float side = 0;
        for (int k = 0; k < normals.Length; k++) side += Vector3.Dot(normals[k], facing ?? vertices[k] - centre);
        if (side < 0)
        {
            Array.Reverse(triangles);
            mesh.triangles = triangles;
            for (int k = 0; k < normals.Length; k++) normals[k] = -normals[k];
        }
        if (facing == null)  // closed around u: hide the seam
            for (int j = 0; j <= nv; j++)
            {
                int a = j * (nu + 1), b = a + nu;
                normals[a] = normals[b] = (normals[a] + normals[b]).normalized;
            }
        mesh.normals = normals;
        mesh.RecalculateBounds();

        var pixels = new Color[texW * texH];
        for (int y = 0; y < texH; y++)
            for (int x = 0; x < texW; x++) pixels[y * texW + x] = colour((x + 0.5f) / texW, (y + 0.5f) / texH);
        var texture = new Texture2D(texW, texH, TextureFormat.RGBA32, true) { wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Trilinear, anisoLevel = 8 };
        texture.SetPixels(pixels);
        texture.Apply(true, true);

        var go = new GameObject(name, typeof(MeshFilter), typeof(MeshRenderer));
        go.transform.SetParent(parent, false);
        go.GetComponent<MeshFilter>().sharedMesh = mesh;
        go.GetComponent<MeshRenderer>().sharedMaterial = NewMaterial(Color.white, texture, smoothness);
        return go.transform;
    }

    Material NewMaterial(Color c, Texture texture, float smoothness)
    {
        var m = new Material(baseMaterial);
        m.SetColor("_BaseColor", c);
        m.SetTexture("_BaseMap", texture);
        m.SetFloat("_Smoothness", smoothness);
        m.SetFloat("_Cull", 0);  // fins and leaves are visible from both sides
        return m;
    }

    Transform Bubble(Vector3 pos, float size)
    {
        var go = GameObject.CreatePrimitive(PrimitiveType.Sphere);
        go.name = "Bubble";
        Destroy(go.GetComponent<Collider>());
        go.transform.SetParent(root.transform, false);
        go.transform.localPosition = pos;
        go.transform.localScale = Vector3.one * size;
        go.GetComponent<Renderer>().sharedMaterial = NewMaterial(Fade(new Color(0.75f, 0.93f, 1f), pos.z), null, 0.95f);
        return go.transform;
    }
}
