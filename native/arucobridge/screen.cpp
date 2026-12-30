// Marker-less screen tracking: finds the laptop screen by the black frame around its picture.
//
// GOAL    the pose (R, t) of the screen:   X_camera = R * X_screen + t
//         (screen coordinates in mm: origin at the screen centre, x right, y up, z towards the viewer)
//
// IDEA    a marker gives known POINTS, the screen gives known LINES: its edges.
//
//   Step 1  knownEdges           where the 7 edges are on the real screen (mm)
//   Step 2  findLines            straight lines in the photo
//   Step 3  planeThrough         photo line -> plane in space              n = K^T l
//   Step 4  poseFromThreeSides   3 planes -> R and t                       n . (R X + t) = 0
//   Step 5  score                does this pose really fit the photo?      points that fit / visible points
//   Step 6  refine               small corrections until the edges match   min sum w (e - J d)^2
//
//   search() = steps 2-6 on the whole photo (slow, needs no earlier pose)
//   follow() = step 6 only, starting from the pose of the previous frame (fast)
//
// To read the code, start with search() at the end of the class.
#include <opencv2/calib3d.hpp>
#include <opencv2/imgproc.hpp>
#include <algorithm>
#include <cmath>
#include <vector>

using cv::Mat;
using cv::Matx33d;
using cv::Matx66d;
using cv::Point2d;
using cv::Vec3d;
using cv::Vec6d;

namespace {

// ---------------------------------------------------------------- settings

// ponytail: "black" is a fixed grey level (0-255); a white monitor frame needs another rule.
const double BLACK_LEVEL = 90;

// A photo point where nothing changes (black next to black: dark room, dark picture) says little, so it counts only 0.3.
const double NO_EDGE_DISCOUNT = 0.7;

// Results below these limits are reported as "not found".
const double MIN_SCORE = 0.5;            // step 5
const double MIN_INLIERS = 0.55;         // step 6: share of the visible edge points that fit
const double MAX_UNCERTAINTY_MM = 0.6;   // step 6: with more, too little of the screen is visible (then 10-60 mm wrong)

// ---------------------------------------------------------------- data types

enum EdgeName { INNER_LEFT, INNER_RIGHT, INNER_TOP, INNER_BOTTOM, OUTER_LEFT, OUTER_RIGHT, OUTER_TOP, NO_EDGE = -1 };

// One edge of the real screen, in mm.
struct ScreenEdge
{
    Vec3d start, end;
    Vec3d outward;  // unit vector away from the screen centre
    bool inner;     // true: picture | black frame (bright side inside).  false: black frame | metal rim (bright side outside)

    Vec3d pointAt(double fraction) const { return start + (end - start) * fraction; }
};

// One straight line in the photo, in pixels.
struct PhotoLine
{
    Point2d start, end;
    double length;
    Point2d brightSide;  // unit vector, perpendicular to the line, towards its brighter side
    Matx33d moments;     // sum of p p^T over the line's points p = (x, y, 1), used to join pieces of one line
    Vec3d equation;      // l = (a, b, c):  a x + b y + c = 0

    double centreX() const { return (start.x + end.x) / 2; }
    double centreY() const { return (start.y + end.y) / 2; }
};

struct Pose
{
    Matx33d R = Matx33d::eye();
    Vec3d t = Vec3d(0, 0, 0);

    Vec3d eye() const { return -(R.t() * t); }  // camera position in screen coordinates: e = -R^T t
};

// Result of step 6.
struct Fit
{
    Pose pose;
    double inliers = 0;          // share of the visible edge points that fit
    double errorPx = 0;          // their rms distance to the edges in the photo
    double uncertaintyMm = 1e9;  // how far the eye position could be off for 1 px of edge noise

