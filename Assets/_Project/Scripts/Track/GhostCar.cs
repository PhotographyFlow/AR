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

        /// <summary>Place the car at an arc position (track space → world via trackRoot).</summary>
        public void PlaceAtArc(float s)
        {
            arcS = Mathf.Repeat(s, track.totalLength);
            Vector3 p = track.GetPosition(arcS);
            Vector3 tan = track.GetTangent(arcS);
            Vector3 world = trackRoot != null ? trackRoot.TransformPoint(p + Vector3.up * rideHeight) : p + Vector3.up * rideHeight;
            transform.position = world;
            if (tan.sqrMagnitude > 0.001f)
            {
                Quaternion rot = Quaternion.LookRotation(tan, Vector3.up);
                transform.rotation = trackRoot != null ? trackRoot.rotation * rot : rot;
            }
        }

        public float SpeedKmh => speed * 3.6f;
    }
}
