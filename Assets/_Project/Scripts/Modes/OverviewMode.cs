using System.Collections;
using UnityEngine;

namespace GhostLap
{
    /// <summary>Tabletop 1:1500 diorama — full-lap ghost comet, corner beacons, intro reveal.</summary>
    public class OverviewMode : MonoBehaviour
    {
        public const float Scale = 1f / 1500f;
        /// <summary>默认摆放距离（米）——俯视构图：贴近+压低，剧场模式进出时沿用。</summary>
        public const float DefaultViewDistance = 1.8f;

        [Header("开场构图（沙盘相对头部）")]
        [Tooltip("沙盘中心离头部多远（米）")]
        public float viewDistance = DefaultViewDistance;
        [Tooltip("沙盘低于视线多少（米）——越大越像从上方俯视")]
        public float eyeDrop = 0.9f;
        [Tooltip("沙盘绕竖轴旋转（度）——改变开场看到城市的哪一侧")]
        public float yawOffsetDeg = 0f;
        [Tooltip("沙盘俯仰（度）——0 = 水平放置")]
        public float pitchDeg = 0f;
        [Tooltip("开场生长动画的起始缩放（1 = 不放大，0.5 = 由小放大一倍）")]
        public float introStartScaleK = 0.5f;

        [Header("开场运镜（0DoF 俯视 → 推近 → 倾斜 → 3DoF）")]
        [Tooltip("0DoF 俯视起始距离（米，相机前方）")]
        public float introStartDistance = 2.1f;
        [Tooltip("推近结束距离（米）")]
        public float introZoomDistance = 1.55f;
        [Tooltip("俯视定格时长（秒）")]
        public float introHoldSeconds = 0.5f;
        [Tooltip("推近时长（秒）")]
        public float introZoomSeconds = 2.0f;
        [Tooltip("倾斜时长（秒）")]
        public float introTiltSeconds = 2.2f;
        [Tooltip("倾斜结束时角（度，-90=正俯视，0=水平）——此姿态是 3DoF 起始视角")]
        public float introTiltEndDeg = -38f;
        [Tooltip("3DoF 交还后把地图放平到桌面的时长（秒）；0 = 保持斜板不动")]
        public float introSettleSeconds = 3.0f;

        [Header("拉近 / 推远（3DoF：上下滑动触摸板；A 键切换近景）")]
        [Tooltip("最近摆放距离（米）")]
        public float minViewDistance = 0.8f;
        [Tooltip("最远摆放距离（米）")]
        public float maxViewDistance = 3.2f;
        [Tooltip("指数缩放率：向上滑满一屏高度 ≈ 距离变成 e^-2.2 ≈ 0.11（直接到最近）")]
        public float pullZoomRate = 2.2f;
        [Tooltip("A/X 键在近景和标准距离之间切换")]
        public bool confirmTogglesNear = true;
        [Tooltip("A 键切换到的近景距离（米）")]
        public float nearViewDistance = 0.95f;

        [Header("强光下可读性")]
        [Tooltip("把城市材质换成自发光贴图着色器，室外强光下也看得清")]
        public bool brightenEnvironment = true;
        [Tooltip("自发光亮度倍率（1 = 原贴图亮度）")]
        public float environmentBoost = 1.35f;

        Transform _worldParent;
        bool _introAnchored;      // intro already froze the pose; Enter() must not re-place it
        float _dropRatio = 0.5f;  // eyeDrop / viewDistance, kept constant while pulling so the map stays centered
        float _viewTarget;
        bool _envBrightened;

        public Transform dioramaRoot;
        public GhostCar ghost;
        public TrailRibbon trail;
        public GameObject carMesh;
        public Beacon beaconPrefab;
        Beacon[] beacons;

        // Point-select focus: the HUD corner card drives CameraLocomotion's beacon orbit
        // (StartOrbitAroundWorldPoint). _focusBeacon is the live orbit anchor and the card's
        // subject; the orbit owns the camera translate/yaw itself, so nothing here re-sends a
        // follow target per frame.
        Beacon _focusBeacon;

        [Header("Beacon 高低错落（世界米）")]
        [Tooltip("两个弯道锚点的 3D 距离小于该值（赛道米）即视为密集段，柱高按 0.24 / 0.36 / 0.48 m 错开，避免标签互相遮挡")]
        public float beaconClusterDistance = 400f;