    bool acceptable() const { return inliers >= MIN_INLIERS && uncertaintyMm <= MAX_UNCERTAINTY_MM; }
};

// A pose that might be the screen (search only).
struct Candidate
{
    Pose pose;
    double score;
    Fit fit;
};

// ---------------------------------------------------------------- small image helpers

bool isInside(const Mat& image, Point2d p, double margin)
{
    return p.x > margin && p.y > margin && p.x < image.cols - 1 - margin && p.y < image.rows - 1 - margin;
}

// Grey level between pixels (bilinear). The caller checks isInside.
float brightnessAt(const Mat& image, Point2d p)
{
    int column = (int)p.x, row = (int)p.y;
    float right = float(p.x - column), down = float(p.y - row);
    const uchar* upper = image.ptr<uchar>(row) + column;
    const uchar* lower = upper + image.step;
    return (1 - down) * ((1 - right) * upper[0] + right * upper[1]) +
           down * ((1 - right) * lower[0] + right * lower[1]);
}

// ================================================================ the finder: one object per photo

class ScreenFinder
{
public:
    // size: screen width, screen height, black frame left/right, black frame top (mm)
    ScreenFinder(const Mat& rgba, const float* size, const Matx33d& K, const Mat& distortion)
        : K(K), distortion(distortion), edges(knownEdges(size[0], size[1], size[2], size[3]))
    {
        cv::cvtColor(rgba, photo, cv::COLOR_RGBA2GRAY);
        // Steps 2 and 5 work on a half-size copy: faster and less noise.
        cv::resize(photo, halfPhoto, {}, 0.5, 0.5, cv::INTER_AREA);
        cv::GaussianBlur(halfPhoto, smoothPhoto, {}, 1);
        cv::Sobel(smoothPhoto, gradientX, CV_16S, 1, 0);
        cv::Sobel(smoothPhoto, gradientY, CV_16S, 0, 1);
    }

private:
    Mat photo, halfPhoto, smoothPhoto, gradientX, gradientY;
    Matx33d K;
    Mat distortion;
    std::vector<ScreenEdge> edges;

    // ============================================================ STEP 1: the real screen
    //
    // The screen is flat, so every edge has z = 0. With picture size W x H:
    //     left  x = -W/2     right  x = +W/2     top  y = +H/2     bottom  y = -H/2
    // The outer edges of the black frame are frameSide / frameTop further out.
    // There is no outer bottom edge: the hinge is there.
    static std::vector<ScreenEdge> knownEdges(double width, double height, double frameSide, double frameTop)
    {
        const double x = width / 2, y = height / 2;
        const double outerX = x + frameSide, outerY = y + frameTop;
        const double round = 14;  // the outer corners are rounded: stop before them
        const Vec3d left(-1, 0, 0), right(1, 0, 0), up(0, 1, 0), down(0, -1, 0);

        std::vector<ScreenEdge> e(7);  // order: EdgeName
        e[INNER_LEFT]   = {{-x, -y, 0}, {-x, y, 0}, left, true};
        e[INNER_RIGHT]  = {{x, -y, 0}, {x, y, 0}, right, true};
        e[INNER_TOP]    = {{-x, y, 0}, {x, y, 0}, up, true};
        e[INNER_BOTTOM] = {{-x, -y, 0}, {x, -y, 0}, down, true};
        e[OUTER_LEFT]   = {{-outerX, -y, 0}, {-outerX, outerY - round, 0}, left, false};
        e[OUTER_RIGHT]  = {{outerX, -y, 0}, {outerX, outerY - round, 0}, right, false};
        e[OUTER_TOP]    = {{-outerX + round, outerY, 0}, {outerX - round, outerY, 0}, up, false};
        return e;
    }

    // ============================================================ STEP 2: straight lines in the photo
    //
    // OpenCV finds short segments. Segments of the same edge are joined, because a longer line has a more exact direction.
    // The equation of the line through two points p, q (with a third coordinate 1) is their cross product:
    //     l = p x q        and a point u is on the line when   l . u = 0
    std::vector<PhotoLine> findLines() const
    {
        std::vector<PhotoLine> lines;
        for (const PhotoLine& segment : findSegments())  // longest first
        {
            auto same = std::find_if(lines.begin(), lines.end(), [&](const PhotoLine& l) { return isSameLine(l, segment); });
            if (same == lines.end()) lines.push_back(segment);
            else join(*same, segment);
        }
        sortByLength(lines);

        for (PhotoLine& line : lines)
        {
            line.start = halfToFull(line.start);
            line.end = halfToFull(line.end);
            line.equation = Vec3d(line.start.x, line.start.y, 1).cross(Vec3d(line.end.x, line.end.y, 1));
        }
        return lines;
    }

