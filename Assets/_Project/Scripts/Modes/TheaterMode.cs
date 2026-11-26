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
        public const float ViewDistance = 20f;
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

        static readonly string[] BeatTitlesZh = { "两回合的棋局", "最后一圈的追逐", "葡京弯的 0.5 秒", "带伤冲线", "起点与传奇" };
        static readonly string[] BeatTitlesEn = { "The Two-Heat Gambit", "Final-Lap Chase", "Half a Second at Lisboa", "Limping Home", "Where Rivalries Begin" };

        float sContact, lisboaS, anchorS;
        float frozenYaw;
        Vector3 lisboaLocal, anchorLocal;
        AppController app => AppController.I;
        Coroutine scenario;
        bool carBcrashed;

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

        public void PlaceInFront(Quaternion headYaw)
        {
            Quaternion R = ApproachRotation(headYaw);
            dioramaRoot.rotation = R;
            dioramaRoot.localScale = Vector3.one * OverviewMode.Scale;
            Vector3 head = app.cameraHead != null ? app.cameraHead.position : Vector3.zero;
            Vector3 fwd = Vector3.ProjectOnPlane(headYaw * Vector3.forward, Vector3.up).normalized;
            dioramaRoot.position = head + fwd * OverviewDist + Vector3.down * OverviewDrop - R * (Scale * anchorLocal);
        }

        /// <summary>Overview framing (kept in sync so mode transitions never jump).</summary>
        float OverviewDist => app != null && app.overview != null ? app.overview.viewDistance : OverviewMode.DefaultViewDistance;
        float OverviewDrop => app != null && app.overview != null ? app.overview.eyeDrop : 0.35f;

        float Scale => dioramaRoot.localScale.x;

        public void Enter()
        {
            Init();   // refresh anchors/fields every entry (robust against Start-time ordering)
            if (scenario != null) StopCoroutine(scenario);
            scenario = StartCoroutine(Sequence());
            // the theater master-drives both cars; disable self-advancing (Overview hands over Playing=true)
            carA.Playing = false;
            carB.Playing = false;
            carA.TimeScale = 1f;
            carB.TimeScale = 1f;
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

        public void Exit()
        {
            if (scenario != null) StopCoroutine(scenario);
            scenario = null;
            carA.Playing = false;
            carB.Playing = false;
            carA.TimeScale = 1f;
            carB.TimeScale = 1f;
            if (carMeshA != null) carMeshA.SetActive(false);
            if (carMeshB != null) carMeshB.SetActive(false);
            SetRibbons(true);   // wayfinding ribbons matter again at tabletop scale
            app.narration.StopAll();
            app.hud.SetSubtitle("", "");
            StartCoroutine(ZoomTo(OverviewMode.Scale, OverviewDist, 1.4f, Quaternion.identity));
        }

        public void Replay() { Enter(); }

        public void ToggleSlowMo()
        {
            float s = carA.TimeScale > 0.5f ? 0.25f : 1f;
            carA.TimeScale = s;
            if (carB.Playing) carB.TimeScale = s;
        }

        IEnumerator Sequence()
        {
            var hud = app.hud;
            var strings = app.strings;
            hud.ShowMode(2);
            hud.SetFactChips(string.Join("  ·  ", strings.factTagsZh));
            app.hud.SetHint(strings.Ui("drag_time", false) + "   " + strings.Ui("drag_view", false), strings.Ui("drag_time", true));

            float yaw = app.cameraHead != null ? app.cameraHead.eulerAngles.y : 0f;
            Quaternion headYaw = Quaternion.Euler(0f, yaw, 0f);
            frozenYaw = yaw;

            yield return ZoomTo(1f, ViewDistance, 3.6f, headYaw);
            foreach (var b in FindObjectsOfType<Beacon>(true)) b.SetVisible(false);

            if (carMeshA != null) carMeshA.SetActive(true);
            if (carMeshB != null) carMeshB.SetActive(true);
            carBcrashed = false;

            float T = 0f;
            float impactT = -1f;

            // ---------- Phase A: staging (cars parked on the approach, in view) ----------
            PlayBeat(0);
            SetCarsArc(sContact - 8f, 26f, sContact - 22f, 26f);
            Debug.Log($"[Theater] phase A begin sContact={sContact:F0} carA={carA.transform.localPosition.ToString("F1")}");
            float timer = 0f;
            while (timer < phaseASeconds)
            {
                timer += Time.deltaTime;
                yield return null;
            }

            // ---------- Phase B: the chase (approach from 600 m, through Lisboa) ----------
            PlayBeat(1);
            Debug.Log($"[Theater] phase B begin");
            float chaseFrom = sContact - 600f;
            float chaseTo = sContact + 60f;
            timer = 0f;
            while (timer < phaseBSeconds)
            {
                timer += Time.deltaTime;
                float f = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(timer / phaseBSeconds));
                float sA = Mathf.Lerp(chaseFrom, chaseTo, f);
                float gapM = Mathf.Lerp(85f, 10f, f);
                SetCarsArc(sA, 0f, sA - gapM, 0f, chaseFrom, chaseFrom - 85f);
                hud.SetTimeline((phaseASeconds + timer) / TotalTime(), phaseASeconds + timer);
                yield return null;
            }

            // ---------- Phase C: slow-mo contact ----------
            PlayBeat(2);
            Debug.Log($"[Theater] phase C begin");
            timer = 0f;
            float cFrom = sContact + 60f;
            float contactAt = -1f;
            while (timer < phaseCSeconds)
            {
                timer += Time.deltaTime;
                // crawl into the braking zone, hit, then hang in the wreck moment
                float sA;
                if (timer < 3f) sA = Mathf.Lerp(cFrom, sContact - 8f, timer / 3f);
                else if (timer < 6f) sA = Mathf.Lerp(sContact - 8f, sContact, (timer - 3f) / 3f);
                else sA = sContact;
                SetCarsArc(sA, 0f, sA, 0f, cFrom, cFrom - 10f);
                if (contactAt < 0f && sA >= sContact)
                {
                    contactAt = timer;
                    impactT = phaseASeconds + phaseBSeconds + timer;
                    DoImpact();
                }
                hud.SetTimeline((phaseASeconds + phaseBSeconds + timer) / TotalTime(), phaseASeconds + phaseBSeconds + timer);
                yield return null;
            }

            // ---------- Phase D: Schumacher limps on ----------
            PlayBeat(3);
            Debug.Log($"[Theater] phase D begin");
            timer = 0f;
            float dFrom = sContact;
            while (timer < phaseDSeconds)
            {
                timer += Time.deltaTime;
                float f = Mathf.Clamp01(timer / phaseDSeconds);
                float sA = Mathf.Lerp(dFrom, dFrom + 320f, f);
                SetCarA(sA);
                KeepBCrashed();
                hud.SetTimeline((phaseASeconds + phaseBSeconds + phaseCSeconds + timer) / TotalTime(), phaseASeconds + phaseBSeconds + phaseCSeconds + timer);
                yield return null;
            }

            // ---------- Phase E: legacy + free replay ----------
            PlayBeat(4);
            Debug.Log("[Theater] phase E begin");
            hud.ShowAftermath(strings, false);
            float Tend = TotalTime();
            float Tfree = phaseASeconds + phaseBSeconds + phaseCSeconds + phaseDSeconds;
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

        float TotalTime() => phaseASeconds + phaseBSeconds + phaseCSeconds + phaseDSeconds + phaseESeconds;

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
            if (carBcrashed == false && carA != null)
            {
                carA.PlaceAtArc(s);
            }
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
            StartCoroutine(TweenCrash(carB, p0, r0, p1, r1World));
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

        void ApplyMasterTime(float T, float impactT)
        {
            float pA = phaseASeconds, pB = phaseBSeconds, pC = phaseCSeconds;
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
                if (sA >= sContact && !carBcrashed) DoImpact();
                if (!carBcrashed) SetCarB(sA); else KeepBCrashed();
            }
            else if (T < pA + pB + pC + phaseDSeconds)
            {
                float f = Mathf.Clamp01((T - pA - pB - pC) / phaseDSeconds);
                SetCarA(Mathf.Lerp(sContact, sContact + 320f, f));
                KeepBCrashed();
            }
            else
            {
                SetCarA(sContact + 320f);
                KeepBCrashed();
            }
        }

        IEnumerator ZoomTo(float targetScale, float targetDist, float dur, Quaternion headYaw)
        {
            float s0 = dioramaRoot.localScale.x;
            Vector3 head = app.cameraHead != null ? app.cameraHead.position : Vector3.zero;
            Vector3 fwd = Vector3.ProjectOnPlane(headYaw * Vector3.forward, Vector3.up).normalized;
            Quaternion R = ApproachRotation(headYaw);
            for (float t = 0f; t < dur; t += Time.deltaTime)
            {
                float k = Mathf.SmoothStep(0f, 1f, t / dur);
                float s = Mathf.Exp(Mathf.Lerp(Mathf.Log(s0), Mathf.Log(targetScale), k));
                float dist = Mathf.Lerp(OverviewDist, targetDist, k);
                float down = Mathf.Lerp(OverviewDrop, 0.5f, k);          // keep eyes just above the road
                Vector3 anchor = head + fwd * dist + Vector3.down * down;
                dioramaRoot.localScale = Vector3.one * s;
                dioramaRoot.rotation = R;
                dioramaRoot.position = anchor - R * (s * anchorLocal) + R * Vector3.right * (3.5f * s);   // shift to the road's outer side, clear of the barrier line
                yield return null;
            }
            dioramaRoot.localScale = Vector3.one * targetScale;
            dioramaRoot.rotation = R;
            Vector3 finalHead = app.cameraHead != null ? app.cameraHead.position : Vector3.zero;
            dioramaRoot.position = finalHead + fwd * targetDist + Vector3.down * 0.5f - R * (targetScale * anchorLocal) + R * Vector3.right * (3.5f * targetScale);
        }
    }
}
