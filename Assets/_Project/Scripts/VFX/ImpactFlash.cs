using UnityEngine;

namespace GhostLap
{
    /// <summary>
    /// Contact VFX for the Lisboa hit: a short, restrained metal-scrape spark burst with a
    /// minimal hot core and a weak, short-range light pulse. The wall dust/debris in
    /// CarDamageVisual is the dominant crash visual; this component stays deliberately small.
    ///
    /// The theater drives this from the master timeline instead of one-shot firing: Burst()
    /// plays the hit on the frame the timeline crosses the contact, SetPose() writes position +
    /// intensity every frame (so a Beat E scrub maps exactly onto playback), and ResetFlash()
    /// clears particles and light when the timeline is rewound before the impact.
    ///
    /// Only GhostLap/NeonRibbon is used: it is referenced by scene materials, so it survives
    /// build stripping (Particles/Standard Unlit would be stripped from a player build).
    /// </summary>
    public class ImpactFlash : MonoBehaviour
    {
        [Header("Metal sparks (one-shot burst)")]
        [Tooltip("Restrained scrape: capped at 48 sparks at Awake so the scene's old 240 value " +
                 "cannot turn the contact into a firework.")]
        public int sparkCount = 40;
        [Header("Hot core flash (one-shot burst)")]
        [Tooltip("No/very small core: capped at 2 particles at Awake, ~0.1 s lifetime.")]
        public int coreCount = 1;
        [Header("Point light pulse")]
        [Tooltip("Weak scrape glow: capped at 1.2 at Awake.")]
        public float lightIntensity = 1.0f;
        [Tooltip("Short range so the barrier dust, not a point light, lights the scene: capped at 4 m.")]
        public float lightRange = 3.5f;
        [Tooltip("Real-time decay of the light when Fire()/Burst() is not re-driven each frame (s).")]
        public float lightDecaySeconds = 0.18f;

        ParticleSystem sparks, core;
        Light pointLight;
        float lightLevel;   // 0..1, driven by SetPose/Burst

        void Awake()
        {
            // Main.unity still serializes the old 240-spark / 9-intensity / 14 m values. Clamp
            // them here so the restrained look wins without touching the scene.
            sparkCount = Mathf.Clamp(sparkCount, 20, 48);
            coreCount = Mathf.Clamp(coreCount, 1, 2);
            lightIntensity = Mathf.Clamp(lightIntensity, 0f, 1.2f);
            lightRange = Mathf.Clamp(lightRange, 0.5f, 4f);
            lightDecaySeconds = Mathf.Clamp(lightDecaySeconds, 0.05f, 0.4f);

            var sparkMat = MakeMaterial(new Color(1f, 0.86f, 0.66f, 1f), 2.2f, 2.6f);
            var coreMat = MakeMaterial(new Color(1f, 0.96f, 0.86f, 1f), 2.6f, 0.6f);

            sparks = BuildSparks(sparkMat);
            core = BuildCore(coreMat);

            var lightGo = new GameObject("FlashLight");
            lightGo.transform.SetParent(transform, false);
            pointLight = lightGo.AddComponent<Light>();
            pointLight.type = LightType.Point;
            pointLight.color = new Color(1f, 0.88f, 0.72f);
            pointLight.range = lightRange;
            pointLight.intensity = 0f;
            pointLight.shadows = LightShadows.None;
            pointLight.renderMode = LightRenderMode.Auto;

            ResetFlash();
        }

        void Update()
        {
            // Fire()/Burst() are allowed to stand alone: without SetPose re-driving the light each
            // frame the pulse fades out here in real time. While the theater scrubs, SetPose runs
            // after Update, so the pose value always wins for rendering.
            if (pointLight == null || lightLevel <= 0f) return;
            lightLevel = Mathf.Max(0f, lightLevel - Time.deltaTime / Mathf.Max(0.01f, lightDecaySeconds));
            pointLight.intensity = lightIntensity * lightLevel;
        }

        ParticleSystem BuildSparks(Material mat)
        {
            var ps = CreateSystem("Sparks");
            var main = ps.main;
            main.duration = 0.5f;
            main.startLifetime = new ParticleSystem.MinMaxCurve(0.18f, 0.45f); // restrained scrape
            main.startSpeed = new ParticleSystem.MinMaxCurve(3f, 9f);
            main.startSize = new ParticleSystem.MinMaxCurve(0.02f, 0.06f);
            main.startColor = new ParticleSystem.MinMaxGradient(
                new Color(1f, 0.94f, 0.80f), new Color(1f, 0.55f, 0.22f));
            main.gravityModifier = 1.25f;
            main.maxParticles = 128;

            int n = Mathf.Clamp(sparkCount, 1, 48);
            var em = ps.emission;
            em.rateOverTime = 0f;
            em.SetBursts(new[]
            {
                new ParticleSystem.Burst(0f, (short)n),
                new ParticleSystem.Burst(0.06f, (short)Mathf.Max(1, Mathf.RoundToInt(n * 0.20f)))
            });

            var shape = ps.shape;
            shape.shapeType = ParticleSystemShapeType.Cone;
            shape.angle = 58f;
            shape.radius = 0.22f;

            var r = ps.GetComponent<ParticleSystemRenderer>();
            if (mat != null) r.sharedMaterial = mat;
            // Stretched billboards read as fast metal sparks; the NeonRibbon shader fades once
            // across the quad (it ignores per-particle vertex colour), so keep them thin.
            r.renderMode = ParticleSystemRenderMode.Stretch;
            r.velocityScale = 0.05f;
            r.lengthScale = 1.9f;
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            r.receiveShadows = false;
            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            return ps;
        }