    std::vector<PhotoLine> findSegments() const
    {
        static cv::Ptr<cv::LineSegmentDetector> detector = cv::createLineSegmentDetector(cv::LSD_REFINE_NONE, 0.8);
        std::vector<cv::Vec4f> found;
        detector->detect(halfPhoto, found);

        std::vector<PhotoLine> segments;
        for (const cv::Vec4f& f : found)
        {
            PhotoLine s;
            s.start = Point2d(f[0], f[1]);
            s.end = Point2d(f[2], f[3]);
            Point2d along = s.end - s.start;
            s.length = cv::norm(along);
            if (s.length < 18) continue;

            Point2d side(-along.y / s.length, along.x / s.length);
            s.brightSide = isBrighterOn(side, s) ? side : -side;

            // sum of p p^T over a segment = length * (centre centre^T + along along^T / 12)
            Vec3d centre((s.start.x + s.end.x) * 0.5, (s.start.y + s.end.y) * 0.5, 1), direction(along.x, along.y, 0);
            s.moments = s.length * (centre * centre.t() + direction * direction.t() * (1 / 12.0));
            segments.push_back(s);
        }
        sortByLength(segments);
        return segments;
    }

    // Compares the brightness 2.5 px to both sides, at 7 places along the segment.
    bool isBrighterOn(Point2d side, const PhotoLine& s) const
    {
        double difference = 0;
        for (int k = 1; k < 8; k++)
        {
            Point2d p = s.start + (s.end - s.start) * (k / 8.0);
            Point2d here = p + side * 2.5, there = p - side * 2.5;
            if (isInside(halfPhoto, here, 1) && isInside(halfPhoto, there, 1))
                difference += brightnessAt(halfPhoto, here) - brightnessAt(halfPhoto, there);
        }
        return difference > 0;
    }

    // Same direction, same bright side, and both ends within 1.5 px of the line.
    static bool isSameLine(const PhotoLine& line, const PhotoLine& segment)
    {
        Point2d along = (line.end - line.start) * (1 / cv::norm(line.end - line.start));
        Point2d across(-along.y, along.x);
        return line.brightSide.dot(segment.brightSide) >= 0.999 &&
               std::abs(across.dot(segment.start - line.start)) <= 1.5 &&
               std::abs(across.dot(segment.end - line.start)) <= 1.5;
    }

    // Best line through all points of both pieces: it passes through their mean, and its angle is
    //     angle = 1/2 atan2( 2 Cxy, Cxx - Cyy )        C = covariance of the points
    static void join(PhotoLine& line, const PhotoLine& segment)
    {
        line.moments += segment.moments;
        const Matx33d& m = line.moments;
        double weight = m(2, 2);
        Point2d mean(m(0, 2) / weight, m(1, 2) / weight);
        double Cxx = m(0, 0) / weight - mean.x * mean.x;
        double Cyy = m(1, 1) / weight - mean.y * mean.y;
        double Cxy = m(0, 1) / weight - mean.x * mean.y;
        double angle = 0.5 * std::atan2(2 * Cxy, Cxx - Cyy);
        Point2d along(std::cos(angle), std::sin(angle));

        double first = 1e9, last = -1e9;  // the outermost ends, measured along the line
        for (Point2d p : {line.start, line.end, segment.start, segment.end})
        {
            first = std::min(first, along.dot(p - mean));
            last = std::max(last, along.dot(p - mean));
        }
        line.start = mean + along * first;
        line.end = mean + along * last;
        line.length += segment.length;
    }

    static void sortByLength(std::vector<PhotoLine>& lines)
    {
        std::sort(lines.begin(), lines.end(), [](const PhotoLine& a, const PhotoLine& b) { return a.length > b.length; });
    }

    // Pixel centres: pixel 0 of the half-size photo covers pixels 0 and 1 of the full one.
    static Point2d halfToFull(Point2d p) { return p * 2 + Point2d(0.5, 0.5); }

    // ============================================================ STEP 3: photo line -> plane in space
    //
    // The camera centre and a line in the photo span a plane; the real edge lies somewhere in that plane.
    //     a space point X is seen at pixel   u = K X
    //     u is on the line l when            l . u = 0
    //     together                           l^T K X = 0   ->   n . X = 0   with   n = K^T l
    // n is the normal of the plane.
    Vec3d planeThrough(const PhotoLine& line) const
    {
        return cv::normalize(K.t() * line.equation);
    }

