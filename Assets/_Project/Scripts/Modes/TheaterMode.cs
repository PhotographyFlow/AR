using System.Collections;
using UnityEngine;

namespace GhostLap
{
    /// <summary>
    /// One instant of the five-beat Lisboa choreography, in the theater's own units.
    /// Everything here is a pure function of the master time T (no Time.deltaTime, no
    /// AppController, no transform reads), so the live Sequence, the Beat E scrub and the
    /// editor sampling tools all read exactly the same pose.
    /// </summary>
    public struct TheaterSample
    {
        public float sA, sB;              // arc length (m, track space; continuous across beats)
        public float lateralA, lateralB;  // m, left-positive (GhostCar clamps against the walls)
        public float speedA, speedB;      // m/s, d(arc)/dT
        public bool carBCrashed;          // true from the contact instant on
        public float crashT;              // 0..1 spin-out progress (0 = the frame of the hit)
        public float flashIntensity;      // 0..1 contact burst / wall ember
        public float carAShakeYaw;        // deg, decaying rear-end yaw kick on CarA
        public float carBYawDeg;          // deg, spin-out yaw around up (impact-relative)
        public bool wallHit;              // true once the slide has reached the outside wall
    }

    /// <summary>
    /// 1:1 Lisboa Bend theater — zooms the shared diorama from tabletop to real scale and
    /// stages the 1990 final-lap Schumacher vs Häkkinen duel, phase-locked to the five
    /// narration beats (~22 s each): staging, chase, slow-mo contact, aftermath, legacy.
    ///
    /// Sprint 6 — the whole five-beat arc is now ONE master-time pose function
    /// (SampleChoreography). Every frame of the live Sequence and every frame of the Beat E
    /// scrub call it, so playback and timeline always agree.
    ///
    /// ROOT CAUSE of the sprint5-hotfix "cars do not run" bug, kept here so it cannot come
    /// back: Init/Enter set carA.Playing = carB.Playing = false (the theater owns the cars and
    /// GhostCar.Update must not advance them by telemetry time), and the old Sequence called
    /// SetCarsArc(sContact-8, sContact-22) exactly ONCE at the start of Beat A. Its while loop
    /// then advanced nothing but `timer` and the follow camera. With Playing=false nothing
    /// else moved the cars, so both stood still for the whole ~23 s Beat A — a static tableaux,
    /// not a coroutine/state/speed bug. (Beat B additionally teleported back 600 m, Beat C
    /// crawled backwards to the contact point and the crash used a fixed 7.5 m offset straight
    /// through the guardrail.) Sprint 6 replaces all of that with a continuous, wall-clamped
    /// arc schedule.
    /// </summary>
    public class TheaterMode : MonoBehaviour
    {
        public const int LisboaIdx = 2;   // 0 = Mandarin, 1 = Lisboa first apex, 2 = Lisboa complex (theater contact)

        // Beat A/B midpoint weights: carA leads into the corner, so the target leans forward.
        const float CarAWeight = 0.55f;
        const float CarBWeight = 0.45f;

        // ---- Sprint 6 choreography, all arc offsets in metres relative to sContact ----
        // The five beats must fill ~23 s of VO each, so the spans are sized for racing speeds
        // (a 200 m Beat A would crawl at 8 m/s). Beat A opens 1300 m before the contact point
        // and hands over at -820 m; Beat B is the flat-out run that arrives at the Lisboa
        // braking zone (the complex's first apex sits ~22 m past the contact).
        public const float AFromMeters = 1300f;   // Beat A opening frame (also the zoom anchor)
        public const float AToMeters = 820f;      // Beat A -> Beat B handover
        public const float BToMeters = 14f;       // Beat B end; Beat C's lead covers the last 14 m
        public const float CAfterMeters = 85f;    // CarA settles here at the end of Beat C
        public const float DToMeters = 320f;      // Beat D finish (the climb out of Lisboa)

        const float GapAStart = 16f;              // Beat A: CarB tucked in behind CarA
        const float GapAEnd = 12f;
        const float GapBEnd = 6f;                 // Beat B: the tow closes to bumper distance
        const float ImpactGap = 4.6f;             // centre distance at contact (bumper touch)

        const float AttackStartMeters = 80f;      // "last 80 m": CarB pulls out of the tow...
        const float AttackFullMeters = 30f;       // ...and is fully alongside here
        const float AttackMaxLateral = 2.6f;      // m outside the racing line (still clamped)
        const float ImpactLateral = 1.2f;         // m outside at contact (overlaps A's rear corner)

        public const float ContactLeadSeconds = 0.9f;   // Beat C start -> contact (master seconds)
        public const float CrashDuration = 3.2f;         // master seconds of the spin-out slide
        public const float WallHitCrashT = 0.45f;        // crashT of the barrier impact (~81% to the wall; +1.44 s after contact at 3.2 s spin)
        const float CrashSlideMeters = 34f;              // forward slide along the tangent
        const float CrashSpinDegrees = 140f;             // around up (spec: 120-160)
        const float CrashPitchDegrees = 6f;              // small nose/roll tilt while spinning
        const float ShakeSeconds = 0.35f;                // CarA rear-end kick after contact

        // The crash pose is clamped with the SAME constants GhostCar uses, plus a safety margin,
        // so the body never pokes through the sampled outside wall.
        const float HalfCarWidth = 1.1f;                 // == GhostCar.halfCarWidth default
        const float WallMargin = 0.2f;

        public Transform dioramaRoot;
        public GhostCar carA;             // Schumacher #3
        public GhostCar carB;             // Häkkinen #2
        public TrailRibbon trailA, trailB;
        public ImpactFlash flash;
        public GameObject carMeshA, carMeshB;
        public CarDamageVisual damageA, damageB;

        [Header("Choreography")]
        [Tooltip("接触点相对 Lisboa 复合弯 apex（cornerIndices[2]）回退的米数。185 m → 刹车/入弯区，" +
                 "不是弯中（旧的 55 m 落在弯心，晚了约 120-130 m）")]
        public float contactOffsetBeforeLisboa = 185f;
        public float phaseASeconds = 22f;           // staging: both cars rolling toward Lisboa
        public float phaseBSeconds = 22f;           // chase: flat out, CarB attacks
        public float phaseCSeconds = 22f;           // slow-mo contact + spin-out
        public float phaseDSeconds = 22f;           // Schumacher limps on
        public float phaseESeconds = 22f;           // legacy + free replay

        /// <summary>Legacy, non-serialized alias for the editor-only TheaterTimelineProbe (it reads
        /// contactApproachMeters and lives outside this file's ownership). Properties are not
        /// serialized, so Main.unity's stale `contactApproachMeters: 55` is ignored and the new
        /// serialized default (185) wins.</summary>
        public float contactApproachMeters
        {
            get => contactOffsetBeforeLisboa;
            set => contactOffsetBeforeLisboa = value;
        }

        [Header("Zoom-in (tabletop → 1:1) / follow framing")]
        [Tooltip("跟随相机到后车的水平距离（米）；到双车中点还要加 gap×0.55——Beat A/B 建议 10.0")]
        public float theaterAnchorDistance = 10.0f;
        [Tooltip("跟随相机高于双车中点的米数（Rokid 垂直半 FOV≈12.9°，建议 1.75 → 俯角≈9.7°）")]
        public float theaterAnchorDrop = 1.75f;
        [Tooltip("沙盘放大到 1:1 的时长（秒）")]
        public float zoomSeconds = 3.6f;

