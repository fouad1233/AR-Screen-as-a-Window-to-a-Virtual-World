using UnityEngine;

// Constant-velocity Kalman filter for the eye position, one independent filter per axis.
// State per axis: [position p, velocity v]. Measurement: position only.
//   Predict:  p = p + v dt,   P = F P F^T + Q,   F = [[1, dt], [0, 1]]
//   Q (random acceleration with std sigmaA): q * [[dt^4/4, dt^3/2], [dt^3/2, dt^2]], q = sigmaA^2
//   Update:   K = P H^T / (H P H^T + R),  H = [1, 0],  R = sigmaM^2
// Smaller sigmaA = smoother but more lag; sigmaM = how noisy one PnP measurement is (mm).
public class KalmanFilter3D
{
    readonly Axis x = new Axis(), y = new Axis(), z = new Axis();

    // Feeds one measurement taken dt seconds after the previous one; returns the filtered position.
    public Vector3 Update(Vector3 measured, float dt, float sigmaA, Vector3 sigmaM)
    {
        return new Vector3(
            (float)x.Update(measured.x, dt, sigmaA, sigmaM.x),
            (float)y.Update(measured.y, dt, sigmaA, sigmaM.y),
            (float)z.Update(measured.z, dt, sigmaA, sigmaM.z));
    }

    public void Reset() { x.initialized = y.initialized = z.initialized = false; }

    class Axis
    {
        public bool initialized;
        double p, v, P00, P01, P11;  // state and its covariance (symmetric 2x2)

        public double Update(double measured, double dt, double sigmaA, double sigmaM)
        {
            double r = sigmaM * sigmaM;
            if (!initialized)
            {
                p = measured; v = 0;
                P00 = r; P01 = 0; P11 = 1e6;  // position as good as one measurement, velocity unknown
                initialized = true;
                return p;
            }

            // Predict
            double q = sigmaA * sigmaA, dt2 = dt * dt;
            p += v * dt;
            P00 += 2 * dt * P01 + dt2 * P11 + q * dt2 * dt2 / 4;
            P01 += dt * P11 + q * dt2 * dt / 2;
            P11 += q * dt2;

            // Update
            double s = P00 + r, k0 = P00 / s, k1 = P01 / s, innovation = measured - p;
            p += k0 * innovation;
            v += k1 * innovation;
            P11 -= k1 * P01;  // uses the old P01, so before the next two lines
            P01 *= 1 - k0;
            P00 *= 1 - k0;
            return p;
        }
    }
}
