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
        public float lateralA, lateralB;  // m, LEFT-positive (legacy; derived from the right-positive fields)
        public float lateralRightA, lateralRightB; // m, RIGHT-positive (driver's right = +wallRight side)
        public float yawA, yawB;          // deg, around up; + = nose toward the driver's RIGHT wall
        public float speedA, speedB;      // m/s, d(arc)/dT
        public bool carBCrashed;          // true from the contact instant on
        public bool crashed { get => carBCrashed; set => carBCrashed = value; } // named alias for previews
        public float crashElapsed;        // s, dt = T - impactT (negative before the contact)
        public float crashT;              // 0..1 crash-choreography progress (0 = contact, 1 = at rest)
        public float flashIntensity;      // 0..1 contact burst / wall ember
        public float carAShakeYaw;        // deg, decaying rear-end yaw kick on CarA (also inside yawA)
        public float carBYawDeg;          // deg, alias of yawB (probe compatibility)
        public bool wallHit;              // true once the slide has reached the outside (right) wall
        public float sContact;            // arc of the contact (so previews never need an instance)
        public float sWallHit;            // centre arc of CarB when its nose reaches the right barrier
        public float lateralRightWallHit; // CarB centre lateral (right-positive) at the barrier
        public float yawWallHit;          // CarB yaw (deg) at the barrier
    }

    /// <summary>
    /// 1:1 Lisboa Bend theater — zooms the shared diorama from tabletop to real scale and
    /// stages the 1990 final-lap Schumacher vs Häkkinen duel, phase-locked to the five
    /// narration beats (~22 s each): staging, chase, slow-mo contact, aftermath, legacy.
    ///
    /// Sprint 7 — the last 3 s before contact and the whole crash are ONE pure function of
    /// dt = T - impactT (SampleChoreography / CrashPose): the 60 m/s approach, the defensive
    /// move, the corner contact, the 70 m slide into the DRIVER-RIGHT barrier, the nose-crush
    /// wall hit and the parked wreck. Normal playback, 0.3x slow motion and the Beat E scrub
    /// all read exactly the same pose, and CarA never brakes at the contact: it carries 60 m/s
    /// into Lisboa, ~45 m/s at the apex and 35 m/s up the San Francisco climb.
    ///
    /// The camera is a small state machine — Follow (default chase) -> Classic (fixed
    /// broadcast tripod at wallHit + 50 m, looking back at the cars) -> Free (manual look) ->
    /// Follow — exposed as CycleCameraMode() for the HUD button, plus PreviewCrashAt(dt) for
    /// the editor/render tooling (no AppController needed).
    ///
    /// ROOT CAUSE of the sprint5-hotfix "cars do not run" bug, kept here so it cannot come
    /// back: Init/Enter set carA.Playing = carB.Playing = false (the theater owns the cars and
    /// GhostCar.Update must not advance them by telemetry time), and the old Sequence called
    /// SetCarsArc(sContact-8, sContact-22) exactly ONCE at the start of Beat A. Its while loop
    /// then advanced nothing but `timer` and the follow camera. With Playing=false nothing
    /// else moved the cars, so both stood still for the whole ~23 s Beat A — a static tableaux,
    /// not a coroutine/state/speed bug. (Beat B additionally teleported back 600 m, Beat C
    /// crawled backwards to the contact point and the crash used a fixed 7.5 m offset straight
    /// through the guardrail.) The dt pose function replaces all of that with a continuous,
    /// OBB-clamped schedule.
    /// </summary>
    public class TheaterMode : MonoBehaviour
    {
        public const int LisboaIdx = 2;   // 0 = Mandarin, 1 = Lisboa first apex, 2 = Lisboa complex (theater contact)

        // Beat A/B midpoint weights: carA leads into the corner, so the target leans forward.
        const float CarAWeight = 0.55f;
        const float CarBWeight = 0.45f;

        // ---- Sprint 7 crash choreography (1990 Lisboa, deterministic) ----
        // Everything from dt = T - impactT = -3 s onward is ONE pure function of dt, so live
        // playback, the 0.3x slow motion and the Beat E scrub show exactly the same pose.
        //
        // HARD SIGN CONVENTION: right = Vector3.Cross(Vector3.up, tangent) = the driver's right
        // = the +wallRight side. Right-positive lateral is measured from the RACING LINE (the
        // centerline the widths are sampled from): right barrier at +wallRight, left barrier at
        // -wallLeft. The AC wL width here includes a left service/verge BEYOND the visible
        // asphalt, so the stage-1 lateral values are calibrated to the rendered road edges
        // (~-4.6..+2.2 m in the preview), not to the (wR-wL)/2 midpoint. This crash goes into
        // the DRIVER-RIGHT barrier; nothing is mirrored.
        //
        // Beat A/B hand over 180 m (3 s at 60 m/s) before the contact so the staging/chase pose
        // can land exactly on the stage-1 opening frame (same s, gap, lateral and 60 m/s).
        public const float AFromMeters = 1300f;   // Beat A opening frame (also the zoom anchor)
        public const float AToMeters = 900f;      // Beat A -> Beat B handover (Beat A ends at ~27 m/s)
        public const float BToMeters = 180f;      // Beat B hands over to stage 1 here (dt = -3 s)
        public const float PreContactSeconds = 3f;   // dt window of stage 1
        public const float PreContactSpeed = 60f;    // m/s, both cars on the straight
        public const float ContactLeadSeconds = 0.9f; // Beat C start -> contact (master seconds)

        public const float WallHitDelay = 1.7f;   // s after contact, CarB nose reaches the right wall
        public const float CrashDuration = 4f;    // s after contact, wreck at rest / pose held
        public const float CrashSlideMeters = 70f;   // stage 3 forward arc (from the contact arc)
        public const float CrashCreepMeters = 25f;   // stage 5 creep along the barrier
        public const float CrashWallSpeed = 28f;     // m/s at the barrier hit
        public const float CrashSpinDegrees = 55f;   // yaw at the barrier (nose into the right wall)
        public const float RestYawDegrees = 5f;      // yaw at rest (4-8 spec; 5 keeps the corner inside)
        public const float ImpactGap = 4.2f;         // centre distance at contact: 4.2 m body, bumpers touch

        // Real body: 4.2 m long x 1.798 m wide (half length 2.1, half width 0.9). GhostCar's
        // halfCarWidth is serialized 1.1 in Main.unity; the crash clamp below uses the REAL
        // half width so the body (not the old conservative 1.1) defines the barrier gap.
        public const float BodyHalfLength = 2.1f;
        public const float BodyHalfWidth = 0.9f;
        public const float WallRestMargin = 0.25f;    // rest centre -> wallRight - 1.15

        // Stage 1 lateral line (right-positive: - is the driver's left). Raycasts against the
        // rendered Env_Direct mesh show the AC width ARRAY SIDES are mirrored at this straight:
        // the visual RIGHT barrier is ~10.77 m (AC wallLeft≈9.9), the visual LEFT barrier is
        // ~1.77 m (AC wallRight≈1.2). VisualWidths() below swaps + offsets the arrays; both
        // cars stay on the rendered asphalt and the crash goes into the rendered RIGHT wall.
        const float StageGapStart = 10f;       // CarB tucked 10 m behind at dt = -3
        const float DefensiveFrom = 1.0f;      // CarA starts right of the line on the wide side
        const float DefensiveTo = 0.2f;        // ...then defends left toward the line
        const float AttackFrom = 0.0f;         // CarB tucked just left of CarA
        const float AttackTo = -0.6f;          // CarB pulls out left to attack
        const float AttackYawDeg = -3f;        // CarB's left flick while pulling out (0 at the contact frame)
        const float ShakeSeconds = 0.25f;      // CarA rear-end yaw kick
        const float ShakeYawDeg = 2.5f;        // +/- 2.5 deg
        const float CarAAccel = 4f;            // m/s^2 after contact (60 -> 35)
        const float CarACruiseSpeed = 35f;     // m/s up the San Francisco climb

        // AC wall arrays → rendered Env_Direct barrier distance. The raycast at sContact hits
        // 10.77 m on the driver-right and 1.77 m on the driver-left; AC wallLeft/wallRight are
        // 9.9/1.17, i.e. the side labels are mirrored. This offset also covers the barrier face.
        const float VisualBarrierOffset = 0.55f;

        // Classic broadcast camera (C contract: CameraLocomotion.SetClassicCamera).
        public const float ClassicAheadMeters = 50f;  // wallHitS + 50 = s 1902.6 (wL 4.77)
        public const float ClassicHeight = 2.4f;
        public const float ClassicLeftOffset = 1.2f;  // visible asphalt is narrow here; stay just left of the line

        const float GapAStart = 16f;              // Beat A: CarB tucked in behind CarA
        const float GapAEnd = 12f;
        const float GapBEnd = StageGapStart;      // Beat B closes to the stage-1 start gap

        // Legacy wall helpers (LateralLimit / OutsideSignAt stay public for the probe/tests).
        const float HalfCarWidth = 1.1f;          // == old GhostCar.halfCarWidth default
        const float WallMargin = 0.2f;


        public Transform dioramaRoot;
        public GhostCar carA;             // Schumacher #3
        public GhostCar carB;             // Häkkinen #2
        public TrailRibbon trailA, trailB;
        public ImpactFlash flash;
        public GameObject carMeshA, carMeshB;
        public CarDamageVisual damageA, damageB;

        [Header("Choreography")]
        [Tooltip("接触点相对 Lisboa 复合弯 apex（cornerIndices[2]）回退的米数。200 m → sContact = " +
                 "lisboaS - 200（该点可见路面约 -4.6..+2.2 m，AC wL 含左侧服务道）")]
        public float contactOffsetBeforeLisboa = 200f;
        public float phaseASeconds = 22f;           // staging: both cars rolling toward Lisboa
        public float phaseBSeconds = 22f;           // chase: flat out, CarB attacks
        public float phaseCSeconds = 22f;           // slow-mo contact + right-wall slide
        public float phaseDSeconds = 22f;           // Schumacher limps on
        public float phaseESeconds = 22f;           // legacy + free replay

        /// <summary>Legacy, non-serialized alias for the editor-only TheaterTimelineProbe (it reads
        /// contactApproachMeters and lives outside this file's ownership). Properties are not
        /// serialized, so Main.unity's stale `contactApproachMeters: 55` is ignored and the new
        /// serialized default (200) wins.</summary>
        public float contactApproachMeters
        {
            get => contactOffsetBeforeLisboa;
            set => contactOffsetBeforeLisboa = value;
        }

        [Header("Zoom-in (tabletop → 1:1) / follow framing")]
        [Tooltip("跟随相机到后车的水平距离（米）；到双车中点还要加 gap×0.55——2.8 m 贴近双车观察")]
        public float theaterAnchorDistance = 2.8f;
        [Tooltip("跟随相机高于双车中点的米数（1.75 m 俯视双车与弯道走线更清晰）")]
        public float theaterAnchorDrop = 1.75f;
        [Tooltip("沙盘放大到 1:1 的时长（秒）")]
        public float zoomSeconds = 3.6f;

        [Header("Follow-car (1:1 theater)")]
        [Tooltip("默认开启：镜头每帧跟随两车加权中点（只平移，不接管旋转）")]
        public bool followCar = true;
        [Tooltip("相机向赛道外侧偏移（米），0 时自动按视觉路宽居中偏右、远离左侧护栏")]
        public float followLateral = 0.0f;
        [Tooltip("撞击后 Beat C/D 的跟随距离（米）——看清碰撞/火花/CarB 停驻")]
        public float postCrashDistance = 4.2f;
        [Tooltip("撞击后 Beat C/D 的跟随高度（米）")]
        public float postCrashHeight = 1.65f;
        [Tooltip("跟随平滑时间（秒）——0.06 s 紧跟高速过弯不拖入左侧护栏")]
        public float followSmoothTime = 0.06f;

        static readonly string[] BeatTitlesZh = { "两回合的棋局", "最后一圈的追逐", "葡京弯的 0.5 秒", "带伤冲线", "起点与传奇" };
        static readonly string[] BeatTitlesEn = { "The Two-Heat Gambit", "Final-Lap Chase", "Half a Second at Lisboa", "Limping Home", "Where Rivalries Begin" };

        /// <summary>Theater view state: Follow (chase), Classic (fixed broadcast tripod), Free
        /// (manual look, no follow). The HUD button cycles Follow -> Classic -> Free -> Follow.</summary>
        public enum TheaterView { Follow, Classic, Free }

        float sContact, lisboaS, anchorS;
        float wallHitS, restS, classicS;                // crash / rest / classic-camera arcs
        float crashArcS;                               // arc the wreck comes to rest at (camera pivot)
        float frozenYaw;
        Vector3 lisboaLocal, anchorLocal, impactLocal, classicLocal;
        AppController app => AppController.I;
        Coroutine scenario;
        bool carBcrashed;
        bool carBWallHit;                              // the slide already slammed the right barrier
        float slowMo = 1f;                             // 1 = normal, 0.3 = slow-motion (affects A-D only)
        readonly float[] beatDur = new float[5];        // per-beat duration computed from the actual VO clips
        float stageGap = GapAStart;                    // staging separation (also the Beat A gap)
        TheaterView view = TheaterView.Follow;
        float currentBlend;                            // last ImpactBlendAt() (camera mode switches)
        int outsideSign = -1;                          // fixed camera side away from the Lisboa apex
        Vector3 _theaterHeadOrigin;
        Vector3 _theaterForward = Vector3.forward;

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
            bool legacy = (Mathf.Approximately(theaterAnchorDistance, 10.5f)
                        && Mathf.Approximately(theaterAnchorDrop, 3.2f)
                        && Mathf.Approximately(followLateral, 2.5f)
                        && Mathf.Approximately(postCrashDistance, 8.0f)
                        && Mathf.Approximately(postCrashHeight, 2.5f))
                       || (Mathf.Approximately(theaterAnchorDistance, 10.0f)
                        && Mathf.Approximately(theaterAnchorDrop, 1.75f)
                        && Mathf.Approximately(followLateral, 2.0f)
                        && Mathf.Approximately(postCrashDistance, 9.5f)
                        && Mathf.Approximately(postCrashHeight, 1.55f))
                       || (Mathf.Approximately(theaterAnchorDistance, 7.5f)
                        && Mathf.Approximately(theaterAnchorDrop, 3.0f)
                        && Mathf.Approximately(followLateral, 2.6f)
                        && Mathf.Approximately(postCrashDistance, 8.5f)
                        && Mathf.Approximately(postCrashHeight, 2.6f))
                       || (Mathf.Approximately(theaterAnchorDistance, 4.6f)
                        && Mathf.Approximately(theaterAnchorDrop, 2.1f)
                        && Mathf.Approximately(followLateral, 0.0f)
                        && Mathf.Approximately(postCrashDistance, 5.8f)
                        && Mathf.Approximately(postCrashHeight, 1.9f));
            if (!legacy) return;

            theaterAnchorDistance = 2.8f;
            theaterAnchorDrop = 1.75f;
            followLateral = 0.0f;
            postCrashDistance = 4.2f;
            postCrashHeight = 1.65f;
            if (Mathf.Approximately(followSmoothTime, 0.25f))
                followSmoothTime = 0.06f;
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

        /// <summary>Legacy centre-only lateral limit toward the OUTSIDE wall at arc s (kept for
        /// the editor probe / external callers). The crash itself now clamps the whole yawed
        /// oriented body with ClampRight + ObbRightExtent, using the real 0.9 m half width.
        ///   lateralLimit = wall(outside, s) - halfCarWidth - 0.2   (>= 0)</summary>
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
            s.sContact = sContact;
            s.crashElapsed = -1f;   // safe pre-contact default (0 would mean the impact frame)
            if (track == null || dur == null || dur.Length < 5) return;

            float dA = Mathf.Max(0.01f, dur[0]);
            float dB = Mathf.Max(0.01f, dur[1]);
            float dC = Mathf.Max(0.01f, dur[2]);
            float dD = Mathf.Max(0.01f, dur[3]);
            if (impactT < 0f) impactT = ComputeImpactTime(dur);

            float tB = dA, tC = tB + dB, tD = tC + dC, tEnd = tD + dD;
            float Tc = Mathf.Clamp(T, 0f, tEnd);
            float dt = Tc - impactT;
            // Every pre-contact sample must carry a NEGATIVE crashElapsed: ApplySample feeds it
            // to CarDamageVisual.ApplyDeterministicState, where 0 means the impact frame.
            s.crashElapsed = dt;

            // ---- The last 3 s before contact and the whole crash are ONE pure function of dt.
            // Normal playback, 0.3x slow motion and the Beat E scrub all land here.
            if (dt >= -PreContactSeconds)
            {
                CrashPose(dt, Tc, track, sContact, ref s);
                return;
            }

            // ---- Staging / chase before the crash window. Beat B is retargeted to hand over
            // exactly at dt = -3: same arc, gap, lateral and 60 m/s as stage 1's first frame.
            float tHandover = impactT - PreContactSeconds;
            if (Tc < tB)
            {
                // Beat A: the two-heat gambit. Both cars already roll (≈7 m/s opening) and
                // accelerate toward Lisboa; CarB tucks in 16 → 12 m behind, never parked.
                float u = Mathf.Clamp01(Tc / dA);
                s.sA = Hermite(sContact - AFromMeters, sContact - AToMeters, 0.49f, 1.51f, u);
                s.sB = s.sA - Mathf.Lerp(GapAStart, GapAEnd, u);
                return;
            }

            // Beat B: flat out, 22 -> 60 m/s, the tow closes 12 -> 10 m and the pair drifts
            // from the racing line onto the stage-1 line (defensive left for A, attack left
            // for B). Duration is the beat minus the 2.1 s now owned by stage 1.
            float dBp = Mathf.Max(0.01f, tHandover - tB);
            float uB = Mathf.Clamp01((Tc - tB) / dBp);
            // Beat A's own endpoint speed (r1 = 1.51 x its average), so the A -> B handover is
            // speed-continuous even if the VO makes Beat A longer/shorter than 22 s.
            float vAEnd = 1.51f * (AFromMeters - AToMeters) / dA;
            s.sA = HermiteAbs(sContact - AToMeters, sContact - BToMeters, vAEnd, PreContactSpeed, dBp, uB);
            s.sB = s.sA - Mathf.Lerp(GapAEnd, GapBEnd, uB);
            float latU = SmoothStep01(uB);
            s.lateralRightA = Mathf.Lerp(0f, DefensiveFrom, latU);
            s.lateralRightB = Mathf.Lerp(0f, AttackFrom, latU);
            s.lateralA = -s.lateralRightA;
            s.lateralB = -s.lateralRightB;
        }

        /// <summary>
        /// Stages 1-5 of the crash, as a pure function of dt = T - impactT.
        ///   dt [-3, 0]   CarA defends left on the approach; CarB tucks in then pulls left and
        ///                its right-front corner touches CarA's left-rear corner at dt = 0.
        ///   dt [0, 1.7]  CarB's front suspension collapses: it slides right across the line
        ///                into the right barrier, +70 m, 60 -> 28 m/s, 0 -> +55 deg yaw. The
        ///                whole oriented body (4.2 x 1.8 m) is kept inside wallRight every frame.
        ///   dt >= 1.7    nose on the right barrier, then the wreck straightens (55 -> 5 deg)
        ///                and creeps +25 m at the wall, 28 -> 0 m/s, and stays parked.
        /// CarA never brakes at contact: 60 m/s, ~45 at the Lisboa apex, 35 up the climb.
        /// </summary>
        static void CrashPose(float dt, float T, TrackCenterline track, float sContact, ref TheaterSample s)
        {
            s.sContact = sContact;
            s.crashElapsed = dt;
            s.sWallHit = sContact + CrashSlideMeters;

            if (dt < 0f)
            {
                // ---- Stage 1: the last 3 s at ~60 m/s on the straight ----
                float u = Mathf.Clamp01((dt + PreContactSeconds) / PreContactSeconds);
                s.sA = sContact + PreContactSpeed * dt;
                float gap = Mathf.Lerp(StageGapStart, ImpactGap, SmoothStep01(u));
                s.sB = s.sA - gap;

                s.lateralRightA = ClampRight(track, s.sA, DefensiveLateral(dt), DefensiveYaw(dt));
                s.lateralRightB = ClampRight(track, s.sB, AttackLateral(dt), AttackYaw(dt));
                s.yawA = DefensiveYaw(dt);
                s.yawB = AttackYaw(dt);
                s.lateralA = -s.lateralRightA;
                s.lateralB = -s.lateralRightB;
                s.carBYawDeg = s.yawB;
                return;
            }

            s.carBCrashed = true;
            s.crashT = Mathf.Clamp01(dt / CrashDuration);

            // ---- CarA: shaken but in control; 60 m/s at contact, 35 m/s up the hill ----
            s.sA = CarAArc(dt, sContact);
            float shake = RearShakeYaw(dt);
            s.carAShakeYaw = shake;
            s.yawA = shake;
            s.lateralRightA = ClampRight(track, s.sA, CarALateral(dt), s.yawA);

            float sWall = sContact + CrashSlideMeters;
            bool wall = dt >= WallHitDelay;
            s.wallHit = wall;

            if (!wall)
            {
                // ---- Stage 3: slide right into the barrier ----
                float u = Mathf.Clamp01(dt / WallHitDelay);
                float e = SmoothStep01(u);
                s.sB = HermiteAbs(sContact - ImpactGap, sWall, PreContactSpeed, CrashWallSpeed, WallHitDelay, u);
                float yaw = CrashSpinDegrees * e;   // 0 at the contact frame -> +55 at the wall
                // The whole OBB must stay inside the right barrier. The wall is sampled at the
                // FRONT-RIGHT CORNER's own arc (it is ahead of the centre by ~0.47 m at 55 deg
                // and the barrier narrows there), so the corner — not the centre — just touches.
                float limit = WallRightLimit(track, s.sB, yaw);
                s.lateralRightB = ClampRight(track, s.sB, Mathf.Lerp(AttackTo, limit, e), yaw);
                s.yawB = yaw;
            }
            else
            {
                // ---- Stages 4-5: nose on the wall, straighten, creep, park ----
                float creepSeconds = Mathf.Max(0.01f, CrashDuration - WallHitDelay);
                float u = Mathf.Clamp01((dt - WallHitDelay) / creepSeconds);
                s.sB = HermiteAbs(sWall, sWall + CrashCreepMeters, CrashWallSpeed, 0f, creepSeconds, u);
                s.yawB = Mathf.Lerp(CrashSpinDegrees, RestYawDegrees, SmoothStep01(u));
                VisualWidths(track, s.sB, out float _, out float wr);
                float extent = ObbRightExtent(s.yawB);
                // Hug the barrier with a 1.15 m centre margin, but never let the corner poke
                // through while the yaw is still large (the OBB limit wins when it is tighter).
                float margin = Mathf.Max(BodyHalfWidth + WallRestMargin, extent);
                s.lateralRightB = ClampRight(track, s.sB,
                    Mathf.Min(wr - margin, WallRightLimit(track, s.sB, s.yawB)), s.yawB);
            }

            s.lateralRightWallHit = WallRightLimit(track, sWall, CrashSpinDegrees);
            s.yawWallHit = CrashSpinDegrees;
            s.lateralA = -s.lateralRightA;
            s.lateralB = -s.lateralRightB;
            s.carBYawDeg = s.yawB;

            // Two spark spikes anchored at the right wall: the touch itself and the barrier
            // impact; between/after them the wreck keeps a low ember flicker.
            float touch = Mathf.Exp(-dt / 0.22f);
            float slam = wall ? Mathf.Exp(-(dt - WallHitDelay) / 0.30f) : 0f;
            float ember = ResidualGlow(T) * Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(dt / CrashDuration));
            s.flashIntensity = Mathf.Max(Mathf.Max(touch, slam), ember);
        }

        /// <summary>Stable stage-1 CarA lateral (right-positive): hold slightly right of the
        /// visible road centre, then defend left between dt -1.5 and -0.2.</summary>
        static float DefensiveLateral(float dt)
        {
            if (dt <= -1.5f) return DefensiveFrom;
            if (dt >= -0.2f) return DefensiveTo;
            return Mathf.Lerp(DefensiveFrom, DefensiveTo, SmoothStep01((dt + 1.5f) / 1.3f));
        }

        static float DefensiveYaw(float dt)
        {
            if (dt <= -1.5f || dt >= -0.2f) return 0f;
            float u = (dt + 1.5f) / 1.3f;
            return -ShakeYawDeg * Mathf.Sin(u * Mathf.PI);   // -2.5 deg steering twitch, 0 at both ends
        }

        /// <summary>CarB tucks in behind CarA, then pulls out LEFT (-right) in the last second.</summary>
        static float AttackLateral(float dt)
        {
            if (dt <= -1f) return AttackFrom;
            if (dt >= 0f) return AttackTo;
            return Mathf.Lerp(AttackFrom, AttackTo, SmoothStep01((dt + 1f) / 1f));
        }

        /// <summary>CarB's steering flick while it pulls out left: a small negative yaw in the
        /// middle of the move, back to 0 exactly at dt = 0 so its right-front corner meets
        /// CarA's left-rear corner square-on.</summary>
        static float AttackYaw(float dt)
        {
            if (dt <= -1f || dt >= 0f) return 0f;
            return AttackYawDeg * Mathf.Sin((dt + 1f) * Mathf.PI);
        }

        /// <summary>CarA arc after contact: constant 4 m/s^2 from 60 to 35 m/s, then the climb
        /// at 35 m/s. At Lisboa (+200 m) the car is doing ≈44.7 m/s.</summary>
        static float CarAArc(float dt, float sContact)
        {
            if (dt <= 0f) return sContact + PreContactSpeed * dt;
            float tAccel = (PreContactSpeed - CarACruiseSpeed) / CarAAccel;   // 6.25 s
            float tau = Mathf.Min(dt, tAccel);
            float d = PreContactSpeed * tau - 0.5f * CarAAccel * tau * tau;
            if (dt > tAccel) d += CarACruiseSpeed * (dt - tAccel);
            return sContact + d;
        }

        /// <summary>CarA after contact: rejoins the racing line within 1.0 s (the left barrier
        /// narrows to ~1.8 m from the line around s=1830, so a slower return would drag the car
        /// along the wall; 1.0 s keeps >=0.4 m clearance at ~2.5 g), then runs the normal line
        /// through Lisboa and up the climb.</summary>
        static float CarALateral(float dt)
        {
            if (dt <= 0f) return DefensiveTo;
            return Mathf.Lerp(DefensiveTo, 0f, SmoothStep01(dt / 1f));
        }

        /// <summary>Half-width of the yawed body along the track's right axis:
        /// HL*|sin(yaw)| + HW*cos(yaw). At 55 deg this is 2.24 m (the front-right corner), at
        /// 0 deg 0.9 m. Used to clamp the centre, never just the centreline point.</summary>
        public static float ObbRightExtent(float yawDeg)
        {
            float r = yawDeg * Mathf.Deg2Rad;
            return BodyHalfLength * Mathf.Abs(Mathf.Sin(r)) + BodyHalfWidth * Mathf.Abs(Mathf.Cos(r));
        }

        /// <summary>Rendered barrier distances at arc s (positive = metres from the racing line).
        /// The AC width arrays are side-mirrored relative to Env_Direct at Lisboa (raycast:
        /// visual right 10.77 / left 1.77 at sContact; AC 9.9/1.17). Swap them and add the
        /// barrier-face offset so the whole car body can reach the RENDERED right wall without
        /// using the mirrored raw array. TrackCenterline is not modified.</summary>
        static void VisualWidths(TrackCenterline track, float s, out float visualLeft, out float visualRight)
        {
            visualLeft = 0f;
            visualRight = 0f;
            if (track == null) return;
            track.SampleWidths(s, out float acLeft, out float acRight);
            if (float.IsNaN(acLeft) || float.IsInfinity(acLeft)) acLeft = 4.5f;
            if (float.IsNaN(acRight) || float.IsInfinity(acRight)) acRight = 4.5f;
            visualRight = Mathf.Max(0f, acLeft + VisualBarrierOffset);
            visualLeft = Mathf.Max(0f, acRight + VisualBarrierOffset);
        }

        /// <summary>Clamp a right-positive centre offset so the whole yawed body stays inside the
        /// RENDERED barriers (visual left/right from VisualWidths) at the CENTRE's arc.</summary>
        static float ClampRight(TrackCenterline track, float s, float rightOffset, float yawDeg)
        {
            if (track == null) return rightOffset;
            VisualWidths(track, s, out float vl, out float vr);
            float extent = ObbRightExtent(yawDeg);
            float min = -(Mathf.Max(0f, vl - extent));
            float max = Mathf.Max(0f, vr - extent);
            if (max < min) max = min;
            return Mathf.Clamp(rightOffset, min, max);
        }

        /// <summary>Centre limit (right-positive) that puts the FRONT-RIGHT corner exactly on the
        /// RENDERED right barrier. The corner sits ahead of the centre by
        /// HL*cos(yaw) - HW*|sin(yaw)| metres; the barrier is sampled at the corner's arc.
        /// Clamping the centre to this value keeps the whole yawed body inside the visual wall.</summary>
        static float WallRightLimit(TrackCenterline track, float sCenter, float yawDeg)
        {
            if (track == null) return float.MaxValue;
            float r = yawDeg * Mathf.Deg2Rad;
            float ahead = BodyHalfLength * Mathf.Cos(r) - BodyHalfWidth * Mathf.Abs(Mathf.Sin(r));
            VisualWidths(track, sCenter + ahead, out float _, out float vr);
            return vr - ObbRightExtent(yawDeg);
        }

        /// <summary>Arc-distance Hermite with ENDPOINT SPEEDS in m/s. The tangents are capped at
        /// 2.8 L so a long VO-driven beat can never make the cubic run backwards; for the
        /// 22 s beats the cap is inactive and the handover speed is exactly v1.</summary>
        static float HermiteAbs(float s0, float s1, float v0, float v1, float seconds, float u)
        {
            float L = s1 - s0;
            if (Mathf.Abs(L) < 1e-4f) return s0;
            u = Mathf.Clamp01(u);
            if (L < 0f) return Mathf.Lerp(s0, s1, u);
            float cap = 2.8f * L;
            float m0 = Mathf.Clamp(v0 * seconds, -cap, cap);
            float m1 = Mathf.Clamp(v1 * seconds, -cap, cap);
            float u2 = u * u, u3 = u2 * u;
            float h00 = 2f * u3 - 3f * u2 + 1f;
            float h10 = u3 - 2f * u2 + u;
            float h01 = -2f * u3 + 3f * u2;
            float h11 = u3 - u2;
            return h00 * s0 + h10 * m0 + h01 * s1 + h11 * m1;
        }

        static float SmoothStep01(float u)
        {
            u = Mathf.Clamp01(u);
            return u * u * (3f - 2f * u);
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

        /// <summary>Decaying sine kick on CarA's rear after the hit (0 at the contact frame, so
        /// the pose does not pop). ±2.5 deg over 0.25 s, no braking, no loss of control.</summary>
        static float RearShakeYaw(float tc)
        {
            if (tc < 0f || tc >= ShakeSeconds) return 0f;
            return ShakeYawDeg * Mathf.Sin(tc * 55f) * (1f - tc / ShakeSeconds);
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

            // Crash geometry: the contact is 200 m before the apex, the right barrier hit +70 m
            // after the contact, the wreck rests +25 m later, and the classic tripod stands
            // 50 m past the barrier hit on the driver's-left edge of the road (s ≈ 1902.6).
            wallHitS = sContact + CrashSlideMeters;
            restS = wallHitS + CrashCreepMeters;
            crashArcS = restS;
            classicS = wallHitS + ClassicAheadMeters;
            Vector3 classicTan = track.GetTangent(classicS);
            Vector3 classicLeft = -Vector3.Cross(Vector3.up, classicTan);
            if (classicLeft.sqrMagnitude < 1e-6f) classicLeft = Vector3.right;
            classicLocal = track.GetPosition(classicS)
                         + classicLeft.normalized * ClassicLeftOffset
                         + Vector3.up * ClassicHeight;

            VisualWidths(track, sContact, out float contactWl, out float contactWr);
            VisualWidths(track, wallHitS, out float wallWl, out float wallWr);
            VisualWidths(track, restS, out float restWl, out float restWr);
            VisualWidths(track, classicS, out float classicWl, out float classicWr);
            float wallExtent = ObbRightExtent(CrashSpinDegrees);
            float restExtent = ObbRightExtent(RestYawDegrees);
            float wallCentre = WallRightLimit(track, wallHitS, CrashSpinDegrees);
            float restCentre = Mathf.Min(restWr - Mathf.Max(BodyHalfWidth + WallRestMargin, restExtent),
                                         WallRightLimit(track, restS, RestYawDegrees));
            float chaseHorizontal = Mathf.Sqrt(theaterAnchorDistance * theaterAnchorDistance + followLateral * followLateral);
            float crashHorizontal = Mathf.Sqrt(postCrashDistance * postCrashDistance + followLateral * followLateral);
            float chasePitch = Mathf.Atan2(theaterAnchorDrop, chaseHorizontal) * Mathf.Rad2Deg;
            float crashPitch = Mathf.Atan2(postCrashHeight, crashHorizontal) * Mathf.Rad2Deg;

            Debug.Log($"[Theater] contactOffsetBeforeLisboa={contactOffsetBeforeLisboa:F0} m → sContact={sContact:F1} m @T={impactT:F2}s " +
                      $"(Lisboa apex s={lisboaS:F1}) | contact widths L={contactWl:F2}/R={contactWr:F2} m, road centre {((contactWr - contactWl) * 0.5f):F2} right | " +
                      $"Sprint7 beats (master s): A {sContact - AFromMeters:F0}→{sContact - AToMeters:F0} m | " +
                      $"B {sContact - AToMeters:F0}→{sContact - BToMeters:F0} m (60 m/s) | stage1 dt[-3,0] | " +
                      $"crash +{CrashSlideMeters:F0} m → +{CrashCreepMeters:F0} m | " +
                      $"first Lisboa apex s={track.ArcAt(track.cornerIndices[1]):F0} | " +
                      $"right-wall hit s={wallHitS:F1} widths L={wallWl:F2}/R={wallWr:F2} centre={wallCentre:F2} (OBB {wallExtent:F2} @{CrashSpinDegrees:F0}°, corner-window wall) | " +
                      $"rest s={restS:F1} widths L={restWl:F2}/R={restWr:F2} centre={restCentre:F2} | " +
                      $"classic cam s={classicS:F1} (wall+{ClassicAheadMeters:F0}) left {ClassicLeftOffset:F1} m h={ClassicHeight:F1} " +
                      $"widths L={classicWl:F2}/R={classicWr:F2} | " +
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
            EnsureWheelRigs();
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
            // Follow is the default shot on every entry; the zoom must not fight a follow
            // target left over from a previous run, so park it (and any classic tripod) before
            // the morph starts.
            followCar = true;
            view = TheaterView.Follow;
            currentBlend = 0f;
            if (app != null && app.locomotion != null)
            {
                app.locomotion.SetClassicCamera(false, Vector3.zero, Vector3.zero);
                app.locomotion.ClearFollowTarget(true);
            }
            scenario = StartCoroutine(Sequence());
            // After Sequence's ShowMode(2) so the theater HUD ends in the "follow" state.
            UpdateCameraHud();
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
        /// per-view envelope (Follow/Classic keep horizontal locomotion locked so Rokid 3DoF stays
        /// strictly on-track; Free unlocks full 35 m walking + 75 deg/s turn).</summary>
        void SetLocomotionLocked(bool locked)
        {
            var loco = app != null ? app.locomotion : null;
            if (loco == null) return;
            if (locked)
            {
                loco.SetProfile(0f, 0f, 35f, true, -1.2f, 10f);
                loco.SetTurnProfile(0f, false);   // the zoom owns the landing yaw: no touch turning
            }
            else
            {
                SetLocomotionForView(view);
            }
        }

        void SetLocomotionForView(TheaterView mode)
        {
            var loco = app != null ? app.locomotion : null;
            if (loco == null) return;
            if (mode == TheaterView.Free)
            {
                loco.SetProfile(1.8f, 0.75f, 35f, true, -1.2f, 10f);
                loco.SetTurnProfile(75f, true);
            }
            else
            {
                // Keep horizontal locomotion stationary in Follow/Classic; vertical ▲/▼ still works.
                loco.SetProfile(0f, 0.75f, 0f, true, -1.2f, 10f);
                loco.SetTurnProfile(0f, false);
            }
        }

        public void Exit()
        {
            if (scenario != null) StopCoroutine(scenario);
            scenario = null;
            IsZooming = false;
            view = TheaterView.Free;
            SetLocomotionLocked(false);   // undo any lock cleanly before returning to Overview/Guide
            if (app != null && app.locomotion != null)
            {
                app.locomotion.SetClassicCamera(false, Vector3.zero, Vector3.zero);
                app.locomotion.ClearFollowTarget(false);
            }
            if (app != null && app.hud != null) app.hud.SetFollowActive(false);
            view = TheaterView.Follow;
            followCar = true;
            slowMo = 1f;
            ResetCrashState();
            carA.Playing = false;
            carB.Playing = false;
            carA.TimeScale = 1f;
            carB.TimeScale = 1f;
            _wheelRigA?.ResetPose();
            _wheelRigB?.ResetPose();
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

        static readonly float[] PreviewBeatDur = { 22f, 22f, 22f, 22f, 22f };

        /// <summary>
        /// Editor/render preview of one crash instant: dtAfterContact &lt; 0 is the approach,
        /// 0..1.7 the slide, 1.7..4 the barrier hit + creep, &gt;4 the parked wreck. Resolves the
        /// track from the cars themselves (no AppController.I), computes the same pure pose the
        /// live Sequence and the Beat E scrub use, then places both cars (arc + right-positive
        /// lateral + yaw + speed) and binds/applies the damage visuals if their components are
        /// present. Safe to call repeatedly with different dt; never saves the scene.
        /// </summary>
        public void PreviewCrashAt(float dtAfterContact)
        {
            var track = TrackOrNull;
            if (track == null || track.points == null || track.points.Length < 2
                || track.cornerIndices == null || track.cornerIndices.Length <= LisboaIdx)
            {
                Debug.LogWarning("[Theater] PreviewCrashAt: no track/corner data available.");
                return;
            }

            // Refresh every derived field the placement/flash/damage helpers read. This is the
            // same math Init uses, minus everything that needs AppController/strings.
            lisboaS = track.ArcAt(track.cornerIndices[LisboaIdx]);
            if (Mathf.Approximately(contactOffsetBeforeLisboa, 185f))
                Debug.LogWarning("[Theater] PreviewCrashAt: contactOffsetBeforeLisboa is still the legacy 185 " +
                                 "(serialized in Main.unity). The verified 1:1 contact needs 200 → sContact " +
                                 $"{lisboaS - 200f:F2} instead of {lisboaS - contactOffsetBeforeLisboa:F2}.");
            if (carA != null && Mathf.Approximately(carA.halfCarWidth, 1.1f))
                Debug.LogWarning("[Theater] PreviewCrashAt: GhostCar.halfCarWidth is still 1.1 (scene). " +
                                 "The crash sample clamps with the real 0.9 m body; set it to 0.9 for an exact match.");
            sContact = Mathf.Max(1f, lisboaS - contactOffsetBeforeLisboa);
            sContact = Mathf.Max(1f, lisboaS - contactOffsetBeforeLisboa);
            wallHitS = sContact + CrashSlideMeters;
            restS = wallHitS + CrashCreepMeters;
            crashArcS = restS;
            classicS = wallHitS + ClassicAheadMeters;
            float ride = carA != null ? carA.rideHeight : 0f;
            impactLocal = track.GetPosition(sContact) + Vector3.up * ride;
            Vector3 classicTan = track.GetTangent(classicS);
            Vector3 classicLeft = -Vector3.Cross(Vector3.up, classicTan);
            if (classicLeft.sqrMagnitude < 1e-6f) classicLeft = Vector3.right;
            classicLocal = track.GetPosition(classicS)
                         + classicLeft.normalized * ClassicLeftOffset
                         + Vector3.up * ClassicHeight;

            BindDamageVisuals();

            float impactT = ComputeImpactTime(PreviewBeatDur);
            // ApplySample's crossing logic fires TriggerImpact / TriggerWallImpact exactly like
            // live playback when the sequence of previews walks through dt = 0 and dt = 1.7; a
            // direct jump into the aftermath is synthesized by ApplyDeterministicState itself.
            var smp = SampleChoreography(impactT + dtAfterContact, track, sContact, PreviewBeatDur, impactT);
            ApplySample(smp);

            // Preview poses must stick even if the components are live (GhostCar.Update would
            // otherwise re-place both cars from telemetry on the next play-mode frame).
            if (carA != null) carA.Playing = false;
            if (carB != null) carB.Playing = false;
        }

        // =====================================================================================
        //  Camera state machine: Follow -> Classic -> Free -> Follow
        // =====================================================================================

        public TheaterView View => view;

        /// <summary>True only in Follow mode (AppController.Recenter relies on this to drop the
        /// follow translation before RecenterInFront).</summary>
        public bool FollowCar => view == TheaterView.Follow;

        /// <summary>HUD / input contract: one click cycles Follow -> Classic -> Free -> Follow.
        /// Default on Enter is Follow; the first click gives the classic broadcast tripod.</summary>
        public void CycleCameraMode()
        {
            // The tabletop -> 1:1 zoom owns the diorama (and therefore the classic pose) for its
            // 3.6 s; a mode switch then would anchor the tripod at the 1:1500 scale.
            if (IsZooming) return;
            switch (view)
            {
                case TheaterView.Follow: SetView(TheaterView.Classic, true); break;
                case TheaterView.Classic: SetView(TheaterView.Free, true); break;
                default: SetView(TheaterView.Follow, true); break;
            }
        }

        /// <summary>Legacy follow toggle kept coherent with the cycle: Follow <-> Free (Classic
        /// first steps back to Follow). Recenter calls this when Follow owns translation.</summary>
        public void ToggleFollowCar()
        {
            SetView(view == TheaterView.Follow ? TheaterView.Free : TheaterView.Follow, true);
        }

        void SetView(TheaterView mode, bool applyCamera)
        {
            var loco = app != null ? app.locomotion : null;
            view = mode;
            followCar = mode == TheaterView.Follow;
            SetLocomotionForView(mode);

            if (applyCamera)
            {
                if (loco != null)
                {
                    loco.SetClassicCamera(false, Vector3.zero, Vector3.zero);
                    loco.ClearFollowTarget(true);
                    loco.SetAutoAimTarget(null);
                }
                if (mode != TheaterView.Free && app != null && app.cameraHead != null)
                {
                    _theaterHeadOrigin = app.cameraHead.position;
                    Vector3 fwd = Vector3.ProjectOnPlane(app.cameraHead.forward, Vector3.up);
                    _theaterForward = fwd.sqrMagnitude > 1e-4f ? fwd.normalized : Vector3.forward;
                }
                if (mode == TheaterView.Classic && dioramaRoot != null)
                {
                    ComputeClassicDioramaPose(out Quaternion classicRot, out Vector3 classicPos);
                    dioramaRoot.rotation = classicRot;
                    dioramaRoot.position = classicPos;
                    AimPreviewPitchToward(FollowFocusPoint(currentBlend), 1f);
                }
                else if (mode == TheaterView.Follow)
                {
                    UpdateFollowTarget(currentBlend);
                }
            }
            UpdateCameraHud();
        }

        void UpdateCameraHud()
        {
            var hud = app != null ? app.hud : null;
            if (hud == null) return;
            switch (view)
            {
                case TheaterView.Follow:
                    hud.SetCameraModeLabel("视角: 追随", true);
                    hud.SetFollowActive(true);
                    break;
                case TheaterView.Classic:
                    hud.SetCameraModeLabel("视角: 经典机位", true);
                    hud.SetFollowActive(true);
                    break;
                default:
                    hud.SetCameraModeLabel("视角: 自由", false);
                    hud.SetFollowActive(false);
                    break;
            }
        }

        /// <summary>One camera frame after ApplySample. Follow moves/rotates dioramaRoot around
        /// the stationary head origin (safe for Rokid 3DoF/OpenXR rigs); Classic places the
        /// tripod pose in diorama space; Free does nothing (manual look owns the camera).</summary>
        void UpdateCameraFrame(float impactBlend)
        {
            currentBlend = Mathf.Clamp01(impactBlend);
            if (view == TheaterView.Follow)
            {
                UpdateFollowTarget(impactBlend);
                return;
            }
            if (view == TheaterView.Classic && dioramaRoot != null)
            {
                ComputeClassicDioramaPose(out Quaternion classicRot, out Vector3 classicPos);
                dioramaRoot.rotation = classicRot;
                dioramaRoot.position = classicPos;
                AimPreviewPitchToward(FollowFocusPoint(currentBlend), 1f - Mathf.Exp(-6f * Time.unscaledDeltaTime));
            }
        }

        void ComputeClassicDioramaPose(out Quaternion dioramaRot, out Vector3 dioramaPos)
        {
            Vector3 fwd = new Vector3(_theaterForward.x, 0f, _theaterForward.z);
            if (fwd.sqrMagnitude < 1e-6f) fwd = Vector3.forward;
            fwd.Normalize();

            Vector3 aLoc = carA != null ? carA.transform.localPosition : Vector3.zero;
            Vector3 bLoc = carB != null ? carB.transform.localPosition : aLoc;
            Vector3 midLocal = aLoc * CarAWeight + bLoc * CarBWeight;
            Vector3 wreckLocal = carB != null ? bLoc + Vector3.up * 0.45f : impactLocal;
            float blend = carBcrashed ? Mathf.Clamp01(currentBlend) : 0f;
            Vector3 focusLocal = blend > 0.001f ? Vector3.Lerp(midLocal, wreckLocal, blend) : midLocal;

            Vector3 toFocusLocal = focusLocal - classicLocal;
            toFocusLocal.y = 0f;
            if (toFocusLocal.sqrMagnitude < 1e-6f) toFocusLocal = Vector3.forward;
            float yaw = Vector3.SignedAngle(toFocusLocal.normalized, fwd, Vector3.up);
            dioramaRot = Quaternion.Euler(0f, yaw, 0f);
            dioramaPos = _theaterHeadOrigin - dioramaRot * classicLocal;
        }

        /// <summary>The classic 1990 broadcast camera: fixed tripod 50 m past the barrier hit,
        /// 2.4 m up and 1.2 m to the DRIVER-LEFT of the track point, looking BACK at the cars.
        /// The look target is the same FollowFocusPoint (midpoint before impact, wreck/wall
        /// after) with its height flattened to the camera, so the shot is yaw-only: no pitch,
        /// no roll.</summary>
        void ClassicCameraPose(out Vector3 world, out Vector3 look)
        {
            world = dioramaRoot != null ? dioramaRoot.TransformPoint(classicLocal) : classicLocal;
            Vector3 focus = FollowFocusPoint(currentBlend);
            look = new Vector3(focus.x, world.y, focus.z);
        }

        public void ToggleSlowMo()
        {
            slowMo = slowMo > 0.5f ? 0.3f : 1f;
            if (carA != null) carA.TimeScale = slowMo;
            if (carB != null) carB.TimeScale = slowMo;
            // keep the HUD status badge in sync (Sprint 2 B contract); ShowMode also resets it
            if (app != null && app.hud != null) app.hud.SetSlowMoActive(slowMo < 0.5f);
            // Note: slowMo scales the MASTER clock only (`timer += Time.deltaTime * slowMo`).
            // The crash is expressed in master-seconds dt too, so 0.3x stretches the slide and
            // the scrub stays aligned with playback (identical pose at identical T).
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
            if (app.locomotion != null) app.locomotion.ResetOffset();
            _theaterHeadOrigin = app.cameraHead != null ? app.cameraHead.position : Vector3.zero;
            Vector3 frozenFwd = Vector3.ProjectOnPlane(headYaw * Vector3.forward, Vector3.up);
            _theaterForward = frozenFwd.sqrMagnitude > 1e-4f ? frozenFwd.normalized : Vector3.forward;

            float impactT = ComputeImpactTime(beatDur);
            float total = TotalTime();

            // Stage the duel on the Beat A opening frame (T = 0). The zoom scales the city
            // around the two cars, and the first follow frame reproduces this pose exactly.
            _wheelRigA?.ResetPose();
            _wheelRigB?.ResetPose();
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

            // Diorama-space follow places the track cleanly around _theaterHeadOrigin on frame 1
            // without ever moving or rotating LocomotionRoot on Rokid 3DoF glasses.
            if (view == TheaterView.Follow)
                UpdateFollowTarget(0f);

            // ---------- Beats A-D: one continuous pose function, zero teleports ----------
            for (int beat = 0; beat < 4; beat++)
            {
                PlayBeat(beat);
                if (beat == 1 && view == TheaterView.Follow)
                    UpdateFollowTarget(0f);
                float t0 = BeatStart(beat);
                float dur = beatDur[beat];
                float timer = 0f;
                while (timer < dur)
                {
                    float stepDt = Time.deltaTime * slowMo;
                    timer += stepDt;
                    float T = t0 + timer;
                    var smp = SampleChoreography(T, track, sContact, beatDur, impactT);
                    ApplySample(smp, stepDt);
                    // Sprint 9: camera yaw comes ONLY from CameraLocomotion's TurnAxis (right
                    // stick / ←→ / J L). The touchpad's horizontal swipe no longer turns the
                    // theater camera in any beat; Beat E keeps DragDelta.x for the timeline.
                    UpdateCameraFrame(ImpactBlendAt(T, impactT));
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
                float prevTfree = Tfree;
                var d = app.input != null ? app.input.DragDelta : Vector2.zero;
                bool scrub = false;
                // Beat E owns DragDelta.x for the timeline scrub; DragDelta.y below still rotates
                // the diorama. Camera yaw is never taken from the touchpad in any beat — it comes
                // only from CameraLocomotion's TurnAxis, so a scrub cannot also turn the head.
                if (Mathf.Abs(d.x) > 0.01f)
                {
                    Tfree = Mathf.Clamp(Tfree + d.x * 0.5f, 0f, Tend);
                    scrub = true;
                }
                bool confirmedReset = app.input != null && app.input.ConfirmPressed;
                if (confirmedReset) { Tfree = 0f; scrub = true; }
                // Pose the cars for the current scrub instant every frame (not only on drag
                // frames), then refresh the camera from the freshly posed cars.
                var smp = SampleChoreography(Tfree, track, sContact, beatDur, impactT);
                if (confirmedReset)
                {
                    _wheelRigA?.ResetPose();
                    _wheelRigB?.ResetPose();
                    ApplySample(smp, 0f);
                }
                else
                {
                    ApplySample(smp, scrub ? (Tfree - prevTfree) : 0f);
                }
                if (view == TheaterView.Free && Mathf.Abs(d.y) > 0.01f && app.cameraHead != null)
                {
                    Vector3 pivot = dioramaRoot.TransformPoint(Scale * anchorLocal);
                    dioramaRoot.RotateAround(pivot, Vector3.up, -d.y * 0.12f);
                }
                float blend = ImpactBlendAt(Tfree, impactT);
                UpdateCameraFrame(blend);   // follow / classic / free, every Beat E frame
                if (scrub && view == TheaterView.Follow)
                    UpdateFollowTarget(blend);
                hud.SetTimeline(Tfree / Tend, Tfree);
                yield return null;
            }
        }

        CarWheelRig _wheelRigA;
        CarWheelRig _wheelRigB;

        void EnsureWheelRigs()
        {
            if (!Application.isPlaying) return;
            _wheelRigA = BindCarWheelRig(carA, includeSteeringWheel: false);
            _wheelRigB = BindCarWheelRig(carB, includeSteeringWheel: true);
        }

        static CarWheelRig BindCarWheelRig(GhostCar car, bool includeSteeringWheel)
        {
            if (car == null) return null;
            Transform modelRoot = FindCarModelTransform(car);
            if (modelRoot == null) return null;
            var rig = modelRoot.GetComponent<CarWheelRig>();
            if (rig == null) rig = modelRoot.gameObject.AddComponent<CarWheelRig>();
            rig.Initialize(includeSteeringWheel);
            return rig;
        }

        static Transform FindCarModelTransform(GhostCar car)
        {
            Transform container = car.transform.Find("Mesh");
            if (container != null)
            {
                foreach (var mf in container.GetComponentsInChildren<MeshFilter>(true))
                {
                    if (mf.name == "Model") return mf.transform;
                }
            }
            foreach (var mf in car.GetComponentsInChildren<MeshFilter>(true))
            {
                if (mf.name == "Model") return mf.transform;
            }
            return null;
        }

        float ComputeWheelSteerDeg(float arcS, float extraYawDeg)
        {
            var track = app != null ? app.track : null;
            if (track == null) return Mathf.Clamp(extraYawDeg * 0.4f, -15f, 15f);
            Vector3 fwd = track.GetTangent(arcS);
            fwd.y = 0f;
            if (fwd.sqrMagnitude < 1e-6f) return Mathf.Clamp(extraYawDeg * 0.4f, -15f, 15f);
            fwd.Normalize();

            float sAhead = Mathf.Repeat(arcS + 14f, Mathf.Max(1f, track.totalLength));
            Vector3 ahead = track.GetTangent(sAhead);
            ahead.y = 0f;
            if (ahead.sqrMagnitude < 1e-6f) ahead = fwd;
            ahead.Normalize();

            return Vector3.SignedAngle(fwd, ahead, Vector3.up) * 1.6f
                 + Mathf.Clamp(extraYawDeg * 0.4f, -15f, 15f);
        }

        /// <summary>Write one sampled instant onto both cars + the flash. THE single place that
        /// touches the cars, shared by live playback, the Beat E scrub and the zoom staging, so
        /// a scrub always shows exactly the frame playback showed.</summary>
        void ApplySample(TheaterSample smp, float simDt = 0f)
        {
            if (carA != null)
            {
                carA.speed = smp.speedA;            // public GhostCar field (engine audio reads it)
                // Right-positive sample -> GhostCar's left-positive placement (the helper does
                // the negation); GhostCar clamps with its own half width, the sample already
                // clamps with the real 0.9 m body.
                carA.PlaceAtArcRightNoClamp(smp.sA, smp.lateralRightA);
                carA.SnapAttitude();                // exact LookRotation(tangent): no inverted/smoothed heading
                // Stage-1 defence / post-contact rear-end kick: a small yaw layered ON TOP of
                // the ground attitude (yawA carries the 0.25 s shake).
                if (Mathf.Abs(smp.yawA) > 0.001f)
                    carA.transform.localRotation *= Quaternion.Euler(0f, smp.yawA, 0f);
                if (_wheelRigA != null)
                    _wheelRigA.UpdateAnimation(smp.speedA, ComputeWheelSteerDeg(smp.sA, smp.yawA), simDt, animateSteeringWheel: false);
            }

            if (carB != null)
            {
                carB.speed = smp.speedB;
                // The slide, the barrier hit and the parked wreck are all the same placement:
                // arc + right-positive lateral + yaw. No 180° spin, no pitch.
                carB.PlaceAtArcRightNoClamp(smp.sB, smp.lateralRightB);
                carB.SnapAttitude();
                if (Mathf.Abs(smp.yawB) > 0.001f)
                    carB.transform.localRotation *= Quaternion.Euler(0f, smp.yawB, 0f);
                if (_wheelRigB != null)
                    _wheelRigB.UpdateAnimation(smp.speedB, ComputeWheelSteerDeg(smp.sB, smp.yawB), simDt, animateSteeringWheel: false);
            }

            // Contact flash: one burst when the master time crosses the touch, a second (the
            // enhanced one) when the slide slams the right barrier, a full clear when the
            // timeline is rewound below the contact, and a per-frame pose so the effect follows
            // the wall and the ember flicker.
            bool crossed = smp.carBCrashed && !carBcrashed;
            bool wallCrossed = smp.wallHit && !carBWallHit;
            bool rewound = !smp.carBCrashed && (carBcrashed || carBWallHit);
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

            // Damage visuals ride the exact same dt sample as the cars/flash. The contact frame
            // fires the two impact bursts (A rear wing + B white smoke and its skid trail); the
            // barrier frame fires B's wall impact with the real right-wall point/normal. Every
            // sampled frame then applies the deterministic time state, and a rewind below
            // contact wipes both cars.
            float dt = smp.crashElapsed;
            if (crossed)
            {
                Vector3 damageDir = FollowTangent(smp.sContact);
                if (damageA != null && carA != null)
                    damageA.TriggerImpact(carA.transform.position + Vector3.up * 0.5f - carA.transform.forward * 1.6f, damageDir);
                if (damageB != null && carB != null)
                {
                    damageB.TriggerImpact(carB.transform.position + Vector3.up * 0.5f + carB.transform.forward * 1.6f, damageDir);
                    damageB.SetSkidSmokeActive(true, 1f);
                }
            }
            if (wallCrossed && damageB != null)
            {
                WallContact(smp, out Vector3 wallPos, out Vector3 wallNormal);
                damageB.TriggerWallImpact(wallPos, wallNormal);
            }
            if (rewound)
            {
                if (damageA != null) damageA.ResetDamage();
                if (damageB != null)
                {
                    damageB.ResetDamage();
                    damageB.SetSkidSmokeActive(false, 0f);
                }
            }
            else
            {
                if (damageA != null) damageA.ApplyDeterministicState(dt, WallHitDelay);
                if (damageB != null) damageB.ApplyDeterministicState(dt, WallHitDelay);
            }
        }

        /// <summary>Right wall point + inward normal at the barrier hit, computed from CarB's
        /// front-right corner (the part that actually touches), not from its centre. All values
        /// are in world space; the normal points from the wall into the track (-right).</summary>
        void WallContact(TheaterSample smp, out Vector3 wallWorldPos, out Vector3 wallNormalWorld)
        {
            wallWorldPos = carB != null ? carB.transform.position + Vector3.up * 0.5f : Vector3.zero;
            wallNormalWorld = Vector3.forward;
            var track = TrackOrNull;
            if (track == null) return;

            float s = smp.sWallHit;
            float yaw = smp.yawWallHit;
            float cornerAhead = BodyHalfLength * Mathf.Cos(yaw * Mathf.Deg2Rad)
                              - BodyHalfWidth * Mathf.Abs(Mathf.Sin(yaw * Mathf.Deg2Rad));
            float sCorner = s + cornerAhead;   // the front-right corner is 0.47 m ahead at 55 deg
            Vector3 tanCorner = track.GetTangent(sCorner);
            Vector3 rightCorner = Vector3.Cross(Vector3.up, tanCorner);
            if (rightCorner.sqrMagnitude < 1e-8f) rightCorner = Vector3.right;
            rightCorner.Normalize();
            track.SampleWidths(sCorner, out float _, out float wrCorner);
            Vector3 local = track.GetPosition(sCorner) + rightCorner * wrCorner + Vector3.up * 0.55f;
            Quaternion rot = dioramaRoot != null ? dioramaRoot.rotation : Quaternion.identity;
            wallWorldPos = dioramaRoot != null ? dioramaRoot.TransformPoint(local) : local;
            wallNormalWorld = -(rot * rightCorner);
        }

        /// <summary>Flash anchor: at the right wall beside the sliding/parked CarB, pushed 0.5 m
        /// toward the barrier so the sparks read against it.</summary>
        Vector3 FlashWorldPosition(TheaterSample smp)
        {
            if (carB == null) return ImpactWorldPoint();
            Vector3 tan = FollowTangent(smp.sB);
            return carB.transform.position + Vector3.up * 0.55f + RightDirection(tan) * 0.5f;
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

        /// <summary>The track that owns the theater, resolved without AppController so the
        /// editor preview (PreviewCrashAt) works in edit mode too.</summary>
        TrackCenterline TrackOrNull
        {
            get
            {
                if (app != null && app.track != null) return app.track;
                if (carA != null && carA.track != null) return carA.track;
                if (carB != null && carB.track != null) return carB.track;
                return null;
            }
        }

        /// <summary>Horizontal travel tangent at arc s, rotated into world by the diorama.
        /// Flattened so the chase height never inherits track banking.</summary>
        Vector3 FollowTangent(Quaternion dioramaRot, float s)
        {
            var track = TrackOrNull;
            if (track == null) return Vector3.forward;
            Vector3 t = Vector3.ProjectOnPlane(dioramaRot * track.GetTangent(s), Vector3.up);
            if (t.sqrMagnitude < 1e-8f)
                t = Vector3.ProjectOnPlane(dioramaRot * Vector3.forward, Vector3.up);
            return t.sqrMagnitude > 1e-8f ? t.normalized : Vector3.forward;
        }

        Vector3 FollowTangent(float s)
        {
            return FollowTangent(dioramaRoot != null ? dioramaRoot.rotation : Quaternion.identity, s);
        }

        /// <summary>Driver's right (+wallRight side) of a world tangent: Cross(up, tangent).</summary>
        static Vector3 RightDirection(Vector3 tangent)
        {
            Vector3 side = Vector3.Cross(Vector3.up, tangent);
            if (side.sqrMagnitude < 1e-8f) return Vector3.zero;
            return side.normalized;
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

        /// <summary>Safe right-positive lateral offset at sCam that guarantees >= GuardrailMargin
        /// clearance from both visual guardrails and keeps followLateral=0 safely away from the left wall.</summary>
        float ComputeClampedFollowLateral(TrackCenterline track, float sCam)
        {
            VisualWidths(track, sCam, out float wL, out float wR);
            const float GuardrailMargin = 2.4f;
            float minLat = -wL + GuardrailMargin;
            float maxLat = wR - GuardrailMargin;
            float roadCenter = (wR - wL) * 0.5f;
            float desiredLat = outsideSign * followLateral;
            if (Mathf.Abs(followLateral) < 1e-3f)
                desiredLat = Mathf.Clamp(roadCenter * 0.35f, -1.5f, 1.8f);
            return minLat > maxLat ? roadCenter : Mathf.Clamp(desiredLat, minLat, maxLat);
        }

        /// <summary>Desired follow head world position sampled directly on the track at sCam
        /// (eliminates chord error relative to curved racing-line cars).</summary>
        Vector3 FollowCameraWorldPos(Quaternion dioramaRot, float s, float distance, float height)
        {
            var track = TrackOrNull;
            if (track == null || track.totalLength <= 1e-3f)
                return FollowFocusPoint(currentBlend) + Vector3.up * height;

            float sCam = Mathf.Repeat(s - distance, track.totalLength);
            Vector3 baseWorld = dioramaRoot != null
                ? dioramaRoot.TransformPoint(track.GetPosition(sCam))
                : dioramaRot * track.GetPosition(sCam);
            Vector3 camTangent = FollowTangent(dioramaRot, sCam);
            float latRight = ComputeClampedFollowLateral(track, sCam);
            return baseWorld + Vector3.up * height + RightDirection(camTangent) * latRight;
        }

        /// <summary>Offset from the followed point to the camera head (world): follows the curved
        /// track centerline behind the cars, above the road, clamped safely inside the visual guardrails.</summary>
        Vector3 FollowOffset(Quaternion dioramaRot, Vector3 tangent, float s, float distance, float height)
        {
            var track = TrackOrNull;
            if (track == null || track.totalLength <= 1e-3f)
                return -tangent * distance + Vector3.up * height;

            float sCur = Mathf.Repeat(s, track.totalLength);
            float sCam = Mathf.Repeat(s - distance, track.totalLength);
            Vector3 worldDelta = dioramaRot * (track.GetPosition(sCam) - track.GetPosition(sCur));
            Vector3 camTangent = FollowTangent(dioramaRot, sCam);
            float latRight = ComputeClampedFollowLateral(track, sCam);
            return worldDelta + Vector3.up * height + RightDirection(camTangent) * latRight;
        }

        Vector3 FollowOffset(Vector3 tangent, float s, float distance, float height)
        {
            Quaternion rot = dioramaRoot != null ? dioramaRoot.rotation : Quaternion.identity;
            return FollowOffset(rot, tangent, s, distance, height);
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
        /// blend: the weighted two-car midpoint before impact, blended to the WRECK at the
        /// right barrier (the wall-hit site CarB comes to rest on) after it. Both
        /// SetFollowWorldTarget, the auto-aim and the classic tripod use this one point, so
        /// translation and gaze can never disagree about where the subject is.</summary>
        Vector3 FollowFocusPoint(float impactBlend)
        {
            impactBlend = carBcrashed ? Mathf.Clamp01(impactBlend) : 0f;
            Vector3 mid = WeightedCarMidpoint();
            return impactBlend > 0.001f
                ? Vector3.Lerp(mid, CrashFocusWorldPoint(), impactBlend)
                : mid;
        }

        /// <summary>The wall-hit subject: CarB's live transform at the right barrier (it is on
        /// the barrier from dt = 1.7 s and parks there). Falls back to the contact anchor if the
        /// car is missing. Raised slightly so the aim sits on the body, not the road.</summary>
        Vector3 CrashFocusWorldPoint()
        {
            if (carB != null) return carB.transform.position + Vector3.up * 0.45f;
            return ImpactWorldPoint();
        }

        /// <summary>Computes the exact diorama rotation and position that places the chase camera
        /// at sCam (distance behind s, height above road, safely clamped inside visual guardrails)
        /// directly at headOrigin facing targetForward — zero LocomotionRoot movement/rotation.</summary>
        public void ComputeDioramaFollowPose(float s, float distance, float height, Vector3 headOrigin, Vector3 targetForward, out Quaternion dioramaRot, out Vector3 dioramaPos)
        {
            var track = TrackOrNull;
            Vector3 fwd = new Vector3(targetForward.x, 0f, targetForward.z);
            if (fwd.sqrMagnitude < 1e-6f) fwd = Vector3.forward;
            fwd.Normalize();

            if (track == null || track.totalLength <= 1e-3f)
            {
                dioramaRot = dioramaRoot != null ? dioramaRoot.rotation : Quaternion.identity;
                dioramaPos = dioramaRoot != null ? dioramaRoot.position : Vector3.zero;
                return;
            }

            float sCam = Mathf.Repeat(s - distance, track.totalLength);
            Vector3 camTanLocal = track.GetTangent(sCam);
            camTanLocal.y = 0f;
            if (camTanLocal.sqrMagnitude < 1e-6f) camTanLocal = Vector3.forward;
            camTanLocal.Normalize();

            float yaw = Vector3.SignedAngle(camTanLocal, fwd, Vector3.up);
            dioramaRot = Quaternion.Euler(0f, yaw, 0f);

            Vector3 camRightLocal = Vector3.Cross(Vector3.up, camTanLocal).normalized;
            float latRight = ComputeClampedFollowLateral(track, sCam);
            Vector3 eyeLocal = track.GetPosition(sCam) + Vector3.up * height + camRightLocal * latRight;
            dioramaPos = headOrigin - dioramaRot * eyeLocal;
        }

        /// <summary>One chase frame. impactBlend: 0 = pure two-car midpoint (Beat A/B),
        /// 1 = the wreck at the right wall. Drives dioramaRoot directly around the stationary
        /// head origin so Rokid 3DoF/OpenXR head tracking never fights LocomotionRoot.</summary>
        void UpdateFollowTarget(float impactBlend)
        {
            var loco = app != null ? app.locomotion : null;
            if (loco != null)
            {
                loco.SetAutoAimTarget(null);
                loco.ClearFollowTarget(true);
            }
            if (!followCar || view != TheaterView.Follow || dioramaRoot == null) return;

            float blend = carBcrashed ? Mathf.Clamp01(impactBlend) : 0f;
            float s;
            if (blend > 0.001f)
                s = Mathf.Lerp(WeightedArcMidpoint(), carB != null ? carB.arcS : crashArcS, blend);
            else
                s = WeightedArcMidpoint();

            float distance = Mathf.Lerp(ChaseDistance(), postCrashDistance, blend);
            float height = Mathf.Lerp(theaterAnchorDrop, postCrashHeight, blend);
            ComputeDioramaFollowPose(s, distance, height, _theaterHeadOrigin, _theaterForward, out Quaternion targetRot, out Vector3 targetPos);
            dioramaRoot.rotation = targetRot;
            dioramaRoot.position = targetPos;
            AimPreviewPitchToward(FollowFocusPoint(blend), 1f - Mathf.Exp(-6f * Time.unscaledDeltaTime));
        }

        /// <summary>Editor-only preview pitch aiming: tilts EditorHeadRotator toward the 1:1
        /// theater subject (with a -3.5 deg upward framing bias so cars sit in the clear upper-middle
        /// viewport above the subtitle box). No-op on device or while holding LeftAlt.</summary>
        void AimPreviewPitchToward(Vector3 worldTarget, float lerpFactor = 1f)
        {
#if UNITY_EDITOR
            if (app == null || app.cameraHead == null) return;
            if (Input.GetKey(KeyCode.LeftAlt)) return;
            var hr = app.cameraHead.GetComponent<EditorHeadRotator>();
            if (hr == null) return;

            Vector3 delta = worldTarget - app.cameraHead.position;
            float horiz = new Vector2(delta.x, delta.z).magnitude;
            if (horiz < 0.05f) return;

            float desiredPitch = Mathf.Clamp(Mathf.Atan2(-delta.y, horiz) * Mathf.Rad2Deg - 3.5f, -30f, 45f);
            float pitch = lerpFactor >= 0.999f
                ? desiredPitch
                : Mathf.LerpAngle(hr.PreviewPitch, desiredPitch, Mathf.Clamp01(lerpFactor));
            hr.SetPreviewLook(pitch);
#endif
        }

        /// <summary>Master-time → contact blend for the camera (live and scrub), now a pure
        /// function of dt: 0 before the touch, ramping to 1 at the barrier hit (+1.7 s), then
        /// held. Ramping to the WRECK by the wall hit (instead of holding 50/50 for all of
        /// Beat C) is what keeps the crash framed while Schumacher keeps his 60 m/s run.</summary>
        float ImpactBlendAt(float T, float impactT)
        {
            if (impactT < 0f) return 0f;
            float dt = T - impactT;
            if (dt <= 0f) return 0f;
            return SmoothStep01(dt / WallHitDelay);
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

            Vector3 head = app.cameraHead != null ? app.cameraHead.position : Vector3.zero;
            Vector3 frozenFwd = Vector3.ProjectOnPlane(headYaw * Vector3.forward, Vector3.up);
            if (frozenFwd.sqrMagnitude < 1e-6f) frozenFwd = Vector3.forward;
            frozenFwd.Normalize();
            _theaterHeadOrigin = head;
            _theaterForward = frozenFwd;

            ComputeDioramaFollowPose(anchorS, StageChaseDistance, theaterAnchorDrop, _theaterHeadOrigin, _theaterForward, out Quaternion rot1, out Vector3 pos1);
            Vector3 anchorWorld1 = pos1 + rot1 * anchorLocal;

#if UNITY_EDITOR
            var hr = app.cameraHead != null ? app.cameraHead.GetComponent<EditorHeadRotator>() : null;
            float startPitch = hr != null && hr.HasPreviewPose
                ? hr.PreviewPitch
                : (app.cameraHead != null ? app.cameraHead.localEulerAngles.x : 0f);
            if (startPitch > 180f) startPitch -= 360f;
            float endPitch = Mathf.Clamp(Mathf.Atan2(theaterAnchorDrop, StageChaseDistance) * Mathf.Rad2Deg - 3.5f, -30f, 45f);
#endif

            for (float t = 0f; t < dur; t += Time.deltaTime)
            {
                float k = Mathf.SmoothStep(0f, 1f, t / dur);
                float s = Mathf.Exp(Mathf.Lerp(Mathf.Log(s0), 0f, k));   // log(1) = 0 → ends at 1:1
                Quaternion rot = Quaternion.Slerp(rot0, rot1, k);
                Vector3 anchor = Vector3.Lerp(anchorWorld0, anchorWorld1, k);
                dioramaRoot.localScale = Vector3.one * s;
                dioramaRoot.rotation = rot;
                dioramaRoot.position = anchor - rot * (s * anchorLocal);
#if UNITY_EDITOR
                if (hr != null && !Input.GetKey(KeyCode.LeftAlt))
                    hr.SetPreviewLook(Mathf.LerpAngle(startPitch, endPitch, k));
#endif
                yield return null;
            }
            dioramaRoot.localScale = Vector3.one;
            dioramaRoot.rotation = rot1;
            dioramaRoot.position = anchorWorld1 - rot1 * anchorLocal;
#if UNITY_EDITOR
            if (hr != null && !Input.GetKey(KeyCode.LeftAlt))
                hr.SetPreviewLook(endPitch);
#endif
        }

        /// <summary>Recenter while inside the theater: keep 1:1 scale and put the two-car
        /// staging anchor back in front of the current gaze (same chase framing as the zoom
        /// landing). AppController turns the follow off first, so this pose is not overwritten
        /// by the next follow frame. (The old path ran the overview re-placement, which shrank
        /// the city back to a 1:1500 sand table.)</summary>
        public void RecenterInFront(Quaternion headYaw)
        {
            if (dioramaRoot == null) return;
            _theaterHeadOrigin = app.cameraHead != null ? app.cameraHead.position : Vector3.zero;
            Vector3 fwd = Vector3.ProjectOnPlane(headYaw * Vector3.forward, Vector3.up);
            _theaterForward = fwd.sqrMagnitude > 1e-4f ? fwd.normalized : Vector3.forward;

            ComputeDioramaFollowPose(anchorS, StageChaseDistance, theaterAnchorDrop, _theaterHeadOrigin, _theaterForward, out Quaternion R, out Vector3 pos);
            dioramaRoot.localScale = Vector3.one;
            dioramaRoot.rotation = R;
            dioramaRoot.position = pos;
            Vector3 anchorWorld = pos + R * anchorLocal;
            AimPreviewPitchToward(anchorWorld, 1f);
        }
    }
}