        [Header("Follow-car (1:1 theater)")]
        [Tooltip("默认开启：镜头每帧跟随两车加权中点（只平移，不接管旋转）")]
        public bool followCar = true;
        [Tooltip("相机向赛道外侧偏移（米），避免贴护栏/穿模")]
        public float followLateral = 2.0f;
        [Tooltip("撞击后 Beat C/D 的跟随距离（米）——看清碰撞/火花/CarB 停驻")]
        public float postCrashDistance = 9.5f;
        [Tooltip("撞击后 Beat C/D 的跟随高度（米）——俯角≈9.1°")]
        public float postCrashHeight = 1.55f;
        [Tooltip("跟随平滑时间（秒）")]
        public float followSmoothTime = 0.25f;
        [Tooltip("剧场内触控板横向拖动 → 转头灵敏度（度 / 输入单位）")]
        public float theaterTouchYawSens = 1.2f;

        static readonly string[] BeatTitlesZh = { "两回合的棋局", "最后一圈的追逐", "葡京弯的 0.5 秒", "带伤冲线", "起点与传奇" };
        static readonly string[] BeatTitlesEn = { "The Two-Heat Gambit", "Final-Lap Chase", "Half a Second at Lisboa", "Limping Home", "Where Rivalries Begin" };

        float sContact, lisboaS, anchorS;
        float crashArcS;                               // arc the wreck comes to rest at (camera pivot)
        float frozenYaw;
        Vector3 lisboaLocal, anchorLocal, impactLocal;
        AppController app => AppController.I;
        Coroutine scenario;
        bool carBcrashed;
        bool carBWallHit;                              // the spin-out already slammed the barrier
        float slowMo = 1f;                             // 1 = normal, 0.3 = slow-motion (affects A-D only)
        readonly float[] beatDur = new float[5];        // per-beat duration computed from the actual VO clips
        float stageGap = GapAStart;                    // staging separation (also the Beat A gap)
        int outsideSign = -1;                          // fixed camera side away from the Lisboa apex

        /// <summary>True while ZoomToRealScale is morphing the diorama and movement is frozen.
        /// AppController uses it to ignore a Recenter that the zoom would overwrite next frame.</summary>
        public bool IsZooming { get; private set; }

        /// <summary>
        /// Main.unity is owned by the scene/step-2 work and still serializes the pre-fix framing
        /// (10.5 / 3.2 / 2.5 / 8.0 / 2.5). Serialized scene values always beat C# field
        /// initializers, so without this migration the new defaults would never reach the device.
        /// Migrates ONLY the exact legacy constants, once: deliberate tuning, or a scene already
        /// updated to the new values, is left untouched. Remove this once Main.unity carries the
        /// new values.
        /// </summary>
        void Awake()
        {
            // All-or-nothing on the exact legacy snapshot: a scene that was deliberately tuned
            // (or already updated to the new values) is never partially overwritten.
            bool legacy = Mathf.Approximately(theaterAnchorDistance, 10.5f)
                       && Mathf.Approximately(theaterAnchorDrop, 3.2f)
                       && Mathf.Approximately(followLateral, 2.5f)
                       && Mathf.Approximately(postCrashDistance, 8.0f)
                       && Mathf.Approximately(postCrashHeight, 2.5f);
            if (!legacy) return;

            theaterAnchorDistance = 10.0f;
            theaterAnchorDrop = 1.75f;
            followLateral = 2.0f;
            postCrashDistance = 9.5f;
            postCrashHeight = 1.55f;
        }

        // =====================================================================================
        //  Pure choreography (public static: the editor sampling tool feeds on these)
        // =====================================================================================

        /// <summary>Master-time instant of the contact. Derived from the beat durations ONLY, so
        /// the live Sequence, the scrub and the sampling tool all agree without having to wait
        /// for a coroutine to set a field. Contact sits ContactLeadSeconds into Beat C.</summary>
        public static float ComputeImpactTime(float[] beatDur)
        {
            if (beatDur == null || beatDur.Length < 3) return -1f;
            return beatDur[0] + beatDur[1] + ContactLeadSeconds;
        }

        /// <summary>Full five-beat pose at master time T. Pure: same T + same track = same pose,
        /// forever. Speeds are the analytic arc derivative (central difference, 0.05 s), which is
        /// what "km/h at this timeline instant" means for both playback and scrubbing.</summary>
        public static TheaterSample SampleChoreography(float T, TrackCenterline track,
                                                       float sContact, float[] beatDur, float impactT)
        {
            PoseCore(T, track, sContact, beatDur, impactT, out TheaterSample s);
            const float h = 0.05f;
            PoseCore(T - h, track, sContact, beatDur, impactT, out TheaterSample before);
            PoseCore(T + h, track, sContact, beatDur, impactT, out TheaterSample after);
            s.speedA = Mathf.Max(0f, (after.sA - before.sA) / (2f * h));
            s.speedB = Mathf.Max(0f, (after.sB - before.sB) / (2f * h));
            return s;
        }

        /// <summary>Sign of the corner's outside in the theater convention (same one Init derives
        /// for the camera): +1 = outside is +right of travel, -1 = outside is left. Computed from
        /// the signed turn between the approach and a point past the apex, so it is stable on a
        /// straight (unlike a per-frame curvature test).</summary>
        public static int OutsideSignAt(TrackCenterline track, float s)
        {
            if (track == null || track.totalLength <= 0f) return -1;
            float L = track.totalLength;
            Vector3 tIn = track.GetTangent(Mathf.Repeat(s - 40f, L));
            Vector3 tOut = track.GetTangent(Mathf.Repeat(s + 120f, L));
            tIn.y = 0f;
            tOut.y = 0f;
            if (tIn.sqrMagnitude < 1e-6f || tOut.sqrMagnitude < 1e-6f) return -1;
            float turn = Vector3.SignedAngle(tIn.normalized, tOut.normalized, Vector3.up);
            return turn >= 0f ? -1 : 1;
        }

        /// <summary>Largest |lateral| (m) the car centre may take toward the OUTSIDE wall at arc s,
        /// keeping half a car body plus a 0.2 m margin inside the barrier. Widths are metres from
        /// the racing line (wallLeft = +left), and outLatSign is the outside in the left-positive
        /// lateral convention (+1 = outside is left). This is the crash wall clamp:
        ///   lateralLimit = wall(outside, sCrash) - halfCarWidth - 0.2   (>= 0)</summary>
        public static float LateralLimit(TrackCenterline track, float s, float outLatSign)
        {
            if (track == null) return 0f;
            track.SampleWidths(s, out float wl, out float wr);
            if (float.IsNaN(wl) || float.IsInfinity(wl)) wl = 4.5f;
            if (float.IsNaN(wr) || float.IsInfinity(wr)) wr = 4.5f;
            float wall = outLatSign > 0f ? wl : wr;
            return Mathf.Max(0f, wall - HalfCarWidth - WallMargin);
        }

