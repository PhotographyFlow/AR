using UnityEngine;

namespace GhostLap
{
    /// <summary>Uniform arc-length sampled Guia circuit centerline (closed loop), Unity world space with baked elevation.</summary>
    [CreateAssetMenu(fileName = "TrackCenterline", menuName = "GhostLap/Track Centerline")]
    public class TrackCenterline : ScriptableObject
    {
        public Vector3[] points;        // uniform step along arc, closed loop (points[n] ≈ points[0] shape)
        public float totalLength = 6120f;
        public float[] curvature;       // signed 1/m, + = left turn
        public int[] cornerIndices;     // apex point index per named corner (hotspot anchor)
        public string[] cornerIds;
        public int startFinishIndex;    // point index of start/finish line

        // AC fast_lane.ai widths: metres from the racing line to the left/right barrier along the
        // travel direction. Optional — null/empty on FBX-built data (SampleWidths falls back to 4.5 m).
        public float[] wallLeft;        // + = metres to the LEFT barrier (left axis = -cross(up, tangent))
        public float[] wallRight;       // + = metres to the RIGHT barrier
        public float[] refSpeed;        // m/s reference speed profile (optional; not used for sampling)

        public float Step => points != null && points.Length > 1 ? totalLength / points.Length : 1f;
        public int Count => points != null ? points.Length : 0;

        public Vector3 GetPosition(float s)
        {
            if (points == null || points.Length < 2) return Vector3.zero;
            int n = points.Length;
            float u = Mathf.Repeat(s / totalLength, 1f) * n;
            int i = Mathf.Min((int)u, n - 1);
            float f = u - i;
            return Vector3.Lerp(points[i], points[(i + 1) % n], f);
        }

        /// <summary>Alias for GetPosition (uniform-index sampling) — kept for newer call sites.</summary>
        public Vector3 Sample(float s) => GetPosition(s);

        /// <summary>Smoothed central-difference tangent over ±ds (ds = max(0.4 m, Step/2)), so dense
        /// resampled data doesn't inherit per-point jitter. Y is preserved (cars need pitch).
        /// Degenerates to the per-segment forward difference (then Vector3.forward).</summary>
        public Vector3 GetTangent(float s)
        {
            if (points == null || points.Length < 2) return Vector3.forward;
            if (totalLength > 0f)
            {
                float ds = Mathf.Max(0.4f, Step * 0.5f);
                Vector3 d = GetPosition(s + ds) - GetPosition(s - ds);
                if (d.sqrMagnitude > 1e-8f) return d.normalized;
            }
            // Degenerate (zero total length or coincident window): original per-segment forward difference.
            int n = points.Length;
            float u = totalLength > 0f ? Mathf.Repeat(s / totalLength, 1f) * n : 0f;
            int i = Mathf.Min((int)u, n - 1);
            Vector3 fwd = points[(i + 1) % n] - points[i];
            return fwd.sqrMagnitude > 1e-8f ? fwd.normalized : Vector3.forward;
        }

        /// <summary>Interpolated barrier distances at arc s, using the same index mapping as GetPosition
        /// (u = Repeat(s/totalLength,1)*n with linear interpolation). Either array missing / not matching
        /// points.Length, or a non-positive totalLength, falls back to 4.5 m on BOTH sides (old ribbon
        /// offset). Per-sample NaN/negative values clamp to 0; a genuine 0 stays 0 (never re-fallback).</summary>
        public void SampleWidths(float s, out float leftWidth, out float rightWidth)
        {
            const float Fallback = 4.5f;
            leftWidth = Fallback;
            rightWidth = Fallback;
            if (points == null || points.Length < 2 || totalLength <= 0f) return;
            if (float.IsNaN(s) || float.IsInfinity(s)) return;

            int n = points.Length;
            if (wallLeft == null || wallRight == null || wallLeft.Length != n || wallRight.Length != n) return;

            float u = Mathf.Repeat(s / totalLength, 1f) * n;
            int i = Mathf.Min((int)u, n - 1);
            float f = Mathf.Clamp01(u - i);
            int j = (i + 1) % n;
            leftWidth = Mathf.Lerp(CleanWidth(wallLeft[i]), CleanWidth(wallLeft[j]), f);
            rightWidth = Mathf.Lerp(CleanWidth(wallRight[i]), CleanWidth(wallRight[j]), f);
        }

        static float CleanWidth(float w) => float.IsNaN(w) || float.IsInfinity(w) ? 0f : Mathf.Max(0f, w);

        public float GetCurvature(float s)
        {
            if (curvature == null || curvature.Length == 0) return 0f;
            int n = curvature.Length;
            int i = Mathf.Min((int)(Mathf.Repeat(s / totalLength, 1f) * n), n - 1);
            return curvature[i];
        }

        public Vector3 GetCornerPosition(int cornerIdx)
        {
            if (cornerIndices == null || cornerIdx < 0 || cornerIdx >= cornerIndices.Length) return Vector3.zero;
            return points[cornerIndices[cornerIdx]];
        }

        public Vector3 GetCornerTangent(int cornerIdx)
        {
            if (cornerIndices == null || cornerIdx < 0 || cornerIdx >= cornerIndices.Length) return Vector3.forward;
            int i = cornerIndices[cornerIdx];
            return (points[(i + 1) % points.Length] - points[i]).normalized;
        }

        /// <summary>Arc length at point index.</summary>
        public float ArcAt(int idx) => (idx % Count) * Step;
    }
}
