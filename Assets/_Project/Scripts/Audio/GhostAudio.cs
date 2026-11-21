using UnityEngine;

namespace GhostLap
{
    /// <summary>Looping engine sound on a ghost car; pitch follows speed. Requires the engine clip wired by the scene builder.</summary>
    public class GhostAudio : MonoBehaviour
    {
        public AudioSource source;
        public GhostCar car;
        public float basePitch = 0.75f;
        public float pitchPerSpeed = 0.012f;   // per m/s
        public float maxVolume = 0.55f;

        void Start()
        {
            if (source == null) source = gameObject.AddComponent<AudioSource>();
            source.playOnAwake = false;
            source.loop = true;
            source.spatialBlend = 1f;      // 3D
            source.rolloffMode = AudioRolloffMode.Linear;
            source.maxDistance = 120f;
            source.minDistance = 4f;
            source.volume = 0f;
            if (source.clip != null) source.Play();
        }

        void Update()
        {
            if (car == null || source == null) return;
            float target = car.gameObject.activeInHierarchy ? Mathf.Clamp01(Mathf.Abs(car.speed) / 40f) * maxVolume : 0f;
            source.volume = Mathf.MoveTowards(source.volume, target, Time.deltaTime * 0.8f);
            source.pitch = Mathf.Clamp(basePitch + car.speed * pitchPerSpeed, 0.6f, 2.2f);
        }
    }
}
