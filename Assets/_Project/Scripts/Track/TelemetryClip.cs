using UnityEngine;

namespace GhostLap
{
    /// <summary>
    /// Physics-reconstructed lap telemetry, calibrated to the historical lap time
    /// (1990 Macau F3 pole 2:20.88 / fastest lap 2:20.81).
    /// Samples are uniform in time; s = arc length along the centerline.
    /// </summary>
    [CreateAssetMenu(fileName = "TelemetryClip", menuName = "GhostLap/Telemetry Clip")]
    public class TelemetryClip : ScriptableObject
    {
        public float dt = 0.1f;          // sample period
        public float lapTime = 140.81f;  // calibrated total lap seconds
        public float[] t, s, v, ax, ay;  // time, arc-length, speed m/s, longitudinal accel, lateral accel

        public float TotalTime => lapTime;

        public void Sample(float time, out float sOut, out float vOut, out float axOut, out float ayOut)
        {
            sOut = 0f; vOut = 0f; axOut = 0f; ayOut = 0f;
            if (t == null || t.Length < 2) return;
            float tt = Mathf.Clamp(time, 0f, lapTime);
            float f = tt / dt;
            int i = Mathf.Min((int)f, t.Length - 2);
            float frac = Mathf.Clamp01(f - i);
            sOut = Mathf.Lerp(s[i], s[i + 1], frac);
            vOut = Mathf.Lerp(v[i], v[i + 1], frac);
            axOut = Mathf.Lerp(ax[i], ax[i + 1], frac);
            ayOut = Mathf.Lerp(ay[i], ay[i + 1], frac);
        }

        /// <summary>Inverse mapping arc-length → first time the car reaches s (monotonic s). Binary search.</summary>
        public float TimeAtS(float sTarget)
        {
            if (s == null || s.Length < 2) return 0f;
            int lo = 0, hi = s.Length - 1;
            if (sTarget <= s[0]) return 0f;
            if (sTarget >= s[hi]) return lapTime;
            while (hi - lo > 1)
            {
                int mid = (lo + hi) >> 1;
                if (s[mid] < sTarget) lo = mid; else hi = mid;
            }
            float f = Mathf.Clamp01((sTarget - s[lo]) / Mathf.Max(1e-5f, s[hi] - s[lo]));
            return Mathf.Lerp(t[lo], t[hi], f);
        }
    }
}
