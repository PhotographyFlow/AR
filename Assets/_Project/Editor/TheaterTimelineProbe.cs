using System.Text;
using UnityEditor;
using UnityEngine;

namespace GhostLap.EditorTools
{
    /// <summary>
    /// Read-only Sprint 6 validation probe: samples TheaterMode.SampleChoreography at the exact
    /// master times requested by the sprint gate. No scene/asset writes; logs only.
    /// </summary>
    public static class TheaterTimelineProbe
    {
        const string TrackPath = "Assets/_Project/Data/TrackCenterline.asset";
        const string StringsPath = "Assets/_Project/Data/StringsData.asset";

        [MenuItem("GhostLap/Tools/Debug Theater Timeline (Sprint 6)", false, 50)]
        public static void Run()
        {
            var track = AssetDatabase.LoadAssetAtPath<TrackCenterline>(TrackPath);
            var strings = AssetDatabase.LoadAssetAtPath<StringsData>(StringsPath);
            if (track == null || track.points == null || track.cornerIndices == null || track.cornerIndices.Length <= TheaterMode.LisboaIdx)
            {
                Debug.LogError("[TheaterProbe] TrackCenterline.asset missing/incomplete.");
                return;
            }

            var tm = Object.FindObjectOfType<TheaterMode>();
            float approach = tm != null ? tm.contactApproachMeters : 55f;
            float lisboaS = track.ArcAt(track.cornerIndices[TheaterMode.LisboaIdx]);
            float sContact = Mathf.Max(1f, lisboaS - approach);

            float[] minDur = tm != null
                ? new[] { tm.phaseASeconds, tm.phaseBSeconds, tm.phaseCSeconds, tm.phaseDSeconds, tm.phaseESeconds }
                : new[] { 22f, 22f, 22f, 22f, 22f };
            var beatDur = new float[5];
            for (int i = 0; i < 5; i++)
            {
                AudioClip vo = strings != null && strings.lisboaBeats != null && i < strings.lisboaBeats.Length
                    ? strings.lisboaBeats[i].vo : null;
                beatDur[i] = vo != null ? Mathf.Max(minDur[i], vo.length + 0.6f) : Mathf.Max(minDur[i], 22f);
            }

            float impactT = TheaterMode.ComputeImpactTime(beatDur);
            float total = 0f;
            for (int i = 0; i < beatDur.Length; i++) total += beatDur[i];
            var diorama = GameObject.Find("Diorama") != null ? GameObject.Find("Diorama").transform : null;

            var sb = new StringBuilder();
            sb.AppendLine("[TheaterProbe] ===== Sprint 6 theater timeline sample =====");
            sb.AppendLine($"[TheaterProbe] track points={track.points.Length} totalLength={track.totalLength:F2} lisboaS={lisboaS:F2} sContact={sContact:F2} (approach={approach:F0})");
            sb.AppendLine($"[TheaterProbe] beatDur A/B/C/D/E = {beatDur[0]:F2}/{beatDur[1]:F2}/{beatDur[2]:F2}/{beatDur[3]:F2}/{beatDur[4]:F2}  total={total:F2}");
            sb.AppendLine($"[TheaterProbe] impactT={impactT:F2}s (Beat C start={beatDur[0] + beatDur[1]:F2} + lead {TheaterMode.ContactLeadSeconds:F2})");
            sb.AppendLine("[TheaterProbe] T | sA | sB | speedA | speedB | crashed | crashT | wallHit | flash | carBYaw | A.world | B.world");

            float[] times = { 0f, 10f, 25f, 45f, impactT - 0.5f, impactT, impactT + 1.5f, 80f };
            var samples = new TheaterSample[times.Length];
            for (int i = 0; i < times.Length; i++)
            {
                float T = times[i];
                var s = TheaterMode.SampleChoreography(T, track, sContact, beatDur, impactT);
                samples[i] = s;
                Vector3 wa = World(track, s.sA, s.lateralA, diorama);
                Vector3 wb = World(track, s.sB, s.lateralB, diorama);
                sb.AppendLine($"[TheaterProbe] {T,7:F2} | {s.sA,8:F2} | {s.sB,8:F2} | {s.speedA,7:F2} | {s.speedB,7:F2} | " +
                              $"{s.carBCrashed,-7} | {s.crashT,6:F3} | {s.wallHit,-7} | {s.flashIntensity,5:F2} | {s.carBYawDeg,7:F1} | " +
                              $"{Fmt(wa)} | {Fmt(wb)}");
            }

            var s0 = samples[0];
            var s10 = samples[1];
            var s25 = samples[2];
            var s45 = samples[3];
            var pre = samples[4];
            var hit = samples[5];
            var post = samples[6];
            var late = samples[7];

            bool moveA = s10.sA > s0.sA + 0.01f && s25.sA > s10.sA + 0.01f && s45.sA > s25.sA + 0.01f;
            bool moveB = s10.sB > s0.sB + 0.01f && s25.sB > s10.sB + 0.01f;
            bool preOk = !pre.carBCrashed;
            bool hitOk = hit.carBCrashed;
            bool postOk = post.carBCrashed;
            var rewind = TheaterMode.SampleChoreography(impactT - 1.0f, track, sContact, beatDur, impactT);
            bool rewindOk = !rewind.carBCrashed && Mathf.Abs(rewind.crashT) < 1e-4f && rewind.flashIntensity < 0.01f;

            sb.AppendLine("[TheaterProbe] ===== gates =====");
            sb.AppendLine($"[TheaterProbe] [{(moveA ? "PASS" : "FAIL")}] CarA monotonically advances at 0/10/25/45: {s0.sA:F1} -> {s10.sA:F1} -> {s25.sA:F1} -> {s45.sA:F1} m");
            sb.AppendLine($"[TheaterProbe] [{(moveB ? "PASS" : "FAIL")}] CarB advances at 0/10/25: {s0.sB:F1} -> {s10.sB:F1} -> {s25.sB:F1} m (gap0={s0.sA - s0.sB:F1}, gap25={s25.sA - s25.sB:F1})");
            sb.AppendLine($"[TheaterProbe] [{(preOk ? "PASS" : "FAIL")}] impactT-0.5 not crashed: crashed={pre.carBCrashed}, sB={pre.sB:F1}");
            sb.AppendLine($"[TheaterProbe] [{(hitOk ? "PASS" : "FAIL")}] impactT crashed: crashed={hit.carBCrashed}, crashT={hit.crashT:F3}, wallHit={hit.wallHit}, sB={hit.sB:F1}, latB={hit.lateralB:F2}");
            sb.AppendLine($"[TheaterProbe] [{(postOk ? "PASS" : "FAIL")}] impactT+1.5 crashed: crashed={post.carBCrashed}, crashT={post.crashT:F3}, wallHit={post.wallHit}, latB={post.lateralB:F2}, yawB={post.carBYawDeg:F1}");
            sb.AppendLine($"[TheaterProbe] [{(rewindOk ? "PASS" : "FAIL")}] rewind T=impactT-1 fully reset: crashed={rewind.carBCrashed}, crashT={rewind.crashT:F3}, flash={rewind.flashIntensity:F2}, sB={rewind.sB:F1}, latB={rewind.lateralB:F2}");
            sb.AppendLine($"[TheaterProbe] late T=80: A s={late.sA:F1} speed={late.speedA:F2} crashedB={late.carBCrashed} wallHit={late.wallHit} flash={late.flashIntensity:F2}");
            bool pass = moveA && moveB && preOk && hitOk && postOk && rewindOk && s0.speedA > 0f && s0.speedB > 0f;
            sb.AppendLine(pass
                ? "[TheaterProbe] RESULT: PASS — cars move from t=0, contact at impactT, crash/wall state persists, rewind resets."
                : "[TheaterProbe] RESULT: FAIL — see gates above.");
            Debug.Log(sb.ToString());
        }

        static Vector3 World(TrackCenterline track, float s, float lateral, Transform diorama)
        {
            Vector3 p = track.GetPosition(s);
            Vector3 tan = track.GetTangent(s);
            Vector3 left = -Vector3.Cross(Vector3.up, tan);
            if (left.sqrMagnitude > 1e-8f) p += left.normalized * lateral;
            p += Vector3.up * 0.35f;
            return diorama != null ? diorama.TransformPoint(p) : p;
        }

        static string Fmt(Vector3 v) => $"({v.x:F1},{v.y:F1},{v.z:F1})";
    }
}
