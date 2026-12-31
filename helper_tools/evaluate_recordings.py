"""Numbers of the report's evaluation section, from the app's recordings folder.

    python helper_tools/evaluate_recordings.py [build/recordings] [date, e.g. 20261220]

- eye_*.csv (key R):       jitter, frame-to-frame step, processing time
- latency.csv (key L):     latency
- snapshot_*.png (key S):  screen-corner error; parallax of the calibration spheres (fish-tank mode)
"""
import csv, glob, json, os, sys
import cv2
import numpy as np

SPHERES = {  # WindowScene.unity, Near_100 / Mid_500 / Far_2000: position in V and radius (mm), HSV hue range
    "red 10 cm": ((-80, -74.5, 100), 15, (170, 8)),
    "yellow 50 cm": ((0, -59.5, 500), 30, (22, 36)),
    "blue 2 m": ((80, 10.5, 2000), 100, (100, 130)),
}
# Snapshots without a parallax check. 172449: the app of that day rejected the frame (foreign marker), so the screen still showed
# the view of an earlier eye. The others are in composite mode (key C), where the spheres are inside the video.
NO_PARALLAX = {f"snapshot_20261230_{t}.png" for t in (172449, 172517, 172520, 172523, 172525, 172527, 172604, 172608, 172611)}


def rms(x):
    return float(np.sqrt(np.mean(np.square(x))))


def recordings(folder, date):
    for path in sorted(glob.glob(folder + f"/eye_{date}*.csv")):
        with open(path) as f:
            rows = list(csv.DictReader(line for line in f if not line.startswith("#")))
        ok = [r for r in rows if r["reason"] == "ok"]
        t = np.array([float(r["time_s"]) for r in ok])
        out = []
        for kind in ("raw", "filt"):
            p = np.array([[float(r[f"{kind}_{a}"]) for a in "xyz"] for r in ok])
            # Deviation from a 0.5 s centred moving average: removes the slow drift of a hand-held phone.
            full = np.nonzero((t - t[0] >= 0.25) & (t[-1] - t >= 0.25))[0]
            jitter = lambda v: rms(np.linalg.norm([v[i] - v[np.abs(t - t[i]) <= 0.25].mean(axis=0) for i in full], axis=1))
            # The same for the picture: where the blue sphere (2 m deep) is on the screen, in screen pixels.
            (x, y, depth), *_ = SPHERES["blue 2 m"]
            on_screen = (p[:, :2] * depth + np.array([x, y]) * p[:, 2:]) / (p[:, 2:] + depth) * 2560 / 286.5
            out.append((jitter(p), rms(np.linalg.norm(np.diff(p, axis=0), axis=1)), p[:, 2].mean(), jitter(on_screen)))
        proc = [float(r["proc_ms"]) for r in ok]
        print(f"{os.path.basename(path)}: {t[-1] - t[0]:.1f} s, {len(ok)}/{len(rows)} frames ok, eye z {out[0][2]:.0f} mm, "
              f"marker {np.mean([float(r['reproj_px']) for r in ok]):.2f} px, jitter {out[0][0]:.2f} -> {out[1][0]:.2f} mm, "
              f"step {out[0][1]:.2f} -> {out[1][1]:.2f} mm, far sphere {out[0][3]:.1f} -> {out[1][3]:.1f} px, processing {np.median(proc):.1f} / {np.percentile(proc, 95):.1f} ms (median / p95)")


def latency(folder, date):
    if not os.path.exists(folder + "/latency.csv"):
        return
    with open(folder + "/latency.csv") as f:
        ms = [float(v) for line in f if line[:19].replace("-", "").replace(":", "").replace(" ", "_").startswith(date) for v in line.split(",")[1].split()]
    if not ms:
        return
    print(f"latency: {len(ms)} flashes, mean {np.mean(ms):.0f}, median {np.median(ms):.0f}, range {min(ms):.0f}-{max(ms):.0f} ms")


def marker_corners(overlay):
    """Black corners (TL, TR, BR, BL) of markers 10-17 in W, same layout as ScreenMarkerOverlay.cs."""
    W, H, m, q = overlay
    x, y = (-W / 2 + q, -m / 2, W / 2 - q - m), (H / 2 - q, m / 2, -H / 2 + q + m)
    spots = {10: (0, 0), 11: (1, 0), 12: (2, 0), 13: (2, 1), 14: (2, 2), 15: (1, 2), 16: (0, 2), 17: (0, 1)}
    return {i: np.array([[x[a], y[b], 0], [x[a] + m, y[b], 0], [x[a] + m, y[b] - m, 0], [x[a], y[b] - m, 0]]) for i, (a, b) in spots.items()}