        // Deterministic 3-tier pillar heights; label line stays 0.048 m for every tier.
        static readonly float[] BeaconTierHeights = { 0.24f, 0.36f, 0.48f };
        const float BeaconLabelWorldLine = 0.048f;   // one Chinese line ≈ 1.5° at 1.8 m
        float[] _beaconHeights;

        Vector3 trackCenter;
        AppController app => AppController.I;
        public bool BeaconsBuilt { get; private set; }

        public void Init()
        {
            var track = app.track;
            var strings = app.strings;
            trackCenter = Vector3.zero;
            foreach (var p in track.points) trackCenter += p;
            trackCenter /= track.Count;

            beacons = new Beacon[strings.corners.Length];
            for (int i = 0; i < strings.corners.Length; i++)
            {
                var data = strings.corners[i];
                if (i >= track.cornerIndices.Length) break;
                // An empty Chinese name marks a corner intentionally removed from the sand table
                // (still kept in the 12-slot arrays so cornerIndices / theater / audits stay aligned).
                if (data == null || string.IsNullOrEmpty(data.nameZh)) continue;
                var b = Instantiate(beaconPrefab);
                b.transform.SetParent(dioramaRoot, false);
                b.transform.localPosition = CornerAnchor(track, i, data);
                b.Build(data, app.pillarMat, app.uiFont, data.theater);
                b.target.onClick.AddListener(() => OnBeacon(b));
                beacons[i] = b;
            }
            BeaconsBuilt = true;
            if (dioramaRoot != null)
            {
                dioramaRoot.localScale = Vector3.one * Scale;
            }
            // deterministic 3-tier pillar heights (0.24/0.36/0.48 m) + one 0.048 m label line
            _beaconHeights = ComputeBeaconHeights(track);
            ApplyBeaconHeights();
            // Sprint 7: Overview is a pure sand table — no car body, no comet, no self-advancing lap.
            // The root stays inactive until TheaterMode.Enter re-activates this same carA.
            if (carMesh != null) carMesh.SetActive(false);
            if (trail != null) trail.enabled = false;
            if (ghost != null)
            {
                ghost.Playing = false;
                ghost.TimeScale = 1f;
                ghost.gameObject.SetActive(false);
            }

            _dropRatio = viewDistance > 0.01f ? Mathf.Clamp(eyeDrop / viewDistance, 0.05f, 2f) : 0.5f;
            _viewTarget = viewDistance;
            if (brightenEnvironment) BrightenEnvironment();

            // Sprint 8: the corner card owns two runtime rows (环绕/自由 toggle + 返回全貌). Binding
            // is idempotent — the HUD stores one callback per row and adds one runtime listener.
            // The orbit-interrupted event fires once when real movement input breaks the orbit.
            if (app.hud != null)
            {
                app.hud.BindCornerFreeRoamToggle(ToggleCornerOrbit);
                app.hud.BindCornerBack(() => DismissCorner(true));
            }
            if (app.locomotion != null)
            {
                app.locomotion.OnOrbitInterruptedByUser -= HandleOrbitInterrupted;
                app.locomotion.OnOrbitInterruptedByUser += HandleOrbitInterrupted;
            }
        }

        /// <summary>Beacon anchor in track-local space. Most corners anchor on the centerline point
        /// at cornerIndices[i]; a corner may carry a positive beaconForwardMeters nudge (e.g. the
        /// Dona Maria label, whose curvature index sits before the visible bend) to slide it along
        /// the racing direction by arc length.</summary>
        static Vector3 CornerAnchor(TrackCenterline track, int i, StringsData.Corner data)
        {
            int idx = track.cornerIndices[i];
            float forward = data != null ? data.beaconForwardMeters : 0f;
            if (Mathf.Abs(forward) < 0.01f) return track.points[idx];
            float s = track.ArcAt(idx) + forward;
            return track.GetPosition(Mathf.Repeat(s, track.totalLength));
        }

