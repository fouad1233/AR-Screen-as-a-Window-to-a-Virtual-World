#!/usr/bin/env python3
"""Make the printable ChArUco calibration board (A4 and A3), with 100 mm bars to check the print with a ruler.
The pattern comes from CharucoCalibrator itself, so the print always matches what calibrate_charuco.py looks for.

A print that is a little too small or too large does not hurt: K does not depend on the size of the squares.
What does hurt: a stretch in one direction only (the two bars differ), and a board that is not flat.

Run: python helper_tools/make_charuco_board.py   ->   print_markers/charuco_board_A4.pdf and _A3.pdf"""
import sys
from pathlib import Path

import cv2
import numpy as np
from PIL import Image

ROOT = Path(__file__).resolve().parent.parent
sys.path.insert(0, str(ROOT))
from camera_calibration.calibrate_charuco import CharucoCalibrator

PX_PER_MM = 20
SIZES = {"A4": (297, 210, 22.0), "A3": (420, 297, 32.0)}  # page width, height, square (mm); marker = 0.6 x square


def px(mm):
    return round(mm * PX_PER_MM)


def make(name):
    page_w, page_h, square = SIZES[name]
    marker = round(0.6 * square, 1)
    cal = CharucoCalibrator(square_length_mm=square, marker_length_mm=marker)
    w, h = px(square * cal.squares_x), px(square * cal.squares_y)
    page = np.full((px(page_h), px(page_w)), 255, np.uint8)
    x0, y0 = (page.shape[1] - w) // 2, (page.shape[0] - h) // 2
    page[y0:y0 + h, x0:x0 + w] = cal.board.generateImage((w, h), marginSize=0)

    def text(label, x, y, scale=1.7):
        cv2.putText(page, label, (x, y), cv2.FONT_HERSHEY_SIMPLEX, scale, 0, 4, cv2.LINE_AA)

    # One bar along each side: both must measure exactly the same (100 mm at 100 % scale).
    bar, tick, xb, yb = px(100), px(2), x0, y0 + h + px(8)
    cv2.line(page, (xb, yb), (xb + bar, yb), 0, 4)
    for x in (xb, xb + bar):
        cv2.line(page, (x, yb - tick), (x, yb + tick), 0, 4)
    xv, yv = x0 - px(8), y0
    cv2.line(page, (xv, yv), (xv, yv + bar), 0, 4)
    for y in (yv, yv + bar):
        cv2.line(page, (xv - tick, y), (xv + tick, y), 0, 4)
    text("both bars: 100 mm, check with a ruler", xb + bar + px(5), yb + px(1))
    text(f"ChArUco 11x8, {square:g} mm squares, {marker:g} mm markers, DICT_4X4_50. "
         f"Print on {name} landscape at 100% / Actual size.", x0, y0 - px(6), 1.4)

    # Self-check: every corner is found where it was drawn.
    corners, ids, _ = cv2.aruco.ArucoDetector(cv2.aruco.getPredefinedDictionary(cv2.aruco.DICT_4X4_50)).detectMarkers(page)
    n, found, found_ids = cv2.aruco.interpolateCornersCharuco(corners, ids, page, cal.board)
    expected = cal.board.getChessboardCorners()[found_ids.ravel(), :2] * PX_PER_MM + (x0, y0)
    assert n == (cal.squares_x - 1) * (cal.squares_y - 1), n
    assert np.abs(found.reshape(-1, 2) - expected).max() < 1.5, np.abs(found.reshape(-1, 2) - expected).max()

    path = ROOT / f"print_markers/charuco_board_{name}.pdf"
    Image.fromarray(page).point(lambda v: 255 if v >= 128 else 0).convert("1").save(path, resolution=PX_PER_MM * 25.4)
    print(f"{path.name}: {square:g} mm squares, {marker:g} mm markers, {n} corners found. Self-check passed.")
    return page, cal, (x0, y0)


if __name__ == "__main__":
    for size in SIZES:
        make(size)