    // ============================================================ STEP 4: three sides -> pose
    //
    // Take two parallel sides (planes n1, n2) and one side across them (plane n3).
    //
    // Rotation. A side lies in its plane, so its direction is perpendicular to the plane's normal:
    //     direction of the parallel sides    d = n1 x n2      (perpendicular to both normals)
    //     direction of the side across       c = d x n3       (perpendicular to d, and to its own normal)
    //     screen normal                      z = x * y        (cross product)
    // d and c are the screen's x and y axes as the camera sees them, and   R = [ x  y  z ]   (columns).
    //
    // Translation. One known point X_i of each side must lie in that side's plane:
    //     n_i . (R X_i + t) = 0     ->     n_i . t = -n_i . (R X_i)        i = 1, 2, 3
    // Three linear equations for tx, ty, tz:   A t = b,  the rows of A are n1, n2, n3.
    //
    // The plane of the screen is then   z . X = z . t
    bool poseFromThreeSides(const PhotoLine& line1, const ScreenEdge& side1,
                            const PhotoLine& line2, const ScreenEdge& side2,
                            const PhotoLine& line3, const ScreenEdge& sideAcross, bool parallelSidesAreVertical, Pose& pose) const
    {
        const Vec3d n1 = planeThrough(line1), n2 = planeThrough(line2), n3 = planeThrough(line3);

        Vec3d parallel = n1.cross(n2);
        if (cv::norm(parallel) < 1e-4) return false;  // twice the same plane
        parallel = cv::normalize(parallel);

        Vec3d across = parallel.cross(n3);
        if (cv::norm(across) < 0.02) return false;  // small when the eye is level with the third side: rough, but step 6 repairs it
        across = cv::normalize(across);

        Vec3d x = parallelSidesAreVertical ? across : parallel;
        Vec3d y = parallelSidesAreVertical ? parallel : across;
        if (x[0] < 0) x = -x;  // a cross product leaves the sign open: x points right in the photo
        if (y[1] > 0) y = -y;  // y points up, and the photo's y axis points down
        const Vec3d z = x.cross(y);
        pose.R = Matx33d(x[0], y[0], z[0],
                         x[1], y[1], z[1],
                         x[2], y[2], z[2]);

        const Matx33d A(n1[0], n1[1], n1[2],
                        n2[0], n2[1], n2[2],
                        n3[0], n3[1], n3[2]);
        const Vec3d b(-n1.dot(pose.R * side1.start),
                      -n2.dot(pose.R * side2.start),
                      -n3.dot(pose.R * sideAcross.start));
        if (std::abs(cv::determinant(A)) < 1e-6) return false;
        pose.t = A.inv() * b;

        return isPossibleViewer(pose);
    }

    // The viewer is 12-120 cm away and at most 70 degrees to the side (cos 70 = 0.34).
    static bool isPossibleViewer(const Pose& pose)
    {
        const Vec3d eye = pose.eye();
        const double distance = cv::norm(eye);
        return pose.t[2] > 100 && distance > 120 && distance < 1200 && eye[2] > 0.34 * distance;
    }

    // ============================================================ STEP 5: does the pose fit the photo?
    //
    // Draw 10 points of each of the 7 edges into the photo:   u = K (R X + t)
    // A point fits if the photo has an edge there, in the right direction, with black on the frame's side.
    //     score = (points that fit / visible points) * (0.5 + 0.5 * visible points / all points)
    // The second factor prefers poses that explain more of the screen.
    double score(const Pose& pose) const
    {
        const int pointsPerEdge = 10;
        const int allPoints = int(edges.size()) * pointsPerEdge;
        const Matx33d KR = K * pose.R;
        const Vec3d Kt = K * pose.t;

        double fitting = 0, seen = 0;
        int visible = 0;
        for (int k = 0; k < pointsPerEdge; k++)
        {
            if (k == 3 && fitting < 0.25 * seen) return 0;  // hopeless after 3 points per edge: most candidates end here
            const double fraction = (k * 7 % pointsPerEdge + 0.5) / pointsPerEdge;  // jump along the edge: 0, 7, 4, 1, ...
            for (const ScreenEdge& edge : edges)
            {
                const Vec3d X = edge.pointAt(fraction);
                const Point2d p = projectToHalf(KR, Kt, X);
                if (!isInside(smoothPhoto, p, 6)) continue;
                visible++;
                seen++;

                Point2d toBright = projectToHalf(KR, Kt, X + edge.outward * 2) - p;
                const double length = cv::norm(toBright);
                if (length < 1e-6) continue;
                toBright *= (edge.inner ? -1 : 1) / length;

                // 4 mm into the black frame it must be black.
                const Point2d inFrame = projectToHalf(KR, Kt, X + edge.outward * (edge.inner ? 4 : -4));
                if (!isInside(smoothPhoto, inFrame, 1) || brightnessAt(smoothPhoto, inFrame) > BLACK_LEVEL) continue;

                bool nothingThere;
                fitting += edgeStrength(p, toBright, nothingThere);
                if (nothingThere) seen -= NO_EDGE_DISCOUNT;
            }
        }
        if (visible < allPoints * 2 / 5) return 0;  // almost everything outside the photo
        return fitting / seen * (0.5 + 0.5 * visible / allPoints);
    }