        /// <summary>Deterministic pillar-height assignment. Corners closer than beaconClusterDistance
        /// (3D distance on the circuit, in track metres) are "dense": each one takes the first of the
        /// 0.24 / 0.36 / 0.48 m tiers not already used by an earlier dense neighbour, so adjacent
        /// beacons (e.g. Lisboa / Melco hairpin / Maternity) never share a height. Isolated corners
        /// get the tallest tier. Pure function of the corner anchors — Enter() re-applies the same set.</summary>
        float[] ComputeBeaconHeights(TrackCenterline track)
        {
            int n = beacons != null ? beacons.Length : 0;
            var heights = new float[n];
            if (n == 0) return heights;

            var pos = new Vector3[n];
            for (int i = 0; i < n; i++)
            {
                bool hasPos = track != null && track.points != null && track.cornerIndices != null
                              && i < track.cornerIndices.Length
                              && track.cornerIndices[i] >= 0 && track.cornerIndices[i] < track.points.Length;
                pos[i] = hasPos ? track.points[track.cornerIndices[i]] : Vector3.zero;
            }

            float d = Mathf.Max(0f, beaconClusterDistance);
            float d2 = d * d;
            var tier = new int[n];
            var used = new bool[BeaconTierHeights.Length];

            for (int i = 0; i < n; i++)
            {
                bool dense = false;
                for (int j = 0; j < n && !dense; j++)
                    if (j != i && (pos[i] - pos[j]).sqrMagnitude < d2) dense = true;

                int pick = BeaconTierHeights.Length - 1;   // isolated → tallest tier
                if (dense)
                {
                    for (int t = 0; t < used.Length; t++) used[t] = false;
                    for (int j = 0; j < i; j++)
                        if ((pos[i] - pos[j]).sqrMagnitude < d2) used[tier[j]] = true;
                    pick = 0;
                    while (pick < used.Length && used[pick]) pick++;
                    // 3+ dense earlier neighbours: fall back deterministically to the index cycle
                    if (pick >= used.Length) pick = i % BeaconTierHeights.Length;
                }
                tier[i] = pick;
                heights[i] = BeaconTierHeights[pick];
            }
            return heights;
        }

        /// <summary>Resize every beacon: per-beacon pillar height (computed in Init) and the shared
        /// 0.048 m world label line. Beacon divides the 1:1500 diorama scale out itself.</summary>
        void ApplyBeaconHeights()
        {
            if (beacons == null) return;
            if (_beaconHeights == null || _beaconHeights.Length != beacons.Length)
                _beaconHeights = ComputeBeaconHeights(app != null ? app.track : null);
            for (int i = 0; i < beacons.Length; i++)
                if (beacons[i] != null) beacons[i].SetWorldHeights(_beaconHeights[i], BeaconLabelWorldLine);
        }

        public void PlaceInFront(Quaternion headYaw)
        {
            EnsureWorldParent();
            dioramaRoot.rotation = Quaternion.Euler(pitchDeg, yawOffsetDeg, 0f);
            dioramaRoot.localScale = Vector3.one * Scale;
            dioramaRoot.position = OverviewPos(headYaw);
            AimPreviewHead(headYaw);
            RefreshWorldFloor();
        }

        /// <summary>Sprint 7: locomotion keeps the head above the sand table. The table can be
        /// re-placed at any time (Recenter, pull-to-zoom, intro hand-over), so the floor is
        /// recomputed from the LIVE diorama transform: min over every centerline point
        /// (4030 of them), transformed to world, + 0.05 m. One pass per re-placement is enough.</summary>
        void RefreshWorldFloor()
        {
            var loco = app != null ? app.locomotion : null;
            if (loco == null) return;
            var pts = app.track != null ? app.track.points : null;
            if (dioramaRoot == null || pts == null || pts.Length == 0)
            {
                loco.SetWorldFloorY(null);
                return;
            }
            float minY = float.PositiveInfinity;
            for (int i = 0; i < pts.Length; i++)
            {
                float y = dioramaRoot.TransformPoint(pts[i]).y;
                if (y < minY) minY = y;
            }
            if (float.IsNaN(minY) || float.IsInfinity(minY))
            {
                loco.SetWorldFloorY(null);
                return;
            }
            float worldFloor = minY + 0.05f;
            loco.SetWorldFloorY(worldFloor);
            Debug.Log($"[Overview] dioramaFloorY={minY:F3} m, worldFloor={worldFloor:F3} m " +
                      $"(scale {dioramaRoot.localScale.x:0.000000}, {pts.Length} pts, head y={(app.cameraHead != null ? app.cameraHead.position.y : 0f):F3})");
        }

