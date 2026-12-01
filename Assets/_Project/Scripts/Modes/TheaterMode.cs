using System.Collections;
using UnityEngine;

namespace GhostLap
{
    /// <summary>
    /// 1:1 Lisboa Bend theater — zooms the shared diorama from tabletop to real scale
    /// and stages the 1990 final-lap Schumacher vs Häkkinen duel, phase-locked to the
    /// five narration beats (~22 s each): staging, chase, slow-mo contact, aftermath, legacy.
    /// </summary>
    public class TheaterMode : MonoBehaviour
    {
        public const int LisboaIdx = 2;   // corners order: 0 Reservoir, 1 Mandarin, 2 Lisboa

        // Beat A/B midpoint weights: carA leads into the corner, so the target leans forward.
        const float CarAWeight = 0.55f;
        const float CarBWeight = 0.45f;

        public Transform dioramaRoot;
        public GhostCar carA;             // Schumacher #3
        public GhostCar carB;             // Häkkinen #2
        public TrailRibbon trailA, trailB;
        public ImpactFlash flash;
        public GameObject carMeshA, carMeshB;

        [Header("Choreography")]
        public float contactApproachMeters = 55f;   // contact happens this far before the Lisboa apex
        public float phaseASeconds = 22f;           // staging: both cars parked before the corner
        public float phaseBSeconds = 22f;           // chase: approach from 600 m back, through view
        public float phaseCSeconds = 22f;           // slow-mo contact + spin
        public float phaseDSeconds = 22f;           // Schumacher limps on
        public float phaseESeconds = 22f;           // legacy + free replay

        [Header("Zoom-in (tabletop → 1:1) / follow framing")]
        [Tooltip("转场落点与跟随相机到双车中点的水平距离（米）——Beat A/B 建议 10.5")]
        public float theaterAnchorDistance = 10.5f;
        [Tooltip("跟随相机高于双车中点的米数——Beat A/B 建议 3.2")]
        public float theaterAnchorDrop = 3.2f;
        [Tooltip("沙盘放大到 1:1 的时长（秒）")]
        public float zoomSeconds = 3.6f;

        [Header("Follow-car (1:1 theater)")]
        [Tooltip("默认开启：镜头每帧跟随两车加权中点（只平移，不接管旋转）")]
        public bool followCar = true;
        [Tooltip("相机向赛道外侧偏移（米），避免贴护栏/穿模")]
        public float followLateral = 2.5f;
        [Tooltip("撞击后 Beat C/D 的跟随距离（米）——看清碰撞/火花/CarB 停驻")]
        public float postCrashDistance = 8.0f;
        [Tooltip("撞击后 Beat C/D 的跟随高度（米）")]
        public float postCrashHeight = 2.5f;
        [Tooltip("跟随平滑时间（秒）")]
        public float followSmoothTime = 0.25f;

        static readonly string[] BeatTitlesZh = { "两回合的棋局", "最后一圈的追逐", "葡京弯的 0.5 秒", "带伤冲线", "起点与传奇" };
        static readonly string[] BeatTitlesEn = { "The Two-Heat Gambit", "Final-Lap Chase", "Half a Second at Lisboa", "Limping Home", "Where Rivalries Begin" };

        float sContact, lisboaS, anchorS;
        float frozenYaw;
        Vector3 lisboaLocal, anchorLocal, impactLocal;
        AppController app => AppController.I;
        Coroutine scenario;
        Coroutine crashTween;
        bool carBcrashed;
        float slowMo = 1f;                             // 1 = normal, 0.3 = slow-motion (affects A-D only)
        readonly float[] beatDur = new float[5];        // per-beat duration computed from the actual VO clips
        float stageGap = 14f;                          // staging car separation (sContact-8 vs -22)
        int outsideSign = -1;                          // fixed camera side away from the Lisboa apex

        /// <summary>True while ZoomToRealScale is morphing the diorama and movement is frozen.
        /// AppController uses it to ignore a Recenter that the zoom would overwrite next frame.</summary>
        public bool IsZooming { get; private set; }