    // 0 (no edge) to 1 (clear edge) within 2 px of p. The brightness must rise towards toBright.
    double edgeStrength(Point2d p, Point2d toBright, bool& nothingThere) const
    {
        double best = 0, strongest = 0;
        for (int step = -2; step <= 2; step++)
        {
            const int column = int(p.x + toBright.x * step + 0.5), row = int(p.y + toBright.y * step + 0.5);
            const Point2d gradient(gradientX.at<short>(row, column) / 8.0, gradientY.at<short>(row, column) / 8.0);
            const double size = std::hypot(gradient.x, gradient.y);
            const double rise = gradient.dot(toBright);
            strongest = std::max(strongest, size);
            const bool rightDirection = rise > 0.9 * size;  // less than 26 degrees off
            if (rightDirection) best = std::max(best, std::min(1.0, rise / 6));
        }
        nothingThere = strongest < 1.5;
        return best;
    }

    // Pixel in the half-size photo.   KR = K R,  Kt = K t
    static Point2d projectToHalf(const Matx33d& KR, const Vec3d& Kt, const Vec3d& X)
    {
        const Vec3d u = KR * X + Kt;
        return Point2d((u[0] / u[2] - 0.5) / 2, (u[1] / u[2] - 0.5) / 2);
    }

    // ============================================================ STEP 6: refine the pose (Gauss-Newton)
    //
    // The pose is close, but some pixels off. For a point every 5 mm along the edges:
    //     e_i   how far the real edge is from the drawn one, in pixels, measured across the edge
    //     J_i   how many pixels the drawn point moves across the edge when each of the 6 pose numbers changes a little
    // Find the small pose change d (3 rotation + 3 translation numbers) that explains the distances:
    //     minimise   sum w_i (e_i - J_i . d)^2      ->      ( sum w_i J_i J_i^T ) d = sum w_i e_i J_i
    // The weight w_i (Tukey) switches wrong points off, e.g. where a hand covers the edge:
    //     w = (1 - (r/c)^2)^2   for |r| < c,   else 0          r = e_i - J_i . d
    // Repeat with a smaller and smaller search range.
    struct Measurement
    {
        Vec6d J;
        std::vector<double> distances;  // the photo may show several edges near the point; the nearest to the fit is used
    };

    Fit refine(const Pose& start) const
    {
        Vec3d rotation, translation = start.t;  // rotation: axis * angle, 3 numbers instead of the 9 of R
        cv::Rodrigues(start.R, rotation);

        Fit fit;
        for (int range : {12, 6, 3, 3})  // px
        {
            double visible;
            const std::vector<Measurement> measurements = measureEdges(rotation, translation, range, visible);
            Vec6d change;
            if (!solveChange(measurements, visible, range, change, fit)) return Fit();
            rotation += Vec3d(change[0], change[1], change[2]);
            translation += Vec3d(change[3], change[4], change[5]);
        }
        cv::Rodrigues(rotation, fit.pose.R);
        fit.pose.t = translation;
        return fit;
    }

    // e_i and J_i for all visible points.
    std::vector<Measurement> measureEdges(const Vec3d& rotation, const Vec3d& translation, int range, double& visible) const
    {
        // Two points per measurement: one on the edge, and one 1 mm further out to know the direction across the edge.
        std::vector<cv::Point3d> points;
        std::vector<bool> isInner;
        for (const ScreenEdge& edge : edges)
        {
            const int count = std::max(2, int(cv::norm(edge.end - edge.start) / 5));
            for (int k = 0; k < count; k++)
            {
                const Vec3d X = edge.pointAt((k + 0.5) / count);
                points.emplace_back(X);
                points.emplace_back(X + edge.outward);
                isInner.push_back(edge.inner);
            }
        }
        std::vector<Point2d> pixels;
        Mat jacobian;  // d(pixel) / d(pose): 2 rows (x, y) per point; the first 6 columns are rotation and translation
        cv::projectPoints(points, rotation, translation, K, distortion, pixels, jacobian);

        std::vector<Measurement> measurements;
        visible = 0;
        for (int i = 0; i < (int)isInner.size(); i++)
        {
            const Point2d p = pixels[2 * i];
            Point2d toBright = pixels[2 * i + 1] - p;
            const double length = cv::norm(toBright);
            if (!isInside(photo, p, range + 4) || length < 1e-6) continue;
            toBright *= (isInner[i] ? -1 : 1) / length;
            visible++;

            Measurement m;
            m.distances = edgeDistances(p, toBright, range);
            if (m.distances.empty())
            {
                visible -= NO_EDGE_DISCOUNT;
                continue;
            }
            const double* dx = jacobian.ptr<double>(4 * i);
            const double* dy = jacobian.ptr<double>(4 * i + 1);
            for (int k = 0; k < 6; k++) m.J[k] = toBright.x * dx[k] + toBright.y * dy[k];
            measurements.push_back(m);
        }
        return measurements;
    }