        static void PoseCore(float T, TrackCenterline track, float sContact, float[] dur,
                             float impactT, out TheaterSample s)
        {
            s = new TheaterSample();
            s.sA = sContact;
            s.sB = sContact;
            if (track == null || dur == null || dur.Length < 5) return;

            float dA = Mathf.Max(0.01f, dur[0]);
            float dB = Mathf.Max(0.01f, dur[1]);
            float dC = Mathf.Max(0.01f, dur[2]);
            float dD = Mathf.Max(0.01f, dur[3]);
            if (impactT < 0f) impactT = ComputeImpactTime(dur);

            float tB = dA, tC = tB + dB, tD = tC + dC, tEnd = tD + dD;
            float Tc = Mathf.Clamp(T, 0f, tEnd);

            // Outside of the corner in the left-positive lateral convention (+1 = left wall).
            float outLatSign = OutsideSignAt(track, sContact) > 0 ? -1f : 1f;

            if (Tc < tB)
            {
                // ---- Beat A: the two-heat gambit. Both cars are already rolling (v0 ≈ 10 m/s:
                // visible displacement within the first second) and accelerate toward Lisboa;
                // CarB tucks in 16 → 12 m behind, never parked.
                float u = Tc / dA;
                s.sA = Hermite(sContact - AFromMeters, sContact - AToMeters, 0.49f, 1.51f, u);
                s.sB = s.sA - Mathf.Lerp(GapAStart, GapAEnd, u);
                return;
            }

            if (Tc < tC)
            {
                // ---- Beat B: flat out. The tow closes 12 → 6 m; in the last 80 m CarB pulls out
                // of the slipstream toward the outside wall, clamped by the real barrier width.
                float u = (Tc - tB) / dB;
                s.sA = Hermite(sContact - AToMeters, sContact - BToMeters, 0.90f, 1.10f, u);
                s.sB = s.sA - Mathf.Lerp(GapAEnd, GapBEnd, u);
                float attackU = Mathf.InverseLerp(sContact - AttackStartMeters, sContact - AttackFullMeters, s.sA);
                float attack = Mathf.SmoothStep(0f, 1f, attackU);
                float limit = LateralLimit(track, s.sB, outLatSign);
                s.lateralB = outLatSign * Mathf.Min(AttackMaxLateral, limit) * attack;
                return;
            }

            if (Tc < tD)
            {
                // ---- Beat C: braking lead-in, contact at impactT, then the slow-motion spin-out.
                float tc = Tc - impactT;
                float lead = Mathf.Max(0.01f, impactT - tC);

                if (tc < 0f)
                {
                    // Last 14 m: CarA brakes hard (≈36 → 9 m/s) while CarB keeps coming and
                    // closes from outside.
                    float u = Mathf.Clamp01((Tc - tC) / lead);
                    s.sA = Hermite(sContact - BToMeters, sContact, 2.30f, 0.58f, u);
                    s.sB = s.sA - Mathf.Lerp(GapBEnd, ImpactGap, u);
                    float limit = LateralLimit(track, s.sB, outLatSign);
                    float from = Mathf.Min(AttackMaxLateral, limit);
                    s.lateralB = outLatSign * Mathf.Lerp(from, Mathf.Min(ImpactLateral, limit), u);
                    return;
                }

                s.carBCrashed = true;
                float cu = Mathf.Clamp01(tc / CrashDuration);
                s.crashT = cu;
                float e = EaseOutCubic(cu);

                // CarA: 0.35 s of decaying rear-end yaw (~3.5°), then settles and keeps braking
                // through Lisboa to sContact + CAfterMeters.
                float dCa = Mathf.Max(0.01f, dC - lead);
                s.sA = Hermite(sContact, sContact + CAfterMeters, 2.40f, 0.08f, Mathf.Clamp01(tc / dCa));
                s.carAShakeYaw = RearShakeYaw(tc);

                // CarB: loses it, slides forward along the tangent and outward into the wall.
                // The lateral target is re-sampled at the CURRENT slide arc, so the clamp follows
                // the real barrier width (never a fixed 7.5 m through the fence). It starts from
                // the contact lateral (continuous) and is clamped to the local wall limit every
                // frame — the Lisboa outside wall narrows toward the apex, so the body scrapes
                // inward along it instead of popping.
                float slideS = sContact - ImpactGap + CrashSlideMeters * e;
                s.sB = slideS;
                float wallLimit = LateralLimit(track, slideS, outLatSign);
                float startLat = Mathf.Min(ImpactLateral, LateralLimit(track, sContact - ImpactGap, outLatSign));
                float latB = Mathf.Clamp(Mathf.Lerp(startLat, wallLimit, e), 0f, wallLimit);
                s.lateralB = outLatSign * latB;
                s.carBYawDeg = CrashSpinDegrees * e;

                // Two spark spikes, both anchored at the wall side by FlashWorldPosition(): the
                // touch itself and the barrier impact (what the brief calls the enhanced flash —
                // the old code only fired at p0, in the middle of the racing line). Between and
                // after them the wreck keeps a low ember flicker instead of going pitch black.
                float touch = Mathf.Exp(-tc / 0.22f);
                float wallT = CrashDuration * WallHitCrashT;
                s.wallHit = tc >= wallT;
                float slam = s.wallHit ? Mathf.Exp(-(tc - wallT) / 0.30f) : 0f;
                float ember = ResidualGlow(Tc) * Mathf.SmoothStep(0f, 1f, cu);
                s.flashIntensity = Mathf.Max(Mathf.Max(touch, slam), ember);
                return;
            }

            // ---- Beat D / E tail: Schumacher climbs on, CarB parked against the outside wall. ----
            float ud = Mathf.Clamp01((Tc - tD) / dD);
            s.carBCrashed = true;
            s.crashT = 1f;
            s.sA = Hermite(sContact + CAfterMeters, sContact + DToMeters, 0.10f, 1.90f, ud);
            s.sB = sContact - ImpactGap + CrashSlideMeters;
            s.lateralB = outLatSign * LateralLimit(track, s.sB, outLatSign);
            s.carBYawDeg = CrashSpinDegrees;
            s.wallHit = true;
            s.flashIntensity = ResidualGlow(Tc);   // lingering sparks / wall flicker
        }

        /// <summary>Cubic Hermite with ENDPOINT SPEEDS given relative to the segment's average
        /// speed (0.5 / 1.5 = accelerate from half to 1.5x the mean). Expressing them relative
        /// keeps the curve monotone for any VO-driven beat length, which absolute m/s tangents
        /// would not (a longer beat would make the cubic overshoot backwards).</summary>
        static float Hermite(float s0, float s1, float r0, float r1, float u)
        {
            float L = s1 - s0;
            float m0 = r0 * L, m1 = r1 * L;
            float u2 = u * u, u3 = u2 * u;
            float h00 = 2f * u3 - 3f * u2 + 1f;
            float h10 = u3 - 2f * u2 + u;
            float h01 = -2f * u3 + 3f * u2;
            float h11 = u3 - u2;
            return h00 * s0 + h10 * m0 + h01 * s1 + h11 * m1;
        }

        static float EaseOutCubic(float u)
        {
            float k = 1f - u;
            return 1f - k * k * k;
        }

        /// <summary>Decaying sine kick on CarA's rear after the hit (0 at the contact frame, so
        /// the pose does not pop).</summary>
        static float RearShakeYaw(float tc)
        {
            if (tc >= ShakeSeconds) return 0f;
            return 3.5f * Mathf.Sin(tc * 55f) * (1f - tc / ShakeSeconds);
        }

