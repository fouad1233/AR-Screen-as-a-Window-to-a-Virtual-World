# 1- Camera Calibration

Calibrate the camera that tracking uses, with the settings used in the demo:
PhoneCam -> OBS Virtual Camera (OpenCV index 1), 1920x1080 landscape, focus fixed at 50 cm,
stabilization off. Focus/zoom/lens change K, so keep them fixed afterwards.
(The first calibration was made with Iriun, index 0: fx 670 -> PhoneCam fx 761, other distortion.)
  python -c "from camera_calibration.calibrate_charuco import CharucoCalibrator as C; C(source=1, output='camera_calibration/camera_calibration.json').run()"
2026-12-13: 13 views, RMS 0.38 px, fx 761.4, fy 743.9, cx 965.3, cy 491.1.


# 2- Window Model

Mac M1 screen
Width: 286,5 mm, 2560 pixel
Height: 179mm, 1600 pixel

In W window coordinate system (0,0,0) point is the middle of the screen
(x right, y up, z out of the screen, units mm; all corners lie on z = 0)
C1: Top left corner coordinate is (-143.25, 89.5, 0)
C2: Top right corner coordinate is (143.25, 89.5, 0)
C3: Bottom left corner coordinate is (-143.25, -89.5, 0)
C4: Bottom right corner coordinate is (143.25, -89.5, 0)

# 3- Unity Scene (WindowScene)

Units: 1 Unity unit = 1 mm.
Virtual world frame V = W with z flipped (Unity is left-handed):
x_V = x_W, y_V = y_W, z_V = -z_W. Behind the screen (z_W < 0) is +z in Unity.
Origin = screen centre.

## Eye Camera
Position (0, 0, -600), rotation (0, 0, 0) and never rotated.
Near clip 10, far clip 5000 (smallest far/near ratio that still holds the scene).
FOV 17 deg = 2 * atan(89.5 / 600); with the Game view at 16:10 the front ring
exactly fills the view (temporary check until the off-axis matrix exists).

## Tunnel (wireframe, 1 m deep)
Ring prefab = 4 cubes, 2 mm thick, centred on the screen edges:
- Top / Bottom: position (0, +-89.5, 0), scale (288.5, 2, 2)
  (286.5 + 2 so the corners close)
- Left / Right: position (+-143.25, 0, 0), scale (2, 179, 2)
Rings at z = 0, 200, 400, 600, 800, 1000.
Edges: 4 cubes at (+-143.25, +-89.5, 500), scale (2, 2, 1000).

## Ground grid
Texture: helper_tools/make_grid_texture.py -> Assets/Textures/grid.png
(256x256 black tile, 2 px white line on top and left edges, Wrap Mode Repeat).
Material: Grid, URP/Unlit, colour grey (150, 150, 150), tiling (10, 30).
Plane: position (0, -91, 1500), scale (100, 1, 300)
-> 1000 mm wide x 3000 mm deep, z = 0..3000, cells 100 x 100 mm.
y = -91 (1.5 mm below the screen bottom edge) avoids flicker with the bottom cubes.

## Materials
All URP/Unlit (colour independent of lighting): Grid, Red, Yellow, Blue.

# 4- Markers (monitor detection)

All markers: ArUco DICT_4X4_50. Corner order everywhere = OpenCV order
(top-left, top-right, bottom-right, bottom-left). Coordinates in W (mm, z = 0).

## Paper frame (compositing mode)
helper_tools/make_print_markers.py -> print_markers/print_markers.pdf + .json
A3 landscape, print at 100 % (check the 100 mm bar). Cut out the screen-size
hole (286.5 x 179 mm) from the bottom edge, glue to card, align the hole with
the screen's visible area (show a white screen while aligning).
IDs 0-7, 45 mm, 8 mm from the hole: 4 on top, 2 per side, none at the bottom (hinge).
Corner coordinates: print_markers/print_markers.json.

## On-screen markers (fish-tank mode)
Assets/Scripts/ScreenMarkerOverlay.cs on Eye Camera, drawn with OnGUI over the render.
IDs 10-17, 30 mm, white 4 mm quiet zone, tile touches the screen edge;
clockwise from top-left: corners + edge middles. Corners: MarkerCornersW().
Needs the Game view to cover the whole screen (16:10), else it logs a warning.