    // Walks across the edge, from range px on the dark side to range px on the bright side, and returns where the
    // brightness rises most steeply (up to 4 places, as signed distances from p, with sub-pixel precision).
    std::vector<double> edgeDistances(Point2d p, Point2d toBright, int range) const
    {
        const int reach = range + 2, count = 2 * reach + 1;
        float brightness[96], slope[96] = {0};
        for (int k = 0; k < count; k++) brightness[k] = brightnessAt(photo, p + toBright * double(k - reach));

        for (int k = 2; k < count - 2; k++)
            slope[k] = (brightness[k + 1] - brightness[k - 1]) * 0.35f + (brightness[k + 2] - brightness[k - 2]) * 0.15f;
        float steepest = 3;
        for (int k = 3; k < count - 3; k++) steepest = std::max(steepest, slope[k]);

        std::vector<double> distances;
        for (int k = 3; k < count - 3 && distances.size() < 4; k++)
        {
            const bool peak = slope[k] >= slope[k - 1] && slope[k] > slope[k + 1];
            const bool clear = slope[k] > 0.3f * steepest && slope[k] > 3;
            const bool blackBefore = brightness[k - 3] < BLACK_LEVEL;
            if (!peak || !clear || !blackBefore) continue;

            // Top of the parabola through the three slopes around the peak:  (s1 - s3) / (2 (s1 - 2 s2 + s3))
            const double bend = slope[k - 1] - 2 * slope[k] + slope[k + 1];
            const double subPixel = bend < -1e-6 ? 0.5 * (slope[k - 1] - slope[k + 1]) / bend : 0;
            distances.push_back(k - reach + subPixel);
        }
        return distances;
    }

    // Solves for the pose change d and fills the quality numbers of fit. False if too few points agree.
    static bool solveChange(const std::vector<Measurement>& measurements, double visible, int range, Vec6d& change, Fit& fit)
    {
        const int minPoints = 20;
        const size_t count = measurements.size();
        if (count < minPoints) return false;

        change = Vec6d::all(0);
        Matx66d A;
        int used = 0;
        double weightedSquares = 0;
        for (int iteration = 0; iteration < 6; iteration++)  // the weights depend on d, so solve a few times
        {
            // r_i = e_i - J_i . d,  with the photo edge that is nearest to the current fit
            std::vector<double> residuals(count), sizes(count);
            for (size_t i = 0; i < count; i++)
            {
                const double predicted = measurements[i].J.dot(change);
                double nearest = measurements[i].distances[0];
                for (double distance : measurements[i].distances)
                    if (std::abs(distance - predicted) < std::abs(nearest - predicted)) nearest = distance;
                residuals[i] = nearest - predicted;
                sizes[i] = std::abs(residuals[i]);
            }

            // Tukey limit c = 4.7 sigma,  sigma = 1.48 * median |r|   (a spread that a few wrong points cannot disturb)
            std::nth_element(sizes.begin(), sizes.begin() + count / 2, sizes.end());
            const double sigma = std::clamp(1.48 * sizes[count / 2], 0.4, std::max(1.0, range / 2.0));
            const double c = 4.7 * sigma;

            // A = sum w J J^T,   b = sum w r J
            A = Matx66d::zeros();
            Vec6d b = Vec6d::all(0);
            used = 0;
            weightedSquares = 0;
            for (size_t i = 0; i < count; i++)
            {
                const double u = residuals[i] / c;
                if (std::abs(u) >= 1) continue;
                const double w = (1 - u * u) * (1 - u * u);
                const Vec6d& J = measurements[i].J;
                A += w * (J * J.t());
                b += w * residuals[i] * J;
                weightedSquares += w * residuals[i] * residuals[i];
                used++;
            }
            if (used < minPoints) return false;

            Vec6d step;
            if (!cv::solve(A, b, step, cv::DECOMP_CHOLESKY)) return false;
            change += step;
        }

        fit.inliers = used / std::max(1.0, visible);
        fit.errorPx = std::sqrt(weightedSquares / used);
        // Covariance of the solution = A^-1 (for 1 px noise). Entries 3, 4, 5 of its diagonal belong to the translation.
        const Matx66d covariance = A.inv(cv::DECOMP_CHOLESKY);
        fit.uncertaintyMm = std::sqrt(std::max({covariance(3, 3), covariance(4, 4), covariance(5, 5)}));
        return true;
    }

