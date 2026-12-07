using System.Collections.Generic;
using UnityEngine;

namespace GhostLap
{
    /// <summary>
    /// Controller-pointer selector. Casts IUXInput.PointerRay (mouse ray in the editor) against
    /// ButtonTarget colliders, dispatches hover/click/hold, and draws a runtime neon laser beam
    /// plus a hover ring. The scene "HoverCursor" sphere is hidden (kept for compatibility).
    /// </summary>
    public class RaySelector : MonoBehaviour
    {
        public IUXInput input;
        public LayerMask rayMask = ~0;
        public float maxDistance = 60f;
        public GameObject hoverVisual;    // legacy scene cursor sphere: kept, hidden at runtime

        /// <summary>Held-press time before onHold fires.</summary>
        const float HoldSeconds = 0.28f;

        // Laser: slightly wider at the pointer, thinner at the hit end, additive NeonRibbon.
        const float LaserStartWidth = 0.004f;
        const float LaserEndWidth = 0.0025f;
        const float DefaultBeamLength = 2.5f;

        // Hover ring laid on the hit surface.
        const int RingSegments = 32;
        const float RingWidth = 0.0015f;
        const float RingRadius = 0.014f;
        const float RingNormalOffset = 0.005f;

        static readonly Color IdleColor = new Color(0.25f, 0.95f, 1f, 1f);    // cyan
        static readonly Color HoverColor = new Color(1f, 0.72f, 0.35f, 1f);   // amber
        static readonly int ColorProp = Shader.PropertyToID("_Color");

        readonly HashSet<ButtonTarget> hovered = new HashSet<ButtonTarget>();
        public ButtonTarget Current { get; private set; }

        LineRenderer laser;
        LineRenderer ring;
        Material lineMat;
        bool amberTint;

        // ---- press state machine ----
        ButtonTarget pressTarget;   // captured on the SelectHeld rising edge (tap candidate)
        float pressStart;
        bool holdStarted;
        bool wasHeld;

        void Start()
        {
            EnsureVisuals();
            if (hoverVisual != null) hoverVisual.SetActive(false);   // one cursor only: the ring
        }

        void Update()
        {
            if (input == null)
            {
                ClearHover();
                Current = null;
                SetVisualsVisible(false);
                CancelPress();
                wasHeld = false;
                return;
            }

            EnsureVisuals();
            if (hoverVisual != null && hoverVisual.activeSelf) hoverVisual.SetActive(false);

            Ray ray = input.PointerRay;
            if (IsDegenerate(ray)) ray = input.GetRay();   // legacy/head-forward fallback only

            RaycastHit hit;
            bool didHit = Physics.Raycast(ray, out hit, maxDistance, rayMask, QueryTriggerInteraction.Collide);
            // Nearest hit wins: the 0.9 m HUD canvas naturally covers a ~1.5 m beacon behind it.
            ButtonTarget target = didHit ? hit.collider.GetComponentInParent<ButtonTarget>() : null;

            // hover bookkeeping
            foreach (var b in hovered)
                if (b != null && b != target) b.SetHover(false);
            hovered.Clear();
            if (target != null)
            {
                target.SetHover(true);
                hovered.Add(target);
            }
            Current = target;

            bool showCursor = input.HasControllerPointer;
            SetTint(target != null);
            UpdateBeam(ray, didHit, hit, showCursor);
            UpdateRing(ray, didHit, hit, showCursor);

            UpdatePress(target, input.SelectHeld, input.SelectPressed);
        }

        void OnDestroy()
        {
            if (lineMat == null) return;
            if (Application.isPlaying) Destroy(lineMat);
            else DestroyImmediate(lineMat);
        }

        // ---------------------------------------------------------------- visuals

        void EnsureVisuals()
        {
            if (laser != null) return;

            var shader = Shader.Find("GhostLap/NeonRibbon");
            if (shader == null)
            {
                Debug.LogWarning("[RaySelector] GhostLap/NeonRibbon shader not found; laser/ring disabled.");
                return;
            }

            lineMat = new Material(shader) { hideFlags = HideFlags.DontSave };
            lineMat.SetColor(ColorProp, IdleColor);
            lineMat.SetFloat("_Intensity", 2.4f);
            lineMat.SetFloat("_Softness", 0.6f);
            lineMat.SetFloat("_Fade", 0.9f);
            amberTint = false;

            var laserGo = new GameObject("LaserBeam");
            laserGo.hideFlags = HideFlags.DontSave;
            laserGo.transform.SetParent(transform, false);
            laser = laserGo.AddComponent<LineRenderer>();
            ConfigureLine(laser, LaserStartWidth, LaserEndWidth, false);
            laser.positionCount = 2;

            var ringGo = new GameObject("HoverRing");
            ringGo.hideFlags = HideFlags.DontSave;
            ringGo.transform.SetParent(transform, false);
            ring = ringGo.AddComponent<LineRenderer>();
            ConfigureLine(ring, RingWidth, RingWidth, true);
            ring.positionCount = RingSegments;

            laser.enabled = false;
            ring.enabled = false;
        }

        void ConfigureLine(LineRenderer lr, float startWidth, float endWidth, bool loop)
        {
            lr.sharedMaterial = lineMat;
            lr.useWorldSpace = true;
            lr.alignment = LineAlignment.View;          // camera-facing ribbon in stereo
            lr.textureMode = LineTextureMode.Stretch;
            lr.numCapVertices = 4;
            lr.numCornerVertices = 0;
            lr.startWidth = startWidth;
            lr.endWidth = endWidth;
            lr.widthMultiplier = 1f;
            lr.startColor = Color.white;                // the shader owns the tint
            lr.endColor = Color.white;
            lr.loop = loop;
            lr.generateLightingData = false;
            lr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            lr.receiveShadows = false;
        }

