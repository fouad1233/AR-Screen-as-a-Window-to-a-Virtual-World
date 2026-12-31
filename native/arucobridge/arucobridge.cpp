// Minimal C wrapper around the OpenCV functions this project needs, so Unity
// can call them with [DllImport("arucobridge")]. OpenCV is linked statically,
// so the built .dylib has no other dependencies.
//
// Conventions: images are RGBA32 (Unity Color32[]), matrices are row-major,
// points are packed floats (x0, y0, x1, y1, ...).
#include <opencv2/core.hpp>
#include <opencv2/imgproc.hpp>
#include <opencv2/calib3d.hpp>
#include <opencv2/objdetect/aruco_detector.hpp>
#include <algorithm>
#include <cmath>
#include <cstdint>
#include <cstring>
#include <vector>

namespace {
cv::aruco::ArucoDetector& Detector()
{
    static cv::aruco::ArucoDetector detector = [] {
        cv::aruco::DetectorParameters params;
        params.cornerRefinementMethod = cv::aruco::CORNER_REFINE_SUBPIX;  // sub-pixel corners = less jitter
        return cv::aruco::ArucoDetector(cv::aruco::getPredefinedDictionary(cv::aruco::DICT_4X4_50), params);
    }();
    return detector;
}

cv::Mat CameraMatrix(const double* K) { return cv::Mat(3, 3, CV_64F, const_cast<double*>(K)); }
cv::Mat DistCoeffs(const double* dist) { return cv::Mat(1, 5, CV_64F, const_cast<double*>(dist)); }

struct MarkerPose { double rvec[3], tvec[3]; double rms = 1e9; };
}