        /// <summary>Deterministic wreck flicker (Perlin, not Random: a scrub to the same master
        /// time must produce the same ember level).</summary>
        static float ResidualGlow(float T)
        {
            return 0.085f + 0.05f * Mathf.PerlinNoise(Mathf.Max(0f, T) * 2.3f, 7.13f);
        }

        // =====================================================================================
        //  Lifecycle
        // =====================================================================================

        public void Init()
        {
            var track = app.track;
            BindDamageVisuals();
            lisboaLocal = track.points[track.cornerIndices[LisboaIdx]];
            lisboaS = track.ArcAt(track.cornerIndices[LisboaIdx]);
            sContact = Mathf.Max(1f, lisboaS - contactOffsetBeforeLisboa);

            // Beat durations first: the staging pose (and the whole choreography) is a function
            // of them, so the zoom anchor can be sampled instead of hard-coded.
            BuildBeatDurations();
            float impactT = ComputeImpactTime(beatDur);
            var stage = SampleChoreography(0f, track, sContact, beatDur, impactT);

            // The zoom must land on the staged duel, not on an empty corner: anchor on the same
            // weighted midpoint the follow uses (CarA 0.55 / CarB 0.45). Ride height keeps the
            // anchor on the cars' plane, so the last zoom frame and the first follow frame
            // describe the same composition (no pop).
            stageGap = Mathf.Abs(stage.sA - stage.sB);
            anchorS = stage.sA * CarAWeight + stage.sB * CarBWeight;
            float ride = carA != null ? carA.rideHeight : 0f;
            anchorLocal = track.GetPosition(stage.sA) * CarAWeight
                        + track.GetPosition(stage.sB) * CarBWeight
                        + Vector3.up * ride;
            impactLocal = track.GetPosition(sContact) + Vector3.up * ride;

            // Fixed outside side for the whole theater: Lisboa is the 3rd right-hander. The
            // data XZ plane is mirrored vs. the real map (positive data turn = scene right),
            // so the camera's outside is -right of travel. Using the live curvature sign
            // would flip this offset whenever the curvature crosses zero on the straight.
            Vector3 tIn = track.GetTangent(Mathf.Repeat(lisboaS - 40f, track.totalLength));
            Vector3 tOut = track.GetTangent(Mathf.Repeat(lisboaS + 40f, track.totalLength));
            tIn.y = 0f; tOut.y = 0f;
            float lisboaTurn = Vector3.SignedAngle(tIn, tOut, Vector3.up);
            outsideSign = lisboaTurn >= 0f ? -1 : 1;

            // The crash pose clamps against the wall with OutsideSignAt(sContact); if the two
            // ever disagree the wreck would be pushed to the wrong side, so say so loudly.
            int signAtContact = OutsideSignAt(track, sContact);
            if (signAtContact != outsideSign)
                Debug.LogWarning($"[Theater] outside sign mismatch: Lisboa={outsideSign}, contact={signAtContact}. Crash clamp uses {signAtContact}.");

            float outLatSign = -signAtContact;
            float crashS = sContact - ImpactGap + CrashSlideMeters;
            crashArcS = crashS;

            track.SampleWidths(sContact, out float contactWl, out float contactWr);
            track.SampleWidths(crashS, out float crashWl, out float crashWr);
            float chaseHorizontal = Mathf.Sqrt(theaterAnchorDistance * theaterAnchorDistance + followLateral * followLateral);
            float crashHorizontal = Mathf.Sqrt(postCrashDistance * postCrashDistance + followLateral * followLateral);
            float chasePitch = Mathf.Atan2(theaterAnchorDrop, chaseHorizontal) * Mathf.Rad2Deg;
            float crashPitch = Mathf.Atan2(postCrashHeight, crashHorizontal) * Mathf.Rad2Deg;

            Debug.Log($"[Theater] contactOffsetBeforeLisboa={contactOffsetBeforeLisboa:F0} m → sContact={sContact:F1} m @T={impactT:F2}s " +
                      $"(Lisboa apex s={lisboaS:F1}; turn-in s≈1800-1810) | contact widths L={contactWl:F2}/R={contactWr:F2} m, " +
                      $"outside limit {LateralLimit(track, sContact, outLatSign):F2} m | " +
                      $"Sprint6 beats (master s): A {sContact - AFromMeters:F0}→{sContact - AToMeters:F0} m | " +
                      $"B {sContact - AToMeters:F0}→{sContact - BToMeters:F0} m | " +
                      $"C→{sContact + CAfterMeters:F0} m | D→{sContact + DToMeters:F0} m | " +
                      $"first Lisboa apex s={track.ArcAt(track.cornerIndices[1]):F0} | " +
                      $"crash wall clamp {LateralLimit(track, crashS, outLatSign):F2} m outside @s={crashS:F1} " +
                      $"widths L={crashWl:F2}/R={crashWr:F2} (wall - halfCar {HalfCarWidth} - {WallMargin}) | " +
                      $"camera chase d={theaterAnchorDistance:F1} + lat {followLateral:F1} h={theaterAnchorDrop:F2} → pitch {chasePitch:F1}° | " +
                      $"post-crash d={postCrashDistance:F1} + lat {followLateral:F1} h={postCrashHeight:F2} → pitch {crashPitch:F1}°");

            if (carMeshA != null) carMeshA.SetActive(false);
            if (carMeshB != null) carMeshB.SetActive(false);
            carA.Playing = false;
            carB.Playing = false;
        }

        /// <summary>Late-bind the two damage visuals to the textured model children. The scene
        /// stores only the component + car refs; CarDamageVisual's modelRoot/identity are runtime
        /// fields, so a scene reload must rediscover the first MeshRenderer (the prefab's Model
        /// child) and tell it which driver it belongs to. Idempotent across theater entries.</summary>
        void BindDamageVisuals()
        {
            if (damageA == null && carA != null) damageA = carA.GetComponent<CarDamageVisual>();
            if (damageB == null && carB != null) damageB = carB.GetComponent<CarDamageVisual>();
            if (damageA != null) damageA.BindCar(false, ModelRootOf(carA));
            if (damageB != null) damageB.BindCar(true, ModelRootOf(carB));
        }

        static Transform ModelRootOf(GhostCar car)
        {
            if (car == null) return null;
            // The scene keeps the old "Mesh" container (TheaterMode.carMeshA/B points at it) and
            // the textured prefab is its child. Prefer that prefab root: it carries the identity
            // rotation, so the damage Roll/Pitch are applied in car space, and it cannot be
            // confused with a pooled debris shard (those live under CarDamageFX).
            Transform container = car.transform.Find("Mesh");
            if (container != null)
            {
                for (int i = 0; i < container.childCount; i++)
                {
                    var c = container.GetChild(i);
                    if (c.name.Contains("Textured")) return c;
                }
                var mf = container.GetComponentInChildren<MeshFilter>(true);
                if (mf != null) return mf.transform.parent != null ? mf.transform.parent : mf.transform;
            }
            var mr = car.GetComponentInChildren<MeshRenderer>(true);
            return mr != null ? mr.transform : null;
        }

        /// <summary>Root yaw that turns the track's travel direction at the anchor to face the viewer's forward.</summary>
        Quaternion ApproachRotation(Quaternion headYaw)
        {
            Vector3 tangent = app.track.GetTangent(anchorS);
            Vector3 dir = new Vector3(tangent.x, 0f, tangent.z).normalized;   // travel direction → into screen
            Vector3 fwd = Vector3.ProjectOnPlane(headYaw * Vector3.forward, Vector3.up).normalized;
            float yaw = Vector3.SignedAngle(dir, fwd, Vector3.up);
            return Quaternion.Euler(0f, yaw, 0f);
        }

