using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace GhostLap.EditorTools
{
    /// <summary>
    /// Read-only calibration helpers for the 12 named corners.
    ///  - GhostLap/Tools/Audit 12 Corners prints one structured table: point index, arc length,
    ///    world position, signed turn over a PHYSICAL arc-length window (±40 m default, ±75 m for
    ///    hairpins/big corners), elevation/slope over ±50 m, distance to the next corner,
    ///    bounds/duplicate/order flags, a StringData alignment check, and a "Sprint 5 硬指标"
    ///    section (max adjacent |dY|, Lisboa +100 m climb, Melco ±75 m turn, seaside R/R/R).
    ///  - GhostLap/Tools/Auto-Search 12 Corners scores candidates within ±300 m of each current
    ///    corner anchor, applies the hard constraints and prints top-3 candidates per corner plus a
    ///    suggested 12-index array. It never writes the asset.
    ///  - GhostLap/Tools/Corner Gizmos toggles a Scene-view overlay (s=0 arrow, 500 m ticks,
    ///    Chinese corner names + dots, faint centerline) for a fast top-down visual check.
    ///  - GhostLap/Tools/Verify Neon Alignment compares the scene's NeonCenterline mesh with the
    ///    Env_Direct road triangles (ALL sub-meshes, transformed into NeonCenterline local space),
    ///    prints a 10-segment hit-rate / horizontal / |dy| table with hard PASS/FAIL gates and
    ///    writes three Temp/verify_neon_*.png screenshots. It never touches the assets either.
    /// Nothing here writes to the assets it reads.
    /// </summary>
    [InitializeOnLoad]
    public static class CornerCalibrationAudit
    {
        const string CenterlinePath = "Assets/_Project/Data/TrackCenterline.asset";
        const string StringsPath = "Assets/_Project/Data/StringsData.asset";
        const string GizmoPrefKey = "GhostLap.Tools.CornerGizmos.Enabled";
        const string GizmoMenu = "GhostLap/Tools/Corner Gizmos";

        // ---- Sprint 5 physical windows / thresholds -------------------------------------------
        const int ExpectedCornerCount = 12;
        const int LisboaCorner = 2;             // TheaterMode.LisboaIdx depends on this
        const int MelcoCorner = 8;              // hairpin
        const float TurnWindowDefault = 40f;    // m of arc each side
        const float TurnWindowWide = 75f;       // m of arc each side, hairpins / big sweepers
        const float SlopeSpan = 50f;            // m each side (elevation triple + dY±50 + slope)
        const float LisbonClimbSpan = 100f;     // m after Lisboa
        const float MaxAdjacentDyLimit = 0.25f; // m, hard metric
        const float LisbonClimbMin = 2f;        // m net climb over 100 m, hard metric
        const float LisbonClimbPreferred = 4f;  // m, "最好 >4m" (informational)
        const float MelcoTurnMin = 160f;        // deg, audit hard metric
        const float MelcoTurnMax = 180f;
        const float MelcoSearchTurnMin = 150f;  // deg, auto-search hard constraint
        const float MelcoSearchTurnMax = 180f;
        const float SearchRadius = 300f;        // m around the current anchor
        const float SearchStepMeters = 2f;      // m sampling cap (one point when Step < 2 m)
        const float MinCornerGap = 80f;         // m, any two corners must be farther apart
        const float MaxCornerGapFactor = 0.5f;  // order guard: adjacent gap must stay below half a lap
        const int SearchBeamWidth = 128;

        // Legacy corner anchors expressed as lap fractions. This is a SOFT prior only: s is always
        // derived from the current totalLength, so any point count / Step (700 → 4030) works.
        static readonly float[] LegacyCornerFractions =
        {
            0.124286f, 0.354286f, 0.445714f, 0.528571f, 0.555714f, 0.598571f,
            0.668571f, 0.730000f, 0.821429f, 0.858571f, 0.972857f, 0.001429f
        };

        static TrackCenterline _track;
        static StringsData _strings;
        static Font _labelFont;

        static CornerCalibrationAudit()
        {
            SceneView.duringSceneGui -= OnSceneGui;
            SceneView.duringSceneGui += OnSceneGui;
            EditorApplication.projectChanged -= InvalidateCache;
            EditorApplication.projectChanged += InvalidateCache;
        }

        static void InvalidateCache()
        {
            _track = null;
            _strings = null;
            _labelFont = null;
        }

        static TrackCenterline Track()
        {
            if (_track == null) _track = AssetDatabase.LoadAssetAtPath<TrackCenterline>(CenterlinePath);
            return _track;
        }

        static StringsData Strings()
        {
            if (_strings == null) _strings = AssetDatabase.LoadAssetAtPath<StringsData>(StringsPath);
            return _strings;
        }

        /// <summary>Hairpin / big-sweeper corners use the wide ±75 m turn window; all others ±40 m.</summary>
        static bool UsesWideWindow(int corner)
        {
            return corner == 3 || corner == MelcoCorner || corner == 11;   // saofrancisco, melco, rbend
        }

        // ==================================================================== audit menu
        [MenuItem("GhostLap/Tools/Audit 12 Corners", false, 40)]
        public static void Audit12Corners()
        {
            var track = AssetDatabase.LoadAssetAtPath<TrackCenterline>(CenterlinePath);
            var strings = AssetDatabase.LoadAssetAtPath<StringsData>(StringsPath);
            if (track == null)
            {
                Debug.LogError($"[CornerAudit] TrackCenterline not found: {CenterlinePath}");
                return;
            }
            if (strings == null)
            {
                Debug.LogError($"[CornerAudit] StringsData not found: {StringsPath}");
                return;
            }

            var pts = track.points;
            int n = pts != null ? pts.Length : 0;
            if (n < 8)
            {
                Debug.LogError($"[CornerAudit] centerline has {n} points — run GhostLap/01 Build Track Data first.");
                return;
            }

            var ci = track.cornerIndices ?? new int[0];
            var warns = new List<string>();
            var sb = new StringBuilder(16384);

            sb.AppendLine("[CornerAudit] ===== 12-corner calibration audit (read-only) =====");
            sb.AppendLine($"[CornerAudit] points={n}  step={track.Step:F3} m  totalLength={track.totalLength:F2} m  curvature={(track.curvature != null ? track.curvature.Length : 0)}");
            sb.AppendLine($"[CornerAudit] Sprint5 windows: signedTurn=±{TurnWindowDefault:F0}m 默认 / ±{TurnWindowWide:F0}m 发夹&大弯 (#03,#08,#11); slope&elevation=±{SlopeSpan:F0}m; lisboa climb=+{LisbonClimbSpan:F0}m (physical arc length, Step-agnostic)");
            bool sfValid = track.startFinishIndex >= 0 && track.startFinishIndex < n;
            sb.AppendLine($"[CornerAudit] startFinishIndex={track.startFinishIndex}  " +
                          (sfValid ? $"s(SF)={track.ArcAt(track.startFinishIndex):F1} m" : "(OUT-OF-BOUNDS)") +
                          $"  s=0 point={Fmt(pts[0])}");
            sb.AppendLine($"[CornerAudit] cornerIndices=[{string.Join(",", ci)}]  cornerIds={(track.cornerIds != null ? track.cornerIds.Length : 0)}");
            if (track.curvature == null || track.curvature.Length != n)
                warns.Add($"curvature length {(track.curvature != null ? track.curvature.Length : 0)} != points {n} — recompute derived data");
            if (!sfValid)
            {
                warns.Add($"startFinishIndex {track.startFinishIndex} is out of range 0..{n - 1}");
            }
            else if (ci.Length > 0)
            {
                float sSF = track.ArcAt(track.startFinishIndex);
                int firstCorner = -1;
                float firstDelta = float.MaxValue;
                for (int i = 0; i < ci.Length; i++)
                {
                    if (ci[i] < 0 || ci[i] >= n) continue;
                    float d = Mathf.Repeat(track.ArcAt(ci[i]) - sSF, track.totalLength);
                    if (d < firstDelta) { firstDelta = d; firstCorner = i; }
                }
                if (firstCorner >= 0)
                {
                    var fc = strings.corners != null && firstCorner < strings.corners.Length ? strings.corners[firstCorner] : null;
                    string fname = fc != null
                        ? fc.nameZh
                        : (track.cornerIds != null && firstCorner < track.cornerIds.Length ? track.cornerIds[firstCorner] : "?");
                    sb.AppendLine($"[CornerAudit] first corner after S/F: #{firstCorner:00} {fname} idx={ci[firstCorner]} (+{firstDelta:F1} m)");
                }
            }

            // ---- sequence checks: bounds / duplicates / monotonic (one wrap allowed) ----
            var dup = new bool[ci.Length];
            var seen = new Dictionary<int, int>();
            for (int i = 0; i < ci.Length; i++)
            {
                int idx = ci[i];
                if (idx < 0 || idx >= n)
                {
                    warns.Add($"corner[{i}] point index {idx} is out of range 0..{n - 1}");
                    continue;
                }
                if (seen.TryGetValue(idx, out int first))
                {
                    dup[i] = true;
                    dup[first] = true;
                    warns.Add($"duplicate point index {idx} at corners {first} and {i}");
                }
                else
                {
                    seen[idx] = i;
                }
            }

            // Cyclic monotonic check: a sorted loop may have at most ONE descending adjacent
            // pair when the last corner wraps to the first.
            int descents = 0;
            for (int i = 1; i < ci.Length; i++)
            {
                if (ci[i] < ci[i - 1]) descents++;
            }
            if (ci.Length > 1 && ci[0] < ci[ci.Length - 1]) descents++;
            bool monotonic = descents <= 1;
            var orderBad = new bool[ci.Length];
            if (!monotonic)
            {
                for (int i = 1; i < ci.Length; i++)
                {
                    if (ci[i] < ci[i - 1])
                    {
                        orderBad[i] = true;
                        warns.Add($"corner order reverses at index {i} (point {ci[i - 1]} → {ci[i]})");
                    }
                }
                if (ci.Length > 1 && ci[0] < ci[ci.Length - 1])
                {
                    orderBad[0] = true;
                    warns.Add($"corner order reverses across the list wrap (point {ci[ci.Length - 1]} → {ci[0]})");
                }
            }
            sb.AppendLine($"[CornerAudit] cornerIndices monotonic(wrap allowed)={monotonic}  cyclicDescents={descents}  duplicateIndices={CountTrue(dup)}");

            sb.AppendLine();
            sb.AppendLine("[CornerAudit] table: strings-id (track-slug) 名称 | pointIdx | s | worldPosition | signedTurn(物理弧长窗口, + = 场景右转/data+, - = 场景左转/data-) | t40/t75(±40m/±75m) | elevationY | y(s-50)/y(s)/y(s+50) | dY±50=y(+50)-y(-50) (+=上坡, %=ΔY/100m) | slope(±50m) | toNext | curvature at apex | flags");
            int signMismatches = 0;
            var turnSigns = new char[ci.Length];
            for (int t = 0; t < turnSigns.Length; t++) turnSigns[t] = '?';
            var cornerS = new float[ci.Length];
            for (int t = 0; t < cornerS.Length; t++) cornerS[t] = -1f;
            for (int i = 0; i < ci.Length; i++)
            {
                int idx = ci[i];
                var c = strings.corners != null && i < strings.corners.Length ? strings.corners[i] : null;
                string sid = c != null && !string.IsNullOrEmpty(c.id) ? c.id : "?";
                string nameZh = c != null && !string.IsNullOrEmpty(c.nameZh) ? c.nameZh : "?";
                string nameEn = c != null && !string.IsNullOrEmpty(c.nameEn) ? c.nameEn : "?";
                string slug = track.cornerIds != null && i < track.cornerIds.Length ? track.cornerIds[i] : "?";

                if (idx < 0 || idx >= n)
                {
                    sb.AppendLine($"[{i:00}] {sid} ({slug}) {nameZh} / {nameEn} | idx={idx} | s=-- | pos=-- | turn=-- | t40/t75=-- | y=-- | y±50=-- | dY±50=-- | slope=-- | next=-- | k=-- | OUT-OF-BOUNDS");
                    continue;
                }

                float s = track.ArcAt(idx);
                cornerS[i] = s;
                Vector3 p = pts[idx];
                float turn40 = TurnDeg(track, s, TurnWindowDefault);
                float turn75 = TurnDeg(track, s, TurnWindowWide);
                float turn = UsesWideWindow(i) ? turn75 : turn40;
                // Data XZ is mirrored vs. the real map: a positive data turn is a RIGHT turn in
                // the scene. Print R/L directly so the "seaside 3 right turns" check is unambiguous.
                turnSigns[i] = turn > 0.5f ? 'R' : (turn < -0.5f ? 'L' : '0');
                string lr = turn > 0.5f ? "右(R, data+)" : (turn < -0.5f ? "左(L, data-)" : "直(0)");
                string winText = UsesWideWindow(i) ? "±75m" : "±40m";
                float slope = SlopePercentByArc(track, s, SlopeSpan);
                float next = NextCornerDistance(track, ci, i);
                float k = track.curvature != null && idx < track.curvature.Length ? track.curvature[idx] : 0f;

                // ΔY across ±50 m of arc (100 m total), sampled on the closed loop via GetPosition.
                float yMinus = track.GetPosition(Mathf.Repeat(s - SlopeSpan, track.totalLength)).y;
                float yPlus = track.GetPosition(Mathf.Repeat(s + SlopeSpan, track.totalLength)).y;
                float dy50 = yPlus - yMinus;
                float grade50 = dy50 / (2f * SlopeSpan) * 100f;   // ΔY per 100 m, percent
                string yTriple = $"{yMinus:F2}/{p.y:F2}/{yPlus:F2}";
                string dy50Text = Mathf.Abs(dy50) < 0.05f
                    ? "0.0m 平"
                    : $"{dy50:+0.0;-0.0}m {(dy50 > 0f ? "上坡" : "下坡")}";
                string grade50Text = $"{grade50:+0.0;-0.0;0.0}%";

                var flags = new List<string>();
                if (dup[i]) flags.Add("DUP");
                if (orderBad[i]) flags.Add("ORDER-INVERTED");
                if (next < 0f) flags.Add("NEXT-INVALID");
                if (Mathf.Abs(turn) < 2f) flags.Add("NEARLY-STRAIGHT");
                if (Mathf.Abs(turn) >= 2f && Mathf.Abs(k) > 0.003f && Mathf.Sign(turn) != Mathf.Sign(k))
                {
                    flags.Add("SIGN!=CURV");
                    signMismatches++;
                }
                string nextText = next >= 0f ? next.ToString("F1") + "m" : "?";

                sb.AppendLine(
                    $"[{i:00}] {sid} ({slug}) {nameZh} / {nameEn}" +
                    $" | idx={idx}" +
                    $" | s={s:F1}m" +
                    $" | pos={Fmt(p)}" +
                    $" | turn={turn.ToString("+0.0;-0.0;0.0")}° {lr} ({winText})" +
                    $" | t40={Deg(turn40)} t75={Deg(turn75)}" +
                    $" | y={p.y:F2}m" +
                    $" | y±50={yTriple}" +
                    $" | dY±50={dy50Text} ({grade50Text})" +
                    $" | slope={slope.ToString("+0.0;-0.0;0.0")}%" +
                    $" | next={nextText}" +
                    $" | k={k.ToString("+0.0000;-0.0000;0.0000")}" +
                    $" | {(flags.Count > 0 ? string.Join(",", flags) : "ok")}");
            }
            if (signMismatches > 0)
                warns.Add($"{signMismatches} corner(s) have a signed turn opposite to the baked curvature (SIGN!=CURV; curvature array is noisy — informational)");

            // ---- turn-sign sequence & consecutive right-handers ----
            sb.AppendLine();
            var seq = new StringBuilder();
            for (int i = 0; i < turnSigns.Length; i++)
            {
                if (i > 0) seq.Append(' ');
                seq.Append(i.ToString("00")).Append(':').Append(turnSigns[i]);
            }
            sb.AppendLine("[CornerAudit] turn-sign sequence (R=场景右转/data+, L=场景左转/data-, 0=直, ?=无效): " + seq);

            var rightRuns = new List<string>();
            int runStart = -1;
            for (int i = 0; i <= turnSigns.Length; i++)
            {
                bool right = i < turnSigns.Length && turnSigns[i] == 'R';
                if (right && runStart < 0) runStart = i;
                if (!right && runStart >= 0)
                {
                    int end = i - 1;
                    if (end - runStart + 1 >= 2)
                    {
                        rightRuns.Add($"#{runStart:00}-#{end:00} " +
                                      $"({CornerNameZh(strings, track, runStart)}→{CornerNameZh(strings, track, end)})");
                    }
                    runStart = -1;
                }
            }
            sb.AppendLine("[CornerAudit] consecutive RIGHT runs (R=场景右转, len>=2): " +
                          (rightRuns.Count > 0 ? string.Join(" ; ", rightRuns) : "none"));

            if (turnSigns.Length >= 3)
            {
                bool seasideTripleRight = turnSigns[0] == 'R' && turnSigns[1] == 'R' && turnSigns[2] == 'R';
                sb.AppendLine($"[CornerAudit] 海滨三连右 {CornerNameZh(strings, track, 0)}(#00)→{CornerNameZh(strings, track, 1)}(#01)→{CornerNameZh(strings, track, 2)}(#02): " +
                              $"{(seasideTripleRight ? "YES" : "NO")}  (signs {turnSigns[0]}{turnSigns[1]}{turnSigns[2]})");
            }

            // ---- Sprint 5 hard metrics ----
            PrintSprint5HardMetrics(track, pts, ci, strings, turnSigns, cornerS, sb, warns);

            // ---- StringsData.corners id/name/order ↔ cornerIndices one-to-one ----
            sb.AppendLine();
            int sc = strings.corners != null ? strings.corners.Length : 0;
            int tc = track.cornerIds != null ? track.cornerIds.Length : 0;
            bool countsOk = sc == ci.Length && tc == ci.Length;
            sb.AppendLine($"[Align] strings.corners={sc}  track.cornerIds={tc}  cornerIndices={ci.Length}  => {(countsOk ? "OK" : "COUNT MISMATCH")}");
            if (ci.Length != 12) warns.Add($"cornerIndices has {ci.Length} entries — expected 12");
            if (sc != 12) warns.Add($"StringsData.corners has {sc} entries — expected 12");
            if (!countsOk)
            {
                warns.Add($"corner group count mismatch: strings.corners={sc}, track.cornerIds={tc}, cornerIndices={ci.Length}");
            }

            bool orderOk = true, idOk = true, nameOk = true;
            var idsSeen = new HashSet<string>();
            var alignIssues = new List<string>();
            for (int i = 0; i < sc; i++)
            {
                var c = strings.corners[i];
                if (c == null)
                {
                    alignIssues.Add($"[{i}] null corner entry");
                    nameOk = false;
                    continue;
                }
                string expectId = "corner_" + (i + 1).ToString("00");
                bool okOrder = c.order == i + 1;
                bool okId = !string.IsNullOrEmpty(c.id) && c.id == expectId && idsSeen.Add(c.id);
                // Empty name = intentionally removed from the sand table (slot kept so
                // cornerIndices/theater/audit indices stay aligned). Only a half-empty pair is suspicious.
                bool removed = string.IsNullOrEmpty(c.nameZh) && string.IsNullOrEmpty(c.nameEn);
                bool okName = removed || (!string.IsNullOrEmpty(c.nameZh) && !string.IsNullOrEmpty(c.nameEn));
                orderOk &= okOrder;
                idOk &= okId;
                nameOk &= okName;
                if (!okOrder || !okId || !okName || i >= ci.Length)
                {
                    alignIssues.Add($"[{i}] id={c.id} order={c.order} nameZh={(string.IsNullOrEmpty(c.nameZh) ? "<empty>" : c.nameZh)} trackId={(i < tc ? track.cornerIds[i] : "MISSING")} idx={(i < ci.Length ? ci[i].ToString() : "MISSING")}");
                }
            }
            sb.AppendLine($"[Align] order==i+1: {(orderOk ? "OK" : "CHECK")}  id==corner_XX & unique: {(idOk ? "OK" : "CHECK")}  names valid (empty=removed): {(nameOk ? "OK" : "CHECK")}");
            if (alignIssues.Count > 0)
            {
                sb.AppendLine($"[Align] issues ({alignIssues.Count}):");
                foreach (var issue in alignIssues) sb.AppendLine("  " + issue);
                warns.Add($"{alignIssues.Count} StringsData.corners alignment issue(s)");
            }
            if (track.cornerIds != null)
            {
                sb.AppendLine($"[Align] track slugs in cornerIndices order: {string.Join(", ", track.cornerIds)}");
            }

            if (warns.Count == 0)
            {
                sb.AppendLine("[CornerAudit] RESULT: OK — no bounds/duplicate/order/alignment problems found.");
            }
            else
            {
                sb.AppendLine($"[CornerAudit] RESULT: {warns.Count} warning(s):");
                foreach (var w in warns) sb.AppendLine("  ! " + w);
            }

            Debug.Log(sb.ToString());
            if (warns.Count > 0)
            {
                Debug.LogWarning($"[CornerAudit] {warns.Count} issue(s) — see the audit table above: {string.Join(" | ", warns)}");
            }
        }

        /// <summary>Sprint 5 hard metrics, evaluated on physical arc length so they keep working on
        /// the rebuilt 4030-point / ~6.2 km centerline as well as on the legacy 700-point asset.</summary>
        static void PrintSprint5HardMetrics(TrackCenterline track, Vector3[] pts, int[] ci,
                                            StringsData strings, char[] turnSigns, float[] cornerS,
                                            StringBuilder sb, List<string> warns)
        {
            int n = pts.Length;
            float L = track.totalLength;

            sb.AppendLine();
            sb.AppendLine("[Sprint5] ===== Sprint 5 硬指标 =====");

            // 1) max |dY| between adjacent points (wrap segment included).
            int maxIdx = 0;
            float maxAbsDy = -1f;
            int overLimitPairs = 0;
            for (int i = 0; i < n; i++)
            {
                int j = (i + 1) % n;
                float dy = Mathf.Abs(pts[j].y - pts[i].y);
                if (dy > maxAbsDy) { maxAbsDy = dy; maxIdx = i; }
                if (dy >= MaxAdjacentDyLimit) overLimitPairs++;
            }
            bool maxDyPass = maxAbsDy < MaxAdjacentDyLimit;
            string wrapNote = maxIdx == n - 1 ? " (闭合段 n-1→0)" : "";
            sb.AppendLine($"[Sprint5] [{(maxDyPass ? "PASS" : "FAIL")}] 全圈最大相邻点 |dY| = {maxAbsDy:F3} m @idx={maxIdx} s={track.ArcAt(maxIdx):F1}m{wrapNote}" +
                          $"；≥{MaxAdjacentDyLimit:F2}m 的相邻对={overLimitPairs}（阈值 < {MaxAdjacentDyLimit:F2} m，旧 80.4m 尖峰应归零）");

            // 2) Lisboa +100 m net climb.
            bool lisValid = ci.Length > LisboaCorner && ci[LisboaCorner] >= 0 && ci[LisboaCorner] < n
                            && cornerS.Length > LisboaCorner && cornerS[LisboaCorner] >= 0f;
            float lisClimb = 0f;
            int lisIdx100 = -1;
            if (lisValid)
            {
                float sLis = cornerS[LisboaCorner];
                float y0 = track.GetPosition(sLis).y;
                float s100 = sLis + LisbonClimbSpan;
                float y1 = track.GetPosition(s100).y;
                lisClimb = y1 - y0;
                lisIdx100 = NearestIndexAtS(track, s100);
                bool wrapped = s100 >= L;
                sb.AppendLine($"[Sprint5] [{(lisClimb > LisbonClimbMin ? "PASS" : "FAIL")}] 葡京后100m净爬升 ΔY = {lisClimb:+0.00;-0.00;0.00} m" +
                              $"（阈值 > {LisbonClimbMin:F0} m；期望 > {LisbonClimbPreferred:F0} m: {(lisClimb > LisbonClimbPreferred ? "YES" : "NO")}）" +
                              $" s={sLis:F1}m y={y0:F2}→y(s+100)={y1:F2} @s+100 idx={lisIdx100}{(wrapped ? " (wrap)" : "")}");
            }
            else
            {
                sb.AppendLine($"[Sprint5] [FAIL] 葡京后100m净爬升 = --（cornerIndices[{LisboaCorner}] 无效，无法评估）");
            }
            bool lisPass = lisValid && lisClimb > LisbonClimbMin;

            // 3) Melco hairpin real turn over ±75 m.
            bool melValid = ci.Length > MelcoCorner && ci[MelcoCorner] >= 0 && ci[MelcoCorner] < n
                            && cornerS.Length > MelcoCorner && cornerS[MelcoCorner] >= 0f;
            float melTurn75 = 0f;
            if (melValid)
            {
                melTurn75 = TurnDeg(track, cornerS[MelcoCorner], TurnWindowWide);
                float a = Mathf.Abs(melTurn75);
                bool pass = a >= MelcoTurnMin && a <= MelcoTurnMax;
                sb.AppendLine($"[Sprint5] [{(pass ? "PASS" : "FAIL")}] 美高发夹弯(#08) ±{TurnWindowWide:F0}m 真实转角 = {Deg(melTurn75)}" +
                              $"（阈值 {MelcoTurnMin:F0}°–{MelcoTurnMax:F0}°，s={cornerS[MelcoCorner]:F1}m idx={ci[MelcoCorner]}）");
            }
            else
            {
                sb.AppendLine($"[Sprint5] [FAIL] 美高发夹弯(#08) = --（cornerIndices[{MelcoCorner}] 无效，无法评估）");
            }
            bool melPass = melValid && Mathf.Abs(melTurn75) >= MelcoTurnMin && Mathf.Abs(melTurn75) <= MelcoTurnMax;

            // 4) Seaside triple right: #0/#1/#2 = R/R/R and s increasing.
            bool seaValid = turnSigns.Length >= 3 && cornerS.Length >= 3 && cornerS[0] >= 0f && cornerS[1] >= 0f && cornerS[2] >= 0f;
            bool seaSigns = seaValid && turnSigns[0] == 'R' && turnSigns[1] == 'R' && turnSigns[2] == 'R';
            bool seaOrder = seaValid && cornerS[0] < cornerS[1] && cornerS[1] < cornerS[2];
            bool seaPass = seaSigns && seaOrder;
            if (seaValid)
            {
                sb.AppendLine($"[Sprint5] [{(seaPass ? "PASS" : "FAIL")}] 海滨三连右 #00 {CornerNameZh(strings, track, 0)}→#01 {CornerNameZh(strings, track, 1)}→#02 {CornerNameZh(strings, track, 2)}" +
                              $" signs={turnSigns[0]}{turnSigns[1]}{turnSigns[2]} s顺序={cornerS[0]:F1}→{cornerS[1]:F1}→{cornerS[2]:F1}m ({(seaOrder ? "递增" : "非递增")})" +
                              $" 间距=+{cornerS[1] - cornerS[0]:F1}m/+{cornerS[2] - cornerS[1]:F1}m => {(seaPass ? "YES" : "NO")}");
            }
            else
            {
                sb.AppendLine("[Sprint5] [FAIL] 海滨三连右 = --（#00/#01/#02 索引无效，无法评估）");
            }

            int passCount = (maxDyPass ? 1 : 0) + (lisPass ? 1 : 0) + (melPass ? 1 : 0) + (seaPass ? 1 : 0);
            sb.AppendLine($"[Sprint5] 结果: {passCount}/4 PASS" + (passCount == 4 ? " — 全部硬指标通过" : " — 未通过项见下方 warning"));

            if (!maxDyPass)
                warns.Add($"Sprint5 hard metric FAIL: max adjacent |dY| {maxAbsDy:F3} m >= {MaxAdjacentDyLimit:F2} m @idx={maxIdx} s={track.ArcAt(maxIdx):F1}m");
            if (!lisPass)
                warns.Add(lisValid
                    ? $"Sprint5 hard metric FAIL: lisboa +100m ΔY {lisClimb:+0.00;-0.00;0.00} m <= {LisbonClimbMin:F0} m @idx={lisIdx100}"
                    : $"Sprint5 hard metric FAIL: lisboa +100m ΔY not evaluable (cornerIndices[{LisboaCorner}] invalid)");
            if (!melPass)
                warns.Add(melValid
                    ? $"Sprint5 hard metric FAIL: melco ±75m turn {Deg(melTurn75)} outside {MelcoTurnMin:F0}°–{MelcoTurnMax:F0}°"
                    : $"Sprint5 hard metric FAIL: melco turn not evaluable (cornerIndices[{MelcoCorner}] invalid)");
            if (!seaPass)
                warns.Add(seaValid
                    ? $"Sprint5 hard metric FAIL: seaside triple right signs={turnSigns[0]}{turnSigns[1]}{turnSigns[2]} s递增={seaOrder} (need R/R/R and increasing s)"
                    : "Sprint5 hard metric FAIL: seaside triple right not evaluable (#00/#01/#02 invalid)");
        }

        static int CountTrue(bool[] a)
        {
            int c = 0;
            foreach (bool b in a) if (b) c++;
            return c;
        }

        static string Fmt(Vector3 p) => $"({p.x:F2}, {p.y:F2}, {p.z:F2})";
        static string Deg(float v) => v.ToString("+0.0;-0.0;0.0") + "°";
        static string M1(float v) => v.ToString("+0.0;-0.0;0.0") + "m";
        static string M2(float v) => v.ToString("+0.00;-0.00;0.00") + "m";
        static string Pct(float v) => v.ToString("+0.0;-0.0;0.0") + "%";

        /// <summary>Signed heading change over ±windowMeters of ARC length, flattened to XZ.
        /// Raw data sign: + = data CCW, which is a RIGHT turn in the mirrored scene; - = data CW
        /// (scene left). Sampling by s keeps the window identical in metres on any Step.</summary>
        static float TurnDeg(TrackCenterline track, float s, float windowMeters)
        {
            if (track == null || track.Count < 3) return 0f;
            float L = track.totalLength;
            if (L <= 0f) return 0f;
            float w = Mathf.Clamp(windowMeters, 1f, L * 0.25f);
            Vector3 prev = track.GetPosition(Mathf.Repeat(s - w, L));
            Vector3 cur = track.GetPosition(Mathf.Repeat(s, L));
            Vector3 next = track.GetPosition(Mathf.Repeat(s + w, L));
            Vector3 inDir = cur - prev;
            Vector3 outDir = next - cur;
            inDir.y = 0f;
            outDir.y = 0f;
            if (inDir.sqrMagnitude < 1e-4f || outDir.sqrMagnitude < 1e-4f) return 0f;
            // Same argument order as ComputeCurvature (in → out), so the sign matches curvature.
            return Vector3.SignedAngle(inDir, outDir, Vector3.up);
        }

        /// <summary>Grade over ±span metres of arc in percent; uphill (Y increases with travel) positive.</summary>
        static float SlopePercentByArc(TrackCenterline track, float s, float span)
        {
            float L = track.totalLength;
            if (L <= 0f) return 0f;
            Vector3 a = track.GetPosition(Mathf.Repeat(s - span, L));
            Vector3 b = track.GetPosition(Mathf.Repeat(s + span, L));
            Vector3 run = b - a;
            run.y = 0f;
            if (run.sqrMagnitude < 1e-6f) return 0f;
            return (b.y - a.y) / run.magnitude * 100f;
        }

        /// <summary>Forward arc distance to the next corner; the last corner wraps to corner 0.
        /// Returns -1 when either endpoint index is invalid.</summary>
        static float NextCornerDistance(TrackCenterline track, int[] ci, int i)
        {
            if (ci == null || ci.Length == 0 || i < 0 || i >= ci.Length) return -1f;
            int n = track.Count;
            int a = ci[i];
            int b = ci[(i + 1) % ci.Length];
            if (a < 0 || a >= n || b < 0 || b >= n) return -1f;
            float s = track.ArcAt(a);
            float nextS = track.ArcAt(b);
            return Mathf.Repeat(nextS - s, track.totalLength);
        }

        /// <summary>Nearest point index for an arc-length position (uniform resampling means
        /// ArcAt(i) == i * Step; this inverts it and wraps).</summary>
        static int NearestIndexAtS(TrackCenterline track, float s)
        {
            int n = track.Count;
            if (n <= 0) return -1;
            float step = track.Step;
            if (step <= 1e-5f || track.totalLength <= 0f) return 0;
            int idx = Mathf.RoundToInt(Mathf.Repeat(s, track.totalLength) / step);
            return ((idx % n) + n) % n;
        }

        static float ForwardDelta(float fromS, float toS, float length)
        {
            if (length <= 0f) return 0f;
            return Mathf.Repeat(toS - fromS, length);
        }

        static float CyclicDistance(float a, float b, float length)
        {
            if (length <= 0f) return Mathf.Abs(a - b);
            float d = Mathf.Repeat(b - a + length * 0.5f, length) - length * 0.5f;
            return Mathf.Abs(d);
        }

        /// <summary>Legacy anchor position as a fraction of the current lap (soft prior only).</summary>
        static float LegacyS(int corner, float totalLength)
        {
            if (corner < 0 || corner >= LegacyCornerFractions.Length) return 0f;
            return LegacyCornerFractions[corner] * totalLength;
        }

        /// <summary>Search sampling: one point per candidate when Step &lt; 2 m, otherwise ~2 m.</summary>
        static float SearchSampleStep(TrackCenterline track)
        {
            return Mathf.Max(Mathf.Min(track.Step, SearchStepMeters), 0.5f);
        }

        // ==================================================================== auto-search menu
        [MenuItem("GhostLap/Tools/Auto-Search 12 Corners", false, 42)]
        public static void AutoSearch12Corners()
        {
            var track = AssetDatabase.LoadAssetAtPath<TrackCenterline>(CenterlinePath);
            var strings = AssetDatabase.LoadAssetAtPath<StringsData>(StringsPath);
            if (track == null || track.points == null || track.Count < 8)
            {
                Debug.LogError($"[CornerSearch] TrackCenterline missing or too short ({CenterlinePath}).");
                return;
            }

            int n = track.Count;
            int corners = ExpectedCornerCount;
            float L = track.totalLength;
            if (L <= 1f)
            {
                Debug.LogError("[CornerSearch] totalLength is zero — rebuild the centerline first.");
                return;
            }

            var ci = track.cornerIndices ?? new int[0];
            bool ciUsable = ci.Length == corners;
            if (ciUsable)
            {
                for (int i = 0; i < ci.Length; i++)
                {
                    if (ci[i] < 0 || ci[i] >= n) { ciUsable = false; break; }
                }
            }

            var sb = new StringBuilder(16384);
            sb.AppendLine("[CornerSearch] ===== 12-corner auto-search (read-only; no asset writes) =====");
            sb.AppendLine($"[CornerSearch] points={n}  step={track.Step:F3}m  totalLength={L:F2}m  curvature={(track.curvature != null ? track.curvature.Length : 0)}  cornerIndices=[{string.Join(",", ci)}]");
            sb.AppendLine($"[CornerSearch] windows: turn±{TurnWindowDefault:F0}m (default) / ±{TurnWindowWide:F0}m (#03,#08,#11); search=±{SearchRadius:F0}m around anchor @{SearchSampleStep(track):F2}m step; gap in ({MinCornerGap:F0}m, {L * MaxCornerGapFactor:F0}m); beam={SearchBeamWidth}");
            sb.AppendLine($"[CornerSearch] mode={(ciUsable ? "local anchors" : "global curvature peaks")}  legacyAnchor=soft  (any Count/Step supported)");
            if (!ciUsable)
                sb.AppendLine("[CornerSearch] WARN cornerIndices missing/invalid → whole-lap curvature peaks are used; suggestions are lower confidence.");

            var globalPeaks = BuildGlobalPeakIndices(track);
            bool melcoWindowRelaxed = false;
            var candidates = new List<List<CornerCandidate>>(corners);
            for (int i = 0; i < corners; i++)
            {
                var list = BuildCornerCandidates(track, i, ciUsable, ci, globalPeaks);
                if (i == MelcoCorner && !HasGatePassingCandidate(i, list))
                {
                    // Explicit, printed widening: a hairpin 150–180° candidate must exist somewhere.
                    var extra = BuildGlobalHairpinCandidates(track);
                    MergeCandidates(list, extra);
                    melcoWindowRelaxed = true;
                }
                candidates.Add(PruneCandidates(track, i, list));
            }
            if (melcoWindowRelaxed)
                sb.AppendLine("[CornerSearch] NOTE #08 melco had no 150–180° candidate inside ±300m — its window was widened to the whole lap (explicit, not silent).");

            var result = RunCornerSearch(track, candidates, true);
            if (result == null || result.violations > 0)
            {
                var relaxed = RunCornerSearch(track, candidates, false);
                if (relaxed != null && (result == null || relaxed.violations < result.violations
                                        || (relaxed.violations == result.violations && relaxed.score > result.score)))
                    result = relaxed;
            }

            // ---- top-3 candidates per corner ----
            sb.AppendLine();
            sb.AppendLine("[CornerSearch] per-corner candidates (gate-first, then score; idx/s/turn±40/turn±75/dY±50/slope/score/confidence; * = suggested):");
            for (int i = 0; i < corners; i++)
            {
                var list = candidates[i];
                string slug = track.cornerIds != null && i < track.cornerIds.Length ? track.cornerIds[i] : "?";
                string nameZh = CornerNameZh(strings, track, i);
                float bestScore = float.NegativeInfinity;
                foreach (var c in list) if (c.baseScore > bestScore) bestScore = c.baseScore;
                int shown = Mathf.Min(3, list.Count);
                sb.AppendLine($"[CornerSearch] #{i:00} {slug} {nameZh} top{shown}:");
                for (int r = 0; r < shown; r++)
                {
                    var c = list[r];
                    bool pickedHere = result != null && result.picked.Count > i && result.picked[i].idx == c.idx;
                    sb.AppendLine(
                        $"   {r + 1}) idx={c.idx} s={c.s:F1}m t40={Deg(c.turn40)} t75={Deg(c.turn75)}" +
                        $" dY±50={M1(c.dy50)} slope={Pct(c.slope)} k={c.k.ToString("+0.0000;-0.0000;0.0000")}" +
                        $" score={c.baseScore:F1} conf={ConfidenceLabel(c.baseScore, bestScore)} gate={(CornerGateOk(i, c) ? "OK" : "FAIL")}" +
                        (pickedHere ? "  *" : ""));
                }
            }

            // ---- suggested array + explicit pass/fail of every hard constraint ----
            sb.AppendLine();
            if (result == null || result.picked.Count != corners)
            {
                sb.AppendLine("[CornerSearch] RESULT: INFEASIBLE — beam search produced no complete 12-index assignment (candidate pools exhausted by uniqueness/gap constraints).");
                var fallback = BuildFallbackIndices(track, ci, ciUsable, globalPeaks);
                sb.AppendLine($"[CornerSearch] FALLBACK cornerIndices = [{string.Join(",", fallback)}]");
                sb.AppendLine($"[CornerSearch] FALLBACK C# = new[] {{ {string.Join(", ", fallback)} }};");
                for (int i = 0; i < corners; i++)
                    sb.AppendLine($"[CornerSearch]   ! #{i:00} no feasible candidate (check the ±300m window / current anchor)");
                Debug.Log(sb.ToString());
                Debug.LogWarning("[CornerSearch] INFEASIBLE — fallback indices printed, no asset written.");
                return;
            }

            var picked = result.picked;
            var ids = new int[corners];
            for (int i = 0; i < corners; i++) ids[i] = picked[i].idx;

            bool feasible = result.violations == 0;
            if (feasible)
            {
                sb.AppendLine("[CornerSearch] RESULT: FEASIBLE — all hard constraints satisfied (beam search heuristic).");
            }
            else
            {
                sb.AppendLine($"[CornerSearch] RESULT: INFEASIBLE — closest solution has {result.violations} unmet item(s):");
                foreach (var note in result.notes) sb.AppendLine("  ! " + note);
                if (melcoWindowRelaxed) sb.AppendLine("  ! #08 window was already widened to the whole lap");
            }

            sb.AppendLine($"[CornerSearch] SUGGESTED cornerIndices = [{string.Join(",", ids)}]");
            sb.AppendLine($"[CornerSearch] SUGGESTED C# = new[] {{ {string.Join(", ", ids)} }};");

            float minGap = float.MaxValue;
            for (int i = 0; i < corners; i++)
            {
                float prevS = picked[(i - 1 + corners) % corners].s;
                float gap = ForwardDelta(prevS, picked[i].s, L);
                if (gap < minGap) minGap = gap;
                sb.AppendLine($"[CornerSearch]   #{i:00} {CornerNameZh(strings, track, i)} idx={picked[i].idx} s={picked[i].s:F1}m" +
                              $" gap{(i == 0 ? "(wrap)" : "Prev")}={gap:F1}m" +
                              $" t40={Deg(picked[i].turn40)} t75={Deg(picked[i].turn75)}" +
                              $" climb100={M2(picked[i].climb100)} dY±50={M1(picked[i].dy50)}");
            }

            bool seaSigns = picked[0].turn40 > 0.5f && picked[1].turn40 > 0.5f && picked[2].turn40 > 0.5f;
            bool seaOrder = picked[0].s < picked[1].s && picked[1].s < picked[2].s;
            int unique = new HashSet<int>(ids).Count;
            sb.AppendLine($"[CornerSearch] checks: lisboa +100m ΔY={M2(picked[LisboaCorner].climb100)} (> {LisbonClimbMin:F0}m: {(picked[LisboaCorner].climb100 > LisbonClimbMin ? "YES" : "NO")})" +
                          $" | melco ±75m={Deg(picked[MelcoCorner].turn75)} ({MelcoSearchTurnMin:F0}–{MelcoSearchTurnMax:F0}: {(Mathf.Abs(picked[MelcoCorner].turn75) >= MelcoSearchTurnMin && Mathf.Abs(picked[MelcoCorner].turn75) <= MelcoSearchTurnMax ? "YES" : "NO")})" +
                          $" | seaside R/R/R={(seaSigns ? "YES" : "NO")} s递增={(seaOrder ? "YES" : "NO")}" +
                          $" | minGap={minGap:F1}m (> {MinCornerGap:F0}m: {(minGap > MinCornerGap ? "YES" : "NO")}) | unique={unique}/{corners}");

            Debug.Log(sb.ToString());
            if (!feasible)
                Debug.LogWarning($"[CornerSearch] {result.violations} hard constraint(s) unmet — closest solution printed above; no asset written.");
        }

        sealed class CornerCandidate
        {
            public int idx;
            public float s;
            public float turn40;
            public float turn75;
            public float dy50;
            public float slope;
            public float k;
            public float climb100;
            public float baseScore;
            public bool gateOk;
        }

        sealed class SearchState
        {
            public readonly List<CornerCandidate> picked = new List<CornerCandidate>(ExpectedCornerCount);
            public float score;
            public int violations;
            public List<string> notes = new List<string>();
        }

        static CornerCandidate MakeCandidate(TrackCenterline track, int corner, int idx)
        {
            float L = track.totalLength;
            float s = track.ArcAt(idx);
            var c = new CornerCandidate
            {
                idx = idx,
                s = s,
                turn40 = TurnDeg(track, s, TurnWindowDefault),
                turn75 = TurnDeg(track, s, TurnWindowWide),
                k = track.curvature != null && idx < track.curvature.Length ? track.curvature[idx] : 0f
            };
            Vector3 a = track.GetPosition(Mathf.Repeat(s - SlopeSpan, L));
            Vector3 b = track.GetPosition(Mathf.Repeat(s + SlopeSpan, L));
            c.dy50 = b.y - a.y;
            Vector3 run = b - a;
            run.y = 0f;
            c.slope = run.sqrMagnitude > 1e-6f ? (b.y - a.y) / run.magnitude * 100f : 0f;
            c.climb100 = track.GetPosition(Mathf.Repeat(s + LisbonClimbSpan, L)).y - track.GetPosition(s).y;
            c.baseScore = ScoreCandidate(track, corner, c);
            c.gateOk = CornerGateOk(corner, c);
            return c;
        }

        /// <summary>Soft score: turn shape (40 m, with 75 m weight for the hairpin), curvature,
        /// elevation slope/grade, and a soft penalty for drifting away from the legacy anchor.
        /// The hard constraints are evaluated separately by the beam search.</summary>
        static float ScoreCandidate(TrackCenterline track, int corner, CornerCandidate c)
        {
            float a40 = Mathf.Abs(c.turn40);
            float a75 = Mathf.Abs(c.turn75);
            float turnScore = corner == MelcoCorner
                ? 0.25f * a40 + 0.75f * a75   // ±75 m dominates the hairpin score
                : 0.80f * a40 + 0.20f * a75;  // ±75 m is a secondary shape term elsewhere
            float curvScore = Mathf.Min(Mathf.Abs(c.k) * 1500f, 45f);
            float slopeScore;
            if (corner == LisboaCorner)
                slopeScore = Mathf.Clamp(c.dy50, -3f, 6f) * 1.5f
                             + Mathf.Clamp(c.climb100, -4f, 8f) * 1.0f;   // reward the post-Lisboa climb
            else
                slopeScore = -Mathf.Abs(c.dy50) * 0.15f;            // mild preference for sane grades
            float dev = CyclicDistance(c.s, LegacyS(corner, track.totalLength), track.totalLength);
            float devPenalty = Mathf.Min(dev / 40f, 12f);           // soft only
            return turnScore + curvScore + slopeScore - devPenalty;
        }

        static bool CornerGateOk(int corner, CornerCandidate c)
        {
            if (corner <= LisboaCorner && c.turn40 <= 0.5f) return false;           // R required
            if (corner == LisboaCorner && c.climb100 <= LisbonClimbMin) return false;
            if (corner == MelcoCorner)
            {
                float a = Mathf.Abs(c.turn75);
                if (a < MelcoSearchTurnMin || a > MelcoSearchTurnMax) return false;
            }
            return true;
        }

        /// <summary>Adds human-readable notes for every violated hard gate; returns true when the
        /// corner is gated (sign R for #0–#2, Lisboa climb, Melco hairpin range).</summary>
        static bool GateViolated(int corner, CornerCandidate c, List<string> notes)
        {
            bool bad = false;
            if (corner <= LisboaCorner && c.turn40 <= 0.5f)
            {
                notes.Add($"#{corner:00} turn±40={Deg(c.turn40)} not R");
                bad = true;
            }
            if (corner == LisboaCorner && c.climb100 <= LisbonClimbMin)
            {
                notes.Add($"#02 lisboa +100m ΔY={M2(c.climb100)} <= {LisbonClimbMin:F0}m");
                bad = true;
            }
            if (corner == MelcoCorner)
            {
                float a = Mathf.Abs(c.turn75);
                if (a < MelcoSearchTurnMin || a > MelcoSearchTurnMax)
                {
                    notes.Add($"#08 melco |turn±75|={a:F1}° outside {MelcoSearchTurnMin:F0}–{MelcoSearchTurnMax:F0}°");
                    bad = true;
                }
            }
            return bad;
        }

        static bool HasGatePassingCandidate(int corner, List<CornerCandidate> list)
        {
            foreach (var c in list) if (CornerGateOk(corner, c)) return true;
            return false;
        }

        static void MergeCandidates(List<CornerCandidate> target, List<CornerCandidate> extra)
        {
            foreach (var e in extra)
            {
                bool dup = false;
                foreach (var t in target) if (t.idx == e.idx) { dup = true; break; }
                if (!dup) target.Add(e);
            }
        }

        /// <summary>Local ±300 m candidates around the current anchor, or global curvature peaks
        /// when the current cornerIndices array is unusable.</summary>
        static List<CornerCandidate> BuildCornerCandidates(TrackCenterline track, int corner, bool ciUsable,
                                                           int[] ci, List<int> globalPeaks)
        {
            var list = new List<CornerCandidate>();
            if (ciUsable)
            {
                float center = track.ArcAt(ci[corner]);
                float stepM = SearchSampleStep(track);
                int steps = Mathf.CeilToInt(SearchRadius / stepM);
                var seen = new HashSet<int>();
                for (int k = -steps; k <= steps; k++)
                {
                    int idx = NearestIndexAtS(track, center + k * stepM);
                    if (idx >= 0 && seen.Add(idx)) list.Add(MakeCandidate(track, corner, idx));
                }
                int centerIdx = ((ci[corner] % track.Count) + track.Count) % track.Count;
                if (seen.Add(centerIdx)) list.Add(MakeCandidate(track, corner, centerIdx));
            }
            else if (globalPeaks != null && globalPeaks.Count > 0)
            {
                foreach (int idx in globalPeaks) list.Add(MakeCandidate(track, corner, idx));
            }
            else
            {
                // Last-resort coarse grid so the menu still prints something actionable.
                int stride = Mathf.Max(1, track.Count / ExpectedCornerCount);
                for (int idx = 0; idx < track.Count; idx += stride)
                    list.Add(MakeCandidate(track, corner, idx));
            }
            return list;
        }

        /// <summary>Whole-lap sharp-turn candidates for the Melco hairpin fallback.</summary>
        static List<CornerCandidate> BuildGlobalHairpinCandidates(TrackCenterline track)
        {
            var list = new List<CornerCandidate>();
            for (int idx = 0; idx < track.Count; idx++)
            {
                float t75 = TurnDeg(track, track.ArcAt(idx), TurnWindowWide);
                float a = Mathf.Abs(t75);
                if (a < MelcoSearchTurnMin || a > MelcoSearchTurnMax) continue;
                list.Add(MakeCandidate(track, MelcoCorner, idx));
            }
            list.Sort((a, b) => b.baseScore.CompareTo(a.baseScore));
            var accepted = new List<CornerCandidate>();
            float minSep = Mathf.Max(20f, track.Step * 1.5f);
            foreach (var c in list)
            {
                bool close = false;
                foreach (var a in accepted) if (CyclicDistance(a.s, c.s, track.totalLength) < minSep) { close = true; break; }
                if (!close) accepted.Add(c);
                if (accepted.Count >= 12) break;
            }
            return accepted;
        }

        /// <summary>Curvature local maxima (falls back to strong ±40 m turn peaks when the baked
        /// curvature is missing/empty), ordered by sharpness with 20 m non-max suppression.</summary>
        static List<int> BuildGlobalPeakIndices(TrackCenterline track)
        {
            int n = track.Count;
            if (n < 3) return new List<int>();
            if (track.curvature != null && track.curvature.Length == n)
            {
                var m = new float[n];
                for (int i = 0; i < n; i++) m[i] = Mathf.Abs(track.curvature[i]);
                var peaks = PeaksFromMeasure(m, track.totalLength, 20f, 160);
                if (peaks.Count >= ExpectedCornerCount) return peaks;
            }
            var turns = new float[n];
            for (int i = 0; i < n; i++) turns[i] = Mathf.Abs(TurnDeg(track, track.ArcAt(i), TurnWindowDefault));
            return PeaksFromMeasure(turns, track.totalLength, 20f, 160);
        }

        static List<int> PeaksFromMeasure(float[] measure, float totalLength, float minSep, int maxCount)
        {
            int n = measure.Length;
            var peaks = new List<int>();
            for (int i = 0; i < n; i++)
            {
                float v = measure[i];
                if (v <= 1e-6f) continue;
                if (v + 1e-9f < measure[(i - 1 + n) % n]) continue;
                if (v + 1e-9f < measure[(i + 1) % n]) continue;
                peaks.Add(i);
            }
            peaks.Sort((a, b) => measure[b].CompareTo(measure[a]));
            var accepted = new List<int>();
            foreach (int idx in peaks)
            {
                float s = idx * totalLength / n;
                bool close = false;
                foreach (int a in accepted)
                {
                    float sa = a * totalLength / n;
                    if (CyclicDistance(s, sa, totalLength) < minSep) { close = true; break; }
                }
                if (!close) accepted.Add(idx);
                if (accepted.Count >= maxCount) break;
            }
            return accepted;
        }

        /// <summary>Gate-first ordering + 20 m non-max suppression. Keeps the best gate-passing
        /// options plus a few fallbacks so the relaxed "closest solution" pass stays possible.</summary>
        static List<CornerCandidate> PruneCandidates(TrackCenterline track, int corner, List<CornerCandidate> list)
        {
            list.Sort((a, b) =>
            {
                if (a.gateOk != b.gateOk) return a.gateOk ? -1 : 1;
                return b.baseScore.CompareTo(a.baseScore);
            });

            const int firstKeep = 12;   // gate-passing entries sort first, so these are preferred
            const int fallbackKeep = 4;
            float minSep = Mathf.Max(20f, track.Step * 1.5f);
            float L = track.totalLength;
            var accepted = new List<CornerCandidate>();
            AppendNms(accepted, list, firstKeep, minSep, L);
            AppendNms(accepted, list, fallbackKeep, minSep, L);
            if (accepted.Count == 0 && list.Count > 0) accepted.Add(list[0]);
            return accepted;
        }

        static void AppendNms(List<CornerCandidate> accepted, List<CornerCandidate> sorted, int maxAdd,
                              float minSep, float length)
        {
            int start = accepted.Count;
            int limit = start + Mathf.Max(0, maxAdd);
            foreach (var c in sorted)
            {
                if (accepted.Count >= limit) break;
                bool close = false;
                foreach (var a in accepted)
                {
                    if (CyclicDistance(a.s, c.s, length) < minSep) { close = true; break; }
                }
                if (!close) accepted.Add(c);
            }
        }

        static bool StateUses(SearchState st, int idx)
        {
            foreach (var p in st.picked) if (p.idx == idx) return true;
            return false;
        }

        static string StateKey(SearchState st)
        {
            var sb = new StringBuilder(st.picked.Count * 6);
            foreach (var p in st.picked) sb.Append(p.idx).Append(',');
            return sb.ToString();
        }

        static float GapSoftScore(float gap)
        {
            return Mathf.Clamp((gap - 120f) / 25f, -3f, 4f);
        }

        /// <summary>Beam search in lap order. Strict mode drops any transition that breaks a gate or
        /// the 80 m gap; relaxed mode keeps them with a violation count so the caller can print the
        /// closest assignment when no fully valid one exists.</summary>
        static SearchState RunCornerSearch(TrackCenterline track, List<List<CornerCandidate>> candidates, bool strict)
        {
            float L = track.totalLength;
            var beam = new List<SearchState> { new SearchState() };

            for (int i = 0; i < ExpectedCornerCount; i++)
            {
                var level = candidates[i];
                if (level == null || level.Count == 0) return null;
                var next = new List<SearchState>(SearchBeamWidth * 4);

                foreach (var st in beam)
                {
                    foreach (var c in level)
                    {
                        if (StateUses(st, c.idx)) continue;   // 12 unique indices, always

                        int addedViolations = 0;
                        var notes = new List<string>(st.notes);
                        float gap = -1f;
                        if (i > 0)
                        {
                            gap = ForwardDelta(st.picked[i - 1].s, c.s, L);
                            if (gap <= MinCornerGap)
                            {
                                addedViolations++;
                                notes.Add($"#{i - 1:00}→#{i:00} gap {gap:F1}m <= {MinCornerGap:F0}m");
                            }
                            else if (gap > L * MaxCornerGapFactor)
                            {
                                // A candidate just BEHIND the previous corner wraps to a near-full-lap
                                // forward gap; reject it instead of silently accepting reversed order.
                                addedViolations++;
                                notes.Add($"#{i - 1:00}→#{i:00} gap {gap:F0}m > half lap — order jump (candidate is behind the previous corner)");
                            }
                        }
                        if (GateViolated(i, c, notes)) addedViolations++;
                        if (strict && addedViolations > 0) continue;

                        var ns = new SearchState
                        {
                            score = st.score + c.baseScore + (i > 0 ? GapSoftScore(gap) : 0f),
                            violations = st.violations + addedViolations,
                            notes = notes
                        };
                        ns.picked.AddRange(st.picked);
                        ns.picked.Add(c);
                        next.Add(ns);
                    }
                }

                if (next.Count == 0) return null;
                next.Sort((a, b) =>
                {
                    if (a.violations != b.violations) return a.violations.CompareTo(b.violations);
                    return b.score.CompareTo(a.score);
                });
                var keyed = new List<SearchState>(SearchBeamWidth);
                var keys = new HashSet<string>();
                foreach (var st in next)
                {
                    if (!keys.Add(StateKey(st))) continue;
                    keyed.Add(st);
                    if (keyed.Count >= SearchBeamWidth) break;
                }
                beam = keyed;
            }

            foreach (var st in beam) FinalizeState(track, st);
            beam.Sort((a, b) =>
            {
                if (a.violations != b.violations) return a.violations.CompareTo(b.violations);
                return b.score.CompareTo(a.score);
            });
            return beam.Count > 0 ? beam[0] : null;
        }

        /// <summary>Cyclic final checks: wrap gap, one-lap order, and Melco being one of the two
        /// sharpest corners of the chosen twelve (all twelve must be distinct by construction).</summary>
        static void FinalizeState(TrackCenterline track, SearchState st)
        {
            if (st.picked.Count != ExpectedCornerCount) return;
            float L = track.totalLength;

            float wrapGap = ForwardDelta(st.picked[ExpectedCornerCount - 1].s, st.picked[0].s, L);
            if (wrapGap <= MinCornerGap)
            {
                st.violations++;
                st.notes.Add($"#11→#00 gap {wrapGap:F1}m <= {MinCornerGap:F0}m");
            }
            else if (wrapGap > L * MaxCornerGapFactor)
            {
                st.violations++;
                st.notes.Add($"#11→#00 gap {wrapGap:F0}m > half lap — order jump");
            }

            int descents = 0;
            for (int i = 1; i < ExpectedCornerCount; i++)
                if (st.picked[i].s < st.picked[i - 1].s) descents++;
            if (st.picked[0].s < st.picked[ExpectedCornerCount - 1].s) descents++;
            if (descents > 1)
            {
                st.violations++;
                st.notes.Add($"corner s order has {descents} cyclic descents (expected <=1 lap wrap)");
            }

            float melco = Mathf.Abs(st.picked[MelcoCorner].turn75);
            int sharper = 0;
            for (int i = 0; i < ExpectedCornerCount; i++)
            {
                if (i == MelcoCorner) continue;
                if (Mathf.Abs(st.picked[i].turn75) > melco) sharper++;
            }
            if (sharper > 1)
            {
                st.violations++;
                st.notes.Add($"#08 melco is not among the two sharpest corners (|turn±75|={melco:F1}°, {sharper} sharper)");
            }
        }

        static int[] BuildFallbackIndices(TrackCenterline track, int[] ci, bool ciUsable, List<int> peaks)
        {
            int n = track.Count;
            var result = new int[ExpectedCornerCount];
            for (int i = 0; i < result.Length; i++)
            {
                if (ciUsable && i < ci.Length) result[i] = ci[i];
                else if (peaks != null && i < peaks.Count) result[i] = peaks[i];
                else result[i] = NearestIndexAtS(track, track.totalLength * i / ExpectedCornerCount);
                if (result[i] < 0 || result[i] >= n) result[i] = 0;
            }
            return result;
        }

        static string ConfidenceLabel(float score, float best)
        {
            float r = 1f - (best - score) / (Mathf.Abs(best) + 10f);
            r = Mathf.Clamp01(r);
            if (r >= 0.85f) return "HIGH";
            if (r >= 0.60f) return "MED";
            return "LOW";
        }

        // ==================================================================== neon alignment verify
        // Sprint 5 hotfix: the neon ribbon drifted off the road. This tool measures the drift
        // instead of eyeballing it: NeonCenterline vertices vs. the Env_Direct road triangles.
        // Everything is compared in NeonCenterline LOCAL space (worldToLocalMatrix * envLocalToWorld),
        // so the ×100 Env_Direct node does not matter and the mesh does not need to be baked.
        const string NeonVerifyMenu = "GhostLap/Tools/Verify Neon Alignment";
        const string NeonSceneName = "NeonCenterline";
        const string EnvSceneName = "Env_Direct";
        const string DioramaSceneName = "Diorama";

        const int VerifySegmentCount = 10;          // 0–10% … 90–100% by neon vertex index
        const float VerifyGridCell = 12f;           // m, XZ acceleration cell (spec: 10–15 m)
        const int VerifyGridMaxRing = 3;            // guaranteed search radius = ±3 cells
        const int VerifyGridBigSpan = 1024;         // triangles covering more cells use the "big" list
        const float VerifyHitRateMin = 0.90f;       // per segment, hard gate
        const float VerifyMedianLimit = 0.20f;      // m, whole-lap horizontal AND vertical median
        const float VerifyP95Limit = 0.50f;         // m, whole-lap 3D / horizontal / vertical p95
        const float VerifyRayUp = 5f;               // m above the neon vertex
        const float VerifyRayDown = 12f;            // m downward (the spec's y+5 → 12 m ray)
        const int VerifyShotSize = 1024;            // square screenshot / render texture
        const float VerifyCornerCameraHeight = 250f;
        const float VerifyCornerOrthoSize = 150f;

        [MenuItem(NeonVerifyMenu, false, 43)]
        public static void VerifyNeonAlignment()
        {
            var sb = new StringBuilder(32768);
            var fails = new List<string>();       // hard-gate failures → drive PASS/FAIL
            var shotFails = new List<string>();   // screenshot failures → diagnostics only
            var warns = new List<string>();

            var neon = FindSceneTransform(NeonSceneName);
            if (neon == null)
            {
                Debug.LogError($"[NeonVerify] '{NeonSceneName}' not found in the open scene — open Main.unity and rebuild the neon centerline first (nothing written).");
                return;
            }
            var env = FindSceneTransform(EnvSceneName);
            if (env == null)
            {
                Debug.LogError($"[NeonVerify] '{EnvSceneName}' not found in the open scene — cannot compare the neon line with the road mesh (nothing written).");
                return;
            }

            var neonMf = FindVerificationMeshFilter(neon);
            var envMf = FindVerificationMeshFilter(env);
            if (neonMf == null || neonMf.sharedMesh == null)
            {
                Debug.LogError($"[NeonVerify] '{NeonSceneName}' (or a child) has no MeshFilter with a shared mesh — rebuild the neon centerline (nothing written).");
                return;
            }
            if (envMf == null || envMf.sharedMesh == null)
            {
                Debug.LogError($"[NeonVerify] '{EnvSceneName}' (or a child) has no MeshFilter with a shared mesh — nothing written.");
                return;
            }

            Mesh neonMesh = neonMf.sharedMesh;
            Mesh envMesh = envMf.sharedMesh;
            if (!neonMesh.isReadable)
            {
                Debug.LogError($"[NeonVerify] neon mesh '{neonMesh.name}' is not Read/Write enabled — the ribbon builder must set isReadable=true.");
                return;
            }
            if (!envMesh.isReadable)
            {
                Debug.LogError($"[NeonVerify] env mesh '{envMesh.name}' is not Read/Write enabled — enable Read/Write on guia_cats.fbx in the model importer.");
                return;
            }

            var track = AssetDatabase.LoadAssetAtPath<TrackCenterline>(CenterlinePath);
            if (track == null)
                warns.Add($"TrackCenterline not found ({CenterlinePath}) — s ranges / corner shots are skipped.");

            // ---- transforms into NeonCenterline local space ----
            Matrix4x4 envToNeon = neon.worldToLocalMatrix * envMf.transform.localToWorldMatrix;
            Matrix4x4 neonToNeon = neon.worldToLocalMatrix * neonMf.transform.localToWorldMatrix;
            Matrix4x4 neonToWorld = neonMf.transform.localToWorldMatrix;
            Vector3 neonScale = neon.lossyScale;
            bool uniformScale = Mathf.Abs(neonScale.x - neonScale.y) < 1e-3f
                                && Mathf.Abs(neonScale.x - neonScale.z) < 1e-3f
                                && Mathf.Abs(neonScale.x) > 1e-6f;
            float unit = uniformScale ? Mathf.Abs(neonScale.x) : 1f;   // local units → metres
            if (!uniformScale)
                warns.Add($"NeonCenterline lossyScale={FmtScale(neonScale)} is not uniform — distances stay in local units (metres only if the scale is 1).");

            var sw = new System.Diagnostics.Stopwatch();
            sw.Start();

            // ---- road triangles: ALL sub-meshes, no material-name filtering ----
            var envVerts = envMesh.vertices;
            var tris = new List<VerifyTri>(Mathf.Max(1024, envVerts.Length));
            int skippedIdx = 0;
            int skippedSliver = 0;
            for (int sub = 0; sub < envMesh.subMeshCount; sub++)
            {
                var idx = envMesh.GetIndices(sub);
                if (idx == null) continue;
                for (int i = 0; i + 2 < idx.Length; i += 3)
                {
                    int i0 = idx[i], i1 = idx[i + 1], i2 = idx[i + 2];
                    if (i0 < 0 || i1 < 0 || i2 < 0
                        || i0 >= envVerts.Length || i1 >= envVerts.Length || i2 >= envVerts.Length)
                    {
                        skippedIdx++;
                        continue;
                    }
                    Vector3 a = envToNeon.MultiplyPoint3x4(envVerts[i0]);
                    Vector3 b = envToNeon.MultiplyPoint3x4(envVerts[i1]);
                    Vector3 c = envToNeon.MultiplyPoint3x4(envVerts[i2]);
                    if (IsDegenerateXz(a, b, c))
                    {
                        skippedSliver++;   // vertical wall / collinear: no XZ footprint, no road surface
                        continue;
                    }
                    tris.Add(new VerifyTri(a, b, c));
                }
            }
            if (tris.Count == 0)
            {
                Debug.LogError($"[NeonVerify] '{envMesh.name}' yielded 0 usable triangles (subMeshes={envMesh.subMeshCount}, skipped={skippedIdx}) — nothing written.");
                return;
            }
            var grid = new VerifyTriGrid(tris, VerifyGridCell);
            long buildMs = sw.ElapsedMilliseconds;

            // ---- neon vertices, into the same local space ----
            var neonVerts = neonMesh.vertices;
            int nv = neonVerts.Length;
            if (nv < 2)
            {
                Debug.LogError($"[NeonVerify] neon mesh '{neonMesh.name}' has {nv} vertices — rebuild the centerline first.");
                return;
            }
            var neonLocal = new Vector3[nv];
            var neonWorldBounds = new Bounds(neonToWorld.MultiplyPoint3x4(neonVerts[0]), Vector3.zero);
            for (int i = 0; i < nv; i++)
            {
                neonLocal[i] = neonToNeon.MultiplyPoint3x4(neonVerts[i]);
                neonWorldBounds.Encapsulate(neonToWorld.MultiplyPoint3x4(neonVerts[i]));
            }

            // Ribbon length ≈ one rail of the 2-vertex-per-section strip: a fast scale-bug detector.
            float railLen = 0f;
            for (int i = 2; i < nv; i += 2) railLen += Vector3.Distance(neonLocal[i], neonLocal[i - 2]);
            railLen *= unit;

            // ---- 10 segments by neon vertex index ----
            var segs = new VerifySeg[VerifySegmentCount];
            for (int i = 0; i < VerifySegmentCount; i++) segs[i] = new VerifySeg();
            for (int i = 0; i < nv; i++)
            {
                int s = nv > 0 ? (int)((long)i * VerifySegmentCount / nv) : 0;
                if (s < 0) s = 0;
                if (s >= VerifySegmentCount) s = VerifySegmentCount - 1;
                var seg = segs[s];
                if (seg.count == 0) seg.firstIdx = i;
                seg.lastIdx = i;
                seg.count++;

                Vector3 p = neonLocal[i];
                float h2, d3sq, yDelta;
                bool hit;
                grid.Query(p, out h2, out d3sq, out yDelta, out hit);

                if (float.IsInfinity(h2)) seg.uncovered++;
                seg.h.Add((float.IsInfinity(h2) ? grid.CoverRadius : Mathf.Sqrt(h2)) * unit);
                seg.d3.Add((float.IsInfinity(d3sq) ? grid.CoverRadius : Mathf.Sqrt(d3sq)) * unit);
                if (hit)
                {
                    seg.hits++;
                    seg.v.Add(yDelta * unit);
                }
            }
            long scanMs = sw.ElapsedMilliseconds - buildMs;
            sw.Stop();

            float totalLength = track != null && track.totalLength > 0f ? track.totalLength : 0f;

            // ---- header ----
            sb.AppendLine("[NeonVerify] ===== 霓虹中心线 vs 路面 对齐校验（只读，不写资产） =====");
            sb.AppendLine($"[NeonVerify] scene='{SceneManager.GetActiveScene().name}'  neon='{neon.name}' mesh='{neonMesh.name}' verts={nv} subMeshes={neonMesh.subMeshCount} scale={FmtScale(neon.lossyScale)}");
            sb.AppendLine($"[NeonVerify] env='{env.name}' mesh='{envMesh.name}' verts={envVerts.Length} subMeshes={envMesh.subMeshCount} envScale={FmtScale(envMf.transform.lossyScale)} 三角面={tris.Count}（全部子网格，无材质名过滤；跳过坏索引={skippedIdx} 退化面={skippedSliver}）");
            sb.AppendLine($"[NeonVerify] 坐标系=NeonCenterline 局部空间 (worldToLocal * envLocalToWorld)；1 局部单位={unit:F4} m；格网 cell={VerifyGridCell:F0} m ±{VerifyGridMaxRing} 格；垂直射线 y+{VerifyRayUp:F0} → −{VerifyRayDown - VerifyRayUp:F0} m");
            sb.AppendLine($"[NeonVerify] 耗时: 三角面+格网 {buildMs} ms / {nv} 顶点扫描 {scanMs} ms  （Ericson point-triangle，无 Collider.ClosestPoint）");
            sb.AppendLine($"[NeonVerify] 霓虹轨道长度≈{railLen:F1} m（2 顶点/段近似）  vs  TrackCenterline.totalLength={totalLength:F1} m" +
                          (totalLength > 1f ? $"  ratio={railLen / totalLength:F4}" : "  ratio=--"));
            if (totalLength > 1f && Mathf.Abs(railLen / totalLength - 1f) > 0.01f)
                warns.Add($"neon ribbon length {railLen:F1} m != totalLength {totalLength:F1} m (ratio {railLen / totalLength:F4}) — check the importer scale (the 0.977 bug looked like this).");
            if (track != null)
            {
                sb.AppendLine($"[NeonVerify] track: points={track.Count} step={track.Step:F3} m totalLength={totalLength:F1} m cornerIndices=[{(track.cornerIndices != null ? string.Join(",", track.cornerIndices) : "")}]");
                if (track.Count == 700)
                    warns.Add("TrackCenterline has 700 points — this is the LEGACY asset; rebuild the 4030-point centerline before trusting the s ranges.");
            }

            // ---- per-segment table ----
            sb.AppendLine();
            sb.AppendLine("[NeonVerify] 段 | 顶点区间 | s区间 | 垂直命中 | 水平XZ med/p95/max | |dy| med/p95/max | 3D med/p95 | 门禁");
            bool allSegmentsHitOk = true;
            float worstHitRate = float.MaxValue;
            int worstSeg = 0;
            for (int i = 0; i < VerifySegmentCount; i++)
            {
                var seg = segs[i];
                float s0 = totalLength > 1f ? totalLength * i / VerifySegmentCount : 0f;
                float s1 = totalLength > 1f ? totalLength * (i + 1) / VerifySegmentCount : 0f;
                float rate = seg.count > 0 ? seg.hits / (float)seg.count : 0f;
                if (rate < worstHitRate) { worstHitRate = rate; worstSeg = i; }
                bool segOk = rate >= VerifyHitRateMin;
                if (!segOk) { allSegmentsHitOk = false; fails.Add($"段 #{i:00} 垂直命中率 {rate * 100f:F1}% < {VerifyHitRateMin * 100f:F0}%"); }

                float hMed, hP95, hMax, vMed, vP95, vMax, dMed, dP95, dMax;
                Distribution(seg.h, out hMed, out hP95, out hMax);
                Distribution(seg.v, out vMed, out vP95, out vMax);
                Distribution(seg.d3, out dMed, out dP95, out dMax);

                string sRange = totalLength > 1f ? $"{s0:F0}–{s1:F0}m" : "--";
                sb.AppendLine($"[NeonVerify] #{i:00} | {seg.firstIdx}..{seg.lastIdx} ({seg.count}) | {sRange}" +
                              $" | {seg.hits}/{seg.count} ({rate * 100f:F1}%) {(segOk ? "PASS" : "FAIL")}" +
                              $" | 水平 {M3(hMed)}/{M3(hP95)}/{M3(hMax)}m" +
                              $" | |dy| {M3(vMed)}/{M3(vP95)}/{M3(vMax)}m (n={seg.hits})" +
                              $" | 3D {M3(dMed)}/{M3(dP95)}m" +
                              $" | 未覆盖={seg.uncovered}");
            }

            // ---- whole lap ----
            var allH = new List<float>(nv);
            var allV = new List<float>(nv);
            var allD3 = new List<float>(nv);
            for (int i = 0; i < VerifySegmentCount; i++)
            {
                allH.AddRange(segs[i].h);
                allV.AddRange(segs[i].v);
                allD3.AddRange(segs[i].d3);
            }
            float medH, p95H, maxH, medV, p95V, maxV, medD, p95D, maxD;
            Distribution(allH, out medH, out p95H, out maxH);
            Distribution(allV, out medV, out p95V, out maxV);
            Distribution(allD3, out medD, out p95D, out maxD);

            int farCount = 0;
            for (int i = 0; i < VerifySegmentCount; i++) farCount += segs[i].uncovered;

            sb.AppendLine();
            sb.AppendLine($"[NeonVerify] 全圈 n={nv} 顶点  垂直命中 {allV.Count}/{nv} ({(nv > 0 ? allV.Count * 100f / nv : 0f):F1}%)");
            sb.AppendLine($"[NeonVerify] 全圈 水平 med={M3(medH)} p95={M3(p95H)} max={M3(maxH)} p99={M3(PercentileOf(allH, 0.99f))} m");
            sb.AppendLine($"[NeonVerify] 全圈 |dy| med={M3(medV)} p95={M3(p95V)} max={M3(maxV)} m (n={allV.Count})");
            sb.AppendLine($"[NeonVerify] 全圈 3D   med={M3(medD)} p95={M3(p95D)} max={M3(maxD)} m");
            if (farCount > 0)
                warns.Add($"{farCount} neon vertex/vertices have no road triangle within {grid.CoverRadius:F0} m (counted as {grid.CoverRadius:F0} m).");

            // ---- hard gates ----
            bool gateHit = allSegmentsHitOk;
            bool gateHMed = !float.IsNaN(medH) && medH < VerifyMedianLimit;
            bool gateVMed = !float.IsNaN(medV) && medV < VerifyMedianLimit;
            float worstP95 = float.NaN;
            string worstP95Name = "-";
            ConsiderP95(p95D, "3D", ref worstP95, ref worstP95Name);
            ConsiderP95(p95H, "水平", ref worstP95, ref worstP95Name);
            ConsiderP95(p95V, "垂直", ref worstP95, ref worstP95Name);
            bool gateP95 = !float.IsNaN(worstP95) && worstP95 < VerifyP95Limit;

            // gateHit failures are already recorded per segment above.
            if (!gateHMed) fails.Add($"全圈水平中位 {M3(medH)} m >= {VerifyMedianLimit:F2} m");
            if (!gateVMed) fails.Add($"全圈垂直中位 {M3(medV)} m >= {VerifyMedianLimit:F2} m");
            if (!gateP95) fails.Add($"全圈 p95 最差项({worstP95Name}) {M3(worstP95)} m >= {VerifyP95Limit:F2} m");

            sb.AppendLine();
            sb.AppendLine("[NeonVerify] ===== 硬门禁 =====");
            sb.AppendLine($"[NeonVerify] [{(gateHit ? "PASS" : "FAIL")}] 10 段每段垂直命中率 >= {VerifyHitRateMin * 100f:F0}%: 最差 #{worstSeg:00} = {worstHitRate * 100f:F1}%");
            sb.AppendLine($"[NeonVerify] [{(gateHMed ? "PASS" : "FAIL")}] 全圈水平中位 {M3(medH)} m (< {VerifyMedianLimit:F2} m)");
            sb.AppendLine($"[NeonVerify] [{(gateVMed ? "PASS" : "FAIL")}] 全圈垂直中位 {M3(medV)} m (< {VerifyMedianLimit:F2} m)");
            sb.AppendLine($"[NeonVerify] [{(gateP95 ? "PASS" : "FAIL")}] 全圈 p95: 3D={M3(p95D)} / 水平={M3(p95H)} / 垂直={M3(p95V)} m → 最差 {worstP95Name} {M3(worstP95)} (< {VerifyP95Limit:F2} m)");

            bool pass = gateHit && gateHMed && gateVMed && gateP95;
            sb.AppendLine(pass
                ? "[NeonVerify] RESULT: PASS — 4/4 门禁通过，霓虹线与路面贴合。"
                : $"[NeonVerify] RESULT: FAIL — {fails.Count} 项未通过:");
            foreach (var f in fails) sb.AppendLine("  x " + f);

            // ---- screenshots (Temp/ only) ----
            sb.AppendLine();
            sb.AppendLine("[NeonVerify] ===== 截图 (Temp/, 1024x1024, 正交) =====");

            float minWorldY = neonWorldBounds.min.y;
            float topY = neonWorldBounds.max.y + 200f;
            var diorama = FindSceneTransform(DioramaSceneName);
            if (diorama != null)
            {
                if (diorama.position != Vector3.zero || diorama.rotation != Quaternion.identity ||
                    (diorama.lossyScale - Vector3.one).sqrMagnitude > 1e-6f)
                    warns.Add($"Diorama transform is not identity (pos={Fmt(diorama.position)} scale={FmtScale(diorama.lossyScale)}) — corner shots use TrackCenterline points as WORLD positions.");
                bool anyRenderer = false;
                var db = new Bounds();
                var renderers = diorama.GetComponentsInChildren<Renderer>(true);
                foreach (var r in renderers)
                {
                    if (r == null) continue;
                    if (!(r is MeshRenderer) && !(r is SkinnedMeshRenderer)) continue;
                    var rb = r.bounds;
                    if (float.IsNaN(rb.center.x) || rb.size.sqrMagnitude < 1e-6f) continue;
                    if (!anyRenderer) { db = rb; anyRenderer = true; }
                    else db.Encapsulate(rb);
                }
                if (anyRenderer)
                {
                    topY = Mathf.Max(topY, db.max.y + 150f);
                    minWorldY = Mathf.Min(minWorldY, db.min.y);
                    sb.AppendLine($"[NeonVerify] Diorama 包围盒 center={Fmt(db.center)} size={Fmt(db.size)}");
                }
            }
            float topSize = Mathf.Max(Mathf.Max(neonWorldBounds.extents.x, neonWorldBounds.extents.z) * 1.10f, 5f);
            float topFar = Mathf.Max(200f, topY - minWorldY + 500f);
            var topPos = new Vector3(neonWorldBounds.center.x, topY, neonWorldBounds.center.z);
            sb.AppendLine($"[NeonVerify] top: 赛道包围盒 center={Fmt(neonWorldBounds.center)} size={Fmt(neonWorldBounds.size)} → camY={topY:F1} orthoSize={topSize:F1} far={topFar:F0}");

            string shotPath;
            if (CaptureOrthoPng("verify_neon_top.png", topPos, topSize, topFar, out shotPath))
                sb.AppendLine($"[NeonVerify] 截图 OK: {shotPath} ({FileSize(shotPath)})");
            else
            {
                shotFails.Add("verify_neon_top.png");
                sb.AppendLine("[NeonVerify] 截图失败: verify_neon_top.png（详见 Console 错误）");
            }

            var ci = track != null ? track.cornerIndices : null;
            bool ciUsable = ci != null && ci.Length > MelcoCorner && track.Count > 0;
            if (!ciUsable)
            {
                warns.Add("cornerIndices[2]/[8] unavailable — Lisboa/Melco screenshots skipped.");
                sb.AppendLine("[NeonVerify] 截图跳过: cornerIndices 不足 9 项（需要 [2] 葡京 / [8] 美高）。");
            }
            else
            {
                CaptureCornerShot("verify_neon_lisboa.png", track, ci, LisboaCorner, "里斯本(Lisboa)", sb, shotFails);
                CaptureCornerShot("verify_neon_melco.png", track, ci, MelcoCorner, "美高发夹(Melco)", sb, shotFails);
            }

            if (shotFails.Count > 0)
            {
                sb.AppendLine($"[NeonVerify] 截图失败 {shotFails.Count} 项: {string.Join(", ", shotFails)}（不影响对齐门禁判定）");
            }

            if (warns.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine($"[NeonVerify] {warns.Count} 条提示:");
                foreach (var w in warns) sb.AppendLine("  ! " + w);
            }

            Debug.Log(sb.ToString());
            if (pass)
                Debug.Log("[NeonVerify] RESULT: PASS — 10 段命中率/中位/p95 全部门禁通过（详见上表）。" +
                          (shotFails.Count > 0 ? $" 注意: {shotFails.Count} 张截图失败。" : " 截图 3/3。"));
            else
                Debug.LogError($"[NeonVerify] RESULT: FAIL — {fails.Count} 项: {string.Join(" | ", fails)}");
        }

        static void ConsiderP95(float value, string name, ref float worst, ref string worstName)
        {
            if (float.IsNaN(value)) return;
            if (float.IsNaN(worst) || value > worst) { worst = value; worstName = name; }
        }

        static void CaptureCornerShot(string fileName, TrackCenterline track, int[] ci, int corner,
                                      string label, StringBuilder sb, List<string> fails)
        {
            int idx = ci[corner];
            if (idx < 0 || idx >= track.Count)
            {
                fails.Add($"{label} 截图: cornerIndices[{corner}]={idx} 越界");
                sb.AppendLine($"[NeonVerify] 截图失败: {label} cornerIndices[{corner}]={idx} 越界");
                return;
            }
            Vector3 p = track.points[idx];
            var camPos = new Vector3(p.x, p.y + VerifyCornerCameraHeight, p.z);
            float far = VerifyCornerCameraHeight + 800f;
            sb.AppendLine($"[NeonVerify] {label}: idx={idx} world={Fmt(p)} s={track.ArcAt(idx):F1}m → camY={p.y + VerifyCornerCameraHeight:F1} orthoSize={VerifyCornerOrthoSize:F0} far={far:F0}");
            string shotPath;
            if (CaptureOrthoPng(fileName, camPos, VerifyCornerOrthoSize, far, out shotPath))
                sb.AppendLine($"[NeonVerify] 截图 OK: {shotPath} ({FileSize(shotPath)})");
            else
                fails.Add($"{label} 截图 {fileName} 失败");
        }

        /// <summary>Renders a square orthographic top-down shot into Temp/ (never Assets/).</summary>
        static bool CaptureOrthoPng(string fileName, Vector3 camPos, float orthoSize, float farClip, out string path)
        {
            path = null;
            RenderTexture rt = null;
            GameObject camGo = null;
            Texture2D tex = null;
            var prevActive = RenderTexture.active;
            try
            {
                string tempDir = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "Temp"));
                Directory.CreateDirectory(tempDir);
                path = Path.Combine(tempDir, fileName);

                rt = new RenderTexture(VerifyShotSize, VerifyShotSize, 24, RenderTextureFormat.ARGB32);
                rt.name = "~NeonVerifyRT";
                rt.antiAliasing = 4;
                rt.Create();

                camGo = new GameObject("~NeonVerifyCam");
                camGo.hideFlags = HideFlags.HideAndDontSave;
                var cam = camGo.AddComponent<Camera>();
                cam.enabled = false;
                cam.orthographic = true;
                cam.orthographicSize = Mathf.Max(1f, orthoSize);
                cam.aspect = 1f;
                cam.transform.position = camPos;
                cam.transform.rotation = Quaternion.Euler(90f, 0f, 0f);
                cam.nearClipPlane = 0.3f;
                cam.farClipPlane = Mathf.Max(farClip, 100f);
                cam.clearFlags = CameraClearFlags.SolidColor;
                cam.backgroundColor = new Color(0.02f, 0.03f, 0.05f, 1f);
                cam.cullingMask = ~0;
                cam.allowHDR = false;
                cam.allowMSAA = true;
                cam.targetTexture = rt;
                cam.Render();

                tex = new Texture2D(VerifyShotSize, VerifyShotSize, TextureFormat.RGB24, false);
                RenderTexture.active = rt;
                tex.ReadPixels(new Rect(0, 0, VerifyShotSize, VerifyShotSize), 0, 0);
                tex.Apply();
                var png = tex.EncodeToPNG();
                if (png == null || png.Length == 0) throw new IOException("EncodeToPNG returned no data");
                File.WriteAllBytes(path, png);
                if (png.Length < 2048)
                    Debug.LogWarning($"[NeonVerify] {fileName} is only {png.Length} B — the render may be empty (camera framing?).");
                return true;
            }
            catch (System.Exception e)
            {
                Debug.LogError($"[NeonVerify] screenshot '{fileName}' failed: {e.Message}");
                return false;
            }
            finally
            {
                RenderTexture.active = prevActive;
                if (camGo != null)
                {
                    var cam = camGo.GetComponent<Camera>();
                    if (cam != null) cam.targetTexture = null;
                    UnityEngine.Object.DestroyImmediate(camGo);
                }
                if (tex != null) UnityEngine.Object.DestroyImmediate(tex);
                if (rt != null) UnityEngine.Object.DestroyImmediate(rt);
            }
        }

        static string FileSize(string path)
        {
            try
            {
                var fi = new FileInfo(path);
                return fi.Exists ? $"{fi.Length} B" : "missing";
            }
            catch { return "?"; }
        }

        static string FmtScale(Vector3 s) => $"({s.x:F3}, {s.y:F3}, {s.z:F3})";

        static string M3(float v) => float.IsNaN(v) ? "--" : v.ToString("F3");

        static void Distribution(List<float> values, out float median, out float p95, out float max)
        {
            median = p95 = max = float.NaN;
            if (values == null || values.Count == 0) return;
            values.Sort();
            int n = values.Count;
            median = n % 2 == 1 ? values[n / 2] : 0.5f * (values[n / 2 - 1] + values[n / 2]);
            p95 = values[Mathf.Clamp(Mathf.CeilToInt(0.95f * n) - 1, 0, n - 1)];
            max = values[n - 1];
        }

        static float PercentileOf(List<float> values, float p)
        {
            if (values == null || values.Count == 0) return float.NaN;
            var copy = new List<float>(values);
            copy.Sort();
            return copy[Mathf.Clamp(Mathf.CeilToInt(p * copy.Count) - 1, 0, copy.Count - 1)];
        }

        sealed class VerifySeg
        {
            public int firstIdx, lastIdx, count, hits, uncovered;
            public readonly List<float> h = new List<float>();    // horizontal (XZ) distance to the nearest road triangle
            public readonly List<float> v = new List<float>();    // |dy| of the vertical column hit
            public readonly List<float> d3 = new List<float>();   // true 3D distance to the nearest road triangle
        }

        sealed class VerifyTri
        {
            public readonly Vector3 a, b, c;
            public readonly float minX, maxX, minZ, maxZ;
            public readonly float xzArea2;   // doubled area of the XZ projection

            public VerifyTri(Vector3 p0, Vector3 p1, Vector3 p2)
            {
                a = p0; b = p1; c = p2;
                minX = Mathf.Min(p0.x, Mathf.Min(p1.x, p2.x));
                maxX = Mathf.Max(p0.x, Mathf.Max(p1.x, p2.x));
                minZ = Mathf.Min(p0.z, Mathf.Min(p1.z, p2.z));
                maxZ = Mathf.Max(p0.z, Mathf.Max(p1.z, p2.z));
                xzArea2 = (p1.z - p2.z) * (p0.x - p2.x) + (p2.x - p1.x) * (p0.z - p2.z);
            }
        }

        /// <summary>True when the XZ footprint is a sliver or a line (vertical wall, collinear
        /// vertices): such a triangle has no usable "surface under the neon" answer and its
        /// barycentric math is numerically unsafe. Relative to the longest edge² so it also
        /// catches the float noise of ~1 km coordinates.</summary>
        static bool IsDegenerateXz(Vector3 p0, Vector3 p1, Vector3 p2)
        {
            float ax = p1.x - p0.x, az = p1.z - p0.z;
            float bx = p2.x - p0.x, bz = p2.z - p0.z;
            float area2 = ax * bz - az * bx;
            float e2 = Mathf.Max(ax * ax + az * az, bx * bx + bz * bz);
            float cx = p2.x - p1.x, cz = p2.z - p1.z;
            e2 = Mathf.Max(e2, cx * cx + cz * cz);
            return Mathf.Abs(area2) < 1e-2f * Mathf.Max(e2, 1e-6f);
        }

        /// <summary>Uniform XZ bucket grid over the road triangles. Queries walk Chebyshev rings
        /// outward and stop once the best hit is inside the guaranteed radius (all remaining
        /// triangles are at least ring*cell away), so the result matches a brute-force scan.</summary>
        sealed class VerifyTriGrid
        {
            public readonly List<VerifyTri> tris;
            public readonly float cell;
            readonly float minX, minZ;
            readonly int nx, nz;
            readonly List<int>[] cells;
            readonly List<int> big = new List<int>();

            public float CoverRadius => (VerifyGridMaxRing + 1) * cell;

            public VerifyTriGrid(List<VerifyTri> triangles, float cellSize)
            {
                tris = triangles;
                float c = Mathf.Max(1f, cellSize);

                float maxX = float.NegativeInfinity, maxZ = float.NegativeInfinity;
                minX = float.PositiveInfinity;
                minZ = float.PositiveInfinity;
                for (int i = 0; i < tris.Count; i++)
                {
                    var t = tris[i];
                    if (t.minX < minX) minX = t.minX;
                    if (t.maxX > maxX) maxX = t.maxX;
                    if (t.minZ < minZ) minZ = t.minZ;
                    if (t.maxZ > maxZ) maxZ = t.maxZ;
                }
                if (float.IsInfinity(minX) || float.IsInfinity(maxX) ||
                    float.IsInfinity(minZ) || float.IsInfinity(maxZ) ||
                    float.IsNaN(minX) || float.IsNaN(maxX) || float.IsNaN(minZ) || float.IsNaN(maxZ))
                {
                    minX = minZ = 0f;
                    nx = nz = 1;
                    cell = c;
                    cells = new List<int>[1];
                    return;
                }

                // Never allocate an absurd bucket array (a stray far-away vertex must not OOM us).
                while (true)
                {
                    long gx = (long)Mathf.CeilToInt((maxX - minX) / c) + 1;
                    long gz = (long)Mathf.CeilToInt((maxZ - minZ) / c) + 1;
                    if (gx * gz <= 1000000L) break;
                    c *= 1.5f;
                }
                cell = c;

                nx = Mathf.Clamp(Mathf.CeilToInt((maxX - minX) / cell) + 1, 1, 8192);
                nz = Mathf.Clamp(Mathf.CeilToInt((maxZ - minZ) / cell) + 1, 1, 8192);
                cells = new List<int>[nx * nz];

                for (int i = 0; i < tris.Count; i++)
                {
                    var t = tris[i];
                    int x0 = CellX(t.minX), x1 = CellX(t.maxX);
                    int z0 = CellZ(t.minZ), z1 = CellZ(t.maxZ);
                    long span = (long)(x1 - x0 + 1) * (z1 - z0 + 1);
                    if (span > VerifyGridBigSpan)
                    {
                        big.Add(i);
                        continue;
                    }
                    for (int gz = z0; gz <= z1; gz++)
                    {
                        for (int gx = x0; gx <= x1; gx++)
                        {
                            int key = gz * nx + gx;
                            var bucket = cells[key];
                            if (bucket == null) { bucket = new List<int>(8); cells[key] = bucket; }
                            bucket.Add(i);
                        }
                    }
                }
            }

            int CellX(float x) => Mathf.Clamp((int)Mathf.Floor((x - minX) / cell), 0, nx - 1);
            int CellZ(float z) => Mathf.Clamp((int)Mathf.Floor((z - minZ) / cell), 0, nz - 1);

            /// <summary>Nearest-triangle query in one pass:
            /// h2 = squared XZ distance, d3sq = squared 3D distance, yDelta = |dy| of the surface
            /// hit by the vertical column (p.y+5 → p.y−7), hit = that column found a surface.</summary>
            public void Query(Vector3 p, out float h2, out float d3sq, out float yDelta, out bool hit)
            {
                h2 = float.PositiveInfinity;
                d3sq = float.PositiveInfinity;
                yDelta = float.PositiveInfinity;
                hit = false;

                int cx = CellX(p.x);
                int cz = CellZ(p.z);
                for (int ring = 0; ring <= VerifyGridMaxRing; ring++)
                {
                    int gx0 = Mathf.Max(0, cx - ring), gx1 = Mathf.Min(nx - 1, cx + ring);
                    int gz0 = Mathf.Max(0, cz - ring), gz1 = Mathf.Min(nz - 1, cz + ring);
                    for (int gz = gz0; gz <= gz1; gz++)
                    {
                        for (int gx = gx0; gx <= gx1; gx++)
                        {
                            if (ring > 0 && Mathf.Abs(gx - cx) != ring && Mathf.Abs(gz - cz) != ring) continue;
                            var bucket = cells[gz * nx + gx];
                            if (bucket == null) continue;
                            for (int k = 0; k < bucket.Count; k++)
                                Eval(bucket[k], p, ref h2, ref d3sq, ref yDelta, ref hit);
                        }
                    }
                    if (ring == 0 && big.Count > 0)
                    {
                        for (int k = 0; k < big.Count; k++)
                            Eval(big[k], p, ref h2, ref d3sq, ref yDelta, ref hit);
                    }
                    // Everything outside the searched block is at least ring*cell away.
                    if (ring > 0)
                    {
                        float reach = ring * cell;
                        if (h2 < reach * reach) break;
                    }
                }
            }

            void Eval(int ti, Vector3 p, ref float h2, ref float d3sq, ref float yDelta, ref bool hit)
            {
                var t = tris[ti];
                float u, v, w;
                if (!BarycentricXZ(t, p.x, p.z, out u, out v, out w)) return;   // sliver footprint: no surface

                float minBary = Mathf.Min(u, Mathf.Min(v, w));
                if (minBary >= -1e-5f)
                {
                    float surfY = u * t.a.y + v * t.b.y + w * t.c.y;
                    // Vertical ray from p.y+5 downwards 12 m → the [p.y-7, p.y+5] window.
                    float rayLow = p.y + VerifyRayUp - VerifyRayDown;
                    float rayHigh = p.y + VerifyRayUp;
                    if (surfY >= rayLow && surfY <= rayHigh)
                    {
                        float dy = Mathf.Abs(p.y - surfY);
                        if (dy < yDelta) { yDelta = dy; hit = true; }
                    }
                }
                float d2 = minBary >= 0f ? 0f : XzDistanceSq(t, p);

                if (d2 < h2) h2 = d2;
                if (d2 < d3sq)
                {
                    Vector3 q = ClosestPointOnTriangle(p, t.a, t.b, t.c);
                    float ex = q.x - p.x, ey = q.y - p.y, ez = q.z - p.z;
                    float d3 = ex * ex + ey * ey + ez * ez;
                    if (d3 < d3sq) d3sq = d3;
                }
            }

            static float XzDistanceSq(VerifyTri t, Vector3 p)
            {
                Vector3 q = ClosestPointOnTriangle(
                    new Vector3(p.x, 0f, p.z),
                    new Vector3(t.a.x, 0f, t.a.z),
                    new Vector3(t.b.x, 0f, t.b.z),
                    new Vector3(t.c.x, 0f, t.c.z));
                float dx = q.x - p.x, dz = q.z - p.z;
                return dx * dx + dz * dz;
            }
        }

        /// <summary>Barycentric coordinates of (x,z) in the XZ projection of the triangle.
        /// Returns false for a degenerate (sliver) footprint — the caller must not use its y.</summary>
        static bool BarycentricXZ(VerifyTri t, float x, float z, out float u, out float v, out float w)
        {
            float d = t.xzArea2;
            if (Mathf.Abs(d) < 1e-9f)
            {
                u = v = w = 0f;
                return false;
            }
            float cx = t.c.x, cz = t.c.z;
            u = ((t.b.z - cz) * (x - cx) + (cx - t.b.x) * (z - cz)) / d;
            v = ((cz - t.a.z) * (x - cx) + (t.a.x - cx) * (z - cz)) / d;
            w = 1f - u - v;
            return true;
        }

        /// <summary>Ericson, Real-Time Collision Detection §5.1.5 — closest point on a triangle.</summary>
        static Vector3 ClosestPointOnTriangle(Vector3 p, Vector3 a, Vector3 b, Vector3 c)
        {
            Vector3 ab = b - a, ac = c - a, ap = p - a;
            float d1 = Vector3.Dot(ab, ap), d2 = Vector3.Dot(ac, ap);
            if (d1 <= 0f && d2 <= 0f) return a;                                  // vertex region A

            Vector3 bp = p - b;
            float d3 = Vector3.Dot(ab, bp), d4 = Vector3.Dot(ac, bp);
            if (d3 >= 0f && d4 <= d3) return b;                                  // vertex region B

            float vc = d1 * d4 - d3 * d2;
            if (vc <= 0f && d1 >= 0f && d3 <= 0f)                                // edge region AB
            {
                float v = d1 / (d1 - d3);
                return a + v * ab;
            }

            Vector3 cp = p - c;
            float d5 = Vector3.Dot(ab, cp), d6 = Vector3.Dot(ac, cp);
            if (d6 >= 0f && d5 <= d6) return c;                                  // vertex region C

            float vb = d5 * d2 - d1 * d6;
            if (vb <= 0f && d2 >= 0f && d6 <= 0f)                                // edge region AC
            {
                float w = d2 / (d2 - d6);
                return a + w * ac;
            }

            float va = d3 * d6 - d5 * d4;
            if (va <= 0f && (d4 - d3) >= 0f && (d5 - d6) >= 0f)                  // edge region BC
            {
                float w = (d4 - d3) / ((d4 - d3) + (d5 - d6));
                return b + w * (c - b);
            }

            float denom = 1f / (va + vb + vc);
            float vv = vb * denom, ww = vc * denom;
            return a + ab * vv + ac * ww;                                        // face region
        }

        static Transform FindSceneTransform(string objectName)
        {
            var go = GameObject.Find(objectName);
            if (go != null) return go.transform;
            var scene = SceneManager.GetActiveScene();
            if (!scene.IsValid() || !scene.isLoaded) return null;
            foreach (var root in scene.GetRootGameObjects())
            {
                var t = FindInChildren(root.transform, objectName);
                if (t != null) return t;
            }
            return null;
        }

        static Transform FindInChildren(Transform t, string objectName)
        {
            if (t.name == objectName) return t;
            for (int i = 0; i < t.childCount; i++)
            {
                var r = FindInChildren(t.GetChild(i), objectName);
                if (r != null) return r;
            }
            return null;
        }

        /// <summary>MeshFilter on the object itself, else the biggest mesh under it (Env_Direct's
        /// single MeshFilter can live on a prefab child).</summary>
        static MeshFilter FindVerificationMeshFilter(Transform root)
        {
            var own = root.GetComponent<MeshFilter>();
            if (own != null && own.sharedMesh != null) return own;
            var all = root.GetComponentsInChildren<MeshFilter>(true);
            MeshFilter best = null;
            int bestVerts = -1;
            foreach (var mf in all)
            {
                if (mf == null || mf.sharedMesh == null) continue;
                if (mf.sharedMesh.vertexCount > bestVerts)
                {
                    bestVerts = mf.sharedMesh.vertexCount;
                    best = mf;
                }
            }
            return best;
        }

        // ==================================================================== scene gizmos
        static bool GizmosEnabled
        {
            get => EditorPrefs.GetBool(GizmoPrefKey, false);
            set => EditorPrefs.SetBool(GizmoPrefKey, value);
        }

        [MenuItem(GizmoMenu, false, 41)]
        static void ToggleCornerGizmos()
        {
            GizmosEnabled = !GizmosEnabled;
            SceneView.RepaintAll();
            Debug.Log($"[CornerGizmos] {(GizmosEnabled ? "ON" : "OFF")} — top-down Scene view shows the start arrow, 500 m ticks and 12 corner names.");
        }

        [MenuItem(GizmoMenu, true)]
        static bool ToggleCornerGizmosValidate()
        {
            Menu.SetChecked(GizmoMenu, GizmosEnabled);
            return true;
        }

        static void OnSceneGui(SceneView view)
        {
            if (!GizmosEnabled) return;
            if (view == null || Event.current == null || Event.current.type != EventType.Repaint) return;

            var track = Track();
            if (track == null)
            {
                Handles.Label(Vector3.zero, "[CornerGizmos] TrackCenterline.asset missing", LabelStyle(Color.red));
                return;
            }
            if (track.points == null || track.points.Length < 2) return;

            var strings = Strings();
            var pts = track.points;
            int n = pts.Length;
            var ci = track.cornerIndices ?? new int[0];

            var prevZ = Handles.zTest;
            Handles.zTest = CompareFunction.Always;   // keep the calibration overlay readable through the city

            // Faint centerline loop so the whole lap reads in one glance.
            Handles.color = new Color(0.25f, 0.9f, 1f, 0.3f);
            Handles.DrawAAPolyLine(2f, pts);

            // s=0 data origin arrow (separate from start/finish).
            Vector3 p0 = pts[0];
            Vector3 d0 = pts[1] - p0;
            d0.y = 0f;
            if (d0.sqrMagnitude < 1e-6f) d0 = Vector3.forward;
            float h0 = HandleUtility.GetHandleSize(p0);
            Handles.color = new Color(0.3f, 1f, 0.45f, 0.95f);
            Handles.ArrowHandleCap(0, p0, Quaternion.LookRotation(d0, Vector3.up), h0 * 2.4f, EventType.Repaint);
            Handles.Label(p0 + Vector3.up * h0 * 0.45f, "S=0 起点", LabelStyle(new Color(0.35f, 1f, 0.5f, 1f)));

            // Start/finish line marker (startFinishIndex is not s=0).
            if (track.startFinishIndex >= 0 && track.startFinishIndex < n)
            {
                Vector3 pf = pts[track.startFinishIndex];
                Vector3 tf = track.GetTangent(track.ArcAt(track.startFinishIndex));
                Vector3 sideF = Vector3.Cross(Vector3.up, tf).normalized;
                float hf = HandleUtility.GetHandleSize(pf);
                Handles.color = new Color(1f, 1f, 1f, 0.9f);
                Handles.DrawLine(pf - sideF * hf, pf + sideF * hf);
                Handles.Label(pf + Vector3.up * hf * 0.4f, "S/F", LabelStyle(Color.white));
            }

            // 500 m ticks: small cross + distance label.
            for (float s = 500f; s < track.totalLength; s += 500f)
            {
                Vector3 p = track.GetPosition(s);
                Vector3 t = track.GetTangent(s);
                Vector3 side = Vector3.Cross(Vector3.up, t).normalized;
                Vector3 fwd = new Vector3(t.x, 0f, t.z);
                fwd = fwd.sqrMagnitude > 1e-6f ? fwd.normalized : Vector3.forward;
                float h = HandleUtility.GetHandleSize(p) * 0.22f;
                Handles.color = new Color(0.92f, 0.94f, 1f, 0.85f);
                Handles.DrawLine(p - side * h, p + side * h);
                Handles.DrawLine(p - fwd * h, p + fwd * h);   // ground-plane cross: visible from above
                Handles.Label(p + Vector3.up * h * 1.6f, s.ToString("F0") + " m", LabelStyle(new Color(0.88f, 0.9f, 1f, 0.9f)));
            }

            // 12 corner dots + Chinese names.
            var seenIdx = new HashSet<int>();
            for (int i = 0; i < ci.Length; i++)
            {
                int idx = ci[i];
                if (idx < 0 || idx >= n)
                {
                    Handles.Label(p0 + Vector3.up * (h0 * 1.5f), $"#{i:00} INVALID idx={idx}", LabelStyle(Color.red));
                    continue;
                }
                bool dup = !seenIdx.Add(idx);
                Vector3 p = pts[idx];
                string nameZh = CornerNameZh(strings, track, i);
                float h = HandleUtility.GetHandleSize(p) * 0.32f;
                Color dotColor = dup ? new Color(1f, 0.32f, 0.28f, 1f) : new Color(1f, 0.72f, 0.35f, 1f);
                Handles.color = dotColor;
                Handles.SphereHandleCap(0, p, Quaternion.identity, h, EventType.Repaint);
                Handles.DrawLine(p, p + Vector3.up * h * 1.4f);
                Handles.Label(p + Vector3.up * h * 1.6f, $"#{i:00} {nameZh}{(dup ? "  DUP" : "")}", LabelStyle(dotColor));
            }

            Handles.zTest = prevZ;
        }

        static string CornerNameZh(StringsData strings, TrackCenterline track, int i)
        {
            if (strings != null && strings.corners != null && i < strings.corners.Length && strings.corners[i] != null
                && !string.IsNullOrEmpty(strings.corners[i].nameZh))
                return strings.corners[i].nameZh;
            if (track.cornerIds != null && i < track.cornerIds.Length) return track.cornerIds[i];
            return "?";
        }

        static GUIStyle LabelStyle(Color color)
        {
            var style = new GUIStyle(GUI.skin.label);
            if (_labelFont == null)
                _labelFont = AssetDatabase.LoadAssetAtPath<Font>("Assets/_Project/Art/Fonts/simhei.ttf");
            if (_labelFont != null) style.font = _labelFont;
            style.normal.textColor = color;
            style.fontSize = 12;
            style.fontStyle = FontStyle.Bold;
            style.alignment = TextAnchor.LowerLeft;
            style.padding = new RectOffset(4, 4, 1, 1);
            return style;
        }
    }
}
