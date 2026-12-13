#!/usr/bin/env python3
"""Make a printable A3 marker frame that fits around the laptop screen.

The sheet has a cut-out exactly the size of the screen and 8 ArUco markers
along its top, left and right sides (none at the bottom, where the hinge is).
Cut out the dashed rectangle, glue the sheet to cardboard, and lay it on the
lid so the hole lines up with the screen edges. Every marker position is then
known from the design, with no measuring.

Outputs, in print_markers/ at the repo root:
  print_markers.pdf   A3 landscape page. Print at 100% / "Actual size".
  print_markers.json  each marker's 4 corners in the window frame W (mm),
                      in OpenCV ArUco order: top-left, top-right,
                      bottom-right, bottom-left. These are the 3D points
                      for solvePnP.
"""

import json
from pathlib import Path

import cv2
import numpy as np
from PIL import Image

# Window model (notes.md, section 2).
SCREEN_W_MM, SCREEN_H_MM = 286.5, 179.0

PAGE_W_MM, PAGE_H_MM = 420, 297  # A3 landscape
PX_PER_MM = 10  # 254 dpi: every mm length is a whole number of pixels
DICTIONARY = "DICT_4X4_50"
# ponytail: IDs 0-7 also exist on the ChArUco calibration board; keep the board
# out of view while tracking, or move these IDs up (e.g. 40-47) if that bites.
MARKER_IDS = list(range(8))
MARKER_MM = 45
GAP_MM = 8  # white paper between the screen edge and the markers
BOTTOM_MM = 10  # paper below the screen; trim to fit above the hinge
# The paper lies on the bezel, slightly in front of the glass (+z in W).
# Measure the step if you want it exact; ~0 for a flush-glass MacBook.
PAPER_Z_MM = 0.0

OUTPUT_DIR = Path(__file__).resolve().parent.parent / "print_markers"


def px(mm: float) -> int:
    return round(mm * PX_PER_MM)


def dashed_rectangle(image, x0, y0, x1, y1, dash=px(4), color=110):
    for xa in range(x0, x1, 2 * dash):
        cv2.line(image, (xa, y0), (min(xa + dash, x1), y0), color, 3)
        cv2.line(image, (xa, y1), (min(xa + dash, x1), y1), color, 3)
    for ya in range(y0, y1, 2 * dash):
        cv2.line(image, (x0, ya), (x0, min(ya + dash, y1)), color, 3)
        cv2.line(image, (x1, ya), (x1, min(ya + dash, y1)), color, 3)


def text(image, label, x, y, scale=1.6):
    cv2.putText(image, label, (x, y), cv2.FONT_HERSHEY_SIMPLEX, scale, 0, 3, cv2.LINE_AA)