        /// <summary>Scale of the diorama right now (1:1500 in the tabletop, 1 at the track).</summary>
        float Scale => dioramaRoot.localScale.x;

        public void Enter()
        {
            // Overview parks the shared carA root inactive (and both trails off). Bring them back
            // BEFORE Init so the staging sample, ride height and zoom all run against live roots.
            // overview.ghost == carA, so this is the same object the sand table hid.
            if (carA != null) carA.gameObject.SetActive(true);
            if (carB != null) carB.gameObject.SetActive(true);
            ClearTrail(trailA);   // no stale 1:1500 ribbon from the last tabletop lap
            ClearTrail(trailB);
            // At 1:1 there is no sand-table floor: the road is the ground.
            if (app != null && app.locomotion != null) app.locomotion.SetWorldFloorY(null);
            Init();   // refresh anchors/fields every entry (robust against Start-time ordering)
            if (scenario != null) StopCoroutine(scenario);
            IsZooming = false;
            SetLocomotionLocked(false);   // never inherit a freeze from an interrupted zoom
            slowMo = 1f;
            ResetCrashState();
            // Chase is the default shot on every entry; the zoom must not fight a follow
            // target left over from a previous run, so park it before the morph starts.
            followCar = true;
            if (app != null && app.locomotion != null) app.locomotion.ClearFollowTarget(true);
            scenario = StartCoroutine(Sequence());
            // After Sequence's ShowMode(2) so the theater HUD ends in the "following" state.
            if (app != null && app.hud != null) app.hud.SetFollowActive(true);
            // the theater master-drives both cars; disable self-advancing (Overview hands over Playing=true)
            carA.Playing = false;
            carB.Playing = false;
            carA.TimeScale = slowMo;
            carB.TimeScale = slowMo;
            // at real scale the camera stands ON the road — the wayfinding ribbons would surround it
            SetRibbons(false);
        }

        /// <summary>TrailRibbon exposes no Clear(); its mesh is private but the MeshFilter it adds
        /// in Awake is ours to clear. The next LateUpdate rebuilds the ribbon from the freshly
        /// staged arc, so this only guarantees no residue from the previous mode is ever shown.</summary>
        static void ClearTrail(TrailRibbon trail)
        {
            if (trail == null) return;
            trail.enabled = true;
            var mf = trail.GetComponent<MeshFilter>();
            if (mf != null && mf.sharedMesh != null) mf.sharedMesh.Clear();
        }

        void SetRibbons(bool on)
        {
            if (dioramaRoot == null) return;
            foreach (var n in new[] { "NeonCenterline", "NeonEdgeLeft", "NeonEdgeRight" })
            {
                var t = dioramaRoot.Find(n);
                if (t != null) t.gameObject.SetActive(on);
            }
        }

        /// <summary>Zoom transition gate: locked = zero speed / no vertical / no turn; unlocked =
        /// the standard theater envelope (walking speed, 35 m radius, 75°/s turn — the same
        /// baseline AppController applies for the Theater state, including the 1:1 vertical
        /// range and no world floor).</summary>
        void SetLocomotionLocked(bool locked)
        {
            var loco = app != null ? app.locomotion : null;
            if (loco == null) return;
            // Keep the 35 m radius while locking speed: SetProfile(..., maxRadius=0, ...)
            // would clamp an existing walking offset back to the origin on the first zoom
            // frame (visible jump). Zero speeds are enough to lock movement.
            if (locked)
            {
                loco.SetProfile(0f, 0f, 35f, true, -1.2f, 10f);
                loco.SetTurnProfile(0f, false);   // the zoom owns the landing yaw: no touch turning
            }
            else
            {
                loco.SetProfile(4.5f, 1.5f, 35f, true, -1.2f, 10f);
                loco.SetTurnProfile(75f, true);
            }
        }

        public void Exit()
        {
            if (scenario != null) StopCoroutine(scenario);
            scenario = null;
            IsZooming = false;
            SetLocomotionLocked(false);   // undo the zoom freeze if we exit mid-transition
            if (app != null && app.locomotion != null) app.locomotion.ClearFollowTarget(false);
            if (app != null && app.hud != null) app.hud.SetFollowActive(false);
            slowMo = 1f;
            ResetCrashState();
            carA.Playing = false;
            carB.Playing = false;
            carA.TimeScale = 1f;
            carB.TimeScale = 1f;
            if (carMeshA != null) carMeshA.SetActive(false);
            if (carMeshB != null) carMeshB.SetActive(false);
            // Every non-theater mode is car-free: park both roots and trails on the way out
            // (to Overview AND to Guide). TheaterMode.Enter re-activates them; Overview.Enter
            // hides carA again, so the chain is idempotent in both directions.
            if (trailA != null) trailA.enabled = false;
            if (trailB != null) trailB.enabled = false;
            if (carA != null) carA.gameObject.SetActive(false);
            if (carB != null) carB.gameObject.SetActive(false);
            SetRibbons(true);   // wayfinding ribbons matter again at tabletop scale
            app.narration.StopAll();
            app.hud.SetSubtitle("", "");
        }

        public void Replay() { Enter(); }

        public bool FollowCar => followCar;

        /// <summary>HUD follow toggle. Off parks the camera where it is (keepCurrentPosition:
        /// true — no snap back); on lets the next scenario frame re-acquire the cars with the
        /// 0.25 s smoothing so the camera glides back instead of cutting.</summary>
        public void ToggleFollowCar()
        {
            followCar = !followCar;
            if (!followCar && app != null && app.locomotion != null)
                app.locomotion.ClearFollowTarget(true);
            if (app != null && app.hud != null) app.hud.SetFollowActive(followCar);
        }

        public void ToggleSlowMo()
        {
            slowMo = slowMo > 0.5f ? 0.3f : 1f;
            if (carA != null) carA.TimeScale = slowMo;
            if (carB != null) carB.TimeScale = slowMo;
            // keep the HUD status badge in sync (Sprint 2 B contract); ShowMode also resets it
            if (app != null && app.hud != null) app.hud.SetSlowMoActive(slowMo < 0.5f);
            // Note: slowMo scales the MASTER clock only (`timer += Time.deltaTime * slowMo`).
            // The crash tween is expressed in master seconds too, so 0.3x stretches the
            // spin-out for free and the scrub stays aligned with playback.
        }

