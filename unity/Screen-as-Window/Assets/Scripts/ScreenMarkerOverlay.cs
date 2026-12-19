using System.Collections.Generic;
using UnityEngine;

// Draws ArUco markers on top of the rendered image, at fixed physical spots
// on the screen, so the tracked camera can find the screen (fish-tank mode).
// The markers sit "on the glass": the 3D world behind keeps its correct
// off-axis geometry and is only covered where a marker is.
//
// Assumes the Game view spans the full physical screen width (see Window > Fullscreen Game View),
// so 1 Game view pixel = screenWidthMm / Screen.width mm in both directions. Its height can be less
// (macOS keeps the window below the menu bar strip): the window W is then the visible Game view,
// WindowHeightMm tall, centred on the Game view.
public class ScreenMarkerOverlay : MonoBehaviour
{
    public float screenWidthMm = 286.5f;
    public float screenHeightMm = 179f;
    public float markerMm = 30f;   // black square incl. its 1-cell border
    public float quietMm = 4f;     // white tile around each marker (ArUco needs contrast)
    public bool show = true;

    // DICT_4X4_50 markers 10..17, clockwise from the top-left corner.
    // Inner 4x4 cells, row by row, 1 = white. Generated with OpenCV:
    //   cv2.aruco.generateImageMarker(cv2.aruco.getPredefinedDictionary(cv2.aruco.DICT_4X4_50), id, 6)
    // IDs 10-17 avoid the paper frame's IDs 0-7.
    static readonly int[] Ids = { 10, 11, 12, 13, 14, 15, 16, 17 };
    static readonly string[] Bits =
    {
        "1111|1001|1001|0001", "0001|0001|1010|0111", "0000|1110|1011|0111", "0010|1010|0000|1111",
        "0010|0100|1011|0001", "0010|0110|0011|1110", "0100|0110|0110|0101", "0110|0110|0000|0000",
    };

    Texture2D[] textures;

    // Physical height of the Game view; equals screenHeightMm only when it fills the screen.
    public float WindowHeightMm => screenWidthMm * Screen.height / Screen.width;

    // Top-left corner of each marker in the window frame W (mm, x right, y up),
    // in the same clockwise order as Ids.
    Vector2[] MarkerTopLefts()
    {
        float w = screenWidthMm / 2f, h = WindowHeightMm / 2f, m = markerMm, q = quietMm;
        float left = -w + q, right = w - q - m, midX = -m / 2f;
        float top = h - q, bottom = -h + q + m, midY = m / 2f;
        return new[]
        {
            new Vector2(left, top), new Vector2(midX, top), new Vector2(right, top), new Vector2(right, midY),
            new Vector2(right, bottom), new Vector2(midX, bottom), new Vector2(left, bottom), new Vector2(left, midY),
        };
    }

    // Marker corners in W (mm, z = 0) for solvePnP, keyed by marker ID.
    // Corner order matches OpenCV ArUco: top-left, top-right, bottom-right, bottom-left.
    public Dictionary<int, Vector3[]> MarkerCornersW()
    {
        var corners = new Dictionary<int, Vector3[]>();
        Vector2[] topLefts = MarkerTopLefts();
        for (int i = 0; i < Ids.Length; i++)
        {
            Vector2 p = topLefts[i];
            corners[Ids[i]] = new[]
            {
                new Vector3(p.x, p.y, 0), new Vector3(p.x + markerMm, p.y, 0),
                new Vector3(p.x + markerMm, p.y - markerMm, 0), new Vector3(p.x, p.y - markerMm, 0),
            };
        }
        return corners;
    }

    void Awake()
    {
        // One 6x6-pixel texture per marker (black border + 4x4 cells). Point
        // filtering keeps the cells sharp when it is drawn hundreds of pixels wide.
        textures = new Texture2D[Ids.Length];
        for (int i = 0; i < Ids.Length; i++)
        {
            var tex = new Texture2D(6, 6, TextureFormat.RGBA32, false)
            {
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp,
            };
            string[] rows = Bits[i].Split('|');
            for (int y = 0; y < 6; y++)
                for (int x = 0; x < 6; x++)
                {
                    bool inner = x >= 1 && x <= 4 && y >= 1 && y <= 4;
                    bool white = inner && rows[y - 1][x - 1] == '1';
                    // Texture rows start at the bottom; the bit strings start at the top.
                    tex.SetPixel(x, 5 - y, white ? Color.white : Color.black);
                }
            tex.Apply();
            textures[i] = tex;
        }
    }

    void Start()
    {
        if (Mathf.Abs(WindowHeightMm - screenHeightMm) > 1f)
            Debug.LogWarning($"Game view is {Screen.width}x{Screen.height}: window is {screenWidthMm} x {WindowHeightMm:F1} mm, " +
                             $"not the full {screenWidthMm} x {screenHeightMm} mm screen. Fine if it spans the full width " +
                             "(Window > Fullscreen Game View); W's origin is the Game view centre.");
    }

    // W (mm) -> GUI pixels (origin top-left, y down).
    Vector2 ToGui(Vector2 w) => new Vector2(
        (w.x / screenWidthMm + 0.5f) * Screen.width,
        (0.5f - w.y / WindowHeightMm) * Screen.height);

    void OnGUI()
    {
        GUI.depth = -10;  // on top of the composite video (Compositor, depth 10), or tracking loses them
        if (!show || textures == null) return;
        float pxPerMm = Screen.width / screenWidthMm;
        Vector2[] topLefts = MarkerTopLefts();
        for (int i = 0; i < Ids.Length; i++)
        {
            Vector2 tl = ToGui(topLefts[i]);
            float size = markerMm * pxPerMm, quiet = quietMm * pxPerMm;
            GUI.DrawTexture(new Rect(tl.x - quiet, tl.y - quiet, size + 2 * quiet, size + 2 * quiet), Texture2D.whiteTexture);
            GUI.DrawTexture(new Rect(tl.x, tl.y, size, size), textures[i]);
        }
    }
}