        /// <summary>If a previous intro left the diorama parented to the camera (e.g. the
        /// user skipped mid-cinematic), put it back under its world parent first.</summary>
        void EnsureWorldParent()
        {
            if (_worldParent != null && dioramaRoot != null && dioramaRoot.parent != _worldParent)
                dioramaRoot.SetParent(_worldParent, true);
        }

        /// <summary>Where the tabletop diorama sits for a given head yaw (world space).</summary>
        Vector3 OverviewPos(Quaternion headYaw)
        {
            Vector3 head = app.cameraHead != null ? app.cameraHead.position : Vector3.zero;
            Vector3 fwd = Vector3.ProjectOnPlane(headYaw * Vector3.forward, Vector3.up).normalized;
            // slightly below eye level, like looking onto a table
            return head + fwd * viewDistance + Vector3.down * eyeDrop
                   - Quaternion.Euler(pitchDeg, yawOffsetDeg, 0f) * (Scale * trackCenter);
        }

        /// <summary>PC preview has no real head: aim it at the map. On device the SDK owns the pose.</summary>
        void AimPreviewHead(Quaternion headYaw)
        {
#if UNITY_EDITOR
            var headRot = app.cameraHead != null ? app.cameraHead.GetComponent<EditorHeadRotator>() : null;
            if (headRot != null)
            {
                float lookDown = Mathf.Atan2(eyeDrop, viewDistance) * Mathf.Rad2Deg + pitchDeg;
                headRot.SetPreviewLook(lookDown, headYaw.eulerAngles.y);
            }
#endif
        }

        void Update()
        {
            if (app == null) return;
            HandlePull();
            // Sprint 7: the sand table is a pure diorama — no car, no lap clock, no speed
            // readout. HudController.SetTelemetryVisible(false) is owned by ShowMode/Enter,
            // so this Update never streams ghost telemetry into the HUD.
        }

        // RaySelector refreshes Current in Update, so running the click-away check in LateUpdate
        // guarantees we read this frame's hit (and never mistake a theater-button click for empty
        // space, which would hand the 1:1 zoom a mid-orbit pose as its starting point).
        void LateUpdate()
        {
            HandleFocusClickAway();
        }

        /// <summary>True while a beacon owns the corner card (and therefore the orbit anchor).</summary>
        public bool HasCornerFocus => _focusBeacon != null;

        /// <summary>The corner's theater flag decides the event row; never a hardcoded index
        /// (only Lisboa carries theater = true in strings.json).</summary>
        bool IsEventCorner => _focusBeacon != null && _focusBeacon.corner != null && _focusBeacon.corner.theater;

        /// <summary>Close the corner card and drop the orbit. smoothReturn = true smoothly returns
        /// the head to the pre-orbit global base (返回全貌); false keeps the current pose for a
        /// caller that re-places the world right after it (Recenter). With no focus this still
        /// hides the card, so every Enter/Exit path can call it blindly.</summary>
        public void DismissCorner(bool smoothReturn = true)
        {
            _focusBeacon = null;
            if (app == null) return;
            if (app.locomotion != null) app.locomotion.StopOrbit(smoothReturn ? false : true);
            if (app.hud != null)
            {
                app.hud.HideCornerCard();
                app.hud.SetCornerCardMode(false, false);
            }
        }

        /// <summary>Card row 1: 环绕 ↔ 自由观察. While orbiting, one tap hands the camera back at
        /// its current pose (StopOrbit(true)); while free roaming, one tap restarts the 0.72 m
        /// beacon orbit. The card and the focus stay open in both directions.</summary>
        void ToggleCornerOrbit()
        {
            if (_focusBeacon == null || app == null) return;
            var loco = app.locomotion;
            var hud = app.hud;
            if (loco == null || hud == null) return;

            if (loco.IsOrbiting)
            {
                loco.StopOrbit(true);
                hud.SetCornerCardMode(IsEventCorner, false);
            }
            else
            {
                loco.StartOrbitAroundWorldPoint(_focusBeacon.transform.position);
                hud.SetCornerCardMode(IsEventCorner, loco.IsOrbiting);
            }
        }

