using UnityEngine;

// Constant-velocity Kalman filter for the eye position, one independent filter per axis.
// State per axis: [position p, velocity v]. Measurement: position only.
//   Predict:  p = p + v dt,   P = F P F^T + Q,   F = [[1, dt], [0, 1]]
//   Q (random acceleration with std sigmaA): q * [[dt^4/4, dt^3/2], [dt^3/2, dt^2]], q = sigmaA^2
//   Update:   K = P H^T / S,  S = H P H^T + R = P00 + sigmaM^2,  H = [1, 0]
// Smaller sigmaA = smoother but more lag; sigmaM = how noisy one PnP measurement is (mm).
//
// Innovation gate (outlier rejection): d2 = sum over axes of innovation^2 / S is chi-square
// with 3 degrees of freedom for a good measurement; above `gate` the measurement is ignored
// (state only predicted). After maxRejected rejections in a row it is taken as real fast
// motion and the filter restarts from the measurement. gate <= 0 turns the gate off.
public class KalmanFilter3D
{
    readonly Axis x = new Axis(), y = new Axis(), z = new Axis();
    int rejectedInARow;

    public float LastGateDistance { get; private set; }  // d2 of the last measurement

    // Returns true if `measured` was used, false if the gate rejected it. `filtered` is the estimate either way.
    public bool Update(Vector3 measured, float dt, float sigmaA, Vector3 sigmaM, float gate, int maxRejected,
                       out Vector3 filtered)
    {
        bool accepted = true;
        if (!x.initialized)
        {
            x.Init(measured.x, sigmaM.x); y.Init(measured.y, sigmaM.y); z.Init(measured.z, sigmaM.z);
            LastGateDistance = 0;
        }
        else
        {
            x.Predict(dt, sigmaA); y.Predict(dt, sigmaA); z.Predict(dt, sigmaA);
            LastGateDistance = (float)(x.Gate(measured.x, sigmaM.x) + y.Gate(measured.y, sigmaM.y) + z.Gate(measured.z, sigmaM.z));
            bool outlier = gate > 0 && LastGateDistance > gate;
            if (outlier && ++rejectedInARow <= maxRejected) accepted = false;
            else if (outlier)
            {
                // Too many rejections: the eye really moved fast. Restart from here.
                x.Init(measured.x, sigmaM.x); y.Init(measured.y, sigmaM.y); z.Init(measured.z, sigmaM.z);
            }
            else
            {
                x.Correct(measured.x, sigmaM.x); y.Correct(measured.y, sigmaM.y); z.Correct(measured.z, sigmaM.z);
            }
        }
        if (accepted) rejectedInARow = 0;
        filtered = new Vector3((float)x.p, (float)y.p, (float)z.p);
        return accepted;
    }

    public void Reset() { x.initialized = y.initialized = z.initialized = false; rejectedInARow = 0; }

    class Axis
    {
        public bool initialized;
        public double p;
        double v, P00, P01, P11;  // velocity and the (symmetric 2x2) covariance

        public void Init(double measured, double sigmaM)
        {
            p = measured; v = 0;
            P00 = sigmaM * sigmaM; P01 = 0; P11 = 1e6;  // position as good as one measurement, velocity unknown
            initialized = true;
        }

        public void Predict(double dt, double sigmaA)
        {
            double q = sigmaA * sigmaA, dt2 = dt * dt;
            p += v * dt;
            P00 += 2 * dt * P01 + dt2 * P11 + q * dt2 * dt2 / 4;
            P01 += dt * P11 + q * dt2 * dt / 2;
            P11 += q * dt2;
        }

        // Normalized innovation squared: innovation^2 / S.
        public double Gate(double measured, double sigmaM)
        {
            double innovation = measured - p;
            return innovation * innovation / (P00 + sigmaM * sigmaM);
        }

        public void Correct(double measured, double sigmaM)
        {
            double s = P00 + sigmaM * sigmaM, k0 = P00 / s, k1 = P01 / s, innovation = measured - p;
            p += k0 * innovation;
            v += k1 * innovation;
            P11 -= k1 * P01;  // uses the old P01, so before the next two lines
            P01 *= 1 - k0;
            P00 *= 1 - k0;
        }
    }
}