def main() -> None:
    page_w, page_h = px(PAGE_W_MM), px(PAGE_H_MM)
    image = np.full((page_h, page_w), 255, dtype=np.uint8)

    # Screen cut-out, centred horizontally, BOTTOM_MM above the page bottom.
    cut_w, cut_h = px(SCREEN_W_MM), px(SCREEN_H_MM)
    cut_x0 = (page_w - cut_w) // 2
    cut_y1 = page_h - px(BOTTOM_MM)
    cut_x1, cut_y0 = cut_x0 + cut_w, cut_y1 - cut_h
    centre_u, centre_v = (cut_x0 + cut_x1) / 2, (cut_y0 + cut_y1) / 2

    def to_window_mm(u: float, v: float) -> list[float]:
        """Page pixel-edge coordinate (y down) -> W frame (mm, y up)."""
        return [
            round((u - centre_u) / PX_PER_MM, 4),
            round((centre_v - v) / PX_PER_MM, 4),
            PAPER_Z_MM,
        ]

    # Marker top-left pixels: 4 along the top (corners included), then 2 more
    # down the right side and 2 up the left side, i.e. clockwise from top-left.
    side, gap = px(MARKER_MM), px(GAP_MM)
    left, right = cut_x0 - gap - side, cut_x1 + gap
    top, bottom = cut_y0 - gap - side, cut_y1 - side
    middle = (top + bottom) // 2
    xs = np.linspace(left, right, 4).round().astype(int)
    origins = [(x, top) for x in xs] + [
        (right, middle), (right, bottom), (left, bottom), (left, middle),
    ]

    dictionary = cv2.aruco.getPredefinedDictionary(getattr(cv2.aruco, DICTIONARY))
    markers = []
    for marker_id, (u0, v0) in zip(MARKER_IDS, origins):
        image[v0:v0 + side, u0:u0 + side] = cv2.aruco.generateImageMarker(
            dictionary, marker_id, side
        )
        u1, v1 = u0 + side, v0 + side
        markers.append({
            "id": marker_id,
            "corners_mm": [
                to_window_mm(u0, v0), to_window_mm(u1, v0),
                to_window_mm(u1, v1), to_window_mm(u0, v1),
            ],
        })
        text(image, f"id {marker_id}", u0, v0 - px(2), scale=1.0)

    dashed_rectangle(image, cut_x0, cut_y0, cut_x1, cut_y1)
    text(image, f"CUT OUT along the dashed line: {SCREEN_W_MM} x {SCREEN_H_MM} mm (screen)",
         cut_x0 + px(20), cut_y0 + px(90))
    text(image, "Print on A3 landscape at 100% / Actual size (NOT 'fit to page').",
         px(20), px(12))
    # Scale check: this bar must measure exactly 100 mm on paper.
    bar_x0, bar_y = (page_w - px(100)) // 2, px(30)
    cv2.line(image, (bar_x0, bar_y), (bar_x0 + px(100), bar_y), 0, 4)
    for x in (bar_x0, bar_x0 + px(100)):
        cv2.line(image, (x, bar_y - px(3)), (x, bar_y + px(3)), 0, 4)
    text(image, "100 mm - check with a ruler", bar_x0 + px(15), bar_y + px(10), scale=1.2)

    # Self-check: all markers detected exactly where they were drawn, on the
    # paper, clear of the cut-out. OpenCV puts pixel centres on integers, so an
    # edge at u sits at u - 0.5.
    corners, ids, _ = cv2.aruco.ArucoDetector(dictionary).detectMarkers(image)
    found = {} if ids is None else dict(zip(ids.ravel().tolist(), corners))
    assert sorted(found) == MARKER_IDS, f"detected IDs {sorted(found)}"
    for (u0, v0), m in zip(origins, markers):
        expected = np.array(
            [[u0, v0], [u0 + side, v0], [u0 + side, v0 + side], [u0, v0 + side]]
        ) - 0.5
        error = np.abs(found[m["id"]].reshape(4, 2) - expected).max()
        assert error < 1.0, f"marker {m['id']} corners off by {error:.2f} px"
        assert min(u0, v0, page_w - u0 - side, page_h - v0 - side) >= px(8), \
            f"marker {m['id']} is within 8 mm of the page edge"
        overlaps_x = u0 < cut_x1 and u0 + side > cut_x0
        overlaps_y = v0 < cut_y1 and v0 + side > cut_y0
        assert not (overlaps_x and overlaps_y), f"marker {m['id']} overlaps the cut-out"

    OUTPUT_DIR.mkdir(exist_ok=True)
    pdf = OUTPUT_DIR / "print_markers.pdf"
    # Pure black/white (mode "1") keeps marker edges sharp: Pillow stores it
    # losslessly, whereas greyscale would be JPEG-compressed.
    Image.fromarray(image).point(lambda v: 255 if v >= 128 else 0).convert("1").save(
        pdf, resolution=PX_PER_MM * 25.4
    )
    info = {
        "dictionary": DICTIONARY,
        "marker_length_mm": MARKER_MM,
        "screen_cutout_mm": [SCREEN_W_MM, SCREEN_H_MM],
        "paper_z_mm": PAPER_Z_MM,
        "corner_order": "top-left, top-right, bottom-right, bottom-left",
        "markers": markers,
    }
    (OUTPUT_DIR / "print_markers.json").write_text(json.dumps(info, indent=2) + "\n")
    print(f"Saved {pdf} and print_markers.json "
          f"({len(markers)} markers, {MARKER_MM} mm). Self-check passed.")


if __name__ == "__main__":
    main()