        /// <summary>Any real move/elevate/turn input during the orbit makes CameraLocomotion stop
        /// it in place and fire this ONCE. The card stays open and the focus stays armed; only the
        /// row flips to the amber "自由观察中 · 点此环绕" state so a tap restarts the orbit.</summary>
        void HandleOrbitInterrupted()
        {
            if (_focusBeacon == null || app == null || app.hud == null) return;
            app.hud.SetCornerCardMode(IsEventCorner, false);
        }

        /// <summary>Clicking empty space releases the corner focus but keeps the camera where it
        /// is (StopOrbit(true)) and hides the card. It never snaps back to the global base.</summary>
        void HandleFocusClickAway()
        {
            if (_focusBeacon == null || app == null || app.input == null) return;
            if (app.State != AppState.Overview) return;
            if (!app.input.SelectPressed) return;
            if (app.raySelector == null || app.raySelector.Current != null) return;

            _focusBeacon = null;
            if (app.locomotion != null) app.locomotion.StopOrbit(true);
            if (app.hud != null)
            {
                app.hud.HideCornerCard();
                app.hud.SetCornerCardMode(false, false);
            }
        }

        /// <summary>3DoF has no positional tracking, so walking forward can never get closer to
        /// the diorama. Vertical touchpad swipe pulls it in / pushes it out instead (A toggles
        /// a near view). The look-down ratio is preserved so the map stays centered in view.
        /// Input split: PullDelta (vertical swipe / right-drag Y) only re-places the table here.
        /// Horizontal DragDelta is never read in Overview (it belongs to B's theater scrub), and
        /// TurnAxis is consumed solely by CameraLocomotion's in-place yaw — one source, one owner.</summary>
        void HandlePull()
        {
            if (app.input == null || app.State != AppState.Overview) return;
            // The beacon orbit owns the camera translation; re-placing the table under it every
            // frame would chase its own focus target. Stop the orbit (自由移动观察 / any move
            // input) to pull again.
            if (app.locomotion != null && app.locomotion.IsOrbiting) return;
            float pull = app.input.PullDelta;
            if (Mathf.Abs(pull) > 1e-5f)
            {
                // swipe up (pull > 0) shrinks the distance → the diorama comes closer
                _viewTarget = Mathf.Clamp(_viewTarget * Mathf.Exp(-pull * pullZoomRate), minViewDistance, Mathf.Max(minViewDistance, maxViewDistance));
            }
            if (confirmTogglesNear && app.input.ConfirmPressed)
            {
                bool near = Mathf.Abs(_viewTarget - nearViewDistance) < 0.3f;
                _viewTarget = near ? DefaultViewDistance : nearViewDistance;
            }
            if (Mathf.Abs(_viewTarget - viewDistance) > 0.002f)
                ApplyViewDistance(Mathf.Lerp(viewDistance, _viewTarget, 1f - Mathf.Exp(-16f * Time.deltaTime)));
        }

        /// <summary>Set the tabletop distance explicitly (e.g. from UI); keeps the same look-down angle.</summary>
        public void SetViewDistance(float meters, bool instant = false)
        {
            _viewTarget = Mathf.Clamp(meters, minViewDistance, Mathf.Max(minViewDistance, maxViewDistance));
            if (instant) ApplyViewDistance(_viewTarget);
        }

        void ApplyViewDistance(float meters)
        {
            viewDistance = meters;
            eyeDrop = meters * _dropRatio;
            if (app == null || app.cameraHead == null) return;
            PlaceInFront(Quaternion.Euler(0f, app.cameraHead.eulerAngles.y, 0f));
        }

