// Marker-less screen tracking: finds the laptop screen by its black frame (bezel).
// Model, all in the screen plane z = 0 of W (mm): the 4 inner edges (picture | black frame, bright inside) and the
// left, right and top outer edges (black frame | metal rim, bright outside). Below the screen is the hinge: not used.
//   detect: line segments -> every U of 3 sides gives a pose in closed form -> score all 7 edges -> refine the best.
//   track:  start from the last pose, find each edge near its predicted place, robust least squares on the pose.
// Any side may be hidden or outside the picture: the edges that are left still fix the pose.
#include <opencv2/calib3d.hpp>
#include <opencv2/imgproc.hpp>
#include <algorithm>
#include <cmath>
#include <vector>

using cv::Matx33d; using cv::Point2d; using cv::Vec3d;

namespace {

const double MAX_SIGMA = 0.6;  // mm per px of edge noise: above this too little of the screen is visible (real frames: then 10-60 mm off)

struct Edge { Vec3d a, b, out; bool inner; };          // ends (mm), direction away from the screen centre
struct Pose { Matx33d R; Vec3d t; };
struct Line { Vec3d l; Point2d a, b; double len; Point2d bright; cv::Matx33d sum; };  // l: a x + b y + c = 0 (full-size pixels)
struct Fit { double inliers = 0, rms = 0, sigma = 1e9; cv::Vec3d r, t; };

// Order: inner left, right, top, bottom, then outer left, right, top.
std::vector<Edge> model(const float* m)  // screen width, height, frame left/right, frame top
{
    double w = m[0] / 2, h = m[1] / 2, W = w + m[2], H = h + m[3], c = 14;  // c: skip the rounded outer corners
    return {{{-w, -h, 0}, {-w, h, 0}, {-1, 0, 0}, true},  {{w, -h, 0}, {w, h, 0}, {1, 0, 0}, true},
            {{-w, h, 0}, {w, h, 0}, {0, 1, 0}, true},     {{-w, -h, 0}, {w, -h, 0}, {0, -1, 0}, true},
            {{-W, -h, 0}, {-W, H - c, 0}, {-1, 0, 0}, false}, {{W, -h, 0}, {W, H - c, 0}, {1, 0, 0}, false},
            {{-W + c, H, 0}, {W - c, H, 0}, {0, 1, 0}, false}};
}

float at(const cv::Mat& g, double x, double y)  // bilinear, caller checks the bounds
{
    int i = (int)x, j = (int)y; float u = float(x - i), v = float(y - j);
    const uchar *p = g.ptr<uchar>(j) + i, *q = p + g.step;
    return (1 - v) * ((1 - u) * p[0] + u * p[1]) + v * ((1 - u) * q[0] + u * q[1]);
}

bool inside(const cv::Mat& g, Point2d p, double m) { return p.x > m && p.y > m && p.x < g.cols - 1 - m && p.y < g.rows - 1 - m; }

std::vector<Line> findLines(const cv::Mat& half)
{
    static cv::Ptr<cv::LineSegmentDetector> lsd = cv::createLineSegmentDetector(cv::LSD_REFINE_NONE, 0.8);
    std::vector<cv::Vec4f> seg;
    lsd->detect(half, seg);
    std::vector<Line> s;
    for (auto& v : seg)
    {
        Point2d a(v[0], v[1]), b(v[2], v[3]), d = b - a; double len = cv::norm(d);
        if (len < 18) continue;
        Point2d n(-d.y / len, d.x / len); double diff = 0;
        for (int k = 1; k < 8; k++)
        {
            Point2d p = a + d * (k / 8.0), q1 = p + n * 2.5, q2 = p - n * 2.5;
            if (inside(half, q1, 1) && inside(half, q2, 1)) diff += at(half, q1.x, q1.y) - at(half, q2.x, q2.y);
        }
        Point2d c = (a + b) * .5;  // sum: moments of the segment's points, to fit one line through several segments
        s.push_back({{}, a, b, len, diff > 0 ? n : -n, len * (Vec3d(c.x, c.y, 1) * Vec3d(c.x, c.y, 1).t() + Vec3d(d.x, d.y, 0) * Vec3d(d.x, d.y, 0).t() * (1 / 12.0))});
    }
    std::sort(s.begin(), s.end(), [](auto& p, auto& q) { return p.len > q.len; });
    // Join pieces of the same straight edge (same bright side), longest first.
    std::vector<Line> out;
    for (auto& p : s)
    {
        bool joined = false;
        for (auto& o : out)
        {
            Point2d d = (o.b - o.a) * (1 / cv::norm(o.b - o.a)), n(-d.y, d.x);
            if (o.bright.dot(p.bright) < 0.999 || std::abs(n.dot(p.a - o.a)) > 1.5 || std::abs(n.dot(p.b - o.a)) > 1.5) continue;
            o.sum += p.sum;
            double m = o.sum(2, 2); Point2d c(o.sum(0, 2) / m, o.sum(1, 2) / m);
            double angle = .5 * std::atan2(2 * (o.sum(0, 1) / m - c.x * c.y), o.sum(0, 0) / m - c.x * c.x - o.sum(1, 1) / m + c.y * c.y);
            Point2d u(std::cos(angle), std::sin(angle)), ends[] = {o.a, o.b, p.a, p.b}; double lo = 1e9, hi = -1e9;
            for (Point2d e : ends) { lo = std::min(lo, u.dot(e - c)); hi = std::max(hi, u.dot(e - c)); }
            o.a = c + u * lo; o.b = c + u * hi;
            o.len += p.len; joined = true; break;
        }
        if (!joined) out.push_back(p);
    }
    std::sort(out.begin(), out.end(), [](auto& p, auto& q) { return p.len > q.len; });
    for (auto& o : out)
    {
        o.a = o.a * 2 + Point2d(.5, .5); o.b = o.b * 2 + Point2d(.5, .5);
        o.l = Vec3d(o.a.x, o.a.y, 1).cross(Vec3d(o.b.x, o.b.y, 1));
    }
    return out;
}

// Three sides of the rectangle: two parallel (p, q) and one across (r). Each image line and the camera centre span a
// plane with normal n = K^T l. The parallel sides point along n_p x n_q; the third side is perpendicular to that and
// lies in its own plane; n . (R X + t) = 0 for one point X of each side is then linear in t.
bool poseFrom3(const Matx33d& Kt, const Line& p, const Line& q, const Line& r, const Edge& ep, const Edge& eq, const Edge& er, bool vertical, Pose& out)
{
    Vec3d n[3] = {cv::normalize(Kt * p.l), cv::normalize(Kt * q.l), cv::normalize(Kt * r.l)};
    Vec3d d = n[0].cross(n[1]); double len = cv::norm(d);
    if (len < 1e-4) return false;
    d *= 1 / len;
    Vec3d e = d.cross(n[2]); len = cv::norm(e);
    if (len < 0.02) return false;  // small when the eye is level with the third side: rough, but good enough to refine
    e *= 1 / len;
    Vec3d x = vertical ? e : d, y = vertical ? d : e;
    if (x[0] < 0) x = -x;
    if (y[1] > 0) y = -y;  // image y points down
    Vec3d z = x.cross(y);
    out.R = Matx33d(x[0], y[0], z[0], x[1], y[1], z[1], x[2], y[2], z[2]);
    Matx33d A(n[0][0], n[0][1], n[0][2], n[1][0], n[1][1], n[1][2], n[2][0], n[2][1], n[2][2]);
    if (std::abs(cv::determinant(A)) < 1e-6) return false;
    out.t = A.inv() * Vec3d(-n[0].dot(out.R * ep.a), -n[1].dot(out.R * eq.a), -n[2].dot(out.R * er.a));
    Vec3d eye = -(out.R.t() * out.t);
    double dist = cv::norm(eye);
    return out.t[2] > 100 && dist > 120 && dist < 1200 && eye[2] > 0.34 * dist;  // a viewer up to 70 degrees to the side
}

// c: the 4 screen corners in the half-size picture. Returns the share of the visible model edge points that lie on an image edge with the right direction and bright side.
// ponytail: "black" = grey level < 90 for the frame; a white monitor frame needs another rule.
double score(const cv::Mat& half, const cv::Mat& gx, const cv::Mat& gy, const std::vector<Edge>& edges, const Matx33d& K, const Pose& P, Point2d* c)
{
    const int N = 10;
    Matx33d A = K * P.R; Vec3d b = K * P.t;
    auto proj = [&](const Vec3d& X) { Vec3d v = A * X + b; return Point2d((v[0] / v[2] - .5) / 2, (v[1] / v[2] - .5) / 2); };
    double hit = 0, seen = 0; int visible = 0;
    for (int k = 0; k < N; k++)
    {
        if (k == 3 && hit < 0.25 * seen) return 0;  // hopeless, most hypotheses end here
        for (auto& e : edges)
        {
            Vec3d X = e.a + (e.b - e.a) * ((k * 7 % N + .5) / N);
            Point2d p = proj(X);
            if (!inside(half, p, 6)) continue;
            visible++; seen++;
            Point2d n = proj(X + e.out * 2) - p; double len = cv::norm(n);
            if (len < 1e-6) continue;
            n *= (e.inner ? -1 : 1) / len;  // towards the bright side
            Point2d black = proj(X + e.out * (e.inner ? 4 : -4));
            if (!inside(half, black, 1) || at(half, black.x, black.y) > 90) continue;
            double best = 0, strongest = 0;
            for (int s = -2; s <= 2; s++)
            {
                int i = int(p.x + n.x * s + .5), j = int(p.y + n.y * s + .5);
                double x = gx.at<short>(j, i) / 8.0, y = gy.at<short>(j, i) / 8.0, m = std::hypot(x, y), a = x * n.x + y * n.y;
                strongest = std::max(strongest, m);
                if (a > 0.9 * m) best = std::max(best, std::min(1.0, a / 6));
            }
            hit += best;
            if (strongest < 1.5) seen -= .7;  // black next to black (dark room, dark picture): says little either way
        }
    }
    int i = 0;
    for (Vec3d X : {edges[2].a, edges[2].b, edges[3].b, edges[3].a}) c[i++] = proj(X);
    return visible < int(edges.size()) * N * 2 / 5 ? 0 : hit / seen * (.5 + .5 * visible / (edges.size() * N));  // more visible edges = more evidence
}

// Gauss-Newton on the pose. Every 5 mm along each edge, look +-range px along the normal for the strongest gradient of
// the right sign; Tukey weights drop the points that belong to something else (a hand, picture content).
Fit refine(const cv::Mat& gray, const std::vector<Edge>& edges, const cv::Mat& K, const cv::Mat& dist, Vec3d r, Vec3d t, std::initializer_list<int> ranges)
{
    std::vector<cv::Point3d> obj; std::vector<bool> inner;
    for (auto& e : edges)
    {
        int n = std::max(2, int(cv::norm(e.b - e.a) / 5));
        for (int k = 0; k < n; k++)
        {
            Vec3d X = e.a + (e.b - e.a) * ((k + .5) / n), Y = X + e.out;
            obj.emplace_back(X); obj.emplace_back(Y); inner.push_back(e.inner);
        }
    }
    Fit f;
    for (int range : ranges)
    {
        std::vector<Point2d> img; cv::Mat J;
        cv::projectPoints(obj, r, t, K, dist, img, J);
        std::vector<cv::Vec6d> rows; std::vector<double> res; std::vector<cv::Vec4d> peaks;
        double visible = 0;
        for (size_t i = 0; i < inner.size(); i++)
        {
            Point2d p = img[2 * i], n = img[2 * i + 1] - p; double len = cv::norm(n);
            if (!inside(gray, p, range + 4) || len < 1e-6) continue;
            visible++;
            n *= (inner[i] ? -1 : 1) / len;  // towards the bright side
            float v[96]; int m = 0;
            for (int s = -range - 2; s <= range + 2; s++) v[m++] = at(gray, p.x + n.x * s, p.y + n.y * s);
            float g[96] = {0}, top = 3; int found = 0; cv::Vec4d peak;
            for (int k = 2; k < m - 2; k++) g[k] = (v[k + 1] - v[k - 1]) * .35f + (v[k + 2] - v[k - 2]) * .15f;
            for (int k = 3; k < m - 3; k++) top = std::max(top, g[k]);
            // Every clear edge with black on the frame's side is a candidate; the fit below picks the one near the model.
            for (int k = 3; k < m - 3 && found < 4; k++)
                if (g[k] >= g[k - 1] && g[k] > g[k + 1] && g[k] > .3f * top && g[k] > 3 && v[std::max(0, k - 3)] < 90)
                {
                    double den = g[k - 1] - 2 * g[k] + g[k + 1];
                    peak[found++] = k - range - 2 + (den < -1e-6 ? .5 * (g[k - 1] - g[k + 1]) / den : 0);
                }
            if (!found) { visible -= .7; continue; }  // no edge at all: black next to black
            for (int k = found; k < 4; k++) peak[k] = peak[0];
            const double *jx = J.ptr<double>(4 * (int)i), *jy = J.ptr<double>(4 * (int)i + 1);
            cv::Vec6d row;
            for (int k = 0; k < 6; k++) row[k] = n.x * jx[k] + n.y * jy[k];
            rows.push_back(row); peaks.push_back(peak); res.push_back(0);
        }
        if (rows.size() < 20) return Fit();
        cv::Vec6d d = cv::Vec6d::all(0); cv::Matx66d H;
        double scale = std::max(1.0, range / 2.0); int in = 0; double sq = 0;
        for (int it = 0; it < 6; it++)
        {
            std::vector<double> e(rows.size()), abs;
            for (size_t i = 0; i < rows.size(); i++)
            {
                double at = rows[i].dot(d); res[i] = peaks[i][0];
                for (int k = 1; k < 4; k++) if (std::abs(peaks[i][k] - at) < std::abs(res[i] - at)) res[i] = peaks[i][k];
                e[i] = res[i] - at; abs.push_back(std::abs(e[i]));
            }
            std::nth_element(abs.begin(), abs.begin() + abs.size() / 2, abs.end());
            double c = 4.7 * std::clamp(1.48 * abs[abs.size() / 2], 0.4, scale);
            H = cv::Matx66d::zeros(); cv::Vec6d b = cv::Vec6d::all(0); in = 0; sq = 0;
            for (size_t i = 0; i < rows.size(); i++)
            {
                double u = e[i] / c; if (std::abs(u) >= 1) continue;
                double w = (1 - u * u) * (1 - u * u);
                in++; sq += w * e[i] * e[i];
                H += w * (rows[i] * rows[i].t()); b += w * e[i] * rows[i];
            }
            if (in < 20) return Fit();
            cv::Vec6d step;
            if (!cv::solve(H, b, step, cv::DECOMP_CHOLESKY)) return Fit();
            d += step;
        }
        r += Vec3d(d[0], d[1], d[2]); t += Vec3d(d[3], d[4], d[5]);
        f.inliers = in / std::max(1.0, visible); f.rms = std::sqrt(sq / in);
        cv::Matx66d C = H.inv(cv::DECOMP_CHOLESKY);  // how well these edges fix the position (mm, for 1 px edge noise)
        f.sigma = std::sqrt(std::max({C(3, 3), C(4, 4), C(5, 5)}));
    }
    f.r = r; f.t = t;
    return f;
}

}  // namespace