def snapshots(folder, date):
    corner_errors, parallax = [], []
    for path in sorted(glob.glob(folder + f"/snapshot_{date}*.png")):
        info = json.load(open(path[:-4] + ".json"))
        K, dist = np.array(info["K"], float).reshape(3, 3), np.array(info["dist"], float)
        W, H = info["overlay_mm"][:2]
        model = marker_corners(info["overlay_mm"])
        # Composite mode shows smaller copies of the markers inside the video: keep the largest of each ID, as the app does.
        found = [(m["id"], np.array(m["corners_px"], np.float32).reshape(4, 2)) for m in info["markers"] if m["id"] in model]
        seen = {i: c.astype(float) for i, c in sorted(found, key=lambda f: cv2.contourArea(f[1]))}
        if len(seen) < 2:
            continue

        def pose(ids):  # (error in px, r, t) from these markers
            obj, img = np.concatenate([model[i] for i in ids]), np.concatenate([seen[i] for i in ids])
            _, r, t = cv2.solvePnP(obj, img, K, dist, flags=cv2.SOLVEPNP_SQPNP)
            return rms(np.linalg.norm(cv2.projectPoints(obj, r, t, K, dist)[0].reshape(-1, 2) - img, axis=1)), r, t

        fit, r, t = pose(seen)
        # A marker that is not on the screen (calibration board on the desk) spoils the fit: drop it, as the app does (ab_solve_markers).
        # ponytail: one marker only; the app repeats this for more.
        if fit > 5 and len(seen) > 3:
            wrong = min(seen, key=lambda i: pose([j for j in seen if j != i])[0])
            without = pose([j for j in seen if j != wrong])
            if without[0] <= 5:
                fit, r, t = without
                del seen[wrong]
                print(f"{os.path.basename(path)}: marker {wrong} is not on the screen, dropped")
        project = lambda p: cv2.projectPoints(np.array(p, float).reshape(-1, 3), r, t, K, dist)[0].reshape(-1, 2)
        if fit > 30:  # same limit as in the app (EyeTracker.maxReprojectionPx)
            print(f"{os.path.basename(path)}: rejected, marker rms {fit:.0f} px")
            continue
        eye = (-cv2.Rodrigues(r)[0].T @ t).ravel()
        print(f"{os.path.basename(path)}: {len(seen)} markers, eye ({eye[0]:.0f}, {eye[1]:.0f}, {eye[2]:.0f}) mm, "
              f"marker rms {fit:.2f} px")
        frame = cv2.imread(path)
        gray, hsv = cv2.cvtColor(frame, cv2.COLOR_BGR2GRAY), cv2.cvtColor(frame, cv2.COLOR_BGR2HSV)
        h, w = gray.shape

        # Screen corner = outer corner of the white tile around a corner marker.
        for i, corner, k in ((10, (-W / 2, H / 2, 0), 0), (12, (W / 2, H / 2, 0), 1), (14, (W / 2, -H / 2, 0), 2), (16, (-W / 2, -H / 2, 0), 3)):
            u = project(corner)[0]
            if i not in seen or not (20 < u[0] < w - 20 and 20 < u[1] < h - 20):
                continue
            # Search only within 6 mm of the corner: the black frame is 8 mm wide, behind it the background can be bright.
            corner = np.array(corner)
            near = np.zeros((h, w), np.uint8)
            cv2.fillConvexPoly(near, project(corner + [(-6, 6, 0), (6, 6, 0), (6, -6, 0), (-6, -6, 0)]).astype(np.int32), 1)
            level, _ = cv2.threshold(gray[near > 0], 0, 255, cv2.THRESH_BINARY + cv2.THRESH_OTSU)
            # The frame 3-6 mm outside the corner must be black. If not, a reflection hides the edge of the tile.
            side = np.sign(corner)
            frame_mask = near.copy()
            cv2.fillConvexPoly(frame_mask, project([corner + side * (a, b, 0) for a, b in ((-9, -9), (3, -9), (3, 3), (-9, 3))]).astype(np.int32), 0)
            if np.mean(gray[frame_mask > 0] > level) > 0.02:
                print(f"    corner of marker {i}: skipped, reflection on the black frame")
                continue
            # The tile is the bright region around the point 2 mm inside the corner (its white border is 4 mm wide).
            _, regions = cv2.connectedComponents(((gray > level) & (near > 0)).astype(np.uint8))
            x, y = np.round(project(corner - 2 * side)[0]).astype(int)
            if regions[y, x] == 0:
                continue
            ys, xs = np.nonzero(regions == regions[y, x])
            out = seen[i][k] - seen[i][(k + 2) % 4]  # outward diagonal of the marker
            best = np.argmax(xs * out[0] + ys * out[1])
            corner_errors.append(np.hypot(xs[best] - u[0], ys[best] - u[1]))
            print(f"    corner of marker {i}: {corner_errors[-1]:.2f} px")

        if os.path.basename(path) in NO_PARALLAX:
            continue
        # Sphere centre in the picture -> point on the screen plane (mm), against the parallax formula.
        to_screen = np.linalg.inv(K @ np.column_stack([cv2.Rodrigues(r)[0][:, :2], t]))
        quad = np.zeros((h, w), np.uint8)
        cv2.fillConvexPoly(quad, project([(-W / 2, H / 2, 0), (W / 2, H / 2, 0), (W / 2, -H / 2, 0), (-W / 2, -H / 2, 0)]).astype(np.int32), 255)
        for name, (p, radius, (lo, hi)) in SPHERES.items():
            predicted = (eye[:2] * p[2] + np.array(p[:2]) * eye[2]) / (eye[2] + p[2])
            # Skip a sphere that the formula puts partly behind a marker tile or outside the screen: its visible centre is not its centre.
            size = radius * eye[2] / (eye[2] + p[2]) + 1
            tiles = [(c[0, 0] - 4, c[2, 1] - 4, c[1, 0] + 4, c[0, 1] + 4) for c in model.values()]
            covered = any(np.hypot(*(predicted - np.clip(predicted, tile[:2], tile[2:]))) < size for tile in tiles)
            if covered or abs(predicted[0]) + size > W / 2 or abs(predicted[1]) + size > H / 2:
                continue
            hue = hsv[..., 0]
            mask = ((hue >= lo) & (hue <= hi) if lo < hi else (hue >= lo) | (hue <= hi)) & (hsv[..., 1] > 110) & (hsv[..., 2] > 70) & (quad > 0)
            n, _, stats, centres = cv2.connectedComponentsWithStats(mask.astype(np.uint8))
            if n < 2:
                continue
            b = 1 + np.argmax(stats[1:, cv2.CC_STAT_AREA])
            x, y, bw, bh, area = stats[b]
            # A whole, round blob, not cut by the picture edge.
            if area < 150 or abs(area / (np.pi / 4 * bw * bh) - 1) > 0.08 or x < 3 or y < 3 or x + bw > w - 3 or y + bh > h - 3:
                continue
            s = to_screen @ [*cv2.undistortPoints(centres[b].reshape(1, 1, 2), K, dist, P=K).ravel(), 1]
            s = s[:2] / s[2]
            parallax.append((name, eye, s, predicted))
            print(f"    {name}: on screen ({s[0]:.1f}, {s[1]:.1f}) mm, formula ({predicted[0]:.1f}, {predicted[1]:.1f}) mm")
    if corner_errors:
        print(f"screen corners: {len(corner_errors)} corners, mean {np.mean(corner_errors):.2f}, rms {rms(corner_errors):.2f}, max {max(corner_errors):.2f} px")
    if parallax:
        print(f"parallax: {len(parallax)} sphere positions, rms difference {rms([np.linalg.norm(s - q) for _, _, s, q in parallax]):.1f} mm, max {max(np.linalg.norm(s - q) for _, _, s, q in parallax):.1f} mm")


if __name__ == "__main__":
    folder = sys.argv[1] if len(sys.argv) > 1 else os.path.join(os.path.dirname(__file__), "../build/recordings")
    date = sys.argv[2] if len(sys.argv) > 2 else ""
    recordings(folder, date)
    latency(folder, date)
    snapshots(folder, date)