        void SetTint(bool overButton)
        {
            if (lineMat == null || amberTint == overButton) return;
            amberTint = overButton;
            lineMat.SetColor(ColorProp, overButton ? HoverColor : IdleColor);
        }

        void SetVisualsVisible(bool visible)
        {
            if (laser != null) laser.enabled = visible;
            if (ring != null) ring.enabled = visible;
        }

        void UpdateBeam(Ray ray, bool didHit, RaycastHit hit, bool show)
        {
            if (laser == null) return;
            if (!show)
            {
                laser.enabled = false;
                return;
            }

            Vector3 end = didHit ? hit.point : ray.origin + ray.direction * DefaultBeamLength;
            laser.SetPosition(0, ray.origin);
            laser.SetPosition(1, end);
            laser.enabled = true;
        }

        void UpdateRing(Ray ray, bool didHit, RaycastHit hit, bool show)
        {
            if (ring == null) return;
            if (!show || !didHit)
            {
                ring.enabled = false;
                return;
            }

            Vector3 n = hit.normal;
            if (n.sqrMagnitude < 1e-6f || float.IsNaN(n.x) || float.IsNaN(n.y) || float.IsNaN(n.z))
                n = Vector3.up;
            n.Normalize();
            if (Vector3.Dot(n, ray.direction) > 0f) n = -n;   // offset toward the ray source
            Vector3 center = hit.point + n * RingNormalOffset;

            Vector3 tangent = Vector3.Cross(n, Vector3.up);
            if (tangent.sqrMagnitude < 1e-4f) tangent = Vector3.Cross(n, Vector3.right);
            tangent.Normalize();
            Vector3 bitangent = Vector3.Cross(n, tangent);

            for (int i = 0; i < RingSegments; i++)
            {
                float a = Mathf.PI * 2f * i / RingSegments;
                Vector3 p = center + (tangent * Mathf.Cos(a) + bitangent * Mathf.Sin(a)) * RingRadius;
                ring.SetPosition(i, p);
            }
            ring.enabled = true;
        }

        // ------------------------------------------------------- press / tap / hold

        /// <summary>
        /// Frame order: rising edge → click/tap (before any cleanup, so a touch release-frame tap
        /// is not lost) → target-change hold cancellation → sustained-hold firing → falling edge.
        /// A reports touch SelectPressed as a one-frame TAP on the release frame, where SelectHeld
        /// is already false, and Station2's light tap has no held edge at all; both are handled by
        /// keeping the press target through the click block and falling back to the hovered target.
        /// </summary>
        void UpdatePress(ButtonTarget target, bool held, bool pressed)
        {
            // Rising edge: only a press that starts over a target can click/hold.
            if (held && !wasHeld)
            {
                pressTarget = target;
                pressStart = Time.unscaledTime;
                holdStarted = false;
            }

            // Click/tap. Keys/mouse/OpenXR fire on the down frame; touch fires on the release
            // frame, where pressTarget is still held for this one frame. A discrete light tap
            // (Station2 KEY_LIGHT_SINGLE_TAP) has no held edge at all, so it falls back to the
            // hovered target. A started hold suppresses the click to avoid a double step.
            // This runs BEFORE the target-change cleanup so a touch tap-on-release survives a
            // one-frame target/pointer flicker on the release frame.
            if (pressed && !holdStarted)
            {
                ButtonTarget click = pressTarget != null ? pressTarget : target;
                if (click != null)
                {
                    click.PulsePress();
                    click.onClick.Invoke();
                }
                if (!held) pressTarget = null;   // touch/discrete tap consumed; nothing left to hold
            }

            // Target lost/changed (or destroyed) while a press is live: end any running hold.
            if (holdStarted && (pressTarget == null || target != pressTarget))
            {
                CancelPress();   // destroyed targets can't dispatch onHoldEnd
            }
            else if (pressTarget != null && target != pressTarget)
            {
                pressTarget = null;
            }

            // Sustained press on the same hold-enabled target: onHold fires exactly once.
            // Beacons and normal HUD buttons keep holdEnabled = false, so a long press there
            // still resolves as an ordinary click instead of a hold.
            if (held && pressTarget != null && pressTarget.holdEnabled && !holdStarted &&
                Time.unscaledTime - pressStart >= HoldSeconds)
            {
                holdStarted = true;
                pressTarget.PulsePress();
                pressTarget.onHold.Invoke();
            }

            // Falling edge: end a running hold; a quick tap was already consumed above.
            if (!held && wasHeld)
            {
                CancelPress();
            }

            wasHeld = held;
        }

        void CancelPress()
        {
            if (holdStarted && pressTarget != null) pressTarget.onHoldEnd.Invoke();
            pressTarget = null;
            holdStarted = false;
        }

        // ---------------------------------------------------------------- helpers

        void ClearHover()
        {
            foreach (var b in hovered)
                if (b != null) b.SetHover(false);
            hovered.Clear();
        }

        static bool IsDegenerate(Ray ray)
        {
            Vector3 o = ray.origin;
            Vector3 d = ray.direction;
            if (d.sqrMagnitude < 1e-6f) return true;
            return !IsFinite(o) || !IsFinite(d);
        }

        static bool IsFinite(Vector3 v) =>
            !float.IsNaN(v.x) && !float.IsNaN(v.y) && !float.IsNaN(v.z) &&
            !float.IsInfinity(v.x) && !float.IsInfinity(v.y) && !float.IsInfinity(v.z);
    }
}
