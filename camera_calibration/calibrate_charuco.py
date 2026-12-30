#!/usr/bin/env python3
"""Capture ChArUco views and calibrate a camera with OpenCV."""

from __future__ import annotations

import json
import sys
import time
from datetime import datetime, timezone
from pathlib import Path

import cv2
import numpy as np

# Detection runs on the full-resolution frame; only the on-screen preview is
# shrunk, because showing a 1920x1080 window costs ~28 ms per frame on macOS.
PREVIEW_WIDTH = 960


# Square pixels (fx = fy, ratio taken from the np.eye(3) guess) and no k3: with only a few
# board views the free 5-term model overfits. Free fx/fy came out 761 vs 744 and k3 = 0.13,
# which made the marker poses 8 px off; fx = fy with no distortion fits them at 1.3 px.
CALIBRATION_FLAGS = cv2.CALIB_FIX_ASPECT_RATIO | cv2.CALIB_FIX_K3


class CharucoCalibrator:
    """Capture board views, calibrate a camera, and save its parameters."""

    def __init__(
        self,
        source: int | str | Path = 1,
        squares_x: int = 11,
        squares_y: int = 8,
        square_length_mm: float = 22.0,
        marker_length_mm: float = 13.2,
        dictionary_name: str = "DICT_4X4_50",
        min_views: int = 12,
        max_views: int = 30,
        min_corners: int = 12,
        still_px: float = 2.0,
        new_view_px: float = 35.0,
        output: str | Path = Path(__file__).with_name("camera_calibration.json"),
    ):
        if min_views < 3:
            raise ValueError("min_views must be at least 3.")
        if max_views < min_views:
            raise ValueError("max_views must be at least min_views.")
        if still_px <= 0 or new_view_px <= 0:
            raise ValueError("still_px and new_view_px must be greater than zero.")
        if min_corners < 4:
            raise ValueError("min_corners must be at least 4.")
        if squares_x < 2 or squares_y < 2:
            raise ValueError("The board must have at least 2 squares per side.")
        if square_length_mm <= 0 or marker_length_mm <= 0:
            raise ValueError("Square and marker lengths must be greater than zero.")
        if marker_length_mm >= square_length_mm:
            raise ValueError("The marker length must be smaller than the square length.")

        self.source = source
        self.squares_x = squares_x
        self.squares_y = squares_y
        self.square_length_mm = square_length_mm
        self.marker_length_mm = marker_length_mm
        self.dictionary_name = dictionary_name
        self.min_views = min_views
        self.max_views = max_views
        self.min_corners = min_corners
        # A view is captured automatically when the corners moved less than
        # still_px since the previous frame (no motion blur) and, on average,
        # more than new_view_px from every view captured so far (a new pose).
        self.still_px = still_px
        self.new_view_px = new_view_px
        self.output = Path(output)
        self.board, self.detector = self._create_detector()

    def _create_detector(self,) -> tuple[cv2.aruco.CharucoBoard, cv2.aruco.ArucoDetector]:
        aruco = cv2.aruco
        # Check if the name exist in opencv
        if self.dictionary_name not in (
            name for name in dir(aruco) if name.startswith("DICT_")
        ):
            raise ValueError(f"Unsupported ArUco dictionary: {self.dictionary_name}")

        dictionary_id = getattr(aruco, self.dictionary_name)
        dictionary = aruco.getPredefinedDictionary(dictionary_id)
        board = aruco.CharucoBoard(
            (self.squares_x, self.squares_y),
            self.square_length_mm,
            self.marker_length_mm,
            dictionary,
        )
        # Match the marker layout used by the supplied printed board.
        board.setLegacyPattern(True)
        detector = aruco.ArucoDetector(dictionary, aruco.DetectorParameters())
        return board, detector

    def _detect(self, gray: np.ndarray):
        """Markers, then the ChArUco corners between them (None if there are none)."""
        marker_corners, marker_ids, _ = self.detector.detectMarkers(gray)
        if marker_ids is None or not len(marker_ids):
            return marker_corners, None, None, None
        _, corners, ids = cv2.aruco.interpolateCornersCharuco(marker_corners, marker_ids, gray, self.board)
        return marker_corners, marker_ids, corners, ids

    def _load_views(self, folder: Path):
        """The views of an earlier run, from its saved photos."""
        object_views, image_views, image_size = [], [], None
        for path in sorted(folder.glob("view_*.png")):
            gray = cv2.imread(str(path), cv2.IMREAD_GRAYSCALE)
            _, _, corners, ids = self._detect(gray)
            if ids is None or len(ids) < self.min_corners:
                continue
            object_view, image_view = self._calibration_points(corners, ids)
            object_views.append(object_view)
            image_views.append(image_view)
            image_size = gray.shape[::-1]
        if len(image_views) < self.min_views:
            raise RuntimeError(f"Only {len(image_views)} usable photos in {folder}.")
        return object_views, image_views, image_size

    def _calibration_points(
        self, corners: np.ndarray, ids: np.ndarray
    ) -> tuple[np.ndarray, np.ndarray]:
        board_corners = np.asarray(self.board.getChessboardCorners(), dtype=np.float32)
        corner_ids = np.asarray(ids, dtype=np.int32).reshape(-1)
        if corner_ids.size == 0:
            raise ValueError("No ChArUco corners were detected.")
        if np.any(corner_ids < 0) or np.any(corner_ids >= len(board_corners)):
            raise ValueError("Detected corner IDs are outside the board.")

        image_points = np.asarray(corners, dtype=np.float32).reshape(-1, 2)
        if len(image_points) != len(corner_ids):
            raise ValueError("Detected corner coordinates and IDs do not match.")

        object_points = board_corners[corner_ids].reshape(-1, 1, 3)
        return object_points, image_points.reshape(-1, 1, 2)

    @staticmethod
    def _corner_map(corners: np.ndarray, ids: np.ndarray) -> dict[int, np.ndarray]:
        """Map each ChArUco corner ID to its pixel position."""
        points = np.asarray(corners, dtype=np.float32).reshape(-1, 2)
        return dict(zip(np.asarray(ids).reshape(-1).tolist(), points))

    @staticmethod
    def _mean_shift(a: dict[int, np.ndarray], b: dict[int, np.ndarray]) -> float | None:
        """Mean pixel distance of corners seen in both views; None if fewer than 4 are shared."""
        shared = a.keys() & b.keys()
        if len(shared) < 4:
            return None
        return float(np.mean([np.linalg.norm(a[i] - b[i]) for i in shared]))

    def _is_new_view(
        self, current: dict[int, np.ndarray], captured: list[dict[int, np.ndarray]]
    ) -> bool:
        for seen in captured:
            shift = self._mean_shift(current, seen)
            if shift is not None and shift < self.new_view_px:
                return False
        return True

    def _capture_views(
        self,
    ) -> tuple[list[np.ndarray], list[np.ndarray], tuple[int, int]]:
        capture = cv2.VideoCapture(self.source)
        if not capture.isOpened():
            capture.release()
            raise RuntimeError(f"Could not open camera/video source: {self.source}")

        # Every view is kept as a photo, so a bad result can be examined or repeated without the camera.
        folder = Path(__file__).parent / "views" / datetime.now().strftime("%Y%m%d_%H%M%S")
        object_views = []
        image_views = []
        captured_maps: list[dict[int, np.ndarray]] = []
        previous: dict[int, np.ndarray] | None = None
        image_size: tuple[int, int] | None = None
        live_rms: float | None = None
        fps = 0.0
        last_frame_time = time.perf_counter()
        print("Point the camera at the board, hold it still, then move to a new pose.")
        print(
            "Views are captured automatically and the RMS updates after each one; "
            f"press Q to save once {self.min_views} views are collected."
        )

        try:
            while True:
                ok, frame = capture.read()
                if not ok:
                    break

                height, width = frame.shape[:2]
                frame_size = (width, height)
                gray = cv2.cvtColor(frame, cv2.COLOR_BGR2GRAY)
                marker_corners, marker_ids, charuco_corners, charuco_ids = self._detect(gray)
                corner_count = 0 if charuco_ids is None else len(charuco_ids)
                if marker_ids is not None:
                    cv2.aruco.drawDetectedMarkers(frame, marker_corners, marker_ids)
                if corner_count:
                    cv2.aruco.drawDetectedCornersCharuco(frame, charuco_corners, charuco_ids, (0, 255, 0))

                current = None
                if corner_count >= self.min_corners:
                    current = self._corner_map(charuco_corners, charuco_ids)
                shift = None
                if current is not None and previous is not None:
                    shift = self._mean_shift(current, previous)
                previous = current

                if image_size is not None and frame_size != image_size:
                    status = "Resolution changed; restart capture."
                elif len(image_views) >= self.max_views:
                    status = f"Reached {self.max_views} views; press Q to save."
                elif current is None:
                    status = f"Detected {corner_count} corners; need {self.min_corners}."
                elif shift is None or shift >= self.still_px:
                    status = "Hold the board still."
                elif not self._is_new_view(current, captured_maps):
                    status = "Move or tilt the board to a new pose."
                else:
                    try:
                        object_view, image_view = self._calibration_points(
                            charuco_corners, charuco_ids
                        )
                    except ValueError as exc:
                        status = f"Skipped view: {exc}"
                    else:
                        image_size = frame_size
                        object_views.append(object_view)
                        image_views.append(image_view)
                        folder.mkdir(parents=True, exist_ok=True)
                        cv2.imwrite(str(folder / f"view_{len(image_views):02d}.png"), gray)
                        captured_maps.append(current)
                        status = f"Captured view {len(image_views)}."
                        # Recalibrate with all views so far. The RMS only changes
                        # when a view is added, so this runs once per capture
                        # (~10-30 ms for 5-30 views), not on every frame.
                        if len(image_views) >= 3:
                            try:
                                live_rms = cv2.calibrateCamera(
                                    object_views, image_views, image_size, np.eye(3), None,
                                    flags=CALIBRATION_FLAGS,
                                )[0]
                            except cv2.error:
                                live_rms = None
                        print(
                            f"Captured view {len(image_views)} ({corner_count} corners)"
                            + (f", RMS {live_rms:.4f} px." if live_rms is not None else ".")
                        )

                now = time.perf_counter()
                instant_fps = 1.0 / max(now - last_frame_time, 1e-6)
                fps = instant_fps if fps == 0.0 else 0.9 * fps + 0.1 * instant_fps
                last_frame_time = now

                preview = cv2.resize(
                    frame, (PREVIEW_WIDTH, round(PREVIEW_WIDTH * height / width))
                )
                cv2.putText(
                    preview,
                    f"Views: {len(image_views)}/{self.min_views} | {status}",
                    (12, 28),
                    cv2.FONT_HERSHEY_SIMPLEX,
                    0.62,
                    (0, 255, 255),
                    2,
                    cv2.LINE_AA,
                )
                if live_rms is None:
                    rms_text, rms_color = "RMS (flat board): needs 3 views", (200, 200, 200)
                else:
                    rms_text = f"RMS (flat board): {live_rms:.4f} px, final is lower"
                    rms_color = (0, 220, 0) if live_rms < 0.5 else (0, 0, 255)
                cv2.putText(
                    preview,
                    f"{rms_text} | {fps:.0f} fps",
                    (12, 58),
                    cv2.FONT_HERSHEY_SIMPLEX,
                    0.62,
                    rms_color,
                    2,
                    cv2.LINE_AA,
                )
                cv2.imshow("ChArUco camera calibration", preview)
                key = cv2.waitKey(1) & 0xFF

                if key == ord("q"):
                    if len(image_views) >= self.min_views:
                        break
                    print(f"Capture at least {self.min_views} views before quitting.")
        finally:
            capture.release()
            cv2.destroyAllWindows()

        if len(image_views) < self.min_views or image_size is None:
            raise RuntimeError(
                f"Collected {len(image_views)} usable views; "
                f"at least {self.min_views} are required."
            )
        return object_views, image_views, image_size

    def _calibrate(
        self,
        object_views: list[np.ndarray],
        image_views: list[np.ndarray],
        image_size: tuple[int, int],
    ) -> None:
        def solve(objects, images):
            # distortion is a 1D array of 5 coefficients: [k1, k2, p1, p2, k3]
            rms, K, distortion, rotations, translations, _, _, errors = cv2.calibrateCameraExtended(
                objects, images, image_size, np.eye(3), None, flags=CALIBRATION_FLAGS
            )
            return rms, K, distortion, rotations, translations, errors.ravel()

        try:
            rms_all, *_, errors = solve(object_views, image_views)
            numbers = list(range(1, len(image_views) + 1))
            print("\nRMS of each view (px): " + "  ".join(f"{n}:{e:.2f}" for n, e in zip(numbers, errors)))

            # Outlier views: worse than twice the median view. Dropped one at a time, because one bad view also
            # spoils the errors of the good ones.
            while len(image_views) > self.min_views and errors.max() > 2 * np.median(errors):
                worst = int(errors.argmax())
                print(f"Dropped view {numbers[worst]} ({errors[worst]:.2f} px)")
                object_views, image_views, numbers = (
                    [v for i, v in enumerate(views) if i != worst] for views in (object_views, image_views, numbers)
                )
                *_, errors = solve(object_views, image_views)

            rms, camera_matrix, distortion, *_ = solve(object_views, image_views)
            board_height = None
            print(f"\nPerfectly flat board: RMS {rms:.4f} px, f {camera_matrix[0, 0]:.1f} px")

            # Paper is never perfectly flat. The board has the same shape in every photo, so its corners can be
            # unknowns too ("releasing object" method, Strobl and Hirzinger 2011). Needs photos that show all corners.
            corners = np.asarray(self.board.getChessboardCorners(), dtype=np.float32)
            full = [p for p in image_views if len(p) == len(corners)]
            if len(full) >= 10:
                fixed = self.squares_x - 2  # last corner of the first row: together with the first and last corner it fixes the plane
                rms, camera_matrix, distortion, _, _, shape = cv2.calibrateCameraRO(
                    [corners.reshape(-1, 1, 3)] * len(full), full, image_size, fixed, np.eye(3), None,
                    flags=CALIBRATION_FLAGS,
                )
                image_views = full
                board_height = np.ptp(shape.reshape(-1, 3)[:, 2])
                print(f"Real board shape ({len(full)} photos with all corners): RMS {rms:.4f} px, "
                      f"f {camera_matrix[0, 0]:.1f} px, paper uneven by {board_height:.1f} mm")
            else:
                print(f"Board shape not estimated: only {len(full)} photos show all corners, 10 needed.")
        except cv2.error as exc:
            raise RuntimeError(f"OpenCV calibration failed: {exc}") from exc
        result = {
            "board": {
                "type": "ChArUco",
                "squares_x": self.squares_x,
                "squares_y": self.squares_y,
                "square_length_mm": self.square_length_mm,
                "marker_length_mm": self.marker_length_mm,
                "dictionary": self.dictionary_name,
            },
            "image_size_px": {"width": image_size[0], "height": image_size[1]},
            "camera_matrix": camera_matrix.tolist(),
            "distortion_coefficients": distortion.reshape(-1).tolist(),
            "rms_reprojection_error_px": float(rms),
            "rms_flat_board_all_views_px": float(rms_all),
            "board_unevenness_mm": None if board_height is None else float(board_height),
            "views_used": len(image_views),
            "calibrated_at_utc": datetime.now(timezone.utc).isoformat(),
        }
        self.output.parent.mkdir(parents=True, exist_ok=True)
        self.output.write_text(json.dumps(result, indent=2) + "\n", encoding="utf-8")

        print(f"\nRMS reprojection error: {rms:.4f} px")
        print("Camera matrix K:")
        print(camera_matrix)
        print("Distortion coefficients:")
        print(distortion.reshape(-1))
        print(f"Saved calibration to {self.output.resolve()}")
        if rms >= 0.5:
            print(
                "Warning: RMS is at or above the target of 0.5 px, and no single view is to blame. "
                "Usual causes: optical stabilization is on in PhoneCam (it moves the lens, so K changes in every "
                "photo), or too few photos show the whole board to estimate its shape."
            )

    def run(self) -> None:
        """Capture views, calibrate the camera, and save the result."""
        if isinstance(self.source, Path):
            object_views, image_views, image_size = self._load_views(self.source)
        else:
            object_views, image_views, image_size = self._capture_views()
        self._calibrate(object_views, image_views, image_size)


if __name__ == "__main__":
    # python calibrate_charuco.py [camera index | folder with saved views]; indices: helper_tools/find_cameras.py
    argument = sys.argv[1] if len(sys.argv) > 1 else "1"
    CharucoCalibrator(source=int(argument) if argument.isdigit() else Path(argument)).run()
