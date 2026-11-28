#!/usr/bin/env python3
"""Capture ChArUco views and calibrate a camera with OpenCV."""

from __future__ import annotations

import argparse
import json
import sys
from datetime import datetime, timezone
from pathlib import Path

import cv2
import numpy as np


DEFAULT_SQUARES_X = 11
DEFAULT_SQUARES_Y = 8
DEFAULT_SQUARE_LENGTH_MM = 50.0
DEFAULT_MARKER_LENGTH_MM = 30.0
DEFAULT_DICTIONARY = "DICT_4X4_50"


def available_dictionaries() -> list[str]:
    return sorted(
        name for name in dir(cv2.aruco) if name.startswith("DICT_")
    )


def parse_source(value: str) -> int | str:
    try:
        return int(value)
    except ValueError:
        return value


def create_board(
    squares_x: int,
    squares_y: int,
    square_length_mm: float,
    marker_length_mm: float,
    dictionary_name: str,
):
    if squares_x < 2 or squares_y < 2:
        raise ValueError("The board must have at least 2 squares in each direction.")
    if square_length_mm <= 0 or marker_length_mm <= 0:
        raise ValueError("Square and marker lengths must be greater than zero.")
    if marker_length_mm >= square_length_mm:
        raise ValueError("The marker length must be smaller than the square length.")
    if dictionary_name not in available_dictionaries():
        raise ValueError(f"Unsupported ArUco dictionary: {dictionary_name}")

    aruco = cv2.aruco
    dictionary_id = getattr(aruco, dictionary_name)
    dictionary = aruco.getPredefinedDictionary(dictionary_id)
    board = aruco.CharucoBoard(
        (squares_x, squares_y),
        square_length_mm,
        marker_length_mm,
        dictionary,
    )
    board.setLegacyPattern(True)
    return board, dictionary



def build_calibration_points(board: cv2.aruco.CharucoBoard, corners, ids):
    board_corners = np.asarray(board.getChessboardCorners(), dtype=np.float32)
    corner_ids = np.asarray(ids, dtype=np.int32).reshape(-1)
    if corner_ids.size == 0:
        raise ValueError("No ChArUco corners were detected.")
    if np.any(corner_ids < 0) or np.any(corner_ids >= len(board_corners)):
        raise ValueError("Detected ChArUco corner IDs are outside the board.")

    image_points = np.asarray(corners, dtype=np.float32).reshape(-1, 2)
    if len(image_points) != len(corner_ids):
        raise ValueError("Detected corner coordinates and IDs do not match.")

    object_points = board_corners[corner_ids].reshape(-1, 1, 3)
    image_points = image_points.reshape(-1, 1, 2)
    return object_points, image_points


def make_parser() -> argparse.ArgumentParser:
    parser = argparse.ArgumentParser(
        description="Capture ChArUco board views and save camera calibration."
    )
    parser.add_argument(
        "--source",
        default="0",
        help="Camera index or video stream URL (default: 0).",
    )
    parser.add_argument("--squares-x", type=int, default=DEFAULT_SQUARES_X)
    parser.add_argument("--squares-y", type=int, default=DEFAULT_SQUARES_Y)
    parser.add_argument(
        "--square-length-mm", type=float, default=DEFAULT_SQUARE_LENGTH_MM
    )
    parser.add_argument(
        "--marker-length-mm", type=float, default=DEFAULT_MARKER_LENGTH_MM
    )
    parser.add_argument(
        "--dictionary",
        choices=available_dictionaries(),
        default=DEFAULT_DICTIONARY,
        help=(
            "Must match the printed board. The default assumes DICT_4X4_50; "
            "change it if your board uses another dictionary."
        ),
    )
    parser.add_argument("--min-views", type=int, default=12)
    parser.add_argument("--min-corners", type=int, default=12)
    parser.add_argument(
        "--output",
        type=Path,
        default=Path("camera_calibration.json"),
        help="Output JSON path (default: camera_calibration.json).",
    )
    return parser