        public void Init()
        {
            var track = app.track;
            lisboaLocal = track.points[track.cornerIndices[LisboaIdx]];
            lisboaS = track.ArcAt(track.cornerIndices[LisboaIdx]);
            sContact = Mathf.Max(1f, lisboaS - contactApproachMeters);
            // The zoom must land on the staged duel, not on an empty corner: anchor on the
            // same weighted midpoint the follow uses (CarA 0.55 / CarB 0.45). Ride height
            // keeps the anchor on the cars' plane, so the last zoom frame and the first
            // follow frame describe the same composition (no pop).
            float sStageA = sContact - 8f;
            float sStageB = sContact - 22f;
            stageGap = Mathf.Abs(sStageA - sStageB);
            anchorS = sStageA * CarAWeight + sStageB * CarBWeight;
            float ride = carA != null ? carA.rideHeight : 0f;
            anchorLocal = track.GetPosition(sStageA) * CarAWeight
                        + track.GetPosition(sStageB) * CarBWeight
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
            if (carMeshA != null) carMeshA.SetActive(false);
            if (carMeshB != null) carMeshB.SetActive(false);
            carA.Playing = false;
            carB.Playing = false;
            BuildBeatDurations();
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

        void SetRibbons(bool on)
        {
            if (dioramaRoot == null) return;
            foreach (var n in new[] { "NeonCenterline", "NeonEdgeLeft", "NeonEdgeRight" })
            {
                var t = dioramaRoot.Find(n);
                if (t != null) t.gameObject.SetActive(on);
            }
        }

        /// <summary>Zoom transition gate: locked = zero speed / no vertical; unlocked = the
        /// standard theater envelope (walking speed, 35 m radius). Implemented with SetProfile
        /// only so the movement contract stays exactly the one CameraLocomotion exposes.</summary>
        void SetLocomotionLocked(bool locked)
        {
            var loco = app != null ? app.locomotion : null;
            if (loco == null) return;
            // Keep the 35 m radius while locking speed: SetProfile(..., maxRadius=0, ...)
            // would clamp an existing walking offset back to the origin on the first zoom
            // frame (visible jump). Zero speeds are enough to lock movement.
            if (locked) loco.SetProfile(0f, 0f, 35f, true);
            else loco.SetProfile(4.5f, 1.5f, 35f, true);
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
        }

        IEnumerator Sequence()
        {
            var hud = app.hud;
            var strings = app.strings;
            hud.ShowMode(2);
            hud.SetFactChips(string.Join("  ·  ", strings.factTagsZh));
            app.hud.SetHint(strings.Ui("look_hint", false) + "   " + strings.Ui("drag_time", false) + "   " + strings.Ui("drag_view", false),
                            strings.Ui("look_hint", true) + "   " + strings.Ui("drag_time", true));

            float yaw = app.cameraHead != null ? app.cameraHead.eulerAngles.y : 0f;
            Quaternion headYaw = Quaternion.Euler(0f, yaw, 0f);
            frozenYaw = yaw;

            // Freeze walking while the city morphs from the 1:1500 table to 1:1: a moving head
            // mid-morph would slide the anchor. Movement returns at the wide theater profile.
            // Stage the duel first: the zoom scales the city around the two cars' midpoint,
            // so the transition ends already framed as a chase (never on an empty corner).
            SetCarsArc(sContact - 8f, 0f, sContact - 22f, 0f);
            IsZooming = true;
            SetLocomotionLocked(true);
            yield return ZoomToRealScale(zoomSeconds, headYaw);
            IsZooming = false;
            SetLocomotionLocked(false);
            foreach (var b in FindObjectsOfType<Beacon>(true)) b.SetVisible(false);

            if (carMeshA != null) carMeshA.SetActive(true);
            if (carMeshB != null) carMeshB.SetActive(true);
            carBcrashed = false;
            UpdateFollowTarget(0f);   // frame 1 of the chase == last zoom frame (no pop)

            float impactT = -1f;
            float total = TotalTime();

            // ---------- Phase A: staging (cars parked on the approach, in view) ----------
            PlayBeat(0);
            SetCarsArc(sContact - 8f, 26f, sContact - 22f, 26f);
            Debug.Log($"[Theater] phase A begin sContact={sContact:F0} carA={carA.transform.localPosition.ToString("F1")}");
            float durA = beatDur[0];
            float timer = 0f;
            while (timer < durA)
            {
                timer += Time.deltaTime * slowMo;
                UpdateFollowTarget(0f);
                yield return null;
            }

            // ---------- Phase B: the chase (approach from 600 m, through Lisboa) ----------
            PlayBeat(1);
            Debug.Log($"[Theater] phase B begin");
            float chaseFrom = sContact - 600f;
            float chaseTo = sContact + 60f;
            float durB = beatDur[1];
            float tB = BeatStart(1);
            // Beat B jumps 600 m back; a smooth follow would spend seconds flying backwards.
            // Cut (position only) to the chase composition, then follow the approach.
            SetCarsArc(chaseFrom, 0f, chaseFrom - 85f, 0f);
            // Hard cut 600 m back: snap the ground attitude too, otherwise both cars spin
            // into the new tangent over ~0.08 s after the teleport.
            if (carA != null) carA.SnapAttitude();
            if (carB != null) carB.SnapAttitude();
            UpdateFollowTarget(0f);
            if (app.locomotion != null) app.locomotion.SnapFollowNow();
            timer = 0f;
            while (timer < durB)
            {
                timer += Time.deltaTime * slowMo;
                float f = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(timer / durB));
                float sA = Mathf.Lerp(chaseFrom, chaseTo, f);
                float gapM = Mathf.Lerp(85f, 10f, f);
                SetCarsArc(sA, 0f, sA - gapM, 0f, chaseFrom, chaseFrom - 85f);
                UpdateFollowTarget(0f);   // chase: 10.5 m behind the weighted midpoint
                hud.SetTimeline((tB + timer) / total, tB + timer);
                yield return null;
            }

            // ---------- Phase C: slow-mo contact ----------
            PlayBeat(2);
            Debug.Log($"[Theater] phase C begin");
            float durC = beatDur[2];
            float tC = BeatStart(2);
            timer = 0f;
            float cFrom = sContact + 60f;
            float contactAt = -1f;
            while (timer < durC)
            {
                timer += Time.deltaTime * slowMo;
                // crawl into the braking zone, hit, then hang in the wreck moment
                float sA;
                if (timer < 3f) sA = Mathf.Lerp(cFrom, sContact - 8f, timer / 3f);
                else if (timer < 6f) sA = Mathf.Lerp(sContact - 8f, sContact, (timer - 3f) / 3f);
                else sA = sContact;
                SetCarsArc(sA, 0f, sA, 0f, cFrom, cFrom - 10f);
                if (contactAt < 0f && sA >= sContact)
                {
                    contactAt = timer;
                    impactT = tC + timer;
                    DoImpact();
                }
                UpdateFollowTarget(carBcrashed ? 0.5f : 0f);   // after contact: 50/50 crash-point blend
                hud.SetTimeline((tC + timer) / total, tC + timer);
                yield return null;
            }

            // ---------- Phase D: Schumacher limps on ----------
            PlayBeat(3);
            Debug.Log($"[Theater] phase D begin");
            float durD = beatDur[3];
            float tD = BeatStart(3);
            timer = 0f;
            float dFrom = sContact;
            while (timer < durD)
            {
                timer += Time.deltaTime * slowMo;
                float f = Mathf.Clamp01(timer / durD);
                float sA = Mathf.Lerp(dFrom, dFrom + 320f, f);
                SetCarA(sA);
                KeepBCrashed();
                // Schumacher pulls away: ramp the target from the 50/50 contact blend to the
                // parked wreck so CarB + sparks stay framed while carA recedes.
                UpdateFollowTarget(Mathf.Lerp(0.5f, 1f, f));
                hud.SetTimeline((tD + timer) / total, tD + timer);
                yield return null;
            }

            // ---------- Phase E: legacy + free replay ----------
            PlayBeat(4);
            Debug.Log("[Theater] phase E begin");
            hud.ShowAftermath(strings, false);
            float Tend = total;
            float Tfree = BeatStart(4);
            while (true)
            {
                var d = app.input != null ? app.input.DragDelta : Vector2.zero;
                bool scrub = false;
                if (Mathf.Abs(d.x) > 0.01f)
                {
                    Tfree = Mathf.Clamp(Tfree + d.x * 0.5f, 0f, Tend);
                    scrub = true;
                }
                if (app.input != null && app.input.ConfirmPressed) { Tfree = 0f; scrub = true; }
                // Pose the cars for the current scrub instant every frame (not only on drag
                // frames), then refresh the follow target from the freshly posed cars.
                ApplyMasterTime(Tfree, impactT);
                if (Mathf.Abs(d.y) > 0.01f && app.cameraHead != null)
                {
                    Vector3 pivot = dioramaRoot.TransformPoint(Scale * anchorLocal);
                    dioramaRoot.RotateAround(pivot, Vector3.up, -d.y * 0.12f);
                }
                UpdateFollowTarget(ImpactBlendAt(Tfree, impactT));
                // A timeline jump must land on that instant, not glide there over seconds.
                if (scrub)
                {
                    if (carA != null) carA.SnapAttitude();
                    // B's wreck pose belongs to the crash tween; snapping it back to the
                    // track tangent would destroy the parked-wreck composition.
                    if (!carBcrashed && carB != null) carB.SnapAttitude();
                    if (app.locomotion != null) app.locomotion.SnapFollowNow();
                }
                hud.SetTimeline(Tfree / Tend, Tfree);
                yield return null;
            }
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

        /// <summary>Place both cars by arc length. The two middle float slots are legacy
        /// staging values from the old track and stay intentionally ignored: the 26 m call
        /// sites were never lateral offsets, and applying them now would clamp both cars
        /// against the guardrail and overlap them. Use the lateral overloads below instead.</summary>
        void SetCarsArc(float sA, float legacyA, float sB, float legacyB, float trailFromA = -1f, float trailFromB = -1f)
        {
            SetCarA(sA);
            SetCarB(sB);
        }

        /// <summary>Place CarA by arc length; lateralMeters is left-positive and is clamped
        /// inside the guardrails by GhostCar.</summary>
        void SetCarA(float s, float lateralMeters = 0f)
        {
            // carA keeps moving through phases D/E (carB is the one that stops after contact)
            if (carA != null) carA.PlaceAtArc(s, lateralMeters);
        }

        void SetCarB(float s, float lateralMeters = 0f)
        {
            if (!carBcrashed && carB != null)
            {
                carB.PlaceAtArc(s, lateralMeters);
            }
        }

        void KeepBCrashed()
        {
            if (!carBcrashed) DoImpact();   // safety: ensure B is parked if we skipped the impact
        }

        void DoImpact()
        {
            if (carBcrashed) return;
            carBcrashed = true;
            carB.Playing = false;
            Vector3 p0 = carB.transform.position;
            Quaternion r0 = carB.transform.rotation;
            Vector3 tan = carA.track.GetTangent(carA.arcS);
            Vector3 left = Vector3.Cross(Vector3.up, tan).normalized;
            Vector3 p1Local = carA.track.GetPosition(Mathf.Repeat(carA.arcS + 22f, app.track.totalLength)) + left * 7.5f + Vector3.up * 0.6f;
            Vector3 p1 = carA.trackRoot != null ? carA.trackRoot.TransformPoint(p1Local) : p1Local;
            Quaternion r1 = Quaternion.LookRotation(-tan, Vector3.up) * Quaternion.Euler(28f, 140f, 0f);
            Quaternion r1World = carA.trackRoot != null ? carA.trackRoot.rotation * r1 : r1;
            crashTween = StartCoroutine(TweenCrash(carB, p0, r0, p1, r1World));
            if (flash != null)
            {
                flash.transform.position = p0;
                flash.Fire();
            }
        }

        IEnumerator TweenCrash(GhostCar car, Vector3 p0, Quaternion r0, Vector3 p1, Quaternion r1)
        {
            float dur = 1.25f;
            for (float t = 0f; t < dur; t += Time.deltaTime)
            {
                float k = 1f - Mathf.Pow(1f - Mathf.Clamp01(t / dur), 2.5f);
                car.transform.position = Vector3.Lerp(p0, p1, k) + Vector3.up * (0.9f * Mathf.Sin(Mathf.PI * Mathf.Clamp01(t / dur)));
                car.transform.rotation = Quaternion.Slerp(r0, r1, k);
                yield return null;
            }
            car.transform.position = p1;
            car.transform.rotation = r1;
        }

        /// <summary>Rewind/scrub the whole five-beat timeline. impactT is the master-time
        /// instant of the contact; dragging back below it undoes the crash (stops the tween,
        /// clears the flash, re-places B on the track) so the impact can fire again.</summary>
        void ApplyMasterTime(float T, float impactT)
        {
            float pA = beatDur[0], pB = beatDur[1], pC = beatDur[2], pD = beatDur[3];

            if (impactT >= 0f && T < impactT && carBcrashed)
                ResetCrashState();   // rewound before contact → undo B's crash pose + sparks

            if (impactT >= 0f && T >= impactT && !carBcrashed)
            {
                // scrubbed forward across contact (even in one big jump): anchor the wreck
                // at the contact point, then let the branch below place A at the target time
                SetCarA(sContact);
                DoImpact();
            }

            if (T < pA)
            {
                SetCarsArc(sContact - 45f, 0f, sContact - 85f, 0f);
            }
            else if (T < pA + pB)
            {
                float f = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((T - pA) / pB));
                float sA = Mathf.Lerp(sContact - 600f, sContact + 60f, f);
                SetCarsArc(sA, 0f, sA - Mathf.Lerp(85f, 10f, f), 0f);
            }
            else if (T < pA + pB + pC)
            {
                float timer = T - pA - pB;
                float cFrom = sContact + 60f;
                float sA;
                if (timer < 3f) sA = Mathf.Lerp(cFrom, sContact - 8f, timer / 3f);
                else if (timer < 6f) sA = Mathf.Lerp(sContact - 8f, sContact, (timer - 3f) / 3f);
                else sA = sContact;
                SetCarA(sA);
                if (!carBcrashed)
                {
                    if (impactT < 0f && sA >= sContact) DoImpact();   // fallback if impactT is unknown
                    else SetCarB(sA);
                }
            }
            else if (T < pA + pB + pC + pD)
            {
                float f = Mathf.Clamp01((T - pA - pB - pC) / pD);
                SetCarA(Mathf.Lerp(sContact, sContact + 320f, f));
                KeepBCrashed();
            }
            else
            {
                SetCarA(sContact + 320f);
                KeepBCrashed();
            }
        }

