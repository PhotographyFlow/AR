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

        public Vector3 GetTangent(float s)
        {
            if (points == null || points.Length < 2) return Vector3.forward;
            int n = points.Length;
            float u = Mathf.Repeat(s / totalLength, 1f) * n;
            int i = Mathf.Min((int)u, n - 1);
            return (points[(i + 1) % n] - points[i]).normalized;
        }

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