def run(args: argparse.Namespace) -> int:
    if args.min_views < 3:
        raise ValueError("--min-views must be at least 3.")
    if args.min_corners < 4:
        raise ValueError("--min-corners must be at least 4.")

    board, dictionary = create_board(
        args.squares_x,
        args.squares_y,
        args.square_length_mm,
        args.marker_length_mm,
        args.dictionary,
    )
    detector = cv2.aruco.ArucoDetector(
        dictionary, cv2.aruco.DetectorParameters()
    )
    capture = cv2.VideoCapture(parse_source(args.source))
    if not capture.isOpened():
        capture.release()
        raise RuntimeError(f"Could not open camera/video source: {args.source}")

    image_points = []
    object_points = []
    image_size = None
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
            marker_corners, marker_ids, _ = detector.detectMarkers(gray) # Find markers and ids in the image
            charuco_corners = None
            charuco_ids = None
            corner_count = 0
            if marker_ids is not None and len(marker_ids):
                # Interpolate the ChArUco corners based on the Aruco markers
                _, charuco_corners, charuco_ids = (
                    cv2.aruco.interpolateCornersCharuco(
                        marker_corners, marker_ids, gray, board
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
            elif corner_count < args.min_corners:
                status = (
                    f"Detected {corner_count} corners; need {args.min_corners}."
                )
            else:
                status = f"Detected {corner_count} corners; SPACE captures."

            cv2.putText(
                frame,
                f"Views: {len(image_points)}/{args.min_views} | {status}",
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
                #quit
                if len(image_points) >= args.min_views:
                    break
                print(
                    f"Collect at least {args.min_views} usable views "
                    f"before quitting."
                )
            elif key == ord(" ") and corner_count >= args.min_corners:
                # Save the current view if it have enough corners and space was pressed.
                if image_size is None:
                    image_size = frame_size
                if frame_size != image_size:
                    print("Skipped view because the capture resolution changed.")
                    continue
                try:
                    object_view, image_view = build_calibration_points(
                        board, charuco_corners, charuco_ids
                    )
                except ValueError as exc:
                    print(f"Skipped view: {exc}")
                    continue
                object_points.append(object_view)
                image_points.append(image_view)
                print(
                    f"Captured view {len(image_points)}/{args.min_views} "
                    f"({corner_count} corners)."
                )
    finally:
        capture.release()
        cv2.destroyAllWindows()

    if len(image_points) < args.min_views or image_size is None:
        raise RuntimeError(
            f"Collected {len(image_points)} usable views; "
            f"at least {args.min_views} are required."
        )

    try:
        rms, camera_matrix, distortion, _, _ = cv2.calibrateCamera(
            object_points,
            image_points,
            image_size,
            None,
            None,
        )
    except cv2.error as exc:
        raise RuntimeError(f"OpenCV calibration failed: {exc}") from exc

    result = {
        "board": {
            "type": "ChArUco",
            "squares_x": args.squares_x,
            "squares_y": args.squares_y,
            "square_length_mm": args.square_length_mm,
            "marker_length_mm": args.marker_length_mm,
            "dictionary": args.dictionary,
        },
        "image_size_px": {"width": image_size[0], "height": image_size[1]},
        "camera_matrix": camera_matrix.tolist(),
        "distortion_coefficients": distortion.reshape(-1).tolist(),
        "rms_reprojection_error_px": float(rms),
        "views_used": len(image_points),
        "calibrated_at_utc": datetime.now(timezone.utc).isoformat(),
    }
    args.output.parent.mkdir(parents=True, exist_ok=True)
    args.output.write_text(json.dumps(result, indent=2) + "\n", encoding="utf-8")

    print(f"\nRMS reprojection error: {rms:.4f} px")
    print("Camera matrix K:")
    print(camera_matrix)
    print("Distortion coefficients:")
    print(distortion.reshape(-1))
    print(f"Saved calibration to {args.output.resolve()}")
    if rms >= 0.5:
        print(
            "Warning: RMS is at or above the assignment target of 0.5 px. "
            "Retake varied, sharp views and verify the board measurements."
        )
    return 0


def main() -> int:
    parser = make_parser()
    args = parser.parse_args()
    try:
        return run(args)
    except (RuntimeError, ValueError) as exc:
        print(f"Error: {exc}", file=sys.stderr)
        return 1


if __name__ == "__main__":
    raise SystemExit(main())