extern "C" {

void ab_project_points(const float* objectPoints, int n, const double* rvec, const double* tvec,
                       const double* K, const double* dist, float* imagePoints);

// Finds DICT_4X4_50 markers. bottomUp = 1 for Unity textures (first row = bottom).
// Writes ids[i] and corners[i*8 .. i*8+7] = 4 corners in pixels (top-left origin),
// order top-left, top-right, bottom-right, bottom-left. Returns the marker count.
int ab_detect_markers(const uint8_t* rgba, int width, int height, int bottomUp,
                      int* ids, float* corners, int maxMarkers)
{
    cv::Mat image(height, width, CV_8UC4, const_cast<uint8_t*>(rgba));
    cv::Mat gray;
    cv::cvtColor(image, gray, cv::COLOR_RGBA2GRAY);
    if (bottomUp) cv::flip(gray, gray, 0);

    std::vector<int> foundIds;
    std::vector<std::vector<cv::Point2f>> foundCorners;
    Detector().detectMarkers(gray, foundCorners, foundIds);

    int n = std::min((int)foundIds.size(), maxMarkers);
    for (int i = 0; i < n; i++)
    {
        ids[i] = foundIds[i];
        for (int c = 0; c < 4; c++)
        {
            corners[i * 8 + c * 2] = foundCorners[i][c].x;
            corners[i * 8 + c * 2 + 1] = foundCorners[i][c].y;
        }
    }
    return n;
}

// Pose from 3D-2D pairs. SQPNP: globally optimal; IPPE picked the wrong planar
// solution when looking straight at the screen (20 mm off in tests). objectPoints: n*3, imagePoints: n*2,
// K: 3x3, dist: 5 (k1 k2 p1 p2 k3). Outputs rvec[3], tvec[3] (object -> camera). Returns 1 on success.
int ab_solve_pnp(const float* objectPoints, const float* imagePoints, int n,
                 const double* K, const double* dist, double* rvec, double* tvec)
{
    if (n < 4) return 0;
    cv::Mat obj(n, 1, CV_32FC3, const_cast<float*>(objectPoints));
    cv::Mat img(n, 1, CV_32FC2, const_cast<float*>(imagePoints));
    cv::Mat r, t;
    if (!cv::solvePnP(obj, img, CameraMatrix(K), DistCoeffs(dist), r, t, false, cv::SOLVEPNP_SQPNP)) return 0;
    std::memcpy(rvec, r.ptr<double>(), 3 * sizeof(double));
    std::memcpy(tvec, t.ptr<double>(), 3 * sizeof(double));
    return 1;
}

// Pose from whole markers (4 corners each), ignoring markers that do not belong to the target: another print with
// the same dictionary (the calibration board) can show the ID of a hidden screen marker.
// used[i] = 1 for the markers that stay, 0 for the dropped ones. Returns the reprojection RMS in px, or -1 without a pose.
float ab_solve_markers(const float* objectPoints, const float* imagePoints, int markers, float maxRmsPx,
                       const double* K, const double* dist, int* used, double* rvec, double* tvec)
{
    // Pose of the chosen markers and its error: rms = sqrt( 1/N * sum |u_i - project(R X_i + t)|^2 )
    auto solve = [&](const std::vector<int>& chosen) {
        std::vector<float> obj, img;
        for (int m : chosen)
        {
            obj.insert(obj.end(), objectPoints + m * 12, objectPoints + m * 12 + 12);
            img.insert(img.end(), imagePoints + m * 8, imagePoints + m * 8 + 8);
        }
        MarkerPose pose;
        int n = (int)chosen.size() * 4;
        if (!ab_solve_pnp(obj.data(), img.data(), n, K, dist, pose.rvec, pose.tvec)) return pose;
        std::vector<float> projected(n * 2);
        ab_project_points(obj.data(), n, pose.rvec, pose.tvec, K, dist, projected.data());
        double sum = 0;
        for (int i = 0; i < n * 2; i++) sum += (projected[i] - img[i]) * (projected[i] - img[i]);
        pose.rms = std::sqrt(sum / n);
        return pose;
    };

    // 1) All markers together. On a good frame this fits and nothing else runs.
    std::vector<int> all(markers);
    for (int m = 0; m < markers; m++) all[m] = m;
    MarkerPose first = solve(all), best = first;
    std::vector<int> kept = all;

    // 2) Bad fit: leave out each marker in turn and drop the one without which the rest fits best.
    //    Repeat until it fits. At least 3 must stay: with fewer it is unclear which one is wrong.
    while (best.rms > maxRmsPx && kept.size() > 3)
    {
        std::vector<int> bestKept;
        best = MarkerPose();
        for (int m : kept)
        {
            std::vector<int> rest;
            for (int other : kept) if (other != m) rest.push_back(other);
            MarkerPose pose = solve(rest);
            if (bestKept.empty() || pose.rms < best.rms) { best = pose; bestKept = rest; }
        }
        kept = bestKept;
    }

    // 3) Still bad: not a problem of single markers. Return the pose of all, the caller checks its error.
    if (best.rms > maxRmsPx) { best = first; kept = all; }
    if (best.rms >= 1e9) return -1;
    for (int m = 0; m < markers; m++) used[m] = std::count(kept.begin(), kept.end(), m) > 0;
    std::memcpy(rvec, best.rvec, sizeof best.rvec);
    std::memcpy(tvec, best.tvec, sizeof best.tvec);
    return (float)best.rms;
}

// Rotation vector -> 3x3 rotation matrix (row-major).
void ab_rodrigues(const double* rvec, double* R)
{
    cv::Mat r(3, 1, CV_64F, const_cast<double*>(rvec)), out;
    cv::Rodrigues(r, out);
    std::memcpy(R, out.ptr<double>(), 9 * sizeof(double));
}

// Projects n object points (n*3) to pixels (n*2), e.g. for reprojection error.
void ab_project_points(const float* objectPoints, int n, const double* rvec, const double* tvec,
                       const double* K, const double* dist, float* imagePoints)
{
    cv::Mat obj(n, 1, CV_32FC3, const_cast<float*>(objectPoints));
    cv::Mat r(3, 1, CV_64F, const_cast<double*>(rvec)), t(3, 1, CV_64F, const_cast<double*>(tvec));
    std::vector<cv::Point2f> out;
    cv::projectPoints(obj, r, t, CameraMatrix(K), DistCoeffs(dist), out);
    std::memcpy(imagePoints, out.data(), n * 2 * sizeof(float));
}

// Homography src -> dst from n >= 4 point pairs (n*2 each). H: 3x3 row-major. Returns 1 on success.
int ab_find_homography(const float* src, const float* dst, int n, double* H)
{
    if (n < 4) return 0;
    cv::Mat s(n, 1, CV_32FC2, const_cast<float*>(src)), d(n, 1, CV_32FC2, const_cast<float*>(dst));
    cv::Mat h = cv::findHomography(s, d);
    if (h.empty()) return 0;
    std::memcpy(H, h.ptr<double>(), 9 * sizeof(double));
    return 1;
}

}