// rgba: top row first. size: screen width, height, black frame left/right, black frame top (mm).
// track = 1: start from the pose in rvec/tvec; 0: search the whole picture. Returns 1 and the pose (W -> camera) if found.
// info: share of visible edge points that fit, their rms (px), position uncertainty (mm per px of edge noise), search score.
extern "C" int ab_find_screen(const unsigned char* rgba, int width, int height, const float* size, const double* K9, const double* dist5,
                              int track, double* rvec, double* tvec, float* info)
{
    cv::Mat gray, K(3, 3, CV_64F, (void*)K9), dist(1, 5, CV_64F, (void*)dist5);
    cv::cvtColor(cv::Mat(height, width, CV_8UC4, (void*)rgba), gray, cv::COLOR_RGBA2GRAY);
    auto edges = model(size);
    auto finish = [&](const Fit& f) {
        info[0] = (float)f.inliers; info[1] = (float)f.rms; info[2] = (float)f.sigma;
        if (f.inliers < 0.55 || f.sigma > MAX_SIGMA) return 0;
        for (int i = 0; i < 3; i++) { rvec[i] = f.r[i]; tvec[i] = f.t[i]; }
        return 1;
    };
    cv::Mat half, smooth, gx, gy;
    cv::resize(gray, half, {}, .5, .5, cv::INTER_AREA);
    cv::GaussianBlur(half, smooth, {}, 1);
    cv::Sobel(smooth, gx, CV_16S, 1, 0); cv::Sobel(smooth, gy, CV_16S, 0, 1);
    Matx33d Km(K9), Kt = Km.t();
    // From a nearby pose. Between two frames the hand mostly shifts the picture: try shifts up to 60 px, fit from the best.
    auto follow = [&](const Vec3d& r0, const Vec3d& t0) {
        Pose P; cv::Rodrigues(r0, P.R); Vec3d t = t0; double top = -1;
        for (int dy = -60; dy <= 60; dy += 6)
            for (int dx = -60; dx <= 60; dx += 6)
            {
                Point2d c[4]; P.t = t0 + Vec3d(dx * t0[2] / Km(0, 0), dy * t0[2] / Km(1, 1), 0);
                double s = score(smooth, gx, gy, edges, Km, P, c) - 0.001 * std::hypot(dx, dy);
                if (s > top) { top = s; t = P.t; }
            }
        return refine(gray, edges, K, dist, r0, t, {12, 6, 3, 3});
    };
    if (track) return finish(follow(Vec3d(rvec), Vec3d(tvec)));
    auto lines = findLines(half);

    // ponytail: the screen is assumed roughly upright in the picture (roll < 45 degrees).
    std::vector<Line> v, h;
    for (auto& l : lines)
    {
        Point2d d = l.b - l.a;
        auto& g = std::abs(d.y) > std::abs(d.x) ? v : h;
        if (g.size() < 26) g.push_back(l);
    }
    auto X = [&](const Line& l) { return (l.a.x + l.b.x) / 2; };
    auto Y = [&](const Line& l) { return (l.a.y + l.b.y) / 2; };
    // Which edge of the model a line can be follows from its bright side.
    auto left = [&](const Line& l) { return l.bright.x > 0 ? 0 : 4; };
    auto right = [&](const Line& l) { return l.bright.x < 0 ? 1 : 5; };
    auto top = [&](const Line& l) { return l.bright.y > 0 ? 2 : 6; };
    auto bottom = [&](const Line& l) { return l.bright.y < 0 ? 3 : -1; };

    struct Hyp { double s; Pose P; Point2d c[4]; };
    std::vector<Hyp> best;
    auto tryPose = [&](const Line& p, const Line& q, const Line& r, int ep, int eq, int er, bool vertical) {
        Hyp y;
        if (er < 0 || !poseFrom3(Kt, p, q, r, edges[ep], edges[eq], edges[er], vertical, y.P)) return;
        y.s = score(smooth, gx, gy, edges, Km, y.P, y.c);
        if (y.s > 0.3) best.push_back(y);
    };
    for (auto& a : v) for (auto& b : v)
        if (X(b) - X(a) > 150)
            for (auto& c : h) { tryPose(a, b, c, left(a), right(b), top(c), true); tryPose(a, b, c, left(a), right(b), bottom(c), true); }
    for (auto& a : h) for (auto& b : h)
        if (Y(b) - Y(a) > 100 && bottom(b) >= 0)
            for (auto& c : v) { tryPose(a, b, c, top(a), bottom(b), left(c), false); tryPose(a, b, c, top(a), bottom(b), right(c), false); }

    std::sort(best.begin(), best.end(), [](auto& a, auto& b) { return a.s > b.s; });
    std::vector<Hyp> tried; std::vector<Fit> fits;
    for (auto& c : best)
    {
        if (tried.size() >= 25) break;
        bool same = false;
        for (auto& o : tried) same |= cv::norm(o.P.t - c.P.t) < 15 && cv::norm(o.P.R - c.P.R) < 0.1;
        if (same) continue;
        Vec3d r; cv::Rodrigues(c.P.R, r);
        Fit f = refine(gray, edges, K, dist, r, c.P.t, {12, 6, 3, 3});
        Pose P; cv::Rodrigues(f.r, P.R); P.t = f.t;
        c.s = f.inliers * score(smooth, gx, gy, edges, Km, P, c.c);
        tried.push_back(c); fits.push_back(f);
    }
    if (tried.empty()) return finish(Fit());
    size_t win = 0;
    for (size_t i = 1; i < tried.size(); i++) if (tried[i].s > tried[win].s) win = i;
    // The composite shows a smaller copy of the laptop on the screen: a good fit around the winner is the real one.
    for (size_t i = 0; i < tried.size(); i++)
    {
        std::vector<cv::Point2f> quad(tried[i].c, tried[i].c + 4);
        bool around = tried[i].s > .5 * tried[win].s;
        for (Point2d c : tried[win].c) around = around && cv::pointPolygonTest(quad, c, true) > 3;
        if (around) win = i;
    }
    info[3] = (float)tried[win].s;
    if (tried[win].s < 0.5) return finish(Fit());
    Fit last = follow(fits[win].r, fits[win].t);
    return finish(last.inliers >= fits[win].inliers ? last : fits[win]);
}