        /// <summary>Undo a crashed B: stop the crash tween, clear the spark burst and let
        /// the next ApplyMasterTime/SetCarB re-place the car on the racing line.</summary>
        void ResetCrashState()
        {
            carBcrashed = false;
            if (crashTween != null)
            {
                StopCoroutine(crashTween);
                crashTween = null;
            }
            if (flash != null) flash.ResetFlash();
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
        /// of the rear car, so without this term the 14 m staging gap put CarB only ~2.8 m
        /// from the camera and the 85 m chase gap put it behind the camera.</summary>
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

        /// <summary>One chase frame. impactBlend: 0 = pure two-car midpoint (Beat A/B),
        /// 0.5 = half midpoint / half impact point (contact), 1 = pure impact point (late
        /// Beat D / aftermath). Translation only — CameraLocomotion owns rotation, and the
        /// user's MoveAxis/ElevateAxis stays additive on top.</summary>
        void UpdateFollowTarget(float impactBlend)
        {
            if (!followCar) return;
            var loco = app != null ? app.locomotion : null;
            if (loco == null) return;

            impactBlend = carBcrashed ? Mathf.Clamp01(impactBlend) : 0f;
            Vector3 mid = WeightedCarMidpoint();
            Vector3 target = impactBlend > 0.001f
                ? Vector3.Lerp(mid, ImpactWorldPoint(), impactBlend)
                : mid;

            // Post-contact B is off-track (crash tween); A's arc is the live tangent source.
            float s = impactBlend > 0.001f && carA != null ? carA.arcS : WeightedArcMidpoint();
            Vector3 tangent = FollowTangent(s);
            float distance = impactBlend > 0.001f ? postCrashDistance : ChaseDistance();
            float height = impactBlend > 0.001f ? postCrashHeight : theaterAnchorDrop;
            loco.SetFollowWorldTarget(target, FollowOffset(tangent, s, distance, height), followSmoothTime);
        }

        /// <summary>Master-time → contact blend for the free scrub (Beat E): pre-impact is
        /// the moving two-car midpoint; C holds 50/50; D ramps to the parked wreck so CarB
        /// and the sparks stay framed while Schumacher drives away.</summary>
        float ImpactBlendAt(float T, float impactT)
        {
            if (impactT < 0f || T < impactT) return 0f;
            float pA = beatDur[0], pB = beatDur[1], pC = beatDur[2], pD = beatDur[3];
            if (T < pA + pB) return 0f;   // guard: impact cannot precede C
            if (T < pA + pB + pC) return 0.5f;
            if (T < pA + pB + pC + pD)
                return Mathf.Lerp(0.5f, 1f, Mathf.Clamp01((T - pA - pB - pC) / pD));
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
