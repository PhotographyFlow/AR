using System.Collections;
using UnityEngine;

namespace GhostLap
{
    /// <summary>
    /// 1:1 Lisboa Bend theater — zooms the shared diorama from tabletop to real scale
    /// and stages the 1990 final-lap Schumacher vs Häkkinen duel with slow-mo replay.
    /// </summary>
    public class TheaterMode : MonoBehaviour
    {
        public const float ViewDistance = 14f;
        public const int LisboaIdx = 2;   // corners order: 0 Reservoir, 1 Mandarin, 2 Lisboa

        public Transform dioramaRoot;
        public GhostCar carA;             // Schumacher #3
        public GhostCar carB;             // Häkkinen #2
        public TrailRibbon trailA, trailB;
        public ImpactFlash flash;
        public GameObject carMeshA, carMeshB;

        [Header("Choreography")]
        public float approachSeconds = 16f;   // visible run-up before contact
        public float gapStart = 0.9f;         // seconds behind at spawn
        public float gapEnd = 0.22f;          // seconds behind just before the lunge
        public float contactApproachMeters = 55f; // contact happens this far before Lisboa apex
        public float slowmoScale = 0.22f;
        public float slowmoPre = 1.3f;        // slow-mo begins this long (real seconds) before impact

        float sContact, tContact, tStart, tEnd;
        float tImpact;                        // master timeline second of the impact
        float frozenYaw;
        Vector3 lisboaLocal;
        AppController app => AppController.I;
        Coroutine scenario;

        public void Init()
        {
            var track = app.track;
            lisboaLocal = track.points[track.cornerIndices[LisboaIdx]];
            sContact = Mathf.Max(1f, track.ArcAt(track.cornerIndices[LisboaIdx]) - contactApproachMeters);
            tContact = app.clip.TimeAtS(sContact);
            tStart = Mathf.Max(0f, tContact - approachSeconds);
            tEnd = Mathf.Min(app.clip.TotalTime, tContact + 10f);
            tImpact = tContact - tStart;
            if (carMeshA != null) carMeshA.SetActive(false);
            if (carMeshB != null) carMeshB.SetActive(false);
            carA.Playing = false;
            carB.Playing = false;
        }

        public void PlaceInFront(Quaternion headYaw)
        {
            dioramaRoot.rotation = Quaternion.identity;
            dioramaRoot.localScale = Vector3.one * OverviewMode.Scale;
            Vector3 head = app.cameraHead != null ? app.cameraHead.position : Vector3.zero;
            Vector3 fwd = Vector3.ProjectOnPlane(headYaw * Vector3.forward, Vector3.up).normalized;
            dioramaRoot.position = head + fwd * OverviewMode.ViewDistance - Scale * lisboaLocal;
        }

        float Scale => dioramaRoot.localScale.x;

        public void Enter()
        {
            if (scenario != null) StopCoroutine(scenario);
            scenario = StartCoroutine(Sequence());
        }

        /// <summary>HUD button: restart the 1990 scenario.</summary>
        public void Replay() { Enter(); }

        /// <summary>HUD button: toggle slow-motion.</summary>
        public void ToggleSlowMo()
        {
            float s = carA.TimeScale > 0.5f ? 0.25f : 1f;
            carA.TimeScale = s;
            if (carB.Playing) carB.TimeScale = s;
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
            app.narration.StopAll();
            app.hud.SetSubtitle("", "");
            StartCoroutine(ZoomTo(OverviewMode.Scale, OverviewMode.ViewDistance, 1.4f, Quaternion.identity));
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

            // zoom in
            yield return ZoomTo(1f, ViewDistance, 3.6f, headYaw);
            foreach (var b in FindObjectsOfType<Beacon>(true)) b.SetVisible(false);

            // cars ready: park at start arc
            carA.SetTime(tStart);
            carB.SetTime(tStart + gapStart);
            if (carMeshA != null) carMeshA.SetActive(true);
            if (carMeshB != null) carMeshB.SetActive(true);
            carA.Playing = true;
            carB.Playing = true;
            carA.TimeScale = 1f;
            carB.TimeScale = 1f;

            // beats
            var beats = strings.lisboaBeats;
            float b01 = 0.4f;
            float b02 = Mathf.Max(1f, tImpact - 14f);
            float b03 = tImpact - 6f;
            float b04 = tImpact + 3.2f;
            float b05 = tImpact + Mathf.Min(26f, tEnd - tImpact);

            yield return PlayBeat(0, b01);
            yield return PlayBeat(1, b02);
            yield return PlayBeat(2, b03);

            // slow-mo window around impact
            float timer = 0f;
            while (carA.time < tContact - slowmoPre / Mathf.Max(0.01f, slowmoScale) && timer < 40f)
            {
                timer += Time.deltaTime;
                yield return null;
            }
            carA.TimeScale = slowmoScale;
            carB.TimeScale = slowmoScale;

            yield return new WaitForSeconds(slowmoPre);   // real seconds (unscaled) at slow-mo

            // IMPACT
            carA.TimeScale = 1f;
            carB.Playing = false;
            Vector3 contactPos = carB.transform.position;
            app.StartCoroutine(CrashCar(carB));
            if (flash != null)
            {
                flash.transform.position = contactPos;
                flash.Fire();
            }
            yield return new WaitForSeconds(1.1f);
            carA.TimeScale = 1f;

            yield return PlayBeat(3, b04);
            yield return PlayBeat(2, b03, true);   // auto slow-mo replay of the moment
            yield return PlayBeat(4, b05);
            hud.ShowAftermath(strings, false);

            // free mode: scrub / orbit
            float T = tEnd;
            while (true)
            {
                var d = app.input.DragDelta;
                if (Mathf.Abs(d.x) > 0.01f)
                {
                    T = Mathf.Clamp(T + d.x * 0.35f, 0f, tEnd);
                    ApplyMasterTime(T);
                }
                if (Mathf.Abs(d.y) > 0.01f && app.cameraHead != null)
                {
                    Vector3 pivot = dioramaRoot.TransformPoint(Scale * lisboaLocal);
                    dioramaRoot.RotateAround(pivot, Vector3.up, -d.y * 0.12f);
                }
                if (app.input.ConfirmPressed) { ApplyMasterTime(0f); T = 0f; }
                hud.SetTimeline(T / Mathf.Max(0.01f, tEnd), T);
                yield return null;
            }
        }

