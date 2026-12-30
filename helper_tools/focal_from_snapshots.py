"""Check the focal length with S-key snapshots: the screen's own markers are a flat calibration target.
Prints the marker error of the calibration the app used and of a new fit (one focal length, no distortion).
Needs snapshots with all 8 markers from clearly different side angles; near-frontal ones fit almost any focal length.
Run: python helper_tools/focal_from_snapshots.py 20261229 [--save]   (--save writes camera_calibration.json)"""
import datetime, glob, json, pathlib, sys
import cv2, numpy as np

ROOT = pathlib.Path(__file__).resolve().parents[1]
SIZE = (1920, 1080)


def load(date):
    views = []
    for path in sorted(glob.glob(str(ROOT / f"build/recordings/snapshot_{date}*.json"))):
        j = json.load(open(path))
        W, H, M, Q = j["overlay_mm"]
        w, h = W / 2, H / 2
        tops = [(-w+Q, h-Q), (-M/2, h-Q), (w-Q-M, h-Q), (w-Q-M, M/2),
                (w-Q-M, -h+Q+M), (-M/2, -h+Q+M), (-w+Q, -h+Q+M), (-w+Q, M/2)]  # IDs 10-17
        obj, img = [], []
        # The largest marker of each ID, as in the app: composite mode shows smaller copies inside the video.
        area = lambda m: cv2.contourArea(np.float32(m["corners_px"]).reshape(4, 2))
        for m in {m["id"]: m for m in sorted(j["markers"], key=area)}.values():
            if not 10 <= m["id"] <= 17:  # printed frame
                continue
            x, y = tops[m["id"] - 10]
            obj += [[x, y, 0], [x+M, y, 0], [x+M, y-M, 0], [x, y-M, 0]]
            img += np.reshape(m["corners_px"], (4, 2)).tolist()
        views.append((path[-11:-5], np.float32(obj), np.float32(img), np.reshape(j["K"], (3, 3)), np.float64(j["dist"])))
    return views


def error(view, K, dist=np.zeros(5)):
    _, obj, img, *_ = view
    _, r, t = cv2.solvePnP(obj, img, K, dist, flags=cv2.SOLVEPNP_SQPNP)
    r, t = cv2.solvePnPRefineLM(obj, img, K, dist, r, t)
    return np.sqrt(np.mean(np.sum((cv2.projectPoints(obj, r, t, K, dist)[0][:, 0] - img) ** 2, axis=1)))


def fit(views):
    K = np.array([[1000, 0, SIZE[0] / 2], [0, 1000, SIZE[1] / 2], [0, 0, 1.0]])
    flags = (cv2.CALIB_USE_INTRINSIC_GUESS | cv2.CALIB_FIX_ASPECT_RATIO | cv2.CALIB_ZERO_TANGENT_DIST |
             cv2.CALIB_FIX_K1 | cv2.CALIB_FIX_K2 | cv2.CALIB_FIX_K3)
    rms, K, *_ = cv2.calibrateCamera([v[1] for v in views], [v[2] for v in views], SIZE, K, None, flags=flags)
    return rms, K


if __name__ == "__main__":
    views = load(sys.argv[1])
    rms, K = fit(views)
    print(f"{len(views)} snapshots: f {K[0, 0]:.0f}, centre ({K[0, 2]:.0f}, {K[1, 2]:.0f}), rms {rms:.2f} px")
    for v in views:
        print(f"  {v[0]}: {len(v[1]) // 4} markers, app's calibration {error(v, v[3], v[4]):5.2f} px -> new {error(v, K):.2f} px")
    # Fit on one half, test on the other: a wrong fit would not carry over.
    for a in (0, 1):
        _, k = fit(views[a::2])
        print(f"half {a}: f {k[0, 0]:.0f}, error on the other half {np.sqrt(np.mean([error(v, k) ** 2 for v in views[1 - a::2]])):.2f} px")
    print("rms by focal length:", ", ".join(
        f"{f}: {np.sqrt(np.mean([error(v, np.array([[f, 0, K[0, 2]], [0, f, K[1, 2]], [0, 0, 1.0]])) ** 2 for v in views])):.2f}"
        for f in (700, 750, 900, 1100, 1300, 1500, 1800)))
    if "--save" in sys.argv:
        path = ROOT / "camera_calibration/camera_calibration.json"
        cal = json.load(open(path))
        cal.update(camera_matrix=K.tolist(), distortion_coefficients=[0.0] * 5, rms_reprojection_error_px=rms, views_used=len(views),
                   calibrated_at_utc=datetime.datetime.now(datetime.timezone.utc).isoformat(),
                   note=f"interim: from the on-screen markers in {len(views)} snapshots ({sys.argv[1]}), not from the ChArUco board")
        path.write_text(json.dumps(cal, indent=2) + "\n")
