using UnityEngine;

namespace GhostLap
{
    /// <summary>
    /// Physics-reconstructed lap telemetry:
    /// curvature → corner-speed limits → forward accel / backward braking passes → time integrate,
    /// with binary-search calibration so the total lap time hits the historical target exactly.
    /// </summary>
    public static class TelemetryBuilder
    {
        public static TelemetryClip Build(TrackCenterline track, float targetLap,
            float vMax = 76.5f, float aLatMax = 21f, float aBrake = 25f,
            float powerOverMass = 205f, float aAccMax = 6.5f, float dt = 0.1f)
        {
            if (track == null || track.points == null || track.points.Length < 2)
            {
                Debug.LogError("[TelemetryBuilder] centerline missing or has fewer than 2 points; rebuild it with menu 01.");
                return null;
            }
            int n = track.Count;
            // Every pass below indexes curvature circularly with the point count, so a
            // mismatched array would throw or silently clip the speed profile.
            if (track.curvature == null || track.curvature.Length != n)
            {
                Debug.LogError($"[TelemetryBuilder] curvature length {(track.curvature == null ? 0 : track.curvature.Length)} != point count {n}; rebuild the centerline with menu 01.");
                return null;
            }
            float step = track.Step;
            float totalArc = track.totalLength;
            if (!(step > 0f) || !(totalArc > 0f))
            {
                Debug.LogError($"[TelemetryBuilder] invalid track step {step} / length {totalArc}; rebuild the centerline with menu 01.");
                return null;
            }
            float[] kAbs = new float[n];
            for (int i = 0; i < n; i++) kAbs[i] = Mathf.Abs(track.curvature[i]);
            // light curvature smoothing: snap noise must not throttle the speed profile
            var ks = new float[n];
            for (int i = 0; i < n; i++)
                ks[i] = 0.25f * kAbs[(i - 1 + n) % n] + 0.5f * kAbs[i] + 0.25f * kAbs[(i + 1) % n];
            kAbs = ks;

            float scLo = 0.55f, scHi = 1.6f;
            float bestT = -1f;
            float[] best = null;
            for (int iter = 0; iter < 34; iter++)
            {
                float sc = 0.5f * (scLo + scHi);
                float[] vlim = new float[n];
                for (int i = 0; i < n; i++)
                {
                    float corner = kAbs[i] > 1e-5f ? Mathf.Sqrt(aLatMax / kAbs[i]) : vMax * 1.2f;
                    vlim[i] = Mathf.Min(vMax * sc, corner * sc);
                }
                float[] v = Simulate(vlim, step, aBrake, powerOverMass, aAccMax);
                float total = LapSeconds(v, step);
                if (Mathf.Abs(total - targetLap) < Mathf.Abs(bestT - targetLap) || best == null)
                {
                    bestT = total;
                    best = v;
                }
                if (Mathf.Abs(total - targetLap) < 0.02f) break;
                if (total > targetLap) scLo = sc; else scHi = sc;   // too slow → raise the scale
            }

            return Resample(best, kAbs, step, dt, totalArc, bestT);
        }

        static float Accel(float v, float powerOverMass, float aAccMax)
            => Mathf.Min(aAccMax, powerOverMass / Mathf.Max(3f, v));

        static float[] Simulate(float[] vlim, float step, float aBrake, float pom, float aAccMax)
        {
            int n = vlim.Length;
            float[] v = (float[])vlim.Clone();
            for (int pass = 0; pass < 2; pass++)
            {
                for (int i = 0; i < n; i++)
                {
                    int j = (i + 1) % n;
                    float a = Accel(v[i], pom, aAccMax);
                    v[j] = Mathf.Min(v[j], Mathf.Sqrt(v[i] * v[i] + 2f * a * step));
                }
                for (int i = n - 1; i >= 0; i--)
                {
                    int j = (i + 1) % n;
                    v[i] = Mathf.Min(v[i], Mathf.Sqrt(v[j] * v[j] + 2f * aBrake * step));
                }
            }
            return v;
        }

        static float LapSeconds(float[] v, float step)
        {
            float t = 0f;
            for (int i = 0; i < v.Length; i++)
            {
                float avg = 0.5f * (v[i] + v[(i + 1) % v.Length]);
                if (avg < 0.5f) avg = 0.5f;
                t += step / avg;
            }
            return t;
        }

        static TelemetryClip Resample(float[] v, float[] kAbs, float step, float dt, float totalArc, float lapSeconds)
        {
            int n = v.Length;
            int count = Mathf.CeilToInt(lapSeconds / dt) + 1;
            var clip = ScriptableObject.CreateInstance<TelemetryClip>();
            clip.dt = dt;
            clip.lapTime = lapSeconds;
            clip.t = new float[count]; clip.s = new float[count];
            clip.v = new float[count]; clip.ax = new float[count]; clip.ay = new float[count];

            float s = 0f;
            int seg = 0;
            float tAcc = 0f;
            for (int i = 0; i < count; i++)
            {
                float tTarget = i * dt;
                // advance segments until tAcc + dtSeg > tTarget
                while (true)
                {
                    int j = (seg + 1) % n;
                    float avg = Mathf.Max(0.5f, (v[seg] + v[j]) * 0.5f);
                    float dtSeg = step / avg;
                    if (tAcc + dtSeg >= tTarget || seg >= n - 1) break;
                    tAcc += dtSeg;
                    s += step;
                    seg++;
                }
                int jn = (seg + 1) % n;
                float avgN = Mathf.Max(0.5f, (v[seg] + v[jn]) * 0.5f);
                float dtSegN = step / avgN;
                float f = Mathf.Clamp01((tTarget - tAcc) / Mathf.Max(1e-4f, dtSegN));
                float vNow = Mathf.Lerp(v[seg], v[jn], f);
                clip.t[i] = tTarget;
                clip.s[i] = Mathf.Min(s + f * step, totalArc);
                clip.v[i] = vNow;
                float axSeg = (v[jn] * v[jn] - v[seg] * v[seg]) / (2f * step);
                clip.ax[i] = axSeg;
                clip.ay[i] = vNow * vNow * kAbs[seg];
            }
            clip.s[count - 1] = totalArc;   // ensure exact coverage for TimeAtS
            return clip;
        }
    }
}
