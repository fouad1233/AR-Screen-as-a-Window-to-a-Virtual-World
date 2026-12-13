// Self-check for Assets/Scripts/KalmanFilter3D.cs, outside Unity (this folder is outside the Unity project).
// Run from unity/Screen-as-Window (expects: still jitter halves, moving error < 10 mm, PASS):
//   S=/Applications/Unity/Hub/Editor/6000.6.3f1/Unity.app/Contents/Resources/Scripting; T=$(mktemp -d)
//   $S/DotNetSdk/dotnet $S/DotNetSdk/sdk/8.0.318/Roslyn/bincore/csc.dll -nologo -noconfig -nostdlib -t:exe -out:$T/Test.dll \
//     -r:$S/NetStandard/ref/2.1.0/netstandard.dll -r:$S/Managed/UnityEngine/UnityEngine.CoreModule.dll \
//     Assets/Scripts/KalmanFilter3D.cs ../tests/KalmanFilterCheck.cs
//   cp $S/Managed/UnityEngine/UnityEngine.CoreModule.dll ../tests/KalmanFilterCheck.runtimeconfig.json $T/
//   mv $T/KalmanFilterCheck.runtimeconfig.json $T/Test.runtimeconfig.json; $S/DotNetSdk/dotnet $T/Test.dll
using System; using UnityEngine;
static class Test {
  static int Main() {
    var rng = new System.Random(1); var f = new KalmanFilter3D();
    double Noise(double s) { double u1 = 1 - rng.NextDouble(), u2 = rng.NextDouble(); return s * Math.Sqrt(-2 * Math.Log(u1)) * Math.Cos(2 * Math.PI * u2); }
    var sig = new Vector3(3, 3, 8); float dt = 1f / 60;
    // 1) eye still at (0, 0, 600): jitter must drop
    double rawSq = 0, filtSq = 0; int n = 0;
    for (int i = 0; i < 600; i++) {
      var m = new Vector3((float)Noise(3), (float)Noise(3), 600 + (float)Noise(8));
      var e = f.Update(m, dt, 1000, sig);
      if (i >= 120) { rawSq += (m - new Vector3(0, 0, 600)).sqrMagnitude; filtSq += (e - new Vector3(0, 0, 600)).sqrMagnitude; n++; }
    }
    double raw = Math.Sqrt(rawSq / n), filt = Math.Sqrt(filtSq / n);
    Console.WriteLine($"still: raw jitter {raw:F2} mm, filtered {filt:F2} mm");
    // 2) eye moving right at 200 mm/s: filter must follow (small lag)
    f.Reset(); double maxLag = 0;
    for (int i = 0; i < 600; i++) {
      float tx = 200f * i * dt;
      var e = f.Update(new Vector3(tx + (float)Noise(3), 0, 600), dt, 1000, sig);
      if (i >= 120) maxLag = Math.Max(maxLag, Math.Abs(e.x - tx));
    }
    Console.WriteLine($"moving 200 mm/s: max error after settling {maxLag:F2} mm");
    bool ok = filt < raw / 2 && maxLag < 10;
    Console.WriteLine(ok ? "PASS" : "FAIL"); return ok ? 0 : 1;
  }
}