## Fullscreen Game view (Editor only, no build needed)
Assets/Editor/FullscreenGameView.cs: Window > Fullscreen Game View (Cmd+Shift+Alt+F)
opens a borderless Game view covering the display, toolbar hidden. Same shortcut closes it.
macOS: System Settings > Control Center > "Automatically hide and show the menu bar" = Always.

# 5- OpenCV binding (own native plugin)

OpenCV for Unity's trial could not be downloaded (server cuts every download at 5 min,
~130 KB/s, no resume), so the project uses its own small C wrapper.

Build OpenCV once (static, only the needed modules, ~10 min on M1):
source 4.12.0 from github.com/opencv/opencv -> ~/opencv-build, cmake with
BUILD_SHARED_LIBS=OFF, BUILD_LIST=core,imgproc,calib3d,features2d,flann,objdetect,imgcodecs,videoio,
WITH_AVFOUNDATION=ON, all image codecs (PNG/JPEG/TIFF/WEBP/...) OFF,
WITH_KLEIDICV/IPP/OPENCL/... OFF, CMAKE_OSX_ARCHITECTURES=arm64, install to ~/opencv-build/install.

native/arucobridge/arucobridge.cpp: 5 extern "C" functions
  ab_detect_markers (ArucoDetector, DICT_4X4_50, sub-pixel corners), ab_solve_pnp (SQPNP),
  ab_rodrigues, ab_project_points (reprojection error), ab_find_homography (compositing).