    // ============================================================ helpers of search()

    // Which screen edge can a photo line be, if it is the left (right, top, bottom) one? Its bright side tells.
    static EdgeName asLeft(const PhotoLine& l) { return l.brightSide.x > 0 ? INNER_LEFT : OUTER_LEFT; }
    static EdgeName asRight(const PhotoLine& l) { return l.brightSide.x < 0 ? INNER_RIGHT : OUTER_RIGHT; }
    static EdgeName asTop(const PhotoLine& l) { return l.brightSide.y > 0 ? INNER_TOP : OUTER_TOP; }
    static EdgeName asBottom(const PhotoLine& l) { return l.brightSide.y < 0 ? INNER_BOTTOM : NO_EDGE; }

    // Tries every "U" of three sides: left + right + (top or bottom), and top + bottom + (left or right).
    std::vector<Candidate> findCandidates(const std::vector<PhotoLine>& vertical, const std::vector<PhotoLine>& horizontal) const
    {
        std::vector<Candidate> candidates;
        auto tryPose = [&](const PhotoLine& line1, EdgeName side1, const PhotoLine& line2, EdgeName side2,
                           const PhotoLine& line3, EdgeName across, bool parallelSidesAreVertical) {
            if (side1 == NO_EDGE || side2 == NO_EDGE || across == NO_EDGE) return;
            Candidate c;
            if (!poseFromThreeSides(line1, edges[side1], line2, edges[side2], line3, edges[across], parallelSidesAreVertical, c.pose)) return;
            c.score = score(c.pose);
            if (c.score > 0.3) candidates.push_back(c);
        };

        for (const PhotoLine& left : vertical)
            for (const PhotoLine& right : vertical)
            {
                if (right.centreX() - left.centreX() <= 150) continue;
                for (const PhotoLine& third : horizontal)
                {
                    tryPose(left, asLeft(left), right, asRight(right), third, asTop(third), true);
                    tryPose(left, asLeft(left), right, asRight(right), third, asBottom(third), true);
                }
            }
        for (const PhotoLine& top : horizontal)
            for (const PhotoLine& bottom : horizontal)
            {
                if (bottom.centreY() - top.centreY() <= 100) continue;
                for (const PhotoLine& third : vertical)
                {
                    tryPose(top, asTop(top), bottom, asBottom(bottom), third, asLeft(third), false);
                    tryPose(top, asTop(top), bottom, asBottom(bottom), third, asRight(third), false);
                }
            }
        std::sort(candidates.begin(), candidates.end(), [](const Candidate& a, const Candidate& b) { return a.score > b.score; });
        return candidates;
    }

    // Refines the 25 best candidates that are really different from each other, and scores them again.
    std::vector<Candidate> refineBest(const std::vector<Candidate>& candidates) const
    {
        std::vector<Candidate> refined;
        std::vector<Pose> tried;
        for (const Candidate& c : candidates)
        {
            if (refined.size() >= 25) break;
            const bool alreadyTried = std::any_of(tried.begin(), tried.end(), [&](const Pose& p) {
                return cv::norm(p.t - c.pose.t) < 15 && cv::norm(p.R - c.pose.R) < 0.1;
            });
            if (alreadyTried) continue;
            tried.push_back(c.pose);

            Candidate r;
            r.fit = refine(c.pose);
            r.pose = r.fit.pose;
            r.score = r.fit.inliers * score(r.pose);
            refined.push_back(r);
        }
        return refined;
    }

    const Candidate& chooseWinner(const std::vector<Candidate>& candidates) const
    {
        const Candidate* winner = &candidates[0];
        for (const Candidate& c : candidates)
            if (c.score > winner->score) winner = &c;
        // The composite view shows a smaller copy of the laptop on the screen: a good pose around the winner is the real one.
        for (const Candidate& c : candidates)
            if (c.score > 0.5 * winner->score && contains(c.pose, winner->pose)) winner = &c;
        return *winner;
    }

