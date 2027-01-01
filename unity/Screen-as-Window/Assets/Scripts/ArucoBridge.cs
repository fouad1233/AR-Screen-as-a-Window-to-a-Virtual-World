using System;
using System.Runtime.InteropServices;

// C# side of our own OpenCV binding: native/arucobridge/arucobridge.cpp,
// built to Assets/Plugins/macOS/arucobridge.dylib by native/arucobridge/build.sh.
// Arrays are passed as pointers; matrices are row-major; points are packed (x0, y0, x1, y1, ...).
public static class ArucoBridge
{
    const string Lib = "arucobridge";

    // RGBA32 image -> DICT_4X4_50 markers. bottomUp = 1 for Unity textures, 0 for ab_camera_read frames.
    // corners: 8 floats per marker (TL, TR, BR, BL in pixels, top-left origin). Returns the count.
    [DllImport(Lib)] public static extern int ab_detect_markers(byte[] rgba, int width, int height, int bottomUp,
                                                                int[] ids, float[] corners, int maxMarkers);

    // Pose (SQPNP): object (n*3) + image (n*2) points -> rvec, tvec (object -> camera).
    [DllImport(Lib)] public static extern int ab_solve_pnp(float[] objectPoints, float[] imagePoints, int n,
                                                           double[] K, double[] dist, double[] rvec, double[] tvec);

    // Pose from whole markers (12 object, 8 image numbers each). If they don't fit within maxRmsPx, drops the markers
    // that belong to something else (used[i] = 0). Returns the reprojection RMS (px), -1 without a pose.
    [DllImport(Lib)] public static extern float ab_solve_markers(float[] objectPoints, float[] imagePoints, int markers, float maxRmsPx,
                                                                 double[] K, double[] dist, int[] used, double[] rvec, double[] tvec);

    [DllImport(Lib)] public static extern void ab_rodrigues(double[] rvec, double[] R);

    [DllImport(Lib)] public static extern void ab_project_points(float[] objectPoints, int n, double[] rvec, double[] tvec,
                                                                 double[] K, double[] dist, float[] imagePoints);

    [DllImport(Lib)] public static extern int ab_find_homography(float[] src, float[] dst, int n, double[] H);

    // Marker-less: the screen from its black frame (native/arucobridge/screen.cpp). size: screen width, height, black frame
    // left/right, top (mm). track = 1 starts from the pose in rvec/tvec (~3 ms), 0 searches the whole picture (~90 ms).
    // info: share of visible edge points that fit, their rms (px), position uncertainty (mm per px), search score.
    [DllImport(Lib)] public static extern int ab_find_screen(byte[] rgba, int width, int height, float[] size, double[] K, double[] dist,
                                                             int track, double[] rvec, double[] tvec, float[] info);

    // Microphone permission: 1 allowed, 0 macOS is asking the user now, -1 denied.
    [DllImport(Lib)] public static extern int ab_microphone_access();

    // Video file (.mp4, native/arucobridge/video.mm). open: sound = 1 records the default microphone too, soundDelay (s) later.
    // write: one RGBA frame and its time in seconds, 0 if it was skipped.
    // close returns the number of frames in the file, -1 if it failed; peak = loudest sound (0..1), -1 without sound.
    [DllImport(Lib)] public static extern IntPtr ab_video_open(string path, int width, int height, int sound, double soundDelay);
    [DllImport(Lib)] public static extern int ab_video_write(IntPtr video, byte[] rgba, int bottomUp, double seconds);
    [DllImport(Lib)] public static extern int ab_video_close(IntPtr video, out float peak);

    // Camera (OpenCV AVFoundation capture on a background thread, native/arucobridge/camera.mm).
    // ab_camera_find: OpenCV index of the first camera whose name contains `name`, or -1;
    // fills `names` with "index name" lines.
    [DllImport(Lib)] public static extern int ab_camera_find(string name, byte[] names, int namesSize);
    [DllImport(Lib)] public static extern IntPtr ab_camera_open(int index, int width, int height);
    [DllImport(Lib)] public static extern void ab_camera_size(IntPtr camera, out int width, out int height);
    // Latest frame as RGBA, top row first; 1 if `rgba` got a new frame.
    [DllImport(Lib)] public static extern int ab_camera_read(IntPtr camera, byte[] rgba, int bufferBytes);
    [DllImport(Lib)] public static extern long ab_camera_frames(IntPtr camera);
    [DllImport(Lib)] public static extern void ab_camera_close(IntPtr camera);
}
