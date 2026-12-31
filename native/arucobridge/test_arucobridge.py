"""Self-check for arucobridge.dylib: renders the on-screen markers (same layout as
ScreenMarkerOverlay.cs) as a camera would see them from a known eye position,
then runs detect -> solvePnP through the dylib and checks the eye comes back.
Run: python3 native/arucobridge/test_arucobridge.py"""
import ctypes, json, pathlib
import cv2, numpy as np

ROOT = pathlib.Path(__file__).resolve().parents[2]
lib = ctypes.CDLL(str(ROOT / "unity/Screen-as-Window/Assets/Plugins/macOS/arucobridge.dylib"))
F, D, I = ctypes.POINTER(ctypes.c_float), ctypes.POINTER(ctypes.c_double), ctypes.POINTER(ctypes.c_int)
ptr = lambda a, t: a.ctypes.data_as(t)

# Screen + marker layout, as in ScreenMarkerOverlay.cs
SW, SH, M, Q = 286.5, 179.0, 30.0, 4.0
w, h = SW / 2, SH / 2
tops = [(-w+Q, h-Q), (-M/2, h-Q), (w-Q-M, h-Q), (w-Q-M, M/2),
        (w-Q-M, -h+Q+M), (-M/2, -h+Q+M), (-w+Q, -h+Q+M), (-w+Q, M/2)]
corners_w = {10+i: np.array([[x, y, 0], [x+M, y, 0], [x+M, y-M, 0], [x, y-M, 0]], np.float32)
             for i, (x, y) in enumerate(tops)}

# Screen image at 4 px/mm (pixel edge u <-> x = u/S - w)
S = 4
screen = np.full((int(SH*S), int(SW*S)), 60, np.uint8)
d = cv2.aruco.getPredefinedDictionary(cv2.aruco.DICT_4X4_50)
for mid, c in corners_w.items():
    u, v = int(round((c[0, 0] + w) * S)), int(round((h - c[0, 1]) * S))
    q, m = int(Q*S), int(M*S)
    screen[v-q:v+m+q, u-q:u+m+q] = 255
    screen[v:v+m, u:u+m] = cv2.aruco.generateImageMarker(d, mid, m)

cal = json.load(open(ROOT / "camera_calibration/camera_calibration.json"))
K = np.array(cal["camera_matrix"], np.float64)
size = (cal["image_size_px"]["width"], cal["image_size_px"]["height"])
dist0 = np.zeros(5)  # image is rendered without lens distortion

def camera_image(eye):
    z = -eye / np.linalg.norm(eye)                     # camera looks at the screen centre
    x = np.cross([0, -1, 0], z); x /= np.linalg.norm(x)  # image y points down = -y_W
    R = np.array([x, np.cross(z, x), z])               # W -> C
    t = -R @ eye
    Sm = np.array([[1/S, 0, -w], [0, -1/S, h], [0, 0, 1]])  # screen px -> mm
    H = K @ np.column_stack([R[:, 0], R[:, 1], t]) @ Sm
    return cv2.warpPerspective(screen, H, size, borderValue=30)

def detect(gray, bottom_up=False):
    img = cv2.flip(gray, 0) if bottom_up else gray
    rgba = np.ascontiguousarray(cv2.cvtColor(img, cv2.COLOR_GRAY2RGBA))
    ids, cs = np.zeros(64, np.int32), np.zeros(64*8, np.float32)
    n = lib.ab_detect_markers(ptr(rgba, ctypes.c_char_p), size[0], size[1], int(bottom_up), ptr(ids, I), ptr(cs, F), 64)
    return ids[:n], cs[:n*8].reshape(n, 4, 2)

def solve(ids, cs):
    obj = np.ascontiguousarray(np.concatenate([corners_w[i] for i in ids]))
    img = np.ascontiguousarray(cs.reshape(-1, 2))
    r, t = np.zeros(3), np.zeros(3)
    assert lib.ab_solve_pnp(ptr(obj, F), ptr(img, F), len(obj), ptr(K, D), ptr(dist0, D), ptr(r, D), ptr(t, D)) == 1
    return obj, img, r, t

for eye in [np.array([0., 0., 600.]), np.array([80., -40., 500.]), np.array([-150., 60., 800.])]:
    gray = camera_image(eye)
    for bottom_up in (False, True):
        ids, cs = detect(gray, bottom_up)
        assert sorted(ids) == list(range(10, 18)), ids
        obj, img, r, t = solve(ids, cs)
        R = np.zeros(9); lib.ab_rodrigues(ptr(r, D), ptr(R, D)); R = R.reshape(3, 3)
        assert np.allclose(R, cv2.Rodrigues(r)[0])
        eye_est = -R.T @ t
        proj = np.zeros_like(img)
        lib.ab_project_points(ptr(obj, F), len(obj), ptr(r, D), ptr(t, D), ptr(K, D), ptr(dist0, D), ptr(proj, F))
        rms = np.sqrt(np.mean(np.sum((proj - img)**2, axis=1)))
        err = np.linalg.norm(eye_est - eye)
        print(f"eye {eye} bottomUp={bottom_up}: estimated {eye_est.round(1)}, error {err:.2f} mm, reprojection RMS {rms:.3f} px")
        assert err < 5 and rms < 1

src = np.ascontiguousarray(np.concatenate([corners_w[i][:, :2] for i in ids]))
Hm = np.zeros(9)
assert lib.ab_find_homography(ptr(src, F), ptr(img, F), len(src), ptr(Hm, D)) == 1
Hp, _ = cv2.findHomography(src, img)
assert np.allclose(Hm.reshape(3, 3) / Hm[8], Hp / Hp[2, 2], atol=1e-6)
# Foreign markers: 1 or 2 screen markers are replaced by the same IDs somewhere else (the calibration board on the desk).
lib.ab_solve_markers.restype = ctypes.c_float
rng, eye, found = np.random.default_rng(1), np.array([-100., 40., 450.]), {}
all_ids, all_corners = detect(camera_image(eye))
for foreign in (0, 1, 2):
    good = 0
    for trial in range(200):
        obj = np.ascontiguousarray(np.concatenate([corners_w[i] for i in all_ids]))
        img, fake = all_corners.copy(), rng.choice(len(all_ids), foreign, replace=False)
        for m in fake:  # smaller, turned, at a random place
            a = rng.uniform(0, 2 * np.pi)
            turn = np.array([[np.cos(a), -np.sin(a)], [np.sin(a), np.cos(a)]])
            img[m] = (img[m] - img[m].mean(axis=0)) @ turn * 0.45 + rng.uniform((100, 100), (1800, 980))
        used, r, t = np.ones(len(all_ids), np.int32), np.zeros(3), np.zeros(3)
        rms = lib.ab_solve_markers(ptr(obj, F), ptr(img, F), len(all_ids), ctypes.c_float(5), ptr(K, D), ptr(dist0, D), ptr(used, I), ptr(r, D), ptr(t, D))
        ok = rms < 1 and set(np.flatnonzero(used == 0)) == set(fake) and np.linalg.norm(-cv2.Rodrigues(r)[0].T @ t - eye) < 5
        good += ok
    print(f"{foreign} foreign markers: right ones dropped in {good} of 200")
    assert good >= (200 if foreign < 2 else 190)
print("all checks passed")
