"""Check the marker-less tracker (native/arucobridge/screen.cpp) against the markers on real S-key snapshots.
1. The snapshots as they are: pose from the black frame vs pose from the markers.
2. The same photos with the screen content (and so the markers) replaced, and with two hand-like blobs over the frame.
Run: python helper_tools/evaluate_markerless.py [picture ...]   (pictures to put on the screen; default: the report's renders)"""
import ctypes, glob, json, pathlib, sys
import cv2, numpy as np

ROOT = pathlib.Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "helper_tools"))
from focal_from_snapshots import load

LIB = ctypes.CDLL(str(ROOT / "unity/Screen-as-Window/Assets/Plugins/macOS/arucobridge.dylib"))
CALIBRATION = json.load(open(ROOT / "camera_calibration/camera_calibration.json"))
K, DIST = np.array(CALIBRATION["camera_matrix"], float), np.array(CALIBRATION["distortion_coefficients"], float)
SIZE = np.float32([286.5, 179.0625, 8.1, 13.4])  # screen, black frame left/right and top (EyeTracker.cs)
W, H = SIZE[0] / 2, SIZE[1] / 2
CORNERS = np.float32([[-W, H, 0], [W, H, 0], [W, -H, 0], [-W, -H, 0]])
MAX_WRONG_PX = 12


def find(picture, start=None):
    """start = None searches the whole picture, else (r, t) to follow from. -> r, t or None"""
    p = lambda a: a.ctypes.data_as(ctypes.c_void_p)
    rgba, k, dist, info = np.ascontiguousarray(cv2.cvtColor(picture, cv2.COLOR_BGR2RGBA)), K.copy(), DIST.copy(), np.zeros(4, np.float32)
    r, t = (np.zeros(3), np.zeros(3)) if start is None else (np.array(start[0], float).ravel(), np.array(start[1], float).ravel())
    ok = LIB.ab_find_screen(p(rgba), picture.shape[1], picture.shape[0], p(SIZE), p(k), p(dist), int(start is not None), p(r), p(t), p(info))
    return (r, t) if ok else None


def eye(r, t):
    return -cv2.Rodrigues(np.float64(r))[0].T @ np.ravel(t)


def corners(r, t):
    return cv2.projectPoints(CORNERS, np.float64(r), np.float64(t), K, DIST)[0][:, 0]


def compare(pose, truth):
    if pose is None:
        return np.nan, np.nan
    return np.sqrt(np.mean(np.sum((corners(*pose) - corners(*truth)) ** 2, axis=1))), np.linalg.norm(eye(*pose) - eye(*truth))


def replace_screen(photo, quad, content):
    size = (1146, 716)
    content = cv2.resize(content, size, interpolation=cv2.INTER_AREA) * 0.9 + 18.0
    M = cv2.getPerspectiveTransform(np.float32([[0, 0], [size[0], 0], size, [0, size[1]]]) - 0.5, quad)
    warped = cv2.warpPerspective(content, M, photo.shape[1::-1], borderMode=cv2.BORDER_REPLICATE)
    mask = cv2.fillConvexPoly(np.zeros((photo.shape[0] * 4, photo.shape[1] * 4), np.uint8), np.round((quad + 0.5) * 4).astype(int), 255)
    mask = cv2.GaussianBlur(cv2.resize(mask, photo.shape[1::-1], interpolation=cv2.INTER_AREA), (0, 0), 1)[..., None] / 255.0
    return np.clip(photo * (1 - mask) + warped * mask, 0, 255).astype(np.uint8)


def add_hand(photo, quad, side):
    """An arm-like blob that comes in over the middle of one side."""
    centre, edge = quad.mean(axis=0), (quad[side] + quad[(side + 1) % 4]) / 2
    size, tip, end = np.linalg.norm(quad[0] - quad[2]) * 0.13, edge + (centre - edge) * 0.15, edge + (edge - centre) * 1.2
    mask = np.zeros(photo.shape[:2], np.uint8)
    cv2.ellipse(mask, tuple(int(v) for v in tip), (int(size * 1.5), int(size)), 30, 0, 360, 255, -1)
    cv2.line(mask, tuple(int(v) for v in tip), tuple(int(v) for v in end), 255, int(size * 0.9))
    mask = cv2.GaussianBlur(mask, (0, 0), 1.5)[..., None] / 255.0
    return (photo * (1 - mask) + np.array([115, 145, 195]) * mask).astype(np.uint8)


if __name__ == "__main__":
    shots = []
    print("black frame vs markers, same photo:")
    for path in sorted(glob.glob(str(ROOT / "build/recordings/snapshot_*.png"))):
        _, obj, img, *_ = load(path[-19:-4])[0]
        if len(obj) < 8:
            continue
        _, r, t = cv2.solvePnP(obj, img, K, DIST, flags=cv2.SOLVEPNP_SQPNP)
        truth = cv2.solvePnPRefineLM(obj, img, K, DIST, r, t)
        if np.abs(cv2.projectPoints(obj, *truth, K, DIST)[0][:, 0] - img).max() > 30:
            print(f"  {path[-19:-4]}: markers do not fit together, no reference")
            continue
        photo, quad = cv2.imread(path), corners(*truth)
        whole = np.mean([(0 < x < photo.shape[1]) and (0 < y < photo.shape[0]) for x, y in quad])
        px, mm = compare(find(photo), truth)
        print(f"  {path[-19:-4]}: {int(whole * 4)}/4 corners in the picture, " + ("not found" if np.isnan(px) else f"corners {px:.1f} px, eye {mm:.1f} mm apart"))
        if whole >= 0.5:
            shots.append((photo, quad, truth))
    rng = np.random.default_rng(1)
    pictures = sys.argv[1:] or [str(ROOT / "docs/report/figs" / n) for n in ("aquarium_front.jpg", "aquarium_left.jpg")]
    for name in pictures:
        content = cv2.imread(name)
        for hands in (0, 2):
            searched, followed = [], []
            for photo, quad, truth in shots:
                for side in range(4 if hands else 1):
                    x = replace_screen(photo, quad, content)
                    for k in range(hands):
                        x = add_hand(x, quad, (side + k) % 4)
                    searched.append(compare(find(x), truth))
                    near = (truth[0].ravel() + rng.normal(0, 0.004, 3), truth[1].ravel() + rng.normal(0, 3, 3))
                    followed.append(compare(find(x, near), truth))
            for what, res in (("search", np.array(searched)), ("follow", np.array(followed))):
                good = res[:, 0] < MAX_WRONG_PX
                print(f"{pathlib.Path(name).stem}, {hands} hands, {what}: right {good.sum()}/{len(res)}, wrong {(res[:, 0] >= MAX_WRONG_PX).sum()}, "
                      f"not found {np.isnan(res[:, 0]).sum()}; median corners {np.median(res[good, 0]):.1f} px, eye {np.median(res[good, 1]):.1f} mm")