        /// <summary>Swap the city's lit materials for the self-lit texture-boost shader so the
        /// model stays readable against a bright real-world background (optical see-through).</summary>
        void BrightenEnvironment()
        {
            if (_envBrightened || dioramaRoot == null) return;
            var sh = Shader.Find("GhostLap/UnlitTextureBoost");
            if (sh == null)
            {
                Debug.LogWarning("[GhostLap] UnlitTextureBoost shader not found — environment stays lit");
                return;
            }
            int n = 0;
            foreach (var mr in dioramaRoot.GetComponentsInChildren<MeshRenderer>(true))
            {
                var mats = mr.sharedMaterials;
                bool changed = false;
                for (int i = 0; i < mats.Length; i++)
                {
                    var m = mats[i];
                    if (m == null || m.shader == null) continue;
                    if (!IsLitCityShader(m.shader) || !m.HasProperty("_MainTex")) continue;
                    if (m.renderQueue > 2000) continue;   // keep glass/transparent surfaces as they are

                    // Preserve the material's colour tendency (Standard/Legacy albedo tint).
                    Color tint = m.HasProperty("_Color") ? m.GetColor("_Color") : Color.white;
                    var tex = m.GetTexture("_MainTex");
                    if (tex == null)
                    {
                        // flat-colour material: paint it over a 1x1 white texture and tint it
                        // with _Color instead of skipping it (which left it lit/dark).
                        tex = Texture2D.whiteTexture;
                    }

                    var nm = new Material(sh) { name = m.name + " (bright)", hideFlags = HideFlags.DontSave };
                    nm.SetTexture("_MainTex", tex);
                    nm.SetTextureScale("_MainTex", m.GetTextureScale("_MainTex"));
                    nm.SetTextureOffset("_MainTex", m.GetTextureOffset("_MainTex"));
                    nm.SetColor("_Color", tint);
                    nm.SetFloat("_Boost", environmentBoost);
                    mats[i] = nm;
                    changed = true;
                    n++;
                }
                if (changed) mr.sharedMaterials = mats;
            }
            _envBrightened = true;
            Debug.Log($"[GhostLap] environment brightened: {n} materials → GhostLap/UnlitTextureBoost ×{environmentBoost:0.##}");
        }

        static bool IsLitCityShader(Shader s)
        {
            string n = s.name;
            return n == "Standard" || n == "Standard (Specular setup)" || n.StartsWith("Legacy Shaders/Diffuse");
        }

        public void Enter()
        {
            if (!BeaconsBuilt && app != null) Init();   // defensive: Start may have failed earlier
            // Sprint 8: a re-entry never inherits a corner card or an orbit from the last visit.
            // StopOrbit(false) is a no-op when neither orbiting nor returning; with a live corner
            // session it sends the head back to the saved pre-orbit base that PlaceInFront below
            // anchors the freshly placed diorama against.
            _focusBeacon = null;
            if (app != null && app.locomotion != null) app.locomotion.StopOrbit(false);
            EnsureWorldParent();
            var head = app.cameraHead;
            Quaternion yaw = head != null ? Quaternion.Euler(0f, head.eulerAngles.y, 0f) : Quaternion.identity;
            if (_introAnchored) _introAnchored = false;   // keep the exact pose the intro handed over
            else PlaceInFront(yaw);
            // Both branches: the floor must be derived from where the table ACTUALLY ended up
            // (PlaceInFront already refreshed it; the anchored intro pose did not go through it).
            RefreshWorldFloor();
            ApplyBeaconHeights();   // same deterministic tiers as Init; heights never drift between enters
            if (beacons != null) foreach (var b in beacons) if (b != null) b.SetVisible(true);
            if (dioramaRoot != null)
                foreach (var n in new[] { "NeonCenterline", "NeonEdgeLeft", "NeonEdgeRight" })
                {
                    var t = dioramaRoot.Find(n);
                    if (t != null) t.gameObject.SetActive(true);
                }
            // Sprint 7: Overview shows the sand table ONLY — no car body, no comet trail, no lap clock.
            // Theater.Enter re-activates this same ghost/carA root; Exit leaves it parked too.
            // TrailRibbon has no Clear() API: disabling it + hiding the root guarantees no residual
            // ribbon, and its mesh is rebuilt on the next LateUpdate after re-enable.
            if (carMesh != null) carMesh.SetActive(false);
            if (trail != null) trail.enabled = false;
            if (ghost != null)
            {
                ghost.Playing = false;
                ghost.TimeScale = 1f;
                ghost.gameObject.SetActive(false);
            }
            app.hud.ShowMode(1);
            app.hud.SetGhostLabel("", "");
            // Sprint 7: the sand table shows no speed, lap, lat-G or pedal telemetry at all.
            if (app.hud != null) app.hud.SetTelemetryVisible(false);
            app.hud.SetHint(app.strings.Ui("select_hint", false), app.strings.Ui("select_hint", true));
            app.hud.HideCornerCard();
            app.hud.SetCornerCardMode(false, false);   // rows/labels reset; the next beacon re-arms them
        }

