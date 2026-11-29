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

        [Header("Zoom-in (tabletop → 1:1)")]
        [Tooltip("转场后视线到赛道锚点的水平距离（米）")]
        public float theaterAnchorDistance = 3.0f;
        [Tooltip("转场后赛道锚点低于视线多少（米）——1.5m ≈ 站立时眼睛到路面")]
        public float theaterAnchorDrop = 1.5f;
        [Tooltip("沙盘放大到 1:1 的时长（秒）")]
        public float zoomSeconds = 3.6f;

        static readonly string[] BeatTitlesZh = { "两回合的棋局", "最后一圈的追逐", "葡京弯的 0.5 秒", "带伤冲线", "起点与传奇" };
        static readonly string[] BeatTitlesEn = { "The Two-Heat Gambit", "Final-Lap Chase", "Half a Second at Lisboa", "Limping Home", "Where Rivalries Begin" };

        float sContact, lisboaS, anchorS;
        float frozenYaw;
        Vector3 lisboaLocal, anchorLocal;
        AppController app => AppController.I;
        Coroutine scenario;
        Coroutine crashTween;
        bool carBcrashed;
        float slowMo = 1f;                             // 1 = normal, 0.3 = slow-motion (affects A-D only)
        readonly float[] beatDur = new float[5];        // per-beat duration computed from the actual VO clips

        /// <summary>True while ZoomToRealScale is morphing the diorama and movement is frozen.
        /// AppController uses it to ignore a Recenter that the zoom would overwrite next frame.</summary>
        public bool IsZooming { get; private set; }

        public void Init()
        {
            var track = app.track;
            lisboaLocal = track.points[track.cornerIndices[LisboaIdx]];
            lisboaS = track.ArcAt(track.cornerIndices[LisboaIdx]);
            sContact = Mathf.Max(1f, lisboaS - contactApproachMeters);
            // stand ON the approach straight, ~30 m before the contact point, looking INTO the corner
            anchorS = Mathf.Max(1f, sContact - 30f);
            anchorLocal = track.GetPosition(anchorS);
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
            scenario = StartCoroutine(Sequence());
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
            IsZooming = true;
            SetLocomotionLocked(true);
            yield return ZoomToRealScale(zoomSeconds, headYaw);
            IsZooming = false;
            SetLocomotionLocked(false);
            foreach (var b in FindObjectsOfType<Beacon>(true)) b.SetVisible(false);

            if (carMeshA != null) carMeshA.SetActive(true);
            if (carMeshB != null) carMeshB.SetActive(true);
            carBcrashed = false;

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
                yield return null;
            }

            // ---------- Phase B: the chase (approach from 600 m, through Lisboa) ----------
            PlayBeat(1);
            Debug.Log($"[Theater] phase B begin");
            float chaseFrom = sContact - 600f;
            float chaseTo = sContact + 60f;
            float durB = beatDur[1];
            float tB = BeatStart(1);
            timer = 0f;
            while (timer < durB)
            {
                timer += Time.deltaTime * slowMo;
                float f = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(timer / durB));
                float sA = Mathf.Lerp(chaseFrom, chaseTo, f);
                float gapM = Mathf.Lerp(85f, 10f, f);
                SetCarsArc(sA, 0f, sA - gapM, 0f, chaseFrom, chaseFrom - 85f);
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
                if (Mathf.Abs(d.x) > 0.01f)
                {
                    Tfree = Mathf.Clamp(Tfree + d.x * 0.5f, 0f, Tend);
                    ApplyMasterTime(Tfree, impactT);
                }
                if (Mathf.Abs(d.y) > 0.01f && app.cameraHead != null)
                {
                    Vector3 pivot = dioramaRoot.TransformPoint(Scale * anchorLocal);
                    dioramaRoot.RotateAround(pivot, Vector3.up, -d.y * 0.12f);
                }
                if (app.input != null && app.input.ConfirmPressed) { Tfree = 0f; ApplyMasterTime(0f, impactT); }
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

        /// <summary>Place both cars by arc length with gap in meters (gapFrom used for trail continuity).</summary>
        void SetCarsArc(float sA, float _, float sB, float __, float trailFromA = -1f, float trailFromB = -1f)
        {
            SetCarA(sA);
            SetCarB(sB);
        }

        void SetCarA(float s)
        {
            // carA keeps moving through phases D/E (carB is the one that stops after contact)
            if (carA != null) carA.PlaceAtArc(s);
        }

        void SetCarB(float s)
        {
            if (!carBcrashed && carB != null)
            {
                carB.PlaceAtArc(s);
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
            Vector3 fwd = Vector3.ProjectOnPlane(headYaw * Vector3.forward, Vector3.up).normalized;
            Vector3 anchorWorld1 = head + fwd * theaterAnchorDistance + Vector3.down * theaterAnchorDrop;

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

        /// <summary>Recenter while inside the theater: keep 1:1 scale and put the Lisboa anchor
        /// back in front of the current gaze. (The old path ran the overview re-placement, which
        /// shrank the city back to a 1:1500 sand table.)</summary>
        public void RecenterInFront(Quaternion headYaw)
        {
            if (dioramaRoot == null) return;
            Quaternion R = ApproachRotation(headYaw);
            Vector3 head = app.cameraHead != null ? app.cameraHead.position : Vector3.zero;
            Vector3 fwd = Vector3.ProjectOnPlane(headYaw * Vector3.forward, Vector3.up).normalized;
            dioramaRoot.localScale = Vector3.one;
            dioramaRoot.rotation = R;
            dioramaRoot.position = head + fwd * theaterAnchorDistance + Vector3.down * theaterAnchorDrop - R * anchorLocal;
        }
    }
}
