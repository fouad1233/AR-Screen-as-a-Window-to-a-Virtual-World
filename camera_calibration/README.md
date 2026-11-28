# ChArUco camera calibration

This utility captures multiple views of a ChArUco board, estimates the camera
intrinsic matrix and lens distortion, reports the RMS reprojection error, and
writes the result as JSON. Board lengths are specified in millimetres.

The supplied board file is an 11-by-8 square board with 50 mm squares and
30 mm ArUco markers. The script uses those values by default. It assumes
`DICT_4X4_50`, based on the 4-by-4 marker sheet; if the board was made with a
different ArUco dictionary, pass that dictionary explicitly.

## Setup

From the repository root, activate the project environment and install the
dependencies:

```bash
source .venv/bin/activate
python -m pip install -r camera_calibration/requirements.txt
```

## Capture and calibrate

Run with the default camera and board settings:

```bash
python camera_calibration/calibrate_charuco.py
```

For custom settings, create and run a calibrator from Python:

```python
from camera_calibration.calibrate_charuco import CharucoCalibrator

calibrator = CharucoCalibrator(
    source=0,
    dictionary_name="DICT_4X4_50",
    output="camera_calibration/camera_calibration.json",
)
calibrator.run()
```

The constructor also accepts board dimensions, square and marker sizes,
minimum views, and minimum visible corners.

Show the whole board clearly, then press **Space** to capture each view.
Collect at least 12 views with the board at different positions, distances, and
tilts; include views near the image edges. Press **Q** to calibrate once the
minimum number of views is reached. The output contains `camera_matrix`
(`K`), `distortion_coefficients`, image dimensions, board settings, and
`rms_reprojection_error_px`.

The project targets RMS below 0.5 px. If the result is higher, check that the
camera stays at a fixed resolution and focus, that the printed square and
marker sizes are accurate, and that the captured views are sharp and varied.
If the board is not detected, check the selected dictionary and board layout.

Use the saved matrix and distortion coefficients in the project’s OpenCV
camera model. The calibration only applies to the camera resolution and focus
used to collect the views.
