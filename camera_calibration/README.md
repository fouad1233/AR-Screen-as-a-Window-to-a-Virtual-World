# ChArUco camera calibration

This utility captures multiple views of a ChArUco board, estimates the camera
intrinsic matrix and lens distortion, reports the RMS reprojection error, and
writes the result as JSON. Board lengths are specified in millimetres.

The supplied board (`print_markers/charuco_board_A4.pdf`) has 11 by 8 squares of 22 mm
with 13.2 mm ArUco markers. The script uses those values by default. It assumes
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
python camera_calibration/calibrate_charuco.py      # camera 1
python camera_calibration/calibrate_charuco.py 0    # another camera index
```

The result overwrites `camera_calibration/camera_calibration.json`. Every view is also saved as a photo in
`camera_calibration/views/<date>/` (not in git); pass that folder instead of the camera index to calibrate again from it.

The RMS of each view is printed and views worse than twice the median are dropped. Then the shape of the paper is estimated
together with the camera (`cv2.calibrateCameraRO`), because paper is never perfectly flat: this needs at least 10 photos that show
**all 70 corners**. The JSON keeps the RMS for a perfectly flat board too (`rms_flat_board_all_views_px`).

If the RMS stays high, check that optical stabilization is off (PhoneCam: Image > Optical stabilization, on by default): it
shifts the image centre by 20-40 px from photo to photo, RMS 1.2 px.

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
minimum and maximum views, minimum visible corners, and the two auto-capture
thresholds (`still_px`, `new_view_px`).

Views are captured automatically. Show the board, hold it still for a moment,
then move or tilt it to a new pose and hold again. A view is taken when the
detected corners moved less than `still_px` (default 2 px) since the previous
frame, so the image is not motion-blurred, and on average more than
`new_view_px` (default 35 px) from every view already captured, so it is a new
pose. Vary position, distance, and tilt, and include views near the image
edges.

From the third view on, the camera is recalibrated after every captured view
and the current RMS reprojection error is shown on screen (green below the
0.5 px target, red above). Keep adding views until the RMS is low and stable,
then press **Q** to save; Q works once at least 12 views are collected. New
views stop being captured at 30. If nothing is captured while you hold still,
raise `still_px`; if too many similar views are captured, raise `new_view_px`. The output contains `camera_matrix`
(`K`), `distortion_coefficients`, image dimensions, board settings, and
`rms_reprojection_error_px`.

## How calibration works

The board dimensions are known, so every detected ChArUco corner has a known
3D position on the board, measured in millimetres. Each captured image provides
the corresponding 2D pixel positions of those corners.

OpenCV uses all captured views to find camera parameters that make the
projected 3D corners line up with their detected 2D positions. The camera
intrinsics and lens distortion are shared across views, while the board's
rotation and translation change for each view:

$$
\mathbf{P}_{c,i} = R_i\,\mathbf{P}_{b} + \mathbf{t}_i
$$

Here, \(\mathbf{P}_{b}\) is a 3D board corner, and \(R_i\) and
\(\mathbf{t}_i\) describe the board pose relative to the camera in view \(i\).
These per-view poses are used during calibration but are not saved by this
script. The script saves the shared camera matrix, distortion coefficients,
and RMS reprojection error.

## Camera projection and distortion

After applying rotation and translation, write the point in camera
coordinates as \(\mathbf{P}_c=(X_c,Y_c,Z_c)\). Divide by its depth to get
normalized image coordinates:

$$
\begin{aligned}
x &= \frac{X_c}{Z_c}, \qquad
y &= \frac{Y_c}{Z_c}, \\
r^2 &= x^2 + y^2
\end{aligned}
$$

The standard five-coefficient OpenCV model uses coefficients in this order:
`[k_1, k_2, p_1, p_2, k_3]`. The radial factor is:

$$
\text{radial} = 1 + k_1 r^2 + k_2 r^4 + k_3 r^6
$$

Apply radial and tangential distortion to get `(xd, yd)`:

$$
\begin{aligned}
x_d &= x\,\text{radial} + 2p_1xy + p_2(r^2 + 2x^2), \\
y_d &= y\,\text{radial} + p_1(r^2 + 2y^2) + 2p_2xy
\end{aligned}
$$

Finally, the intrinsic matrix converts the distorted normalized point to
pixels:

$$
K =
\begin{bmatrix}
f_x & 0 & c_x \\
0 & f_y & c_y \\
0 & 0 & 1
\end{bmatrix},
\qquad
\begin{bmatrix}u\\v\\1\end{bmatrix}
=
K
\begin{bmatrix}x_d\\y_d\\1\end{bmatrix}
$$

`k_1`, `k_2`, and `k_3` describe radial distortion; `p_1` and `p_2` describe
tangential distortion. Use these coefficients when projecting onto the
original camera image. If you undistort the image or points first, do not apply
the distortion a second time.

The RMS reprojection error summarizes the pixel distance between detected and
projected corners across all views:

$$
\mathrm{RMS}
=
\sqrt{
\frac{1}{N}
\sum_{j=1}^{N}
\left[
(u_j^{\mathrm{det}}-u_j^{\mathrm{proj}})^2
+(v_j^{\mathrm{det}}-v_j^{\mathrm{proj}})^2
\right]
}
$$

Here, \(N\) is the total number of detected corners. A lower RMS means the
estimated camera model projects closer to the observed image points.

The project targets RMS below 0.5 px. If the result is higher, check that the
camera stays at a fixed resolution and focus, that the printed square and
marker sizes are accurate, and that the captured views are sharp and varied.
If the board is not detected, check the selected dictionary and board layout.

Use the saved matrix and distortion coefficients in the project’s OpenCV
camera model. The calibration only applies to the camera resolution and focus
used to collect the views.
