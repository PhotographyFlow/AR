using UnityEngine;

namespace GhostLap
{
    /// <summary>Drives a hologram ghost car along the centerline by telemetry time. Also emits state for HUD.</summary>
    public class GhostCar : MonoBehaviour
    {
        public TrackCenterline track;
        public TelemetryClip clip;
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
            Vector3 p = track.GetPosition(arcS);
            Vector3 tan = track.GetTangent(arcS);
            transform.position = p + Vector3.up * rideHeight;
            if (tan.sqrMagnitude > 0.001f)
                transform.rotation = Quaternion.LookRotation(tan, Vector3.up);
        }

        public float SpeedKmh => speed * 3.6f;
    }
}