        ParticleSystem BuildCore(Material mat)
        {
            var ps = CreateSystem("Core");
            var main = ps.main;
            main.duration = 0.2f;
            main.startLifetime = new ParticleSystem.MinMaxCurve(0.06f, 0.12f);
            main.startSpeed = new ParticleSystem.MinMaxCurve(0f, 1.2f);
            main.startSize = new ParticleSystem.MinMaxCurve(0.25f, 0.50f);
            main.startColor = new ParticleSystem.MinMaxGradient(
                new Color(1f, 1f, 1f), new Color(1f, 0.80f, 0.50f));
            main.gravityModifier = 0f;
            main.maxParticles = 8;

            int count = Mathf.Clamp(coreCount, 1, 2);
            var em = ps.emission;
            em.rateOverTime = 0f;
            em.SetBursts(new[] { new ParticleSystem.Burst(0f, (short)count) });

            var shape = ps.shape;
            shape.shapeType = ParticleSystemShapeType.Sphere;
            shape.radius = 0.25f;

            var r = ps.GetComponent<ParticleSystemRenderer>();
            if (mat != null) r.sharedMaterial = mat;
            r.renderMode = ParticleSystemRenderMode.Billboard;
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            r.receiveShadows = false;
            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            return ps;
        }

        /// <summary>Child system with the defaults every burst needs (no auto-play, no loop,
        /// world-space simulation, rate-over-time 0 so only the bursts emit).</summary>
        ParticleSystem CreateSystem(string name)
        {
            var go = new GameObject(name);
            go.transform.SetParent(transform, false);
            var ps = go.AddComponent<ParticleSystem>();
            // A freshly added ParticleSystem starts playing; Unity rejects main.duration changes
            // while it plays, so stop it before configuring.
            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);

            var main = ps.main;
            main.playOnAwake = false;
            main.loop = false;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            var em = ps.emission;
            em.enabled = true;
            return ps;
        }

        static Material MakeMaterial(Color color, float intensity, float flow)
        {
            var shader = Shader.Find("GhostLap/NeonRibbon");
            if (shader == null)
            {
                Debug.LogWarning("[ImpactFlash] GhostLap/NeonRibbon missing — sparks keep the default particle material.");
                return null;
            }
            var mat = new Material(shader);
            mat.SetColor("_Color", color);
            mat.SetFloat("_Intensity", intensity);
            mat.SetFloat("_FlowSpeed", flow);
            mat.SetFloat("_Softness", 0.6f);
            mat.SetFloat("_Fade", 1f);
            return mat;
        }

        /// <summary>Legacy one-shot entry (kept for call sites outside the theater).</summary>
        public void Fire()
        {
            Burst(transform.position, 1f);
        }

        /// <summary>One-shot entry with an explicit world position + intensity.</summary>
        public void Fire(Vector3 worldPos, float intensity = 1f)
        {
            Burst(worldPos, intensity);
        }

        /// <summary>Play the metal-spark burst and the hot core flash here, at this intensity.</summary>
        public void Burst(Vector3 worldPos, float intensity = 1f)
        {
            SetPose(worldPos, intensity);
            Play(sparks);
            Play(core);
        }

        /// <summary>Timeline pose: position the effect and set the flash level, WITHOUT restarting
        /// the particles. Called every theater frame so the Beat E scrub maps 1:1 onto playback.
        /// intensity 0 also releases the light, so rewinding below the contact goes fully dark.</summary>
        public void SetPose(Vector3 worldPos, float intensity)
        {
            transform.position = worldPos;
            float i = float.IsNaN(intensity) || float.IsInfinity(intensity) ? 0f : Mathf.Clamp01(intensity);
            lightLevel = i;
            if (pointLight != null) pointLight.intensity = lightIntensity * i;
        }

        /// <summary>Timeline rewind hook: clear live sparks + core and release the light.</summary>
        public void ResetFlash()
        {
            lightLevel = 0f;
            if (pointLight != null) pointLight.intensity = 0f;
            Stop(sparks);
            Stop(core);
        }

        static void Play(ParticleSystem ps)
        {
            if (ps == null) return;
            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            ps.Play(true);
        }

        static void Stop(ParticleSystem ps)
        {
            if (ps == null) return;
            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            ps.Clear(true);
        }
    }
}
