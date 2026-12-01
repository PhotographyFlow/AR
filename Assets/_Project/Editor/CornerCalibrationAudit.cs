using System.Collections.Generic;
using System.Text;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace GhostLap.EditorTools
{
    /// <summary>
    /// Read-only calibration helpers for the 12 named corners.
    ///  - GhostLap/Tools/Audit 12 Corners prints one structured table: point index, arc length,
    ///    world position, signed turn angle (±4-point tangents), elevation/slope, distance to the
    ///    next corner, bounds/duplicate/order flags, plus a StringsData alignment check.
    ///  - GhostLap/Tools/Corner Gizmos toggles a Scene-view overlay (s=0 arrow, 500 m ticks,
    ///    Chinese corner names + dots, faint centerline) for a fast top-down visual check.
    /// Nothing here writes to the assets it reads.
    /// </summary>
    [InitializeOnLoad]
    public static class CornerCalibrationAudit
    {
        const string CenterlinePath = "Assets/_Project/Data/TrackCenterline.asset";
        const string StringsPath = "Assets/_Project/Data/StringsData.asset";
        const string GizmoPrefKey = "GhostLap.Tools.CornerGizmos.Enabled";
        const string GizmoMenu = "GhostLap/Tools/Corner Gizmos";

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
            var sb = new StringBuilder(8192);

            sb.AppendLine("[CornerAudit] ===== 12-corner calibration audit (read-only) =====");
            sb.AppendLine($"[CornerAudit] points={n}  step={track.Step:F3} m  totalLength={track.totalLength:F2} m  curvature={(track.curvature != null ? track.curvature.Length : 0)}");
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
            sb.AppendLine("[CornerAudit] table: strings-id (track-slug) 名称 | pointIdx | s | worldPosition | signedTurn(±4pt, + = 场景右转/数据CCW, - = 场景左转/数据CW) | elevationY | y(s-50)/y(s)/y(s+50) | dY±50=y(+50)-y(-50) (+=上坡, %=ΔY/100m) | slope(±2pt) | toNext | curvature at apex | flags");
            int signMismatches = 0;
            var turnSigns = new char[ci.Length];
            for (int t = 0; t < turnSigns.Length; t++) turnSigns[t] = '?';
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
                    sb.AppendLine($"[{i:00}] {sid} ({slug}) {nameZh} / {nameEn} | idx={idx} | s=-- | pos=-- | turn=-- | y=-- | y±50=-- | dY±50=-- | slope=-- | next=-- | k=-- | OUT-OF-BOUNDS");
                    continue;
                }

                float s = track.ArcAt(idx);
                Vector3 p = pts[idx];
                float turn = SignedTurnDeg(track, idx, 4);
                // Data XZ is mirrored vs. the real map: a positive data turn is a RIGHT turn in
                // the scene. Print R/L directly so the "seaside 3 right turns" check is unambiguous.
                turnSigns[i] = turn > 0.5f ? 'R' : (turn < -0.5f ? 'L' : '0');
                string lr = turn > 0.5f ? "右(R, data+)" : (turn < -0.5f ? "左(L, data-)" : "直(0)");
                float slope = SlopePercent(pts, idx, 2);
                float next = NextCornerDistance(track, ci, i);
                float k = track.curvature != null && idx < track.curvature.Length ? track.curvature[idx] : 0f;

                // ΔY across ±50 m of arc (100 m total), sampled on the closed loop via GetPosition.
                const float AltSpan = 50f;
                float yMinus = track.GetPosition(Mathf.Repeat(s - AltSpan, track.totalLength)).y;
                float yPlus = track.GetPosition(Mathf.Repeat(s + AltSpan, track.totalLength)).y;
                float dy50 = yPlus - yMinus;
                float grade50 = dy50 / (2f * AltSpan) * 100f;   // ΔY per 100 m, percent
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
                    $" | turn={turn.ToString("+0.0;-0.0;0.0")}° {lr}" +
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
                bool okName = !string.IsNullOrEmpty(c.nameZh) && !string.IsNullOrEmpty(c.nameEn);
                orderOk &= okOrder;
                idOk &= okId;
                nameOk &= okName;
                if (!okOrder || !okId || !okName || i >= ci.Length)
                {
                    alignIssues.Add($"[{i}] id={c.id} order={c.order} nameZh={(string.IsNullOrEmpty(c.nameZh) ? "<empty>" : c.nameZh)} trackId={(i < tc ? track.cornerIds[i] : "MISSING")} idx={(i < ci.Length ? ci[i].ToString() : "MISSING")}");
                }
            }
            sb.AppendLine($"[Align] order==i+1: {(orderOk ? "OK" : "CHECK")}  id==corner_XX & unique: {(idOk ? "OK" : "CHECK")}  names non-empty: {(nameOk ? "OK" : "CHECK")}");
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

        static int CountTrue(bool[] a)
        {
            int c = 0;
            foreach (bool b in a) if (b) c++;
            return c;
        }

        static string Fmt(Vector3 p) => $"({p.x:F2}, {p.y:F2}, {p.z:F2})";

        /// <summary>Signed heading change over ±span points, flattened to XZ. Raw data sign:
        /// + = data CCW, which is a RIGHT turn in the mirrored scene; - = data CW (scene left).
        /// The baked curvature array uses the same raw sign but is noisy — informational only.</summary>
        static float SignedTurnDeg(TrackCenterline track, int idx, int span)
        {
            int n = track.Count;
            Vector3 prev = track.points[(idx - span + n) % n];
            Vector3 cur = track.points[idx];
            Vector3 next = track.points[(idx + span) % n];
            Vector3 inDir = cur - prev;
            Vector3 outDir = next - cur;
            inDir.y = 0f;
            outDir.y = 0f;
            if (inDir.sqrMagnitude < 1e-4f || outDir.sqrMagnitude < 1e-4f) return 0f;
            // Same argument order as ComputeCurvature (in → out), so the sign matches curvature.
            return Vector3.SignedAngle(inDir, outDir, Vector3.up);
        }

        /// <summary>Grade over ±span points in percent; uphill (Y increases with travel) is positive.</summary>
        static float SlopePercent(Vector3[] pts, int idx, int span)
        {
            int n = pts.Length;
            Vector3 a = pts[(idx - span + n) % n];
            Vector3 b = pts[(idx + span) % n];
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