        IEnumerator Sequence()
        {
            var hud = app.hud;
            var strings = app.strings;
            var track = app.track;
            hud.ShowMode(2);
            hud.SetFactChips(string.Join("  ·  ", strings.factTagsZh));
            app.hud.SetHint(strings.Ui("look_hint", false) + "   " + strings.Ui("drag_time", false) + "   " + strings.Ui("drag_view", false),
                            strings.Ui("look_hint", true) + "   " + strings.Ui("drag_time", true));

            float yaw = app.cameraHead != null ? app.cameraHead.eulerAngles.y : 0f;
            Quaternion headYaw = Quaternion.Euler(0f, yaw, 0f);
            frozenYaw = yaw;

            float impactT = ComputeImpactTime(beatDur);
            float total = TotalTime();

            // Stage the duel on the Beat A opening frame (T = 0). The zoom scales the city
            // around the two cars, and the first follow frame reproduces this pose exactly.
            ApplySample(SampleChoreography(0f, track, sContact, beatDur, impactT));
            IsZooming = true;
            SetLocomotionLocked(true);
            yield return ZoomToRealScale(zoomSeconds, headYaw);
            IsZooming = false;
            SetLocomotionLocked(false);
            foreach (var b in FindObjectsOfType<Beacon>(true)) b.SetVisible(false);

            if (carMeshA != null) carMeshA.SetActive(true);
            if (carMeshB != null) carMeshB.SetActive(true);
            ResetCrashState();   // B on the racing line, sparks cleared before the chase starts

            // The head kept whatever yaw it had when the zoom started (possibly 90° off the
            // road). Frame 1 must already be the chase composition: aim horizontally at the
            // same weighted midpoint the follow uses, hand the aim to the per-frame damper,
            // then cut the translation onto the exact target+offset pose.
            UpdateFollowTarget(0f);   // follow target + auto-aim for frame 1 (no pop)
            if (app.locomotion != null)
            {
                Vector3 focus = FollowFocusPoint(0f);
                app.locomotion.AlignFacingWorldPoint(focus);
                app.locomotion.SetAutoAimTarget(focus, followSmoothTime);
                app.locomotion.SnapFollowNow();
            }

            // ---------- Beats A-D: one continuous pose function, zero teleports ----------
            for (int beat = 0; beat < 4; beat++)
            {
                PlayBeat(beat);
                // Beat B opens on the hard cut: snap to the chase pose and re-aim instantly so
                // the flat-out run starts already framed on the two cars, not drifting in.
                if (beat == 1)
                {
                    UpdateFollowTarget(0f);
                    if (app.locomotion != null)
                    {
                        Vector3 focus = FollowFocusPoint(0f);
                        app.locomotion.AlignFacingWorldPoint(focus);
                        app.locomotion.SetAutoAimTarget(focus, followSmoothTime);
                        app.locomotion.SnapFollowNow();
                    }
                }
                float t0 = BeatStart(beat);
                float dur = beatDur[beat];
                float timer = 0f;
                while (timer < dur)
                {
                    timer += Time.deltaTime * slowMo;
                    float T = t0 + timer;
                    var smp = SampleChoreography(T, track, sContact, beatDur, impactT);
                    ApplySample(smp);
                    // Beats A-D: touchpad x = look around. Beat E owns x for the timeline.
                    TheaterTouchYaw();
                    UpdateFollowTarget(ImpactBlendAt(T, impactT));
                    hud.SetTimeline(T / total, T);
                    yield return null;
                }
            }

            // ---------- Beat E: legacy + free replay (timeline scrub) ----------
            PlayBeat(4);
            Debug.Log("[Theater] phase E begin");
            hud.ShowAftermath(strings, false);
            float Tend = total;
            float Tfree = BeatStart(4);   // continues from the end of Beat D
            while (true)
            {
                var d = app.input != null ? app.input.DragDelta : Vector2.zero;
                bool scrub = false;
                // Beat E priority: DragDelta.x scrubs and NEVER also turns the head. HudController
                // exposes no IsTimelineDragging in this sprint, so the beat itself is the gate
                // (Beats A-D call TheaterTouchYaw, this loop does not).
                if (Mathf.Abs(d.x) > 0.01f)
                {
                    Tfree = Mathf.Clamp(Tfree + d.x * 0.5f, 0f, Tend);
                    scrub = true;
                }
                if (app.input != null && app.input.ConfirmPressed) { Tfree = 0f; scrub = true; }
                // Pose the cars for the current scrub instant every frame (not only on drag
                // frames), then refresh the follow target from the freshly posed cars.
                var smp = SampleChoreography(Tfree, track, sContact, beatDur, impactT);
                ApplySample(smp);
                if (Mathf.Abs(d.y) > 0.01f && app.cameraHead != null)
                {
                    Vector3 pivot = dioramaRoot.TransformPoint(Scale * anchorLocal);
                    dioramaRoot.RotateAround(pivot, Vector3.up, -d.y * 0.12f);
                }
                float blend = ImpactBlendAt(Tfree, impactT);
                UpdateFollowTarget(blend);   // follow + auto-aim target, every Beat E frame
                // A timeline jump must land on that instant, not glide there over seconds:
                // translation snaps and the horizontal aim is re-aligned at the same instant.
                if (scrub && app.locomotion != null)
                {
                    Vector3 focus = FollowFocusPoint(blend);
                    app.locomotion.AlignFacingWorldPoint(focus);
                    app.locomotion.SetAutoAimTarget(focus, followSmoothTime);
                    app.locomotion.SnapFollowNow();
                }
                hud.SetTimeline(Tfree / Tend, Tfree);
                yield return null;
            }
        }

        /// <summary>Write one sampled instant onto both cars + the flash. THE single place that
        /// touches the cars, shared by live playback, the Beat E scrub and the zoom staging, so
        /// a scrub always shows exactly the frame playback showed.</summary>
        void ApplySample(TheaterSample smp)
        {
            if (carA != null)
            {
                carA.speed = smp.speedA;            // public GhostCar field (engine audio reads it)
                carA.PlaceAtArc(smp.sA, smp.lateralA);
                carA.SnapAttitude();                // exact LookRotation(tangent): no inverted/smoothed heading
                // Contact kick: a small decaying yaw layered ON TOP of the ground attitude.
                // GhostCar's grounding math is untouched; next frame rebuilds the base attitude.
                if (Mathf.Abs(smp.carAShakeYaw) > 0.001f)
                    carA.transform.localRotation *= Quaternion.Euler(0f, smp.carAShakeYaw, 0f);
            }

            if (carB != null)
            {
                carB.speed = smp.speedB;
                // Both branches place by arc + lateral (GhostCar clamps the lateral inside the
                // sampled walls); the crashed branch then replaces the racing attitude with the
                // spin-out pose. Nothing outside ApplySample calls PlaceAtArc/SnapAttitude on B
                // while carBcrashed is true — that guard is what keeps the wreck from being
                // snapped back to the racing tangent.
                carB.PlaceAtArc(smp.sB, smp.lateralB);
                carB.SnapAttitude();
                if (smp.carBCrashed)
                {
                    carB.transform.localRotation *= Quaternion.Euler(
                        CrashPitchDegrees * smp.crashT, smp.carBYawDeg, 0f);
                }
            }

            // Contact flash: one burst when the master time crosses the touch, a second (the
            // enhanced one) when the slide slams the barrier, a full clear when the timeline is
            // rewound below the contact, and a per-frame pose so the effect follows the wall and
            // the ember flicker.
            bool crossed = smp.carBCrashed && !carBcrashed;
            bool wallCrossed = smp.wallHit && !carBWallHit;
            bool rewound = !smp.carBCrashed && carBcrashed;
            carBcrashed = smp.carBCrashed;
            carBWallHit = smp.wallHit;
            if (flash != null)
            {
                Vector3 flashPos = FlashWorldPosition(smp);
                if (crossed) flash.Burst(flashPos, 0.7f);
                if (wallCrossed) flash.Burst(flashPos, 1f);
                if (rewound) flash.ResetFlash();
                flash.SetPose(flashPos, smp.flashIntensity);
            }

            // Damage visuals ride the exact same master sample as the cars/flash: the crossing
            // frame spawns each car's car-specific damage (shards are deduped inside
            // CarDamageVisual), and ApplyCrashVisual runs every frame so a Beat E scrub to any
            // post-impact instant shows the correct wing loss / suspension collapse / smoke.
            float damageElapsed = smp.carBCrashed ? smp.crashT * CrashDuration : 0f;
            if (crossed)
            {
                Vector3 damageDir = FollowTangent(sContact);
                if (damageA != null && carA != null)
                    damageA.TriggerImpact(carA.transform.position + Vector3.up * 0.5f - carA.transform.forward * 1.6f, damageDir);
                if (damageB != null && carB != null)
                    damageB.TriggerImpact(carB.transform.position + Vector3.up * 0.5f + carB.transform.forward * 1.6f, damageDir);
            }
            if (damageA != null) damageA.ApplyCrashVisual(smp.carBCrashed, damageElapsed);
            if (damageB != null) damageB.ApplyCrashVisual(smp.carBCrashed, damageElapsed);
            if (rewound)
            {
                if (damageA != null) damageA.ResetDamage();
                if (damageB != null) damageB.ResetDamage();
            }
        }

