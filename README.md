# Screen as a Window to a Virtual World

CSE462/562 Augmented Reality term project (fish-tank VR). A tracked camera is the viewer's eye; the
laptop screen becomes a window into a 3D world rendered with a self-built off-axis projection.

Unity 6 (6000.6.3f1, URP) + our own OpenCV 4.12 binding (`arucobridge.dylib`), macOS on Apple silicon.

**Demo video (3 min):** https://www.youtube.com/watch?v=tyj-at6J5tU

[![Demo video](https://img.youtube.com/vi/tyj-at6J5tU/maxresdefault.jpg)](https://www.youtube.com/watch?v=tyj-at6J5tU)

## Download and try the app

**[Download Screen-as-Window-macOS.zip](https://github.com/fouad1233/AR-Screen-as-a-Window-to-a-Virtual-World/releases/latest/download/Screen-as-Window-macOS.zip)**
(Mac with Apple silicon, macOS 14.5 or newer). Unity and OpenCV are not needed.

1. Unzip it and move `Screen-as-Window.app` to Applications.
2. Open it. It is a student project without a paid Apple certificate, so macOS blocks the first start: click *Done*,
   then **System Settings › Privacy & Security › Open Anyway**.
3. Allow camera access (the microphone is only for recording videos with V). The app needs a phone camera that looks at the Mac's screen:
   - **iPhone**: Continuity Camera (same Apple Account, Wi-Fi and Bluetooth on), or
   - **Android**: our app **[PhoneCam](https://github.com/fouad1233/phone-as-mac-webcam)** ([download](https://github.com/fouad1233/phone-as-mac-webcam/releases/latest)) sends the phone's picture over USB
     into the OBS Virtual Camera. It needs [OBS](https://obsproject.com) installed, with *Start Virtual Camera* clicked once and
     USB debugging on the phone; its README shows the steps. This is the setup of the demo video.

   The status text in the middle of the screen shows the camera in use; **N** switches to the next one.
4. Hold the phone sideways, 30–60 cm from the screen, so that it sees the markers, and move it. Look at the phone's
   picture: the screen should look like a window.
5. Keys: **Tab** aquarium, **C** composite mode, **M** without markers, **H** hide the text, **Esc** quit
   ([all keys](#3-run)).

The app reads the screen size from macOS. The camera calibration is the one of our phone: with another phone the effect
works, but the distance is a little off. For exact results [calibrate](#1-calibrate-the-camera) and copy
`camera_calibration.json` to `~/Movies/Screen-as-Window/`. Mode M is fitted to the black frame of a 13" MacBook Air.

## Demo

All pictures are frames from the tracked phone camera, taken from the demo video.

**Fish-tank mode**: the laptop itself shows the view that is correct for the camera's position. The calibration
scene is a 1 m deep tunnel whose front edges lie on the screen edges, with spheres 10 cm (red), 50 cm (yellow) and
2 m (blue) behind the screen. When the camera moves to the right, the far sphere follows it across the screen and
the near one almost stays, as behind a real window.

| Camera in front | Camera moved to the right |
|---|---|
| ![Tunnel from the front](docs/images/tunnel_front.jpg) | ![Tunnel from the right](docs/images/tunnel_right.jpg) |

**Composite mode** (C): the app replaces the screen area in the camera picture with the virtual world. The markers
are still on the real screen, but covered in the output.

| Camera in front | Camera higher |
|---|---|
| ![Composite from the front](docs/images/composite_front.jpg) | ![Composite from above](docs/images/composite_above.jpg) |

**Aquarium** (Tab): the same geometry with a real scene. You can look around the frame: from the right you see the
left wall, from above the sand, from below the water surface.

| From the left | From the right |
|---|---|
| ![Aquarium from the left](docs/images/aquarium_from_left.jpg) | ![Aquarium from the right](docs/images/aquarium_from_right.jpg) |

| From above | From below |
|---|---|
| ![Aquarium from above](docs/images/aquarium_from_above.jpg) | ![Aquarium from below](docs/images/aquarium_from_below.jpg) |

**Without markers** (M): the app follows the black frame of the screen, also when a hand covers part of it.

<img src="docs/images/markerless_hand.jpg" width="480" alt="Tracking without markers, a hand covers a corner of the screen">

**Room light** (O): the light in the aquarium follows the light in the room.

| Lamp on | Lamp off |
|---|---|
| ![Aquarium with the lamp on](docs/images/light_on.jpg) | ![Aquarium with the lamp off](docs/images/light_off.jpg) |

## How it works

Every camera frame:

1. **Detect** the 8 ArUco markers (DICT_4X4_50, IDs 10–17) that the app draws at known places on the screen.
2. **Pose**: `solvePnP` (SQPNP) on the marker corners → camera pose; eye position in the window
   frame `e_W = -Rᵀt`. Poses with a large reprojection error are dropped.
3. **Filter**: constant-velocity Kalman filter on `e_W`.
4. **Off-axis render**: the Unity camera sits at the eye, never rotates, and gets an asymmetric
   frustum built from the screen rectangle (`OffAxisProjection.cs`).
5. **Output**, two modes (C key):
   - *fish-tank*: the off-axis view is shown on the screen itself, so the raw camera video already looks right;
   - *composite*: the render is warped by a homography onto the screen quad in the camera video and blended in.

Frames (all in mm): camera **C** (OpenCV: x right, y down, z forward); window **W** (origin at the
screen centre, x right, y up, z towards the viewer); virtual world **V** = W with z flipped
(Unity is left-handed: behind the screen is +z).

## Repository

| Path | What |
|---|---|
| `unity/Screen-as-Window` | Unity project (scene `Assets/Scenes/WindowScene.unity`) |
| `unity/Screen-as-Window/Assets/Scripts` | `EyeTracker` (camera, markers, PnP, Kalman, recording), `OffAxisProjection`, `ScreenMarkerOverlay`, `Compositor`, `FishTankWorld`, `RoomLight`, `LatencyTest`, `KalmanFilter3D` |
| `native/arucobridge` | C++/Obj-C++ plugin: ArUco, solvePnP, projectPoints, findHomography, AVFoundation capture; marker-less screen tracking (`screen.cpp`) |
| `camera_calibration` | ChArUco calibration script and the result `camera_calibration.json` |
| `unity/tests` | Kalman filter self-check |
| `helper_tools`, `print_markers` | `evaluate_recordings.py` (all numbers of the report from `build/recordings`), `focal_from_snapshots.py` (checks the focal length with S-key snapshots), `evaluate_markerless.py` (marker-less pose against the markers), grid texture, printable marker frame, camera list |
| `notes.md` | step-by-step design notes and measurements |

## 1. Calibrate the camera

Print `print_markers/charuco_board_A4.pdf` at 100 % (11×8 squares of 22 mm, 13.2 mm markers, DICT_4X4_50; an A3
version with 32 / 19.2 mm is next to it), check that both 100 mm bars are equal, and glue it to something flat. Use the camera
exactly as in the demo: same app ([PhoneCam](https://github.com/fouad1233/phone-as-mac-webcam) → OBS Virtual Camera), 1920×1080 landscape, **fixed focus**
(50 cm), **both stabilizations off** in PhoneCam (Optical and Digital; Optical is on by default and moves the lens).

```bash
python3 -m venv .venv && source .venv/bin/activate
pip install -r camera_calibration/requirements.txt
python camera_calibration/calibrate_charuco.py 1
```

`1` is the OpenCV camera index (`python helper_tools/find_cameras.py` lists them). Views are taken
automatically when the board is still; cover the image corners and tilt the board 30–45°. Press Q after
12+ views. The script fixes fx = fy and k3 = 0 (the free model overfit). Target RMS < 0.5 px.

## 2. Configure the screen size

Measure the visible screen area in mm and set it on the **Eye Camera** object:
`ScreenMarkerOverlay.screenWidthMm`, `OffAxisProjection.screenWidth`, `FishTankWorld.screenWidthMm`
(default 286.5 mm, MacBook Air 13"). The built app does this by itself with the size macOS reports, if it differs by more
than 2 mm. The height follows the Game view's aspect ratio, so the window is
always the visible Game view.

## 3. Run

**Camera permission:** launch Unity directly, not from Unity Hub (macOS asks the Hub for the camera and
silently denies it):

```bash
open -a /Applications/Unity/Hub/Editor/6000.6.3f1/Unity.app --args -projectPath "$PWD/unity/Screen-as-Window"
```

**Demo app (recommended, true fullscreen):** in Unity choose **Build › macOS Fullscreen App**. It writes
`build/Screen-as-Window.app`; open it from Finder and allow camera access. In the Editor,
`Window › Fullscreen Game View` (⌘⇧⌥F) works too, but macOS keeps the menu bar strip.

The camera is picked by name (`EyeTracker.cameraName`, default "OBS Virtual Camera"), else an iPhone, else the first one.

| Key | Action |
|---|---|
| N | next camera |
| C | fish-tank ↔ composite mode |
| Tab | calibration scene (tunnel, grid, spheres at 10 / 50 / 200 cm) ↔ aquarium |
| P | markers: drawn on the screen (default) ↔ printed paper frame (`print_markers/print_markers.pdf`, A3 at 100 %) |
| M | marker-less: follow the screen's black frame, nothing drawn on the picture ↔ markers |
| O | aquarium light: matched to the room (default) ↔ fixed |
| H | hide / show the status text |
| R | start / stop recording tracking to CSV |
| S | save the current camera frame + detected corners |
| V | start / stop a video (`video_<date>.mp4`, with the Mac's microphone): the tracked camera's picture, in composite mode the composite |
| L | end-to-end latency test (screen flashes 10×) |
| Esc | quit (built app) |

Recordings go to `recordings/` (Editor); the app uses a `recordings` folder next to it if there is one (`build/recordings/`),
else `~/Movies/Screen-as-Window/`.

## Rebuilding the native plugin

Only needed after changing `native/arucobridge`. Build OpenCV 4.12 statically (modules core, imgproc,
calib3d, features2d, flann, objdetect, imgcodecs, videoio; arm64; see `notes.md` §5) into
`~/opencv-build/install`, then:

```bash
native/arucobridge/build.sh
python3 -I native/arucobridge/test_arucobridge.py
```

Restart Unity afterwards; it only loads the new library on start-up.
