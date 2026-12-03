using UnityEngine;

namespace GhostLap
{
    /// <summary>Drives a hologram ghost car along the centerline by telemetry time. Also emits state for HUD.</summary>
    public class GhostCar : MonoBehaviour
    {
        public TrackCenterline track;
        public TelemetryClip clip;
        [Tooltip("Transform the track coordinates are expressed in (the diorama root). null = world.")]
        public Transform trackRoot;
        [Tooltip("Extra height above the road surface (m).")]
        public float rideHeight = 0.35f;
        [Tooltip("Exponential smoothing time for the ground attitude (s). Lower = snappier; 0.08 damps tangent jitter.")]
        public float attitudeSmoothTime = 0.08f;
        [Tooltip("Half the car body width (m); lateral offsets are clamped this far inside the guardrails.")]
        public float halfCarWidth = 0.9f;   // real prefab body is 1.798 m wide (Main.unity still serializes 1.1)
        [HideInInspector] public float time;
        [HideInInspector] public float speed;     // m/s
        [HideInInspector] public float ax, ay;    // accelerations
        [HideInInspector] public float arcS;

        public bool Playing { get; set; } = true;
        public float TimeScale { get; set; } = 1f;

        void Update()
        {
            if (!Playing || clip == null || track == null) return;
            time += Time.deltaTime * TimeScale;
            if (time > clip.TotalTime) time = Mathf.Repeat(time, clip.TotalTime);
            SetTime(time);
        }

        public void SetTime(float t)
        {
            time = t;
            if (clip == null || track == null) return;
            clip.Sample(t, out arcS, out speed, out ax, out ay);
            PlaceAtArc(arcS);
        }

        /// <summary>Place the car on the racing line (lateral offset 0).</summary>
        public void PlaceAtArc(float s) => PlaceAtArc(s, 0f);

        /// <summary>Place the car at arc s with a RIGHT-positive lateral offset (driver's
        /// right = +right = the +wallRight side; negative = driver's left). Thin wrapper over
        /// PlaceAtArc, which is left-positive: it negates and applies the same wall clamp.</summary>
        public void PlaceAtArcRight(float s, float rightOffsetMeters) => PlaceAtArc(s, -rightOffsetMeters);

        /// <summary>Theater placement: the caller already clamps the whole oriented body against
        /// the RENDERED barrier (which can differ from the raw AC width array), so skip the
        /// legacy half-width clamp here. Without this, a car on the visual right-wall side would
        /// be pulled back to the mirrored raw wall and never reach the barrier.</summary>
        public void PlaceAtArcRightNoClamp(float s, float rightOffsetMeters) => PlaceAtArc(s, -rightOffsetMeters, false);

        /// <summary>Place the car at arc s with a lateral offset in meters.
        /// Positive = left of travel, negative = right (same convention as wallLeft/wallRight).
        /// The offset is clamped so the car body stays inside the sampled guardrails.</summary>
        public void PlaceAtArc(float s, float lateralMeters) => PlaceAtArc(s, lateralMeters, true);

        void PlaceAtArc(float s, float lateralMeters, bool clampToRawWalls)
        {
            if (track == null || track.totalLength <= 0f) return;
            arcS = Mathf.Repeat(s, track.totalLength);
            Vector3 p = track.GetPosition(arcS);
            Vector3 tan = track.GetTangent(arcS);
            bool hasTan = tan.sqrMagnitude > 0.001f;
            if (hasTan) tan.Normalize();

            float lat = 0f;
            if (hasTan && clampToRawWalls)
            {
                // wall distances are measured from the racing line; keep half a car inside
                track.SampleWidths(arcS, out float wl, out float wr);
                if (float.IsNaN(wl) || float.IsInfinity(wl)) wl = 4.5f;
                if (float.IsNaN(wr) || float.IsInfinity(wr)) wr = 4.5f;
                float maxLeft = Mathf.Max(0f, wl - halfCarWidth);
                float maxRight = Mathf.Max(0f, wr - halfCarWidth);
                lat = Mathf.Clamp(lateralMeters, -maxRight, maxLeft);
            }
            else if (hasTan)
            {
                lat = lateralMeters;
            }

            Vector3 local = p + Vector3.up * rideHeight;
            if (hasTan)
            {
                // Cross(up, tan) = right of travel, so negate it for the left-positive convention.
                Vector3 leftDir = -Vector3.Cross(Vector3.up, tan);
                if (leftDir.sqrMagnitude > 1e-6f)
                    local += leftDir.normalized * lat;

                Quaternion targetLocal = Quaternion.LookRotation(tan, Vector3.up);
                float k = 1f - Mathf.Exp(-Time.deltaTime / Mathf.Max(0.01f, attitudeSmoothTime));
                transform.localRotation = Quaternion.Slerp(transform.localRotation, ToCarLocalRotation(targetLocal), k);
            }
            // degenerate tangent: keep the previous rotation, still move along the track
            transform.position = trackRoot != null ? trackRoot.TransformPoint(local) : local;
        }

        /// <summary>Snap the ground attitude to the current arc without smoothing.
        /// Timeline scrubs / hard cuts must not glide the rotation there over several frames.</summary>
        public void SnapAttitude()
        {
            if (track == null || track.totalLength <= 0f) return;
            Vector3 tan = track.GetTangent(arcS);
            if (tan.sqrMagnitude <= 0.001f) return;
            transform.localRotation = ToCarLocalRotation(Quaternion.LookRotation(tan.normalized, Vector3.up));
        }

        /// <summary>Track-space attitude → this transform's local rotation, routed through
        /// trackRoot without applying the parent rotation twice.</summary>
        Quaternion ToCarLocalRotation(Quaternion targetTrackLocal)
        {
            Quaternion world = trackRoot != null ? trackRoot.rotation * targetTrackLocal : targetTrackLocal;
            Transform parent = transform.parent;
            return parent != null ? Quaternion.Inverse(parent.rotation) * world : world;
        }

        public float SpeedKmh => speed * 3.6f;
    }
}
