#!/usr/bin/env python3
"""Generate the tileable ground-grid texture for the Unity calibration scene.

Black 256x256 tile with a white line along its top and left edges. With the
texture's Wrap Mode set to Repeat, the tiles join into a continuous grid.
"""

from pathlib import Path

import cv2
import numpy as np

SIZE_PX = 256
LINE_PX = 2
OUTPUT = (
    Path(__file__).resolve().parent.parent
    / "unity/Screen-as-Window/Assets/Textures/grid.png"
)

tile = np.zeros((SIZE_PX, SIZE_PX), dtype=np.uint8)
tile[:LINE_PX, :] = 255  # top edge
tile[:, :LINE_PX] = 255  # left edge

OUTPUT.parent.mkdir(parents=True, exist_ok=True)
if not cv2.imwrite(str(OUTPUT), tile):
    raise RuntimeError(f"Could not write {OUTPUT}")
print(f"Saved {OUTPUT}")
