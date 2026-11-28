#!/usr/bin/env python3
"""Capture ChArUco views and calibrate a camera with OpenCV."""

from __future__ import annotations

import json
from datetime import datetime, timezone
from pathlib import Path

import cv2
import numpy as np


class CharucoCalibrator:
    """Capture board views, calibrate a camera, and save its parameters."""

    def __init__(
        self,
        source: int | str = 0,
        squares_x: int = 11,
        squares_y: int = 8,
        square_length_mm: float = 50.0,
        marker_length_mm: float = 30.0,
        dictionary_name: str = "DICT_4X4_50",
        min_views: int = 12,
        min_corners: int = 12,
        output: str | Path = "camera_calibration.json",
    ):
        if min_views < 3:
            raise ValueError("min_views must be at least 3.")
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
        self.min_corners = min_corners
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

    def _capture_views(
        self,
    ) -> tuple[list[np.ndarray], list[np.ndarray], tuple[int, int]]:
        capture = cv2.VideoCapture(self.source)
        if not capture.isOpened():
            capture.release()
            raise RuntimeError(f"Could not open camera/video source: {self.source}")

        object_views = []
        image_views = []
        image_size: tuple[int, int] | None = None
        print("Point the camera at the entire board and vary its position and tilt.")
        print("Press SPACE to capture a view; press Q when enough views are collected.")

        try:
            while True:
                ok, frame = capture.read()
                if not ok:
                    break

                height, width = frame.shape[:2]
                frame_size = (width, height)
                gray = cv2.cvtColor(frame, cv2.COLOR_BGR2GRAY)
                # Find markers and ids in the image.
                marker_corners, marker_ids, _ = self.detector.detectMarkers(gray)
                charuco_corners = None
                charuco_ids = None
                corner_count = 0

                # Find ChArUco corners by interpolating between detected markers.
                if marker_ids is not None and len(marker_ids):
                    _, charuco_corners, charuco_ids = (
                        cv2.aruco.interpolateCornersCharuco(
                            marker_corners, marker_ids, gray, self.board
                        )
                    )
                    cv2.aruco.drawDetectedMarkers(frame, marker_corners, marker_ids)
                    if charuco_ids is not None:
                        corner_count = len(charuco_ids)
                        cv2.aruco.drawDetectedCornersCharuco(
                            frame, charuco_corners, charuco_ids, (0, 255, 0)
                        )

                if image_size is not None and frame_size != image_size:
                    status = "Resolution changed; restart capture."
                elif corner_count < self.min_corners:
                    status = f"Detected {corner_count} corners; need {self.min_corners}."
                else:
                    status = f"Detected {corner_count} corners; SPACE captures."

                cv2.putText(
                    frame,
                    f"Views: {len(image_views)}/{self.min_views} | {status}",
                    (12, 28),
                    cv2.FONT_HERSHEY_SIMPLEX,
                    0.62,
                    (0, 255, 255),
                    2,
                    cv2.LINE_AA,
                )
                cv2.imshow("ChArUco camera calibration", frame)
                key = cv2.waitKey(1) & 0xFF

                if key == ord("q"):
                    if len(image_views) >= self.min_views:
                        break
                    print(f"Capture at least {self.min_views} views before quitting.")
                elif key == ord(" ") and corner_count >= self.min_corners:
                    # Save the current view if it has enough corners and Space was pressed.
                    if image_size is None:
                        image_size = frame_size
                    if frame_size != image_size:
                        print("Skipped view because the capture resolution changed.")
                        continue
                    try:
                        object_view, image_view = self._calibration_points(
                            charuco_corners, charuco_ids
                        )
                    except ValueError as exc:
                        print(f"Skipped view: {exc}")
                        continue
                    object_views.append(object_view)
                    image_views.append(image_view)
                    print(
                        f"Captured view {len(image_views)}/{self.min_views} "
                        f"({corner_count} corners)."
                    )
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
        try:
            # distortion is a 1D array of 5 coefficients: [k1, k2, p1, p2, k3]
            rms, camera_matrix, distortion, _, _ = cv2.calibrateCamera(
                object_views, image_views, image_size, None, None
            )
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
                "Warning: RMS is at or above the assignment target of 0.5 px. "
                "Retake varied, sharp views and verify the board measurements."
            )

    def run(self) -> None:
        """Capture views, calibrate the camera, and save the result."""
        object_views, image_views, image_size = self._capture_views()
        self._calibrate(object_views, image_views, image_size)


if __name__ == "__main__":
    CharucoCalibrator().run()