        public void Exit()
        {
            _focusBeacon = null;
            // Release the orbit/follow BEFORE the theater zoom (ToTheater calls Exit first) so the
            // 1:1 morph starts from the pre-focus free base, not the orbiting corner view.
            // StopOrbit(false) also covers a still-running smooth return (no-op otherwise).
            if (app != null && app.locomotion != null)
            {
                app.locomotion.StopOrbit(false);
                app.locomotion.ClearFollowTarget(false);
                app.locomotion.SetWorldFloorY(null);   // never leak the sand-table floor into another mode
            }
            if (beacons != null) foreach (var b in beacons) if (b != null) b.SetVisible(false);
            // Stay car-free on the way out: ToTheater's TheaterMode.Enter re-activates both roots
            // explicitly, and Guide/other paths must not inherit a visible ghost.
            if (trail != null) trail.enabled = false;
            if (carMesh != null) carMesh.SetActive(false);
            // The theater drives this same GhostCar (overview.ghost == theater.carA). Park its
            // self-advancing lap clock and hide the root; TheaterMode hands it back on re-entry.
            if (ghost != null)
            {
                ghost.Playing = false;
                ghost.TimeScale = 1f;
                ghost.gameObject.SetActive(false);
            }
            if (app != null && app.hud != null)
            {
                app.hud.HideCornerCard();
                app.hud.SetCornerCardMode(false, false);
            }
        }

        // Never unsubscribed in Exit: Overview re-enters later and Init's idempotent binding must
        // stay armed. The locomotion component outlives this mode, so drop the handler here.
        void OnDestroy()
        {
            if (app != null && app.locomotion != null)
                app.locomotion.OnOrbitInterruptedByUser -= HandleOrbitInterrupted;
        }

        /// <summary>The player skipped the opening cinematic mid-flight: undo the camera
        /// parenting and disarm the "keep the frozen pose" flag so the next Enter() places
        /// the diorama normally instead of trusting a half-finished intro pose.</summary>
        public void AbortIntro()
        {
            _introAnchored = false;
            EnsureWorldParent();
            if (dioramaRoot != null) dioramaRoot.localScale = Vector3.one * Scale;
        }

        void OnBeacon(Beacon b)
        {
            if (b == null) return;
            app.hud.ShowCornerCard(b.corner, false);
            // the "enter theater" button's persistent listener (AppController.ToTheater) is wired by the scene builder

            _focusBeacon = b;
            // Point-select focus is an Overview-only affordance: Intro/Theater/Guide never start
            // an orbit (the opening cinematic owns the camera until Overview starts).
            if (app.State == AppState.Overview)
            {
                var loco = app.locomotion;
                if (loco != null) loco.StartOrbitAroundWorldPoint(b.transform.position);
                // StartOrbit is synchronous: if it refused (not ready / bad anchor) IsOrbiting
                // stays false and the card still opens in the free-roaming state.
                app.hud.SetCornerCardMode(b.corner != null && b.corner.theater,
                                          loco != null && loco.IsOrbiting);
            }
        }

        void EnterTheater() => app.ToTheater();

