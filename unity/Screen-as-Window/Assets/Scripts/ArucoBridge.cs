using System;
using System.Runtime.InteropServices;

// C# side of our own OpenCV binding: native/arucobridge/arucobridge.cpp,
// built to Assets/Plugins/macOS/arucobridge.dylib by native/arucobridge/build.sh.
// Arrays are passed as pointers; matrices are row-major; points are packed (x0, y0, x1, y1, ...).
public static class ArucoBridge
{
    const string Lib = "arucobridge";

    // RGBA32 image -> DICT_4X4_50 markers. bottomUp = 1 for Unity textures.
    // corners: 8 floats per marker (TL, TR, BR, BL in pixels, top-left origin). Returns the count.
    [DllImport(Lib)] public static extern int ab_detect_markers(IntPtr rgba, int width, int height, int bottomUp,
                                                                int[] ids, float[] corners, int maxMarkers);

    // Pose (SQPNP): object (n*3) + image (n*2) points -> rvec, tvec (object -> camera).
    [DllImport(Lib)] public static extern int ab_solve_pnp(float[] objectPoints, float[] imagePoints, int n,
                                                           double[] K, double[] dist, double[] rvec, double[] tvec);

    [DllImport(Lib)] public static extern void ab_rodrigues(double[] rvec, double[] R);

    [DllImport(Lib)] public static extern void ab_project_points(float[] objectPoints, int n, double[] rvec, double[] tvec,
                                                                 double[] K, double[] dist, float[] imagePoints);

    [DllImport(Lib)] public static extern int ab_find_homography(float[] src, float[] dst, int n, double[] H);
}
