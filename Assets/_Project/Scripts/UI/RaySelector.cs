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

        // Laser: slightly wider at the pointer, thinner at the hit end, SPI-compatible UiOverlay.
        const float LaserStartWidth = 0.006f;
        const float LaserEndWidth = 0.003f;
        const float DefaultBeamLength = 2.5f;

        // Double-ring reticle laid on the hit surface or at the beam tip.
        const int RingSegments = 32;
        const float RingWidth = 0.0025f;
        const float RingRadius = 0.018f;
        const float RingNormalOffset = 0.005f;

        const int DotSegments = 16;
        const float DotWidth = 0.0035f;
        const float DotRadius = 0.0055f;

        static readonly Color IdleColor = new Color(0.20f, 0.95f, 1.0f, 0.90f);    // bright cyan
        static readonly Color HoverColor = new Color(1.0f, 0.78f, 0.25f, 1.0f);    // warm amber
        static readonly int ColorProp = Shader.PropertyToID("_Color");

        readonly HashSet<ButtonTarget> hovered = new HashSet<ButtonTarget>();
        public ButtonTarget Current { get; private set; }
        public string DebugHitName { get; private set; } = "NONE";

        LineRenderer laser;
        LineRenderer ring;
        LineRenderer dot;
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
                DebugHitName = "NONE";
                SetVisualsVisible(false);
                CancelPress();
                wasHeld = false;
                return;
            }

            EnsureVisuals();
            if (hoverVisual != null && hoverVisual.activeSelf) hoverVisual.SetActive(false);

            Ray ray = input.PointerRay;
            if (IsDegenerate(ray)) ray = input.GetRay();   // legacy/head-forward fallback only

            RaycastHit[] hits = Physics.RaycastAll(ray, maxDistance, ~0, QueryTriggerInteraction.Collide);
            ButtonTarget bestHudTarget = null;
            RaycastHit bestHudHit = default;
            float bestHudDist = float.MaxValue;

            Beacon bestBeacon = null;
            ButtonTarget bestBeaconTarget = null;
            RaycastHit bestBeaconHit = default;
            float bestBeaconDist = float.MaxValue;

            for (int i = 0; i < hits.Length; i++)
            {
                RaycastHit h = hits[i];
                if (h.collider == null) continue;

                var beacon = h.collider.GetComponentInParent<Beacon>();
                if (beacon == null)
                {
                    var hud = h.collider.GetComponentInParent<ButtonTarget>();
                    if (hud != null && h.distance < bestHudDist)
                    {
                        bestHudDist = h.distance;
                        bestHudTarget = hud;
                        bestHudHit = h;
                    }
                }
                else
                {
                    var bt = beacon.target != null ? beacon.target : h.collider.GetComponentInParent<ButtonTarget>();
                    if (bt != null && h.distance < bestBeaconDist)
                    {
                        bestBeaconDist = h.distance;
                        bestBeacon = beacon;
                        bestBeaconTarget = bt;
                        bestBeaconHit = h;
                    }
                }
            }

            ButtonTarget target = null;
            RaycastHit hit = default;
            if (bestHudTarget != null)
            {
                target = bestHudTarget;
                hit = bestHudHit;
                DebugHitName = target.gameObject.name;
            }
            else if (bestBeaconTarget != null)
            {
                target = bestBeaconTarget;
                hit = bestBeaconHit;
                DebugHitName = !object.ReferenceEquals(bestBeacon.corner, null) && !string.IsNullOrEmpty(bestBeacon.corner.id)
                    ? bestBeacon.corner.id
                    : "Beacon:" + bestBeacon.name;
            }
            else
            {
                DebugHitName = "NONE";
            }

            bool didHit = target != null;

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

            SetTint(target != null);
            UpdateBeam(ray, didHit, hit);
            UpdateReticle(ray, didHit, hit);

            bool pressed = input.SelectPressed || input.ConfirmPressed;
            UpdatePress(target, input.SelectHeld, pressed);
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

            var shader = Shader.Find("GhostLap/UiOverlay");
            if (shader == null)
            {
                Debug.LogWarning("[RaySelector] GhostLap/UiOverlay shader not found; falling back to Sprites/Default.");
                shader = Shader.Find("Sprites/Default");
            }
            if (shader == null)
            {
                Debug.LogWarning("[RaySelector] Sprites/Default shader not found; laser/reticle disabled.");
                return;
            }

            lineMat = new Material(shader) { hideFlags = HideFlags.DontSave };
            lineMat.SetTexture("_MainTex", Texture2D.whiteTexture);
            lineMat.SetColor(ColorProp, IdleColor);
            lineMat.renderQueue = 4001;
            amberTint = false;

            laser = CreateLineRenderer("LaserBeam", LaserStartWidth, LaserEndWidth, 2, false);
            ring = CreateLineRenderer("HoverRing", RingWidth, RingWidth, RingSegments, true);
            dot = CreateLineRenderer("HoverDot", DotWidth, DotWidth, DotSegments, true);
        }

        LineRenderer CreateLineRenderer(string goName, float startWidth, float endWidth, int positionCount, bool loop)
        {
            var go = new GameObject(goName);
            go.hideFlags = HideFlags.DontSave;
            go.transform.SetParent(transform, false);
            var lr = go.AddComponent<LineRenderer>();
            ConfigureLine(lr, startWidth, endWidth, loop);
            lr.positionCount = positionCount;
            lr.enabled = false;
            return lr;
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
            lr.startColor = Color.white;                // UiOverlay multiplies v.color * _Color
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
            if (dot != null) dot.enabled = visible;
        }

        void UpdateBeam(Ray ray, bool didHit, RaycastHit hit)
        {
            if (laser == null) return;

            Vector3 start = input.HasControllerPointer
                ? ray.origin
                : (Camera.main != null
                    ? Camera.main.transform.TransformPoint(new Vector3(0.18f, -0.20f, 0.12f))
                    : ray.origin);
            Vector3 end = didHit ? hit.point : ray.origin + ray.direction * DefaultBeamLength;
            laser.SetPosition(0, start);
            laser.SetPosition(1, end);
            laser.enabled = true;
        }

        void UpdateReticle(Ray ray, bool didHit, RaycastHit hit)
        {
            if (ring == null && dot == null) return;

            Vector3 n;
            Vector3 center;
            if (didHit)
            {
                n = hit.normal;
                if (n.sqrMagnitude < 1e-6f || !IsFinite(n)) n = -ray.direction;
                n.Normalize();
                if (Vector3.Dot(n, ray.direction) > 0f) n = -n;   // offset toward the ray source
                center = hit.point + n * RingNormalOffset;
            }
            else
            {
                n = (-ray.direction).normalized;
                center = ray.origin + ray.direction * DefaultBeamLength;
            }

            Vector3 tangent = Vector3.Cross(n, Vector3.up);
            if (tangent.sqrMagnitude < 1e-4f) tangent = Vector3.Cross(n, Vector3.right);
            tangent.Normalize();
            Vector3 bitangent = Vector3.Cross(n, tangent);

            if (ring != null)
            {
                DrawCircle(ring, RingSegments, RingRadius, center, tangent, bitangent);
                ring.enabled = true;
            }
            if (dot != null)
            {
                DrawCircle(dot, DotSegments, DotRadius, center, tangent, bitangent);
                dot.enabled = true;
            }
        }

        static void DrawCircle(LineRenderer lr, int segments, float radius, Vector3 center, Vector3 tangent, Vector3 bitangent)
        {
            for (int i = 0; i < segments; i++)
            {
                float a = Mathf.PI * 2f * i / segments;
                Vector3 p = center + (tangent * Mathf.Cos(a) + bitangent * Mathf.Sin(a)) * radius;
                lr.SetPosition(i, p);
            }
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