        /// <summary>Opening sequence: 0DoF head-locked top-down map of the circuit →
        /// camera pushes in → map tilts into 3D → hand-over to 3DoF (world-anchored
        /// tabletop the player can look around).</summary>
        public IEnumerator PlayIntro()
        {
            var hud = app.hud;
            hud.ShowMode(0);
            hud.SetGhostLabel(app.strings.Ui("edition_tag", false), app.strings.Ui("edition_tag", true));
            var head = app.cameraHead;
            if (head == null) yield break;
            _worldParent = dioramaRoot.parent;
            var origParent = _worldParent;

            // ---- phase 1 (0DoF): glued to the view, map face-on = top-down circuit ----
            dioramaRoot.SetParent(head, false);
            dioramaRoot.localRotation = Quaternion.Euler(-90f, 0f, 0f);   // top face toward the viewer
            dioramaRoot.localPosition = new Vector3(0f, 0.02f, introStartDistance);
            dioramaRoot.localScale = Vector3.one * (Scale * introStartScaleK);
            for (float t = 0f; t < introHoldSeconds; t += Time.deltaTime) yield return null;

            // ---- phase 2: dolly in + grow to full scale (still 0DoF) ----
            for (float t = 0f; t < introZoomSeconds; t += Time.deltaTime)
            {
                float k = Mathf.SmoothStep(0f, 1f, t / introZoomSeconds);
                dioramaRoot.localPosition = new Vector3(0f, 0.02f, Mathf.Lerp(introStartDistance, introZoomDistance, k));
                dioramaRoot.localScale = Vector3.one * Mathf.Lerp(Scale * introStartScaleK, Scale, k);
                yield return null;
            }
            dioramaRoot.localPosition = new Vector3(0f, 0.02f, introZoomDistance);
            dioramaRoot.localScale = Vector3.one * Scale;

            // narration starts here and plays through the tilt / settle.
            // Prefer the single continuous recording (Assets/_Project/Resources/intro_full.wav);
            // subtitles still step per cue using the original VO lengths as weights.
            var introFull = Resources.Load<AudioClip>("intro_full");
            if (introFull != null) app.narration.PlayIntroFull(app.strings.intro, introFull);
            else app.narration.PlayCues(app.strings.intro);

            // ---- phase 3: tilt out of top-down into oblique 3D (still glued) ----
            var tiltFrom = Quaternion.Euler(-90f, 0f, 0f);
            var tiltTo = Quaternion.Euler(introTiltEndDeg, 0f, 0f);
            for (float t = 0f; t < introTiltSeconds; t += Time.deltaTime)
            {
                float k = Mathf.SmoothStep(0f, 1f, t / introTiltSeconds);
                dioramaRoot.localRotation = Quaternion.Slerp(tiltFrom, tiltTo, k);
                yield return null;
            }

            // ---- phase 4a: hand over to 3DoF at the EXACT pose (no jump) ----
            _worldParent = origParent;
            Vector3 startPos = dioramaRoot.position;
            Quaternion startRot = dioramaRoot.rotation;
            dioramaRoot.SetParent(origParent, true);   // world pose preserved -> pixel-identical switch
            dioramaRoot.localScale = Vector3.one * Scale;
            _introAnchored = true;                     // Enter() must not re-place it afterwards

            // ---- phase 4b: settle the map FLAT onto the table. A world-anchored tilted
            // plane reads as a diagonal "roll" as soon as the player turns their head;
            // laying it horizontal keeps the horizon level from every yaw. ----
            if (introSettleSeconds > 0.01f)
            {
                float startPreviewPitch = 0f;
#if UNITY_EDITOR
                {
                    var hr0 = app.cameraHead != null ? app.cameraHead.GetComponent<EditorHeadRotator>() : null;
                    if (hr0 != null && hr0.HasPreviewPose) startPreviewPitch = hr0.PreviewPitch;
                }
#endif
                for (float t = 0f; t < introSettleSeconds; t += Time.deltaTime)
                {
                    float k = Mathf.SmoothStep(0f, 1f, t / introSettleSeconds);
                    Quaternion hy = Quaternion.Euler(0f, head.eulerAngles.y, 0f);
                    dioramaRoot.position = Vector3.Lerp(startPos, OverviewPos(hy), k);
                    dioramaRoot.rotation = Quaternion.Slerp(startRot, Quaternion.Euler(pitchDeg, yawOffsetDeg, 0f), k);
#if UNITY_EDITOR
                    {
                        var hr = app.cameraHead != null ? app.cameraHead.GetComponent<EditorHeadRotator>() : null;
                        if (hr != null)
                        {
                            float lookDown = Mathf.Atan2(eyeDrop, viewDistance) * Mathf.Rad2Deg + pitchDeg;
                            hr.SetPreviewLook(Mathf.LerpAngle(startPreviewPitch, lookDown, k), hy.eulerAngles.y);
                        }
                    }
#endif
                    yield return null;
                }
                Quaternion yawEnd = Quaternion.Euler(0f, head.eulerAngles.y, 0f);
                dioramaRoot.position = OverviewPos(yawEnd);
                dioramaRoot.rotation = Quaternion.Euler(pitchDeg, yawOffsetDeg, 0f);
                AimPreviewHead(yawEnd);
            }


            // light the corners one by one while narration runs
            float step = Mathf.Max(0.6f, app.narration.TotalIntroLength() / Mathf.Max(1, beacons.Length));
            float next = 1.5f;
            float timer = 0f;
            for (int i = 0; i < beacons.Length; i++)
            {
                while (timer < next) { timer += Time.deltaTime; yield return null; }
                next += step;
                if (beacons[i] != null) beacons[i].SetVisible(true);
            }
        }
    }
}