    bool contains(const Pose& outer, const Pose& inner) const
    {
        std::vector<cv::Point2f> area;
        for (Point2d corner : screenCorners(outer)) area.emplace_back(corner);
        for (Point2d corner : screenCorners(inner))
            if (cv::pointPolygonTest(area, corner, true) <= 3) return false;
        return true;
    }

    std::vector<Point2d> screenCorners(const Pose& pose) const
    {
        const Matx33d KR = K * pose.R;
        const Vec3d Kt = K * pose.t;
        std::vector<Point2d> corners;
        for (const Vec3d& X : {edges[INNER_TOP].start, edges[INNER_TOP].end, edges[INNER_BOTTOM].end, edges[INNER_BOTTOM].start})
            corners.push_back(projectToHalf(KR, Kt, X));
        return corners;
    }

public:
    // ============================================================ the two ways to get the pose

    // Whole photo, no earlier pose needed (~70-90 ms).
    Fit search(double& bestScore) const
    {
        // Step 2. ponytail: the screen is assumed roughly upright in the photo (turned less than 45 degrees).
        std::vector<PhotoLine> vertical, horizontal;
        for (const PhotoLine& line : findLines())
        {
            const Point2d along = line.end - line.start;
            std::vector<PhotoLine>& group = std::abs(along.y) > std::abs(along.x) ? vertical : horizontal;
            if (group.size() < 26) group.push_back(line);  // the longest ones
        }

        // Steps 3, 4, 5: a pose and a score for every possible set of three sides.
        const std::vector<Candidate> candidates = findCandidates(vertical, horizontal);
        if (candidates.empty()) return Fit();

        // Step 6 for the best ones.
        const std::vector<Candidate> refined = refineBest(candidates);
        const Candidate& winner = chooseWinner(refined);
        bestScore = winner.score;
        if (winner.score < MIN_SCORE) return Fit();

        const Fit polished = follow(winner.fit.pose);
        return polished.inliers >= winner.fit.inliers ? polished : winner.fit;
    }

    // From the pose of the previous frame (~3-5 ms).
    // Between two frames the hand mostly shifts the picture. Moving the screen by (dx, dy) pixels in the photo means
    //     t_x += dx * t_z / f_x        t_y += dy * t_z / f_y
    // Try shifts up to 60 px, take the one with the best score, then do step 6.
    Fit follow(const Pose& previous) const
    {
        Pose best = previous;
        double bestScore = -1;
        for (int dy = -60; dy <= 60; dy += 6)
            for (int dx = -60; dx <= 60; dx += 6)
            {
                Pose shifted = previous;
                shifted.t += Vec3d(dx * previous.t[2] / K(0, 0), dy * previous.t[2] / K(1, 1), 0);
                const double s = score(shifted) - 0.001 * std::hypot(dx, dy);  // prefer the smaller shift
                if (s > bestScore)
                {
                    bestScore = s;
                    best = shifted;
                }
            }
        return refine(best);
    }
};

}  // namespace

// ---------------------------------------------------------------- called from Unity (ArucoBridge.cs)

// rgba: top row first. size: screen width, height, black frame left/right, black frame top (mm).
// track = 1: follow from the pose in rvec/tvec; 0: search the whole photo. Returns 1 and the pose (screen -> camera) if found.
// info: share of visible edge points that fit, their rms (px), position uncertainty (mm per px of edge noise), search score.
extern "C" int ab_find_screen(const unsigned char* rgba, int width, int height, const float* size, const double* K, const double* distortion,
                              int track, double* rvec, double* tvec, float* info)
{
    const Mat image(height, width, CV_8UC4, (void*)rgba);
    const ScreenFinder finder(image, size, Matx33d(K), Mat(1, 5, CV_64F, (void*)distortion));

    Fit fit;
    if (track)
    {
        Pose previous;
        cv::Rodrigues(Vec3d(rvec), previous.R);
        previous.t = Vec3d(tvec);
        fit = finder.follow(previous);
    }
    else
    {
        double score = 0;
        fit = finder.search(score);
        info[3] = (float)score;
    }

    info[0] = (float)fit.inliers;
    info[1] = (float)fit.errorPx;
    info[2] = (float)fit.uncertaintyMm;
    if (!fit.acceptable()) return 0;

    Vec3d rotation;
    cv::Rodrigues(fit.pose.R, rotation);
    for (int i = 0; i < 3; i++)
    {
        rvec[i] = rotation[i];
        tvec[i] = fit.pose.t[i];
    }
    return 1;
}