        IEnumerator PlayBeat(int idx, float atTime, bool slowmo = false)
        {
            var strings = app.strings;
            float timer = 0f;
            float T = 0f;
            // wait until master timeline reaches atTime
            while (T < atTime)
            {
                T = Mathf.Min(tEnd, carA.time - tStart);
                timer += Time.deltaTime;
                yield return null;
            }
            if (idx < strings.lisboaBeats.Length)
            {
                app.hud.SetBeatTitle("", "");
                var b = strings.lisboaBeats[idx];
                app.narration.StopAll();
                var cue = new StringsData.Cue { id = b.id, zh = b.zh, en = b.en, vo = b.vo, voLen = b.voLen };
                app.narration.PlayCues(new[] { cue });
                if (slowmo)
                {
                    carA.TimeScale = slowmoScale;
                    yield return new WaitForSeconds(4.5f);
                    carA.TimeScale = 1f;
                }
            }
        }

        void ApplyMasterTime(float T)
        {
            float tA = tStart + Mathf.Clamp(T, 0f, tEnd);
            carA.SetTime(tA);
            if (tA < tContact)
                carB.SetTime(tStart + Mathf.Lerp(gapStart, gapEnd, Mathf.Clamp01((tA - tStart) / Mathf.Max(0.1f, tContact - tStart - 3f))) + tA);
            // after contact carB stays in crashed pose
        }

        IEnumerator CrashCar(GhostCar car)
        {
            car.Playing = false;
            Vector3 p0 = car.transform.position;
            Quaternion r0 = car.transform.rotation;
            Vector3 tan = carA.track.GetTangent(carA.arcS);
            Vector3 left = Vector3.Cross(Vector3.up, tan).normalized;
            Vector3 p1 = carA.track.GetPosition(carA.arcS + 22f) + left * 7.5f + Vector3.up * 0.6f;
            Quaternion r1 = Quaternion.LookRotation(-tan, Vector3.up) * Quaternion.Euler(28f, 140f, 0f);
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

        IEnumerator ZoomTo(float targetScale, float targetDist, float dur, Quaternion headYaw)
        {
            float s0 = dioramaRoot.localScale.x;
            Vector3 head = app.cameraHead != null ? app.cameraHead.position : Vector3.zero;
            Vector3 fwd = Vector3.ProjectOnPlane(headYaw * Vector3.forward, Vector3.up).normalized;
            for (float t = 0f; t < dur; t += Time.deltaTime)
            {
                float k = Mathf.SmoothStep(0f, 1f, t / dur);
                // exponential interpolation keeps the zoom perceptually linear
                float s = Mathf.Exp(Mathf.Lerp(Mathf.Log(s0), Mathf.Log(targetScale), k));
                float dist = Mathf.Lerp(OverviewMode.ViewDistance, targetDist, k);
                Vector3 anchor = head + fwd * dist;
                dioramaRoot.localScale = Vector3.one * s;
                dioramaRoot.rotation = Quaternion.identity;
                dioramaRoot.position = anchor - s * lisboaLocal;
                yield return null;
            }
            dioramaRoot.localScale = Vector3.one * targetScale;
            dioramaRoot.rotation = Quaternion.identity;
            Vector3 finalHead = app.cameraHead != null ? app.cameraHead.position : Vector3.zero;
            dioramaRoot.position = finalHead + fwd * targetDist - targetScale * lisboaLocal;
        }
    }
}
