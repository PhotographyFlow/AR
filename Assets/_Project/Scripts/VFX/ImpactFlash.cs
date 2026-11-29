using UnityEngine;

namespace GhostLap
{
    /// <summary>One-shot additive spark burst for the 1990 contact moment.</summary>
    public class ImpactFlash : MonoBehaviour
    {
        public float burstSize = 60;

        void Awake()
        {
            var ps = gameObject.AddComponent<ParticleSystem>();

            // A freshly added ParticleSystem starts playing; Unity rejects
            // main.duration changes while it plays, so stop it first.
            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);

            var main = ps.main;
            main.playOnAwake = false;
            main.duration = 0.4f;
            main.loop = false;
            main.startLifetime = new ParticleSystem.MinMaxCurve(0.35f, 0.9f);
            main.startSpeed = new ParticleSystem.MinMaxCurve(6f, 18f);
            main.startSize = new ParticleSystem.MinMaxCurve(0.12f, 0.45f);
            main.startColor = new ParticleSystem.MinMaxGradient(new Color(1f, 0.85f, 0.4f), new Color(1f, 0.4f, 0.15f));
            main.gravityModifier = 0.6f;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            var emission = ps.emission;
            emission.rateOverTime = 0f;
            emission.SetBursts(new[] { new ParticleSystem.Burst(0f, (short)burstSize) });
            var shape = ps.shape;
            shape.shapeType = ParticleSystemShapeType.Cone;
            shape.angle = 55f;
            shape.radius = 0.4f;
            var col = ps.colorOverLifetime;
            col.enabled = true;
            var grad = new Gradient();
            grad.SetKeys(
                new[]
                {
                    new GradientColorKey(new Color(1f, 1f, 0.9f), 0f),
                    new GradientColorKey(new Color(1f, 0.6f, 0.2f), 0.4f),
                    new GradientColorKey(new Color(0.4f, 0.1f, 0.05f), 1f)
                },
                new[]
                {
                    new GradientAlphaKey(1f, 0f),
                    new GradientAlphaKey(0.9f, 0.4f),
                    new GradientAlphaKey(0f, 1f)
                });
            col.color = new ParticleSystem.MinMaxGradient(grad);
            var r = ps.GetComponent<ParticleSystemRenderer>();
            // GhostLap/NeonRibbon is referenced by scene materials, so it survives
            // build stripping (unlike Particles/Standard Unlit).
            var mat = new Material(Shader.Find("GhostLap/NeonRibbon"));
            mat.SetColor("_Color", new Color(1f, 0.7f, 0.35f, 1f));
            mat.SetFloat("_Intensity", 2.2f);
            mat.SetFloat("_FlowSpeed", 1.6f);
            mat.SetFloat("_Softness", 0.6f);
            mat.SetFloat("_Fade", 1f);
            r.material = mat;
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;

            emission.enabled = false;
            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
        }

        /// <summary>Timeline rewind hook: clear live sparks and stop emitting.</summary>
        public void ResetFlash()
        {
            var ps = GetComponent<ParticleSystem>();
            if (ps == null) return;
            var em = ps.emission;
            em.enabled = false;
            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            ps.Clear(true);
        }

        public void Fire()
        {
            var ps = GetComponent<ParticleSystem>();
            var em = ps.emission;
            em.enabled = true;
            ps.Simulate(0f, true, true);
            ps.Play(true);
        }
    }
}