        /// <summary>Flash anchor: at the wall beside the sliding/parked CarB (not at the contact
        /// p0), pushed 0.5 m further out so the sparks read against the barrier.</summary>
        Vector3 FlashWorldPosition(TheaterSample smp)
        {
            if (carB == null) return ImpactWorldPoint();
            Vector3 tan = FollowTangent(smp.sB);
            return carB.transform.position + Vector3.up * 0.55f + OutsideDirection(tan) * 0.5f;
        }

        /// <summary>Theater touch turning (Beats A-D only): add the horizontal swipe to the head
        /// yaw on top of whatever the user already turned to. Follow only translates, so this
        /// never fights the camera. Beat E consumes DragDelta.x for the timeline instead.</summary>
        void TheaterTouchYaw()
        {
            if (app == null || app.input == null || app.locomotion == null) return;
            float dx = app.input.DragDelta.x;
            if (Mathf.Abs(dx) < 0.01f) return;
            app.locomotion.AddYawDegrees(dx * theaterTouchYawSens);
        }

        /// <summary>Per-beat duration: never shorter than the Inspector value (22 s default),
        /// and long enough for the real VO clip to finish (+0.6 s tail). A missing clip
        /// falls back to the Inspector value (22 s).</summary>
        void BuildBeatDurations()
        {
            var beats = app != null && app.strings != null ? app.strings.lisboaBeats : null;
            float[] minDur = { phaseASeconds, phaseBSeconds, phaseCSeconds, phaseDSeconds, phaseESeconds };
            for (int i = 0; i < beatDur.Length; i++)
            {
                float min = Mathf.Max(0.1f, minDur[i]);
                AudioClip vo = beats != null && i < beats.Length ? beats[i].vo : null;
                beatDur[i] = vo != null ? Mathf.Max(min, vo.length + 0.6f) : Mathf.Max(min, 22f);
            }
        }

        /// <summary>Master-time offset at which beat idx starts.</summary>
        float BeatStart(int idx)
        {
            float t = 0f;
            for (int i = 0; i < idx && i < beatDur.Length; i++) t += beatDur[i];
            return t;
        }

        float TotalTime()
        {
            float t = 0f;
            for (int i = 0; i < beatDur.Length; i++) t += beatDur[i];
            if (t <= 0.001f)   // not built yet: fall back to the Inspector values
                t = phaseASeconds + phaseBSeconds + phaseCSeconds + phaseDSeconds + phaseESeconds;
            return t;
        }

        void PlayBeat(int idx)
        {
            var strings = app.strings;
            var hud = app.hud;
            if (idx < strings.lisboaBeats.Length)
            {
                hud.SetBeatTitle(BeatTitlesZh[Mathf.Min(idx, BeatTitlesZh.Length - 1)], BeatTitlesEn[Mathf.Min(idx, BeatTitlesEn.Length - 1)]);
                var b = strings.lisboaBeats[idx];
                app.narration.StopAll();
                var cue = new StringsData.Cue { id = b.id, zh = b.zh, en = b.en, vo = b.vo, voLen = b.voLen };
                app.narration.PlayCues(new[] { cue });
            }
        }

        /// <summary>Undo a crashed B: clear the spark burst. The next ApplySample puts B back on
        /// the racing line by itself (the pose is derived, not stored).</summary>
        void ResetCrashState()
        {
            carBcrashed = false;
            carBWallHit = false;
            if (flash != null) flash.ResetFlash();
            if (damageA != null) damageA.ResetDamage();
            if (damageB != null) damageB.ResetDamage();
        }

        /// <summary>Weighted midpoint of the two live car transforms (world). Beat A/B contract:
        /// CarA 0.55 / CarB 0.45.</summary>
        Vector3 WeightedCarMidpoint()
        {
            Vector3 a = carA != null ? carA.transform.position : Vector3.zero;
            Vector3 b = carB != null ? carB.transform.position : a;
            return a * CarAWeight + b * CarBWeight;
        }

        /// <summary>Arc length matching WeightedCarMidpoint (used for tangent/curvature).</summary>
        float WeightedArcMidpoint()
        {
            if (carA == null) return anchorS;
            if (carB == null) return carA.arcS;
            return carA.arcS * CarAWeight + carB.arcS * CarBWeight;
        }

        /// <summary>Contact point in world space (track-local anchor transformed by the
        /// diorama, so a Phase E yaw drag keeps it attached to the city).</summary>
        Vector3 ImpactWorldPoint()
        {
            return dioramaRoot != null ? dioramaRoot.TransformPoint(impactLocal) : WeightedCarMidpoint();
        }

        /// <summary>Horizontal travel tangent at arc s, rotated into world by the diorama.
        /// Flattened so the chase height never inherits track banking.</summary>
        Vector3 FollowTangent(Quaternion dioramaRot, float s)
        {
            if (app == null || app.track == null) return Vector3.forward;
            Vector3 t = Vector3.ProjectOnPlane(dioramaRot * app.track.GetTangent(s), Vector3.up);
            if (t.sqrMagnitude < 1e-8f)
                t = Vector3.ProjectOnPlane(dioramaRot * Vector3.forward, Vector3.up);
            return t.sqrMagnitude > 1e-8f ? t.normalized : Vector3.forward;
        }

        Vector3 FollowTangent(float s)
        {
            return FollowTangent(dioramaRoot != null ? dioramaRoot.rotation : Quaternion.identity, s);
        }

        /// <summary>Camera side away from the Lisboa apex. Fixed at Init from the corner's
        /// signed turn (the data plane is mirrored, so a positive data turn is the scene's
        /// right-hander and the outside is -right of travel). The old per-frame curvature
        /// test flipped this 2.5 m offset whenever curvature crossed zero on the straight.</summary>
        Vector3 OutsideDirection(Vector3 tangent)
        {
            Vector3 side = Vector3.Cross(Vector3.up, tangent);   // right of travel
            if (side.sqrMagnitude < 1e-8f) return Vector3.zero;
            side.Normalize();
            return side * outsideSign;
        }

        /// <summary>Offset from the followed point to the camera head (world): behind the
        /// travel direction, above the road, pushed to the outside of the corner.</summary>
        Vector3 FollowOffset(Vector3 tangent, float s, float distance, float height)
        {
            return -tangent * distance + Vector3.up * height + OutsideDirection(tangent) * followLateral;
        }