native/arucobridge/camera.mm: ab_camera_find (by name, OpenCV's uniqueID order), ab_camera_open/read/size/
  frames/close: OpenCV AVFoundation capture on a background thread, latest frame as RGBA.
native/arucobridge/build.sh -> Assets/Plugins/macOS/arucobridge.dylib (arm64, only system libs/frameworks).
Unity keeps the loaded dylib until the Editor restarts: after rebuilding, restart Unity.
native/arucobridge/test_arucobridge.py: renders the screen markers from known eyes,
runs the dylib, checks eye error < 5 mm (got 0.3-2.5 mm) and reprojection RMS < 1 px.
SOLVEPNP_IPPE was 20 mm off when looking straight at the screen (planar ambiguity) -> SQPNP.
Assets/Scripts/ArucoBridge.cs: the [DllImport("arucobridge")] declarations.

# 6- Eye position (fish-tank)

Assets/Scripts/EyeTracker.cs on Eye Camera (needs ScreenMarkerOverlay on the same object).
Camera = our plugin (WebCamTexture got no frames from OBS Virtual Camera, which only offers
1920x1080 @ 60 fps BGRA). Chosen by name: cameraName = "OBS Virtual Camera" (PhoneCam sends the phone
picture there; OpenCV order: 0 Iriun, 1 OBS Virtual Camera, 2 FaceTime HD). Names are printed in the Console.
Phone must stay landscape (or PhoneCam "Follow phone orientation" off), like the calibration;
1920x1080 requested (= calibration size; K is scaled if the camera gives another size).
Calibration read from camera_calibration/camera_calibration.json (path relative to the Unity project).
Per new frame: ab_camera_read -> ab_detect_markers -> corners of IDs 10-17 paired with
MarkerCornersW() -> ab_solve_pnp -> eye_W = -R^T t -> position = (x, y, -z).
Needs 2+ screen markers; ignores poses with the eye behind the screen.
Status text in the middle of the screen.
Parallax check: moving right, far objects (blue sphere) shift right with you, objects at the
screen plane stay put, objects in front of it shift left: shift = de * D / (d + D). Correct.
The display size comes from Finder (osascript): Unity's GetBoundsOfDesktopAtPoint throws
"Not implemented on OSX". The shortcut closes any open fullscreen view (found by title / hidden toolbar).

## Camera permission (macOS)
Unity started from Unity Hub can't get the camera: macOS asks the responsible app (Unity Hub),
which has no camera usage text, so access is denied silently and Unity never shows up under
Privacy & Security > Camera. Start the Editor directly instead (Unity Hub can stay open):
  open -a /Applications/Unity/Hub/Editor/6000.6.3f1/Unity.app --args -projectPath <repo>/unity/Screen-as-Window
First Play asks for camera access -> Allow -> stop and Play again.

# 7- Kalman filter + jitter

Assets/Scripts/KalmanFilter3D.cs: constant-velocity Kalman filter, one per axis, state [p, v].
  predict p += v dt, P = F P F^T + Q, Q = sigmaA^2 [[dt^4/4, dt^3/2], [dt^3/2, dt^2]]
  update  K = P H^T / (P00 + sigmaM^2), H = [1 0]
EyeTracker: useKalman, sigmaAcceleration = 1000 mm/s^2 (smaller = smoother, more lag),
sigmaMeasurement = (3, 3, 8) mm (depth is noisier). dt = real time between measurements;
filter resets after a 0.5 s tracking gap.
Jitter readout: RMS distance of the last 60 raw / filtered positions from their mean, in mm
(hold the phone still -> numbers for the report).
Check: unity/tests/KalmanFilterCheck.cs (synthetic: still jitter 8.9 -> 4.4 mm, moving 200 mm/s
lag 5.5 mm, one-frame 150 mm spikes all rejected, real 200 mm jump followed after 10 frames).
Run command in the file header.

# 8- Outlier rejection + recording

Two checks before a pose moves the camera:
1. Reprojection error: project the marker corners with the found pose (ab_project_points),
   RMS distance to the detected corners; > maxReprojectionPx (4 px, 0 = off) -> pose dropped.
   After the window-height fix good poses reach ~4 px (Editor Game view loses the menu bar strip).
   First real test: 13.8 px -> every pose dropped. So the poses were bad all along (the cause
   of the jitter); S key saves a camera frame + corners (recordings/snapshot_*) to find out why.
2. Kalman innovation gate: d2 = sum over axes of innovation^2 / S (chi-square, 3 dof);
   d2 > gate (16, ~0.1 % false rejections) -> measurement ignored, state only predicted.
   After maxRejectedInARow (10) rejections it's real fast motion -> filter restarts there.
   Real test: with the guessed sigmaMeasurement (3,3,8) the gate dropped good measurements and the
   restarts made it jumpy (filtered jitter = raw). Now gate = 0 (off) until sigma is measured from a
   still recording; reprojection check stays (it found the Game view bug).
Status line shows reprojection px and rejection counts.
Recording: R key (or Record in the Inspector) -> recordings/eye_<date>.csv, one row per camera frame:
time_s, markers, raw_x/y/z, reproj_px, gate_d2, reason (ok / gate / reprojection / markers / pnp / behind),
filt_x/y/z. First line (#) holds the filter settings. Use it to find what breaks and to tune offline.
Real cause of the 14 px reprojection error: macOS keeps the fullscreen popup below the menu bar strip,
so the Game view was ~1440x870, not 1440x900. Marker y positions were spread over 179 mm anyway ->
vertically squeezed 3.4 % -> no rigid pose fits. Fix: window height = screenWidthMm * Screen.height /
Screen.width (ScreenMarkerOverlay.WindowHeightMm, same rule in OffAxisProjection); W = visible Game view.


# 9- macOS fullscreen build

The Editor's Game view can't cover the menu bar strip (~1440x870), so for the demo: a real player.
Unity menu Build > macOS Fullscreen App (Assets/Editor/MacBuild.cs) -> build/Screen-as-Window.app:
- FullScreenWindow, native resolution, Retina, arm64 (arucobridge.dylib is arm64 only), run in background.
- Copies camera_calibration.json into the app's StreamingAssets (EyeTracker reads it there in a build).
- Adds NSCameraUsageDescription to Info.plist (else macOS silently denies the camera) and re-signs ad hoc.
- Esc quits; R/S recordings go to build/recordings/.
Open the app from Finder (not from Unity) so macOS asks for camera access for the app itself.
Headless (Editor closed): Unity -batchmode -quit -projectPath <project> -executeMethod MacBuild.Build

# 10- Compositing (stage 6)

C key toggles fish-tank <-> composite (Assets/Scripts/Compositor.cs, Assets/Resources/Composite.shader).
Composite mode, every frame:
1. Eye Camera renders into a RenderTexture (Game view size -> same aspect for OffAxisProjection)
   = the window image, from the Kalman-filtered eye.
2. EyeTracker projects the 4 screen corners (+-W/2, +-H/2, 0) into the camera frame with this
   frame's RAW pose (ab_project_points, with distortion), so the warp has no filter lag.
3. Homography camera px -> window UV from the 4 corners (ab_find_homography = cv::findHomography).
4. Shader, per output pixel: p = H [x, y, 1]; inside 0..1 -> window image, else camera frame;
   soft edge (featherUv). Pose lost > 0.3 s -> camera frame only.
5. Output = camera video fills the monitor (5 % cut off left and right, no black bars: they confused the M mode); on-screen markers stay drawn on top (GUI.depth),
   so tracking still works and the camera sees the markers, which the warp then covers.
Limitation: homography maps straight edges; lens distortion bends the real bezel slightly near the image edges.

# 11- Snapshot diagnosis: calibration aspect ratio

3 snapshots from the fullscreen app (2026-12-19), PnP redone in Python on the detected corners:
| intrinsics                         | marker reprojection RMS |
| calibration K + dist (fx 761, fy 744, k3 0.13) | 7.9 - 9.5 px |
| same K, no distortion              | 4.8 - 5.1 px |
| fx = fy, no distortion             | 1.3 px |
-> the free fx/fy ratio (2.3 % apart) squashed the model vertically: the composite quad came out
short at top/bottom. The 13-view calibration overfit. calibrate_charuco.py now uses
CALIB_FIX_ASPECT_RATIO | CALIB_FIX_K3. Recalibrate (same PhoneCam settings) with more views and tilts.

# 12- Timing (fps, processing, latency)

Status line: camera fps, app (render) fps, processing ms = one camera frame from read to camera
update (detection + PnP + reprojection + Kalman). CSV recordings got proc_ms and app_fps columns.
H key hides the status text (for the video).
Latency (L key, Assets/Scripts/LatencyTest.cs): screen flashes white 10x; time from the flash to the
first camera frame whose mean grey level rises by 20 = display + exposure + PhoneCam/USB + frame read.
Mean/median/min/max on screen, Console and recordings/latency.csv. Render of that frame adds ~1 refresh.

# 13- Own virtual world: aquarium (Tab)

Assets/Scripts/FishTankWorld.cs (on Eye Camera) builds an aquarium from primitives at start-up;
Tab switches it with the "Calibration" root (tunnel, grid, depth spheres).
- Tank floor/back/side walls start at the screen edges -> glass = the screen, depth 900 mm.
- Fish on loops at depths 0-800 mm; the two front ones swim out through the glass (z_W > 0).
- Rocks (60-820 mm), swaying plants (120-800 mm), bubble columns (60, 300, 600 mm).
- Colours fade to the water colour with depth (hand-made fog: URP strips fog variants in builds).
- Materials copied from the primitive's default material (URP Lit), so nothing depends on Shader.Find.

# 14- Measurements (2026-12-20, fullscreen app, interim calibration fx = fy = 752.7, no distortion)

Latency (L, 2 runs x 10 flashes): mean 155 ms, median 159, min 130, max 178, std 15.
= screen flash -> camera frame read (display + exposure + PhoneCam/OBS + USB). Dominated by the
phone pipeline; rendering the frame adds one more refresh (~17 ms).

Tracking recordings (R, phone hand-held: no tripod), 30 fps camera, every frame accepted:
| eye z  | marker reproj | proc ms (median/p95) | jitter raw -> filtered (3D rms, mm) | step raw -> filt (mm) |
| 159 mm | 1.99 px       | 10.2 / 10.7          | 0.21 -> 0.22                        | 0.15 -> 0.12          |
| 210 mm | 1.32 px       | 11.9 / 12.4          | 0.19 -> 0.18                        | 0.17 -> 0.13          |
| 262 mm | 1.55 px       | 11.4 / 12.0          | 0.25 -> 0.22                        | 0.26 -> 0.18          |
Jitter = deviation from a 0.5 s centred moving average (removes the slow hand drift; hand tremor
stays in, so it is an upper bound on tracking noise). Step = frame-to-frame change: the Kalman
filter cuts it 20-30 %. Total std incl. hand drift 0.3-3 mm. Render loop ~390 fps (no vsync).

Screen-corner reprojection (S, 6 snapshots, strong side angles, eye x -206..+122 mm): the true
screen corner = outer corner of the white quiet-zone tile at a corner marker, found in the image
(Otsu threshold, extreme bright pixel along the outward diagonal); compared with the projected
virtual screen corner. 8 corners: mean 1.80 px, rms 1.94, max 3.00 (one corner outside the image
dropped). Marker corner rms per snapshot 1.1-2.0 px.

# 15- Report draft

docs/report/report.tex (IEEEtran conference, 5 pages) -> report.pdf. Build (BasicTeX + user-mode ieeetran):
  cd docs/report && pdflatex report.tex && pdflatex report.tex
Red values (\tbd) = fill in after the final ChArUco calibration (Table II) and the student number.

# 16- Room-matched lighting (bonus, lighting half)

Assets/Scripts/RoomLight.cs on Eye Camera; O key toggles matched / fixed light. Aquarium only (tunnel is unlit).
- Mean linear colour of every 16th camera pixel outside the screen quad (quad grown 15 %), smoothed 0.5 s.
- Colour -> tint of directional + ambient light; brightness / 0.18 (0.15 - 2) -> strength, also reflections.
- Tested offline on 2 snapshots: normal room level 0.78 / 1.12; same frames darkened and warmed in Python: 0.24 / 0.33.
  Not yet tested live.
- Limits: no light direction; phone auto-exposure / white balance hide part of a change -> lock them.
- Occlusion (the other half of the +3 bonus) is not done.

# 17- Aquarium with better models

FishTankWorld.cs rewritten: fish (6 patterns, bending swim), seaweed, branching coral, rocks, sand with light web.
- No model files: each shape is position(u, v) + colour(u, v), turned into mesh and texture at start-up by Surface().
- Quaternius CC0 models were the first choice, but Google Drive answered "Quota exceeded" for the files on 28 Dec.
- Cost (Editor, batch mode): build 0.6 s once, 69k triangles, 269 objects, bending the fish and seaweed 0.9 ms per frame.
- Tank walls still start at the screen edges; two fish still cross the glass.

# 18- Aquarium with ready-made models

Fish, jellyfish, starfish, anemone and coral are now 11 CC0 models from mint.gg (Assets/Resources/Aquarium, sources in SOURCES.txt).
Section 17's code-built fish and coral are gone; sand, walls, rocks, seaweed and bubbles are still built in code.
- GLB -> OBJ + base colour JPG (Unity reads no GLB without an extra package). Normal maps left out.
- The models have no animation: our script bends them (wave from nose to tail), jellyfish pulse.
- Cost (Editor, batch mode): 370k triangles, 138 objects, animation 1.4 ms per frame. App fps not measured yet.

# 19- Report corrections

helper_tools/evaluate_recordings.py prints every number of the evaluation section:
  python helper_tools/evaluate_recordings.py build/recordings 20261220
- New: parallax check. Sphere centres in the snapshots vs s = e D/(d+D) + p d/(d+D): 5 positions, rms 0.4 mm, max 0.5 mm.
  Spheres partly behind a marker tile or cut by the screen edge are skipped (decided from the formula, not from the error).
- The corner script was lost and rewritten: mean 1.75, rms 1.90, max 2.89 px (section 14 had 1.80 / 1.94 / 3.00).
- Report: phone model (Galaxy S26), 11 plugin functions, what SQPnP really minimises, 30 px threshold, room light, aquarium figure.
- Still open in the report: final calibration column, camera frames of the aquarium and of composite mode.

# 20- Pink aquarium in the built app

Tab showed a flat magenta screen in the app, but not in the Editor. Magenta = the material has no shader.
- Cause: I copied the material of a primitive cube. In the app that material is Hidden/InternalErrorShader: a build only
  contains shaders that a scene or a Resources asset uses, and all our scene materials are Unlit.
- Fix: Assets/Resources/Aquarium/Lit.mat (URP Lit), loaded with Resources.Load.
- RoomLight also made the app darker than the Editor: it replaced the sky's light with a flat colour 5x darker.
  It now starts from the sky's mean light (ambient probe).
- Checked inside a built player this time (aquarium rendered to a PNG), not only in the Editor.

# 21- Live test 2026-12-29: focal length was wrong, room light reference

10 snapshots (aquarium, composite, lamp off). helper_tools/focal_from_snapshots.py 20261229:
- f = 1308 px, not 752.7. Marker error 1.3-21 px -> 1.1-1.7 px; fit on one half gives 1.3-1.6 px on the other half.
- 19 and 20 December snapshots fit both values (few markers / near-frontal), so nothing showed it before.
- 1308 px = about 24 mm equivalent (main camera), 753 px = about 14 mm (ultra-wide). Either the board views had too
  little tilt or PhoneCam used another lens. If it was the lens: keep the main lens from now on.
- With f too short the eye is estimated 1.7x too close. camera_calibration.json now holds f = 1308 (interim 2);
  the board calibration is still needed. Measurements of section 14 must be repeated.
- App with the aquarium: more than 100 fps.
Room light: the camera sees even the lit room as dark (0.038), so the old fixed reference 0.18 gave 0.21 with the lamp on
and 0.15 with it off. Now the room at the moment the mode is switched on is the reference (O twice = new reference): 1 -> 0.15.
To film it, lock exposure and white balance in PhoneCam (AE lock, AWB lock).

# 22- Room light did not dim after section 21

- Reproduced with the real lamp on/off snapshots fed into a built player: if the first frame is dark, the dark room
  became "normal light" (level 1.00). Now the reference follows a brighter room (10 s) and never falls: lamp off -> 0.33
  after a dark start, 0.22 after a lit start.
- RoomLight runs in LateUpdate, so it always comes after EyeTracker. (The order was not the cause: both orders worked.)
- The status text shows "room light level (room, normal)".
- Player tests in batch mode always have a 640x480 window: the marker layout is then wrong and every pose is rejected.

# 23- Paper frame in the app (P key)

- P switches between the on-screen markers (IDs 10-17) and the printed frame (IDs 0-7, nothing drawn on the screen).
  Corners come from print_markers/print_markers.json (MacBuild copies it into the app). Both are in W, the rest is unchanged.
- Tested in a built player with synthetic images of the PDF: eye found within 1 mm. Not tested with a real print yet.
- Paper on card sits in front of the glass. Measure card + paper thickness, set PAPER_Z_MM in make_print_markers.py,
  run it and rebuild (the PDF does not change). If ignored, the window edges shift by thickness * tan(view angle).

# 24- New calibration board (A4 / A3)

- helper_tools/make_charuco_board.py -> print_markers/charuco_board_A4.pdf (22 / 13.2 mm) and _A3.pdf (32 / 19.2 mm).
  Same 11x8 DICT_4X4_50 legacy pattern as the old 50 mm board, taken from CharucoCalibrator, with a 100 mm bar along each side.
- Simulated with true f = 1308 (A4, 16 views): tilted views 1307.8; nearly flat views 1292 (tilt matters most);
  print 3 % too small 1308.7 (harmless); print stretched 1 % in one direction 1299 (bad: the two bars must be equal).
- The report still describes the 50 mm board: update it with the new calibration.

# 25- Marker-less tracking (M key, bonus)

Idea: the screen is a plane with a black frame. Known edges in W (z = 0): 4 inner edges (picture | black) and the outer
left, right and top edges (black | metal rim), 8.1 mm and 13.4 mm outside the picture. Code: native/arucobridge/screen.cpp.

1. Search (~90 ms, background task): line segments (LSD) -> each line's bright side says which edge it can be ->
   3 sides give the pose: image line l and the camera centre span a plane with normal n = K^T l. Two parallel sides point
   along n1 x n2, the third side is perpendicular to that and to n3: R. Then n_i . (R X_i + t) = 0 is linear in t.
   Every pose is scored by how many points of all 7 edges lie on a real image edge with black on the right side.
2. Follow (~3 ms, every frame): start from the last pose, find each edge along its normal (every 5 mm), robust
   least squares (Tukey) on the pose. A hidden side or a hand only removes points.
3. Not accepted if the visible edges do not fix the eye (more than 0.6 mm per px of edge noise).
   Plane: normal = third column of R, distance from n . t.

Check: helper_tools/evaluate_markerless.py (reference = markers in the same photo).
- 15 snapshots with at least 2 screen corners in the picture: all right, eye 0.6-3.3 mm from the marker pose.
- 4 snapshots with 1 corner in the picture: 2 not found, 2 WRONG (31 and 125 mm). Keep at least half of the screen in view.
- Screen content (and markers) replaced in the photo + 2 hand-like blobs: search 101/120 right, 19 not found;
  follow 107/120 right, 5 wrong, 8 not found.
- All-black picture: often wrong or not found (no inner edge). The app's scenes are not black.
- The frame size 8.1 / 13.4 mm was fitted on the same snapshots. Not tested live yet.

# 26- Calibration error 1.2 px: optical stabilization

Two board sessions (30 + 22 photos): RMS 1.30 and 1.24 px, f 1312 and 1266. The errors are smooth over the board, so no corner noise
and no outlier views. Fits with extra freedom, board shape included:
- nothing extra 1.14 / 1.07 px, own focal length per photo 0.95 / 0.91, own image centre per photo 0.47 / 0.44.
- The centre moves by 20-40 px (std) between photos: PhoneCam's "Optical stabilization" is on by default and moves the lens.
  "Digital stabilization" is a separate switch. A moving image during the readout would fit about as well (0.46 / 0.43).
- Fix: switch Optical stabilization off for calibration AND demo, then calibrate again. Also glue the paper: it was lifted by up to 1-2 mm.

# 27- Board calibration: 0.16 px

Optical stabilization off, 12 photos: flat board RMS 0.70 px, f 1329. An image centre per photo no longer helps (0.68), so the lens stands still now.
- Rest = paper not flat. The script now estimates the board's shape too (calibrateCameraRO, 11 photos with all corners): RMS 0.16 px, f 1308.2,
  paper uneven by 1.9 mm. Simulated board with a bulge, true f 1308: 1281 -> 1308.0.
- f agrees with the value from the on-screen markers (1308.3), found in another way.
- Leaving out any one photo: f 1281-1315, cy 553-583. For the final numbers take 20+ photos, also at the left and bottom edge of the picture.
- Marker-less mode with the new values: edge error in the live frames 0.65 -> 0.54 px.

# 28- Final calibration: 0.14 px, f 1315

30 photos (29 with all corners), tilt 15-49 deg: RMS 0.139 px, f 1315.5, c (958, 544), flat board 0.55 px, paper uneven by 1.2 mm.
- Stable: leaving out any one photo f 1314-1316 (the 12-photo session: 1281-1315); two halves 1315 and 1314.
- Old snapshots: marker error 1.39 px (before 1.47); marker-less mode the same as before (edge 0.55 px, 16 of 18 live frames).
- App built with it, report table filled. Still to repeat with it: the measurements (snapshots, recordings, latency).

# 29- Snapshots with the final calibration (2026-12-30, 17:24-17:26, stabilization off)

22 snapshots (18 with markers, 4 marker-less), eye 37-51 cm away. No new R recordings or L latency yet.
- Screen corners: 61 corners, mean 0.88, rms 1.02, max 2.58 px (before 1.90 rms, 8 corners). Markers 0.6-1.5 px.
- Parallax: 6 spheres, rms 0.6, max 0.8 mm. Marker-less: found in all 17 photos, corners 0.5-1.3 px; 4 of 4 live frames.
- Evaluation scripts fixed: largest marker per ID (composite mode shows small copies), corner searched only on the 8 mm black frame,
  corners next to a reflection skipped, no parallax check in composite mode, distortion used in the marker-less check.
- 17:24:49 rejected: marker 12 hidden by a reflection, the ChArUco board on the desk supplied its own ID 12. Keep the board out of view.

# 30- Jitter and latency with the final calibration (2026-12-30, 17:47, stabilization off)

| eye z  | markers | marker reproj | jitter raw -> filt (mm) | step raw -> filt (mm) | far sphere on screen (px) | proc ms |
| 282 mm | 8       | 1.13 px       | 0.18 -> 0.17            | 0.14 -> 0.10          | 1.0 -> 1.0                | 10.7    |
| 303 mm | 7       | 1.10 px       | 0.21 -> 0.18            | 0.19 -> 0.13          | 1.3 -> 1.2                | 12.4    |
| 451 mm | 5-6     | 1.35 px       | 0.69 -> 0.50            | 0.90 -> 0.44          | 4.8 -> 3.4                | 13.6    |
| 582 mm | 4-6     | 2.10 px       | 2.59 -> 1.84            | 3.63 -> 1.75          | 17.7 -> 12.5              | 12.8    |
- Far away the noise is sideways (x, y), not in depth: small tilt error x distance. Eye jumps when a marker appears or disappears.
- Latency: 20 flashes, mean 163, median 160, range 149-189 ms.
- Possible fix: let sigmaMeasurement grow with the distance.

# 31- Less jitter far away, foreign markers dropped (2026-12-31)

- Kalman: sigma_xy(d) = 3 mm * (d / 300 mm)^3, d / 300 limited to 1..2; sigma_z stays 8 mm. In the simulation the PnP noise grows about like d^3.
  Replay of the recordings of 2026-12-30: 45 cm 0.50 -> 0.39 mm, 58 cm 1.84 -> 1.01 mm (far sphere 12.5 -> 6.6 px), 30 cm the same.
  Price: filter delay at 58 cm 30 ms (slow) to 55 ms (fast motion), before 3 to 6 ms. Smoother/faster: noiseDistanceMm in EyeTracker (bigger = less smoothing).
- Refining SQPnP with solvePnPRefineLM changes nothing (same noise), not added.
- ab_solve_markers: fit worse than 5 px -> leave one marker out at a time, drop the wrong one (at least 3 stay). Snapshot 172449: 135 px -> 0.86 px without marker 12.
  Test: 1 wrong marker 200/200, 2 wrong 196/200. Costs 0.1 ms on a good frame, 5 ms when a marker is dropped.

# 32- Video of the demo from the app (2026-12-31)

- V starts, V stops: recordings/video_<date>.mp4, 1920x1080 H.264, up to 90 MB per minute, sound see 33. Starts 1.5 s after the key, so the message is not filmed.
- Fish-tank mode: the frames of the tracked camera (what the assignment asks for). Composite mode: the composite, read back with the same shader. Both can be in one file.
- native/arucobridge/video.mm (AVAssetWriter). Every frame has its real time, missing frames don't make the video faster.
- Tested with a photo as the camera: 266 frames in 8.6 s, longest gap 62 ms, 0 skipped. Longest app frame while recording 16 ms (composite 36 ms). Not yet with the phone.
- The app stalls for about 1 s when its window loses the focus: don't switch windows while filming.

# 33- Sound in the video, composite edge (2027-01-01)

- V also records the Mac's default microphone (AAC). The first start asks for permission; without it the video is silent and the app says so.
- The camera picture arrives late, so the sound is moved back by VideoRecorder.soundDelay = 0.13 s (latency test 163 ms minus a guess for the screen). Lips before the voice: make it smaller, voice before the lips: larger.
- No sound track if the microphone delivers nothing: the encoder would wait for it. Starting the encoder takes ~0.6 s, the sound of that time waits in the queue.
- Check without a microphone: native/arucobridge/test_video.mm (flash + beep once per second): 240 frames, 0 skipped, beep 94 ms after the flash (100 set), also when the sound stops in the middle.
- Composite: the soft edge now lies outside the screen area (on the black frame). Before, slivers of the white markers showed through along the edge.
- Composite and fish-tank look the same on purpose: the same view, once drawn into the camera picture, once on the real screen. How to tell: composite has no markers, no status text, no reflections, and a hand in front of the screen is covered (no occlusion). Marker-less (M) is still fish-tank.

# 34- Release of the app (2027-01-01)

- For other Macs: N = next camera (before: only OBS Virtual Camera), screen size from macOS (CGDisplayScreenSize; ours reports 286.9 mm, measured 286.5, kept), tunnel and floor scaled to the screen.
- First start: the app waits for the answer to the camera question, then opens the camera. OpenCV alone gives up before anybody can click.
- No `recordings` folder next to the app: files go to ~/Movies/Screen-as-Window. macOS runs a downloaded app from a read-only place.
- Signed ad hoc, not notarized (needs a paid Apple developer account), so the first start needs "Open Anyway". Apple silicon, macOS 14.5+ (the plugin's minimum).
- Zip with `ditto -c -k --keepParent` (plain zip can break the signature).
