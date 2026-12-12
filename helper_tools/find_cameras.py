#!/usr/bin/env python3
"""Show every camera OpenCV can open, labelled with its index and resolution.

Use the index shown on the phone's window as `source` in CharucoCalibrator.
Press Q to close all windows.
"""

import cv2

MAX_INDEX = 5  # ponytail: probes indices 0-4; raise it if you have more cameras

captures = {}
for index in range(MAX_INDEX):
    capture = cv2.VideoCapture(index)
    if capture.isOpened():
        captures[index] = capture
    else:
        capture.release()

if not captures:
    raise SystemExit(
        "No camera could be opened. Allow camera access for this terminal app in "
        "System Settings > Privacy & Security > Camera, then restart it."
    )

print(f"Opened camera indices: {sorted(captures)}. Press Q to quit.")
reported = set()
try:
    while True:
        for index, capture in captures.items():
            ok, frame = capture.read()
            if not ok:
                continue
            height, width = frame.shape[:2]
            if index not in reported:
                print(f"source={index}: {width}x{height}")
                reported.add(index)
            preview = cv2.resize(frame, (640, round(640 * height / width)))
            cv2.putText(
                preview,
                f"source={index}  {width}x{height}",
                (12, 32),
                cv2.FONT_HERSHEY_SIMPLEX,
                0.9,
                (0, 255, 255),
                2,
                cv2.LINE_AA,
            )
            cv2.imshow(f"source {index}", preview)
        if cv2.waitKey(1) & 0xFF == ord("q"):
            break
finally:
    for capture in captures.values():
        capture.release()
    cv2.destroyAllWindows()