        /// <summary>Distance behind the WEIGHTED MIDPOINT such that the camera sits
        /// theaterAnchorDistance behind the rear car. The midpoint is gap*frontWeight ahead
        /// of the rear car, so without this term the gap put CarB only a few metres from the
        /// camera and a large chase gap put it behind the camera.</summary>
        float ChaseDistance()
        {
            float gap = 0f;
            float frontWeight = CarAWeight;
            if (carA != null && carB != null)
            {
                gap = Mathf.Abs(carA.arcS - carB.arcS);
                frontWeight = carA.arcS >= carB.arcS ? CarAWeight : CarBWeight;
            }
            return theaterAnchorDistance + gap * frontWeight;
        }

        /// <summary>Zoom/recenter framing uses the fixed staging gap, so the last zoom frame
        /// exactly matches the first follow frame.</summary>
        float StageChaseDistance => theaterAnchorDistance + stageGap * CarAWeight;

        /// <summary>The exact world point the chase follows AND aims at for a given contact
        /// blend: the weighted two-car midpoint before impact, the blended midpoint → impact
        /// point after it. Both SetFollowWorldTarget and SetAutoAimTarget use this one point, so
        /// translation and gaze can never disagree about where the subject is.</summary>
        Vector3 FollowFocusPoint(float impactBlend)
        {
            impactBlend = carBcrashed ? Mathf.Clamp01(impactBlend) : 0f;
            Vector3 mid = WeightedCarMidpoint();
            return impactBlend > 0.001f
                ? Vector3.Lerp(mid, ImpactWorldPoint(), impactBlend)
                : mid;
        }

        /// <summary>One chase frame. impactBlend: 0 = pure two-car midpoint (Beat A/B),
        /// 0.5 = half midpoint / half impact point (contact), 1 = pure impact point (late
        /// Beat D / aftermath). Translation only — CameraLocomotion owns rotation, and the
        /// user's MoveAxis/ElevateAxis stays additive on top. The auto-aim target is always the
        /// same point the follow uses; follow off clears it so the user's look is never fought.</summary>
        void UpdateFollowTarget(float impactBlend)
        {
            var loco = app != null ? app.locomotion : null;
            if (!followCar)
            {
                if (loco != null) loco.SetAutoAimTarget(null);
                return;
            }
            if (loco == null) return;

            float blend = carBcrashed ? Mathf.Clamp01(impactBlend) : 0f;
            Vector3 target = FollowFocusPoint(blend);

            // Post-contact the camera frames the wreck: use its own arc for the offset direction
            // (A's arc keeps running to sContact+320 and would swing the offset around the
            // corner, orbiting the camera while Schumacher drives away).
            float s = blend > 0.001f
                ? Mathf.Lerp(WeightedArcMidpoint(), crashArcS, blend)
                : WeightedArcMidpoint();
            Vector3 tangent = FollowTangent(s);
            float distance = blend > 0.001f ? postCrashDistance : ChaseDistance();
            float height = blend > 0.001f ? postCrashHeight : theaterAnchorDrop;
            loco.SetFollowWorldTarget(target, FollowOffset(tangent, s, distance, height), followSmoothTime);
            loco.SetAutoAimTarget(target, followSmoothTime);
        }

        /// <summary>Master-time → contact blend for the follow (live and scrub): pre-impact is
        /// the moving two-car midpoint; C holds 50/50 on the wreck; D ramps to the parked CarB so
        /// the sparks stay framed while Schumacher drives away; E holds 100%.</summary>
        float ImpactBlendAt(float T, float impactT)
        {
            if (impactT < 0f || T < impactT) return 0f;
            float tD = BeatStart(3);
            float tE = BeatStart(4);
            if (T < tD) return 0.5f;
            if (T < tE) return Mathf.Lerp(0.5f, 1f, Mathf.Clamp01((T - tD) / Mathf.Max(0.01f, beatDur[3])));
            return 1f;
        }

        /// <summary>Tabletop → 1:1 transition that scales the diorama AROUND the theater anchor
        /// instead of dollying it 20 m away. The anchor stays at (almost) the same spot in view,
        /// so the city grows around the player and the model never "flies off" when the event
        /// starts. The rotation is slerped from the current pose to the approach-aligned pose
        /// around the same pinned anchor (no instant yaw snap).</summary>
        IEnumerator ZoomToRealScale(float dur, Quaternion headYaw)
        {
            float s0 = Mathf.Max(1e-6f, dioramaRoot.localScale.x);
            Quaternion rot0 = dioramaRoot.rotation;
            Vector3 anchorWorld0 = dioramaRoot.TransformPoint(anchorLocal);
            Quaternion rot1 = ApproachRotation(headYaw);

            Vector3 head = app.cameraHead != null ? app.cameraHead.position : Vector3.zero;
            // Land already in the chase composition: the anchor (two-car midpoint at 1:1)
            // goes to head - offset, i.e. head = midpoint + offset. Because anchorLocal
            // includes rideHeight and the follow tangent uses the same anchorS/curvature,
            // the first follow frame reproduces this pose exactly (no jump at zoom end).
            Vector3 tangent1 = FollowTangent(rot1, anchorS);
            Vector3 offset1 = FollowOffset(tangent1, anchorS, StageChaseDistance, theaterAnchorDrop);
            Vector3 anchorWorld1 = head - offset1;

            for (float t = 0f; t < dur; t += Time.deltaTime)
            {
                float k = Mathf.SmoothStep(0f, 1f, t / dur);
                float s = Mathf.Exp(Mathf.Lerp(Mathf.Log(s0), 0f, k));   // log(1) = 0 → ends at 1:1
                Quaternion rot = Quaternion.Slerp(rot0, rot1, k);
                Vector3 anchor = Vector3.Lerp(anchorWorld0, anchorWorld1, k);
                dioramaRoot.localScale = Vector3.one * s;
                dioramaRoot.rotation = rot;
                dioramaRoot.position = anchor - rot * (s * anchorLocal);
                yield return null;
            }
            dioramaRoot.localScale = Vector3.one;
            dioramaRoot.rotation = rot1;
            dioramaRoot.position = anchorWorld1 - rot1 * anchorLocal;
        }

        /// <summary>Recenter while inside the theater: keep 1:1 scale and put the two-car
        /// staging anchor back in front of the current gaze (same chase framing as the zoom
        /// landing). AppController turns the follow off first, so this pose is not overwritten
        /// by the next follow frame. (The old path ran the overview re-placement, which shrank
        /// the city back to a 1:1500 sand table.)</summary>
        public void RecenterInFront(Quaternion headYaw)
        {
            if (dioramaRoot == null) return;
            Quaternion R = ApproachRotation(headYaw);
            Vector3 head = app.cameraHead != null ? app.cameraHead.position : Vector3.zero;
            // Same chase pose as the zoom landing (AppController turns the follow off first,
            // so this recenter is not overwritten by the next follow frame).
            Vector3 tangent = FollowTangent(R, anchorS);
            Vector3 anchorWorld = head - FollowOffset(tangent, anchorS, StageChaseDistance, theaterAnchorDrop);
            dioramaRoot.localScale = Vector3.one;
            dioramaRoot.rotation = R;
            dioramaRoot.position = anchorWorld - R * anchorLocal;
        }
    }
}
