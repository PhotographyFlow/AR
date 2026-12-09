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
        bool _cockpitMode;

        public void SetCockpitMode(bool on)
        {
            _cockpitMode = on;
            if (source == null) return;
            source.spatialBlend = on ? 0f : 1f;
            if (on && source.clip != null && !source.isPlaying && gameObject.activeInHierarchy)
                source.Play();
        }

        // ---- Lightweight procedural UI SFX (no wav assets) ----
        const float UiVolume = 0.10f;
        const float HoverCooldown = 0.08f;
        const float HoverLength = 0.025f;   // 25 ms
        const float ClickLength = 0.055f;   // 55 ms
        const int UiSampleRate = 44100;

        static AudioClip hoverClip;
        static AudioClip clickClip;
        static AudioSource uiSource;
        static float lastHoverTime = -99f;

        /// <summary>Soft 880 Hz tick; rate-limited so repeated hovers stay quiet.</summary>
        public static void PlayUiHover()
        {
            if (!Application.isPlaying) return;
            if (Time.unscaledTime - lastHoverTime < HoverCooldown) return;
            lastHoverTime = Time.unscaledTime;
            if (hoverClip == null) hoverClip = BuildHoverClip();
            PlayUiClip(hoverClip);
        }

        /// <summary>Two-tone confirmation blip (1320 Hz into 660 Hz).</summary>
        public static void PlayUiClick()
        {
            if (!Application.isPlaying) return;
            if (clickClip == null) clickClip = BuildClickClip();
            PlayUiClip(clickClip);
        }

        static void PlayUiClip(AudioClip clip)
        {
            if (clip == null) return;
            try
            {
                if (uiSource == null) uiSource = CreateUiSource();
                if (uiSource == null) return;
                uiSource.PlayOneShot(clip, 1f);
            }
            catch { /* audio unavailable — stay silent */ }
        }

        static AudioSource CreateUiSource()
        {
            try
            {
                GameObject go = new GameObject("GhostUiAudio");
                go.hideFlags = HideFlags.HideInHierarchy;
                UnityEngine.Object.DontDestroyOnLoad(go);
                AudioSource src = go.AddComponent<AudioSource>();
                src.playOnAwake = false;
                src.loop = false;
                src.spatialBlend = 0f;      // 2D
                src.volume = UiVolume;
                return src;
            }
            catch { return null; }
        }

        static AudioClip BuildHoverClip()
        {
            try
            {
                int n = Mathf.Max(1, Mathf.RoundToInt(HoverLength * UiSampleRate));
                float[] data = new float[n];
                for (int i = 0; i < n; i++)
                {
                    float t = i / (float)UiSampleRate;
                    float u = i / (float)n;
                    float attack = Mathf.Clamp01(t / 0.001f);
                    float env = attack * (1f - u) * (1f - u);
                    data[i] = Mathf.Sin(2f * Mathf.PI * 880f * t) * env * 0.5f;
                }
                AudioClip clip = AudioClip.Create("GhostUiHover", n, 1, UiSampleRate, false);
                if (clip != null) clip.SetData(data, 0);
                return clip;
            }
            catch { return null; }
        }

        static AudioClip BuildClickClip()
        {
            try
            {
                int n = Mathf.Max(2, Mathf.RoundToInt(ClickLength * UiSampleRate));
                float[] data = new float[n];
                int mid = n / 2;
                for (int i = 0; i < n; i++)
                {
                    bool second = i >= mid;
                    int segStart = second ? mid : 0;
                    int segLen = second ? n - mid : mid;
                    int local = i - segStart;
                    float t = local / (float)UiSampleRate;
                    float u = segLen > 0 ? local / (float)segLen : 1f;
                    float freq = second ? 660f : 1320f;
                    float attack = Mathf.Clamp01(t / 0.001f);
                    float env = attack * (1f - u) * (1f - u);
                    data[i] = Mathf.Sin(2f * Mathf.PI * freq * t) * env * 0.45f;
                }
                AudioClip clip = AudioClip.Create("GhostUiClick", n, 1, UiSampleRate, false);
                if (clip != null) clip.SetData(data, 0);
                return clip;
            }
            catch { return null; }
        }

        void OnEnable()
        {
            if (source != null && source.clip != null && !source.isPlaying)
                source.Play();
        }

        void Start()
        {
            if (source == null) source = gameObject.AddComponent<AudioSource>();
            source.playOnAwake = false;
            source.loop = true;
            source.spatialBlend = _cockpitMode ? 0f : 1f;
            source.rolloffMode = AudioRolloffMode.Linear;
            source.maxDistance = 120f;
            source.minDistance = 4f;
            source.volume = 0f;
            if (source.clip != null) source.Play();
        }

        void Update()
        {
            if (car == null || source == null) return;
            if (car.gameObject.activeInHierarchy && source.clip != null && !source.isPlaying)
                source.Play();

            float volCap = _cockpitMode ? Mathf.Clamp(maxVolume * 1.65f, 0.75f, 0.95f) : maxVolume;
            float speedNorm = car.gameObject.activeInHierarchy
                ? (_cockpitMode ? Mathf.Clamp01(0.32f + Mathf.Abs(car.speed) / 55f) : Mathf.Clamp01(Mathf.Abs(car.speed) / 40f))
                : 0f;
            float target = car.gameObject.activeInHierarchy ? speedNorm * volCap : 0f;
            source.volume = Mathf.MoveTowards(source.volume, target, Time.deltaTime * (_cockpitMode ? 2.5f : 0.8f));

            float pBase = _cockpitMode ? 0.80f : basePitch;
            float pScale = _cockpitMode ? 0.016f : pitchPerSpeed;
            source.pitch = Mathf.Clamp(pBase + car.speed * pScale, _cockpitMode ? 0.75f : 0.6f, _cockpitMode ? 2.35f : 2.2f);
        }
    }
}
