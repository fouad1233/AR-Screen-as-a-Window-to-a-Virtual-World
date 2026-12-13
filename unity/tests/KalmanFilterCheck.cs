// Self-check for Assets/Scripts/KalmanFilter3D.cs, outside Unity (this folder is outside the Unity project).
// Run from unity/Screen-as-Window (expects PASS):
//   S=/Applications/Unity/Hub/Editor/6000.6.3f1/Unity.app/Contents/Resources/Scripting; T=$(mktemp -d)
//   $S/DotNetSdk/dotnet $S/DotNetSdk/sdk/8.0.318/Roslyn/bincore/csc.dll -nologo -noconfig -nostdlib -t:exe -out:$T/Test.dll \
//     -r:$S/NetStandard/ref/2.1.0/netstandard.dll -r:$S/Managed/UnityEngine/UnityEngine.CoreModule.dll \
//     Assets/Scripts/KalmanFilter3D.cs ../tests/KalmanFilterCheck.cs
//   cp $S/Managed/UnityEngine/UnityEngine.CoreModule.dll ../tests/KalmanFilterCheck.runtimeconfig.json $T/
//   mv $T/KalmanFilterCheck.runtimeconfig.json $T/Test.runtimeconfig.json; $S/DotNetSdk/dotnet $T/Test.dll
using System; using UnityEngine;
static class Test {
  const float SigmaA = 1000, Gate = 16; const int MaxRejected = 10;
  static int Main() {
    var rng = new System.Random(1); var f = new KalmanFilter3D();
    double Noise(double s) { double u1 = 1 - rng.NextDouble(), u2 = rng.NextDouble(); return s * Math.Sqrt(-2 * Math.Log(u1)) * Math.Cos(2 * Math.PI * u2); }
    var sig = new Vector3(3, 3, 8); float dt = 1f / 60; var eye = new Vector3(0, 0, 600);
    Vector3 Meas(Vector3 truth) => truth + new Vector3((float)Noise(3), (float)Noise(3), (float)Noise(8));
    bool ok = true;

    // 1) eye still: jitter must drop
    double rawSq = 0, filtSq = 0; int n = 0;
    for (int i = 0; i < 600; i++) {
      var m = Meas(eye); f.Update(m, dt, SigmaA, sig, Gate, MaxRejected, out var e);
      if (i >= 120) { rawSq += (m - eye).sqrMagnitude; filtSq += (e - eye).sqrMagnitude; n++; }
    }
    double raw = Math.Sqrt(rawSq / n), filt = Math.Sqrt(filtSq / n);
    Console.WriteLine($"still: raw jitter {raw:F2} mm, filtered {filt:F2} mm"); ok &= filt < raw / 2;

    // 2) moving right at 200 mm/s: filter must follow
    f.Reset(); double maxErr = 0;
    for (int i = 0; i < 600; i++) {
      var truth = new Vector3(200f * i * dt, 0, 600); f.Update(Meas(truth), dt, SigmaA, sig, Gate, MaxRejected, out var e);
      if (i >= 120) maxErr = Math.Max(maxErr, Math.Abs(e.x - truth.x));  // lag along the motion
    }
    Console.WriteLine($"moving 200 mm/s: max x error (lag) {maxErr:F2} mm"); ok &= maxErr < 10;

    // 3) eye still with a 150 mm one-frame spike every 50 frames: spikes rejected, estimate stays put
    f.Reset(); int rejected = 0; maxErr = 0;
    for (int i = 0; i < 600; i++) {
      var m = i > 0 && i % 50 == 0 ? eye + new Vector3(150, -80, 200) : Meas(eye);
      if (!f.Update(m, dt, SigmaA, sig, Gate, MaxRejected, out var e)) rejected++;
      if (i >= 60) maxErr = Math.Max(maxErr, (e - eye).magnitude);
    }
    Console.WriteLine($"spikes: rejected {rejected} of 11 spikes (plus noise), max error {maxErr:F2} mm"); ok &= rejected >= 11 && rejected < 20 && maxErr < 15;

    // 4) real jump of 200 mm (e.g. tracking regained elsewhere): filter must follow within ~MaxRejected+ frames
    f.Reset(); int settled = -1;
    for (int i = 0; i < 300; i++) {
      var truth = i < 100 ? eye : eye + new Vector3(200, 0, 0); f.Update(Meas(truth), dt, SigmaA, sig, Gate, MaxRejected, out var e);
      if (i >= 100 && settled < 0 && (e - truth).magnitude < 10) settled = i - 100;
    }
    Console.WriteLine($"200 mm jump: back within 10 mm after {settled} frames"); ok &= settled >= 0 && settled <= MaxRejected + 5;

    Console.WriteLine(ok ? "PASS" : "FAIL"); return ok ? 0 : 1;
  }
}
