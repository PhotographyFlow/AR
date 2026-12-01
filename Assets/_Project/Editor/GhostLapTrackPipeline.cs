using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace GhostLap.EditorTools
{
    /// <summary>Asset-side pipeline: centerline, telemetry, env buckets, elevation bake, neon ribbons, car mesh.</summary>
    public static class GhostLapTrackPipeline
    {
        public const string TrackDir = "Assets/_Project/Art/Track";
        public const string DataDir = "Assets/_Project/Data";
        public const string MeshDir = "Assets/_Project/Art/Meshes";
        public const string MatDir = "Assets/_Project/Art/Materials";
        public const string RoadFbx = TrackDir + "/track_road.fbx";
        public const string EnvFbx = TrackDir + "/guia_env.fbx";
        public const string EnvTexFbx = TrackDir + "/guia_env_tex.fbx";
        public const string EnvTex2Fbx = TrackDir + "/guia_env_tex2.fbx";
        public const string EnvVcFbx = TrackDir + "/guia_env_vc.fbx";
        public const string EnvCombinedFbx = TrackDir + "/guia_combined.fbx";
        public const string EnvCatsFbx = TrackDir + "/guia_cats.fbx";
        public const string EnvRoadCatsFbx = TrackDir + "/road_cats.fbx";
        public const string CarFbx = "Assets/_Project/Art/Cars/Schumacher.fbx";
        public const string CarFbxHakkinen = "Assets/_Project/Art/Cars/Hakkinen.fbx";
        public const string CenterlineAsset = DataDir + "/TrackCenterline.asset";
        public const string TelemetryAsset = DataDir + "/TelemetryClip.asset";

        /// <summary>Unity project root (parent of Assets/) — resolved, never hard-coded.</summary>
        static string ProjectRoot => Path.GetFullPath(Path.Combine(Application.dataPath, ".."));

        // ---------- 00a Import scales ----------
        /// <summary>Asset-mesh verts are baked at fileScale 0.01; FBX node transforms compensate ×100 in scene.
        /// When reading asset meshes directly, multiply by this to reach real meters.</summary>
        public const float AssetToMeters = 100f;

        [MenuItem("GhostLap/00a Fix FBX Import Scales")]
        public static void EnsureImportScales()
        {
            // The original default (useFileScale=true, globalScale=1) yields exact real-meter scene sizes
            // (verified: env scene footprint 2143m). Restore it everywhere.
            foreach (var path in new[] { RoadFbx, EnvFbx, EnvTexFbx, EnvTex2Fbx, EnvVcFbx, EnvCombinedFbx, EnvCatsFbx, CarFbx, CarFbxHakkinen })
            {
                if (AssetDatabase.LoadAssetAtPath<Object>(path) == null) { Debug.LogWarning("[GhostLap] missing fbx: " + path); continue; }
                var imp = (ModelImporter)AssetImporter.GetAtPath(path);
                if (imp == null) continue;
                if (!imp.useFileScale || !Mathf.Approximately(imp.globalScale, 1f))
                {
                    imp.useFileScale = true;
                    imp.globalScale = 1f;
                    imp.SaveAndReimport();
                    Debug.Log($"[GhostLap] importer restored to fileScale=true/globalScale=1 → {path}");
                }
            }
            var road = FindRoadMesh();
            if (road != null) Debug.Log($"[GhostLap] road asset verts scale = 1/{AssetToMeters}; dims×{AssetToMeters} = {road.bounds.size * AssetToMeters}");
        }

        // ---------- 01 Track data ----------
        /// <summary>Set by 01b for one run so the FBX pipeline may bypass the AC-centerline guard.</summary>
        static bool _forceFbxPipeline;

        /// <summary>True when the asset is an AC fast_lane rebuild (dense points + width arrays).</summary>
        static bool HasAcCenterline()
        {
            var t = AssetDatabase.LoadAssetAtPath<TrackCenterline>(CenterlineAsset);
            return t != null && t.points != null && t.points.Length >= 1000
                && t.wallLeft != null && t.wallLeft.Length == t.points.Length;
        }

        [MenuItem("GhostLap/01 Build Track Data")]
        public static void BuildTrackData()
        {
            // 00 Build All runs this first: never clobber the AC rebuild with the legacy FBX trace.
            if (!_forceFbxPipeline && HasAcCenterline())
            {
                Debug.LogWarning("[GhostLap] AC centerline detected — skip 01 Build Track Data (use 01b to force)");
                return;
            }
            BuildTrackDataInternal();
        }

        /// <summary>Legacy FBX trace. Only reachable through 01b / _forceFbxPipeline — it OVERWRITES
        /// TrackCenterline.asset and drops the AC width/refSpeed arrays.</summary>
        [MenuItem("GhostLap/01b Force Rebuild Track Data (FBX)")]
        public static void ForceRebuildTrackDataFbx()
        {
            Debug.LogWarning("[GhostLap] 01b forced FBX rebuild — overwriting TrackCenterline (AC widths/refSpeed dropped)");
            _forceFbxPipeline = true;
            try { BuildTrackDataInternal(); }
            finally { _forceFbxPipeline = false; }
        }

        static void BuildTrackDataInternal()
        {
            Debug.Log("[GhostLap] 01 v3 (direction anchor + road snap)");
            var roadMesh = FindRoadMesh();
            if (roadMesh == null) { Debug.LogError("[GhostLap] road mesh not found in " + RoadFbx); return; }
            var centers = ExtractCenterline(roadMesh, out float rawLen);
            Debug.Log($"[GhostLap] road centerline: {centers.Count} sections, raw length {rawLen:F1} m");

            var pts = ResampleClosed(centers, 700);
            NormalizeDirection(pts);

            // Physical anchor: the Melco hairpin is the sharpest bend on the lap and a RIGHT turn.
            // Sign convention of ComputeCurvature in this data frame: +1/m = left bend, so along the
            // true (clockwise) travel direction the Melco signed curvature must be NEGATIVE.
            var k0 = ComputeCurvature(pts, out _);
            int melco = ArgMaxAbs(k0);
            if (k0[melco] > 0f)
            {
                pts.Reverse();
                k0 = ComputeCurvature(pts, out _);   // signs flip with direction; re-derive on corrected pts
                melco = ArgMaxAbs(k0);
                Debug.Log("[GhostLap] centerline reversed → Melco hairpin on the right (clockwise travel)");
            }
            Debug.Log($"[GhostLap] direction anchored: Melco k={k0[melco]:F4} 1/m at idx {melco}");

            // Snap the 700 pts onto the env mesh vertices in XZ so the neon ribbons hug the road.
            // Y stays 0 here — elevation is baked afterwards (menu 04 Bake Centerline Elevation).
            var envMesh = LoadEnvSnapMesh();
            if (envMesh != null)
            {
                float moved = SnapCenterlineToEnv(pts, envMesh);
                Debug.Log($"[GhostLap] centerline snapped: avg move {moved:F2} m ({envMesh.name}, {envMesh.vertexCount} verts)");
                SmoothClosed(pts);   // 3-tap moving average, loop stays closed
                SmoothClosed(pts);   // second pass: kill snap wiggles that inflate curvature
                // NN snapping hugs road EDGES (curbs, seawall) — pull each point to the
                // lateral center of the road surface instead, so the line rides the lane.
                CenterlineLateralCentering(pts, envMesh);
                CenterlineLateralCentering(pts, envMesh);
                SmoothClosed(pts);
            }
            else
            {
                Debug.LogWarning("[GhostLap] no env mesh for snapping (Env_VC / Env_Road missing) — keeping traced centerline");
            }

            var curv = ComputeCurvature(pts, out float total);
            // clamp snap spikes to the physical hairpin floor (r ≥ ~4 m) so telemetry isn't throttled by noise
            for (int i = 0; i < curv.Length; i++) curv[i] = Mathf.Clamp(curv[i], -0.26f, 0.26f);
            int sf = FindStartFinish(curv, pts.ToArray());
            var cornerIdx = DetectCorners(curv, sf, total / pts.Count);

            var so = LoadOrCreateSO<TrackCenterline>(CenterlineAsset);
            so.points = pts.ToArray();
            so.curvature = curv;
            so.totalLength = total;
            so.startFinishIndex = sf;
            so.cornerIndices = cornerIdx;
            so.cornerIds = CanonicalCornerIds();
            // FBX pipeline has no AC widths: drop stale arrays so SampleWidths uses its 4.5 m fallback.
            so.wallLeft = null;
            so.wallRight = null;
            so.refSpeed = null;
            EditorUtility.SetDirty(so);
            AssetDatabase.SaveAssets();
            Debug.Log($"[GhostLap] TrackCenterline saved: {pts.Count} pts, len {total:F1} m, SF idx {sf}, corners [{string.Join(",", cornerIdx)}]");
        }

        static Mesh FindRoadMesh()
        {
            Mesh best = null;
            float bestScore = 0f;
            foreach (var o in AssetDatabase.LoadAllAssetsAtPath(RoadFbx))
            {
                var m = o as Mesh;
                if (m == null) continue;
                if (m.vertexCount < 800 || m.vertexCount > 5000) continue;
                var ext = m.bounds.extents;
                float score = Mathf.Max(ext.x, ext.z);
                if (score > bestScore) { bestScore = score; best = m; }
            }
            return best;
        }

        /// <summary>Cluster road-strip vertices by uv.y (arc-length tiling), average each cross-section; uv.y order = path order.
        /// The FBX keeps the env frame (footprint on XY, heights on Z): remap to Unity-native (x, up=0, -y).</summary>
        static List<Vector3> ExtractCenterline(Mesh mesh, out float totalLen)
        {
            var v = mesh.vertices;
            var uv = mesh.uv;
            var idxOrder = new List<int>(v.Length);
            for (int i = 0; i < v.Length; i++) idxOrder.Add(i);
            idxOrder.Sort((a, b) => uv[a].y.CompareTo(uv[b].y));

            var centers = new List<Vector3>();
            var acc = new List<Vector3>();
            float curY = uv[idxOrder[0]].y;
            foreach (int idx in idxOrder)
            {
                if (Mathf.Abs(uv[idx].y - curY) > 0.02f)
                {
                    centers.Add(Average(acc));
                    acc.Clear();
                    curY = uv[idx].y;
                }
                acc.Add(v[idx]);
            }
            if (acc.Count > 0) centers.Add(Average(acc));

            // env(x, y_north, z_up=0) → Unity(x, up=0, z=-y_north); asset verts are ×0.01 of real meters
            for (int i = 0; i < centers.Count; i++)
                centers[i] = new Vector3(centers[i].x * AssetToMeters, 0f, -centers[i].y * AssetToMeters);

            totalLen = 0f;
            for (int i = 0; i < centers.Count; i++) totalLen += Vector3.Distance(centers[i], centers[(i + 1) % centers.Count]);
            return centers;
        }

        static Vector3 Average(List<Vector3> l)
        {
            Vector3 s = Vector3.zero;
            foreach (var p in l) s += p;
            return s / l.Count;
        }

        static List<Vector3> ResampleClosed(List<Vector3> src, int target)
        {
            int m = src.Count;
            float[] cum = new float[m + 1];
            for (int i = 0; i < m; i++) cum[i + 1] = cum[i] + Vector3.Distance(src[i], src[(i + 1) % m]);
            float total = cum[m];
            var outPts = new List<Vector3>(target);
            for (int i = 0; i < target; i++)
            {
                float s = total * i / target;
                int seg = 0;
                while (seg < m - 1 && cum[seg + 1] < s) seg++;
                float f = (s - cum[seg]) / Mathf.Max(1e-5f, cum[seg + 1] - cum[seg]);
                outPts.Add(Vector3.Lerp(src[seg], src[(seg + 1) % m], Mathf.Clamp01(f)));
            }
            return outPts;
        }

        /// <summary>Ensure travel direction is clockwise (negative total turn), matching the traced loop.</summary>
        static void NormalizeDirection(List<Vector3> pts)
        {
            float sum = 0f;
            for (int i = 0; i < pts.Count; i++)
            {
                var d1 = pts[i] - pts[(i - 1 + pts.Count) % pts.Count];
                var d2 = pts[(i + 1) % pts.Count] - pts[i];
                sum += Mathf.Atan2(Vector3.Dot(Vector3.Cross(d1, d2), Vector3.up), Vector3.Dot(d1, d2));
            }
            if (sum > 0f)
            {
                pts.Reverse();
                Debug.Log("[GhostLap] centerline direction reversed → clockwise travel");
            }
        }


        /// <summary>Editor entry: recompute curvature/length for the current points
        /// (used by the manual Line Editor after point edits).</summary>
        public static void RecomputeCenterlineDerived()
        {
            var track = AssetDatabase.LoadAssetAtPath<TrackCenterline>(CenterlineAsset);
            if (track == null || track.points == null || track.points.Length == 0) { Debug.LogError("[GhostLap] centerline asset missing"); return; }
            var pts = new List<Vector3>(track.points);
            var curv = ComputeCurvature(pts, out float total);
            track.curvature = curv;
            track.totalLength = total;
            EditorUtility.SetDirty(track);
            AssetDatabase.SaveAssets();
            Debug.Log($"[GhostLap] curvature recomputed: len {total:F1} m, {pts.Count} pts");
        }

        static float[] ComputeCurvature(List<Vector3> pts, out float total)
        {
            int n = pts.Count;            var k = new float[n];
            total = 0f;
            for (int i = 0; i < n; i++)
            {
                var p0 = pts[(i - 1 + n) % n];
                var p1 = pts[i];
                var p2 = pts[(i + 1) % n];
                var d1 = p1 - p0; var d2 = p2 - p1;
                total += Vector3.Distance(p0, p1);
                float turn = Mathf.Atan2(Vector3.Dot(Vector3.Cross(d1, d2), Vector3.up), Vector3.Dot(d1, d2));
                float step = Mathf.Max(1e-4f, (Vector3.Distance(p0, p1) + Vector3.Distance(p1, p2)) * 0.5f);
                k[i] = turn / step;
            }
            return k;
        }

        static int FindStartFinish(float[] k, Vector3[] pts)
        {
            // Prefer the actual StartFinish quad from the FBX (ground truth); fallback: longest flat run midpoint.
            var sfMesh = AssetDatabase.LoadAllAssetsAtPath(RoadFbx).OfType<Mesh>().FirstOrDefault(m => m.name.Contains("StartFinish"));
            if (sfMesh != null)
            {
                Vector3 c = sfMesh.bounds.center * AssetToMeters;   // env frame (x, y_north, z)
                Vector3 unityC = new Vector3(c.x, 0f, -c.y);
                int best = 0; float bd = float.MaxValue;
                for (int i = 0; i < pts.Length; i++)
                {
                    float d = Vector2.SqrMagnitude(new Vector2(pts[i].x - unityC.x, pts[i].z - unityC.z));
                    if (d < bd) { bd = d; best = i; }
                }
                if (bd < 40000f) return best;   // within 200 m — trust it
            }
            int n = k.Length;
            int bestStart = 0, bestLen = 0, runStart = -1;
            for (int i = 0; i <= n; i++)
            {
                bool flat = i < n && Mathf.Abs(k[i]) < 0.0025f;
                if (flat && runStart < 0) runStart = i;
                if (!flat && runStart >= 0)
                {
                    if (i - runStart > bestLen) { bestLen = i - runStart; bestStart = runStart; }
                    runStart = -1;
                }
            }
            return (bestStart + bestLen / 2) % n;
        }

        public static string[] CanonicalCornerIds() => new[]
        {
            "reservoir", "mandarin", "lisboa", "saofrancisco", "lingnan", "twin90",
            "maternity", "solitude", "melco", "donamaria", "fishermans", "rbend"
        };

        static int[] DetectCorners(float[] k, int sf, float step)
        {
            int n = k.Length;
            // smooth |k|
            var ks = new float[n];
            for (int i = 0; i < n; i++)
            {
                float a = 0f;
                for (int w = -3; w <= 3; w++) a += Mathf.Abs(k[(i + w + n) % n]);
                ks[i] = a / 7f;
            }
            // candidate local maxima above threshold
            var peaks = new List<(int idx, float val)>();
            for (int i = 0; i < n; i++)
                if (ks[i] > 0.0075f && ks[i] >= ks[(i - 1 + n) % n] && ks[i] >= ks[(i + 1) % n])
                    peaks.Add((i, ks[i]));
            // greedy pick 12 strongest separated clusters
            peaks.Sort((a, b) => b.val.CompareTo(a.val));
            var chosen = new List<int>();
            foreach (var p in peaks)
            {
                bool near = false;
                foreach (int c in chosen) { int d = Mathf.Abs(((p.idx - c + n) % n)); if (Mathf.Min(d, n - d) < 20) { near = true; break; } }
                if (!near) chosen.Add(p.idx);
                if (chosen.Count >= 12) break;
            }
            if (chosen.Count < 12) Debug.LogWarning($"[GhostLap] only {chosen.Count} corner clusters detected — pad with spacing");
            while (chosen.Count < 12) chosen.Add((chosen[chosen.Count - 1] + 40) % n);

            // order by arc distance forward from start/finish (corner 0 after SF = Mandarin)
            var slots = chosen.ToArray();
            System.Array.Sort(slots, (a, b) => ((a - sf + n) % n).CompareTo((b - sf + n) % n));
            var canonical = new int[12];
            for (int i = 0; i < 12; i++) canonical[(i + 1) % 12] = slots[i];  // slot0=Mandarin(canonical1)… slot11=Reservoir(0)
            return canonical;
        }

        /// <summary>Index of the largest-magnitude entry (Melco hairpin = sharpest bend on the lap).</summary>
        static int ArgMaxAbs(float[] a)
        {
            int best = 0;
            for (int i = 1; i < a.Length; i++) if (Mathf.Abs(a[i]) > Mathf.Abs(a[best])) best = i;
            return best;
        }

        /// <summary>Env mesh used to snap the centerline: CATS road-surface cloud first
        /// (road+lane-marking faces only — no seawalls/railings), then the legacy road bucket.</summary>
        static Mesh LoadEnvSnapMesh()
        {
            foreach (var o in AssetDatabase.LoadAllAssetsAtPath(EnvRoadCatsFbx))
            {
                var m = o as Mesh;
                if (m != null && m.vertexCount > 1000) return m;
            }
            // snap to ROAD vertices only — the full-city cloud would wobble the line onto buildings
            var m2 = AssetDatabase.LoadAssetAtPath<Mesh>(MeshDir + "/Env_Road.asset");
            if (m2 == null) m2 = AssetDatabase.LoadAssetAtPath<Mesh>(MeshDir + "/Env_VC.asset");
            return m2;
        }

        /// <summary>Snap each point to the nearest env vertex in XZ (Y kept at 0 — elevation baked later).
        /// Uniform 8 m grid over the env verts + expanding-ring search ⇒ exact nearest neighbour in XZ.
        /// Returns the average XZ move distance.</summary>
        static float SnapCenterlineToEnv(List<Vector3> pts, Mesh env)
        {
            var v = env.vertices;
            if (v == null || v.Length == 0) return 0f;
            const float cell = 8f;
            var grid = new Dictionary<Vector2Int, List<int>>();
            for (int i = 0; i < v.Length; i++)
            {
                var c = new Vector2Int(Mathf.FloorToInt(v[i].x / cell), Mathf.FloorToInt(v[i].z / cell));
                if (!grid.TryGetValue(c, out var list)) grid[c] = list = new List<int>();
                list.Add(i);
            }
            double sum = 0.0;
            int hits = 0;
            var snapped = new Vector3[pts.Count];
            for (int p = 0; p < pts.Count; p++)
            {
                var q = pts[p];
                int cx = Mathf.FloorToInt(q.x / cell), cz = Mathf.FloorToInt(q.z / cell);
                float best = float.MaxValue;
                int bestIdx = -1;
                for (int r = 0; r <= 256; r++)
                {
                    for (int dx = -r; dx <= r; dx++)
                        for (int dz = -r; dz <= r; dz++)
                        {
                            if (Mathf.Max(Mathf.Abs(dx), Mathf.Abs(dz)) != r) continue;   // this ring only
                            if (!grid.TryGetValue(new Vector2Int(cx + dx, cz + dz), out var list)) continue;
                            foreach (int i in list)
                            {
                                float ax = v[i].x - q.x, az = v[i].z - q.z;
                                float d2 = ax * ax + az * az;
                                if (d2 < best) { best = d2; bestIdx = i; }
                            }
                        }
                    // rings beyond r are at least r·cell away ⇒ current best is already exact
                    if (Mathf.Sqrt(best) <= r * cell) break;
                }
                if (bestIdx >= 0)
                {
                    snapped[p] = new Vector3(v[bestIdx].x, 0f, v[bestIdx].z);
                    float mx = snapped[p].x - q.x, mz = snapped[p].z - q.z;
                    sum += Mathf.Sqrt(mx * mx + mz * mz);
                    hits++;
                }
                else snapped[p] = q;
            }
            for (int p = 0; p < pts.Count; p++) pts[p] = snapped[p];
            return hits > 0 ? (float)(sum / hits) : 0f;
        }

        /// <summary>One pass of 3-tap moving average over the closed loop (wraps at both ends) — removes snap jitter.</summary>
        static void SmoothClosed(List<Vector3> pts)
        {
            int n = pts.Count;
            if (n < 3) return;
            var src = pts.ToArray();
            for (int i = 0; i < n; i++)
                pts[i] = (src[(i - 1 + n) % n] + src[i] + src[(i + 1) % n]) / 3f;
        }

        /// <summary>Pull the line toward the lateral center of the road surface: for each
        /// point, take road-cloud verts within 15 m XZ / 5 m Y, compute the median signed
        /// lateral offset relative to the point's tangent, and shift onto it (clamped).
        /// NN snapping alone rides road EDGES — curbs, seawalls — this re-centers the
        /// line in the driving lane. Clamped per pass so it can never jump.</summary>
        static void CenterlineLateralCentering(List<Vector3> pts, Mesh road)
        {
            var verts = road.vertices;
            var grid = new Dictionary<Vector2Int, List<int>>();
            for (int i = 0; i < verts.Length; i++)
            {
                var c = new Vector2Int(Mathf.FloorToInt(verts[i].x / 8f), Mathf.FloorToInt(verts[i].z / 8f));
                if (!grid.TryGetValue(c, out var l)) grid[c] = l = new List<int>();
                l.Add(i);
            }
            for (int pass = 0; pass < 2; pass++)
            {
                var src = pts.ToArray();
                int n = src.Length;
                for (int p = 0; p < n; p++)
                {
                    var prev = src[(p - 1 + n) % n];
                    var next = src[(p + 1) % n];
                    var t = next - prev;
                    t.y = 0f;
                    if (t.sqrMagnitude < 1e-6f) continue;
                    t.Normalize();
                    var right = new Vector3(t.z, 0f, -t.x);   // cross(up, t)
                    int cx = Mathf.FloorToInt(src[p].x / 8f), cz = Mathf.FloorToInt(src[p].z / 8f);
                    var lat = new List<float>(16);
                    for (int dx = -2; dx <= 2; dx++)
                        for (int dz = -2; dz <= 2; dz++)
                        {
                            if (!grid.TryGetValue(new Vector2Int(cx + dx, cz + dz), out var l)) continue;
                            foreach (int i in l)
                            {
                                var d = verts[i] - src[p];
                                float dy = Mathf.Abs(d.y);
                                d.y = 0f;
                                if (d.magnitude > 15f || dy > 5f) continue;
                                lat.Add(UnityEngine.Vector3.Dot(d, right));
                            }
                        }
                    if (lat.Count < 4) continue;
                    lat.Sort();
                    float median = lat[lat.Count / 2];
                    float shift = Mathf.Clamp(median, -6f, 6f);
                    pts[p] = src[p] + right * shift;
                }
            }
        }

        /// <summary>Dump the centerline points and the road-surface cloud to JSON for
        /// offline overlay verification (same meter frame as the scene).</summary>
        public static void DumpCenterlineAndRoad()
        {
            var track = AssetDatabase.LoadAssetAtPath(GhostLapTrackPipeline.CenterlineAsset, typeof(TrackCenterline)) as TrackCenterline;
            var sb = new System.Text.StringBuilder();
            sb.Append("{\"centerline\":[");
            if (track != null && track.points != null)
            {
                for (int i = 0; i < track.points.Length; i++)
                {
                    if (i > 0) sb.Append(",");
                    var p = track.points[i];
                    sb.Append($"[{p.x.ToString(System.Globalization.CultureInfo.InvariantCulture)},{p.y.ToString(System.Globalization.CultureInfo.InvariantCulture)},{p.z.ToString(System.Globalization.CultureInfo.InvariantCulture)}]");
                }
            }
            sb.Append("],\"road\":[");
            var meshes = AssetDatabase.LoadAllAssetsAtPath(EnvRoadCatsFbx);
            bool first = true;
            foreach (var o in meshes)
            {
                if (!(o is Mesh m) || m.vertexCount < 1000) continue;
                var v = m.vertices;
                for (int i = 0; i < v.Length; i++)
                {
                    if (!first) sb.Append(",");
                    first = false;
                    sb.Append($"[{v[i].x.ToString(System.Globalization.CultureInfo.InvariantCulture)},{v[i].y.ToString(System.Globalization.CultureInfo.InvariantCulture)},{v[i].z.ToString(System.Globalization.CultureInfo.InvariantCulture)}]");
                }
            }
            sb.Append("]}");
            string logDir = Path.Combine(ProjectRoot, "Logs");
            string outPath = Path.Combine(logDir, "cl_dump.json");
            try
            {
                if (!Directory.Exists(logDir)) Directory.CreateDirectory(logDir);
                File.WriteAllText(outPath, sb.ToString());
                Debug.Log("[GhostLap] dumped centerline+road to " + outPath);
            }
            catch (System.Exception e)
            {
                Debug.LogWarning("[GhostLap] cl_dump write failed at " + outPath + ": " + e.Message);
            }
        }

        // ---------- 02 Telemetry ----------
        [MenuItem("GhostLap/02 Build Telemetry Clip")]
        public static void BuildTelemetry()
        {
            var track = AssetDatabase.LoadAssetAtPath<TrackCenterline>(CenterlineAsset);
            if (track == null) { Debug.LogError("[GhostLap] run 01 first"); return; }
            // 1990 Macau F3: Häkkinen pole 2:20.88, fastest lap 2:20.81 → calibrate to 140.81 s
            var clip = TelemetryBuilder.Build(track, 140.81f);
            // Update the existing asset in place: deleting/recreating it would null every scene
            // reference (AppController.clip, both GhostCar.clip). The scene owns those refs.
            var existingClip = AssetDatabase.LoadAssetAtPath<TelemetryClip>(TelemetryAsset);
            if (existingClip != null)
            {
                existingClip.dt = clip.dt;
                existingClip.lapTime = clip.lapTime;
                existingClip.t = clip.t;
                existingClip.s = clip.s;
                existingClip.v = clip.v;
                existingClip.ax = clip.ax;
                existingClip.ay = clip.ay;
                EditorUtility.SetDirty(existingClip);
                AssetDatabase.SaveAssets();
                UnityEngine.Object.DestroyImmediate(clip);
                clip = existingClip;
            }
            else
            {
                AssetDatabase.CreateAsset(clip, TelemetryAsset);
            }
            float vmax = 0f, vmin = float.MaxValue;
            foreach (float v in clip.v) { vmax = Mathf.Max(vmax, v); vmin = Mathf.Min(vmin, v); }
            Debug.Log($"[GhostLap] TelemetryClip saved: lap {clip.lapTime:F2}s  vMax {vmax * 3.6f:F0} km/h  vMin {vmin * 3.6f:F0} km/h");
        }

        // ---------- 03b Textured env split ----------
        [MenuItem("GhostLap/03b Split Textured Env")]
        public static void BuildTexturedEnv()
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(EnvTexFbx);
            if (prefab == null) { Debug.LogError("[GhostLap] textured env fbx not imported: " + EnvTexFbx); return; }
            var jsonPath = "Assets/_Project/Data/Raw/env_materials.json";
            if (!File.Exists(jsonPath)) { Debug.LogError("[GhostLap] env_materials.json missing"); return; }
            var slotBarriers = new List<bool>();
            var arr = Newtonsoft.Json.Linq.JArray.Parse(File.ReadAllText(jsonPath));
            foreach (var tok in arr) slotBarriers.Add((bool)tok["is_barrier"]);

            var go = (GameObject)PrefabUtility.InstantiatePrefab(prefab);
            try
            {
                // keep the prefab's node transforms: they carry the fileScale compensation (×100) and axis conversion
                var texList = new List<CombineInstance>();
                var barList = new List<CombineInstance>();
                foreach (var mf in go.GetComponentsInChildren<MeshFilter>(true))
                {
                    var r = mf.GetComponent<MeshRenderer>();
                    if (r == null || mf.sharedMesh == null) continue;
                    var allV = mf.sharedMesh.vertices;
                    var allUv = mf.sharedMesh.uv;
                    var shared = r.sharedMaterials;
                    for (int s = 0; s < mf.sharedMesh.subMeshCount && s < shared.Length; s++)
                    {
                        bool isBarrier = shared[s] != null && s < slotBarriers.Count && slotBarriers[s];
                        var sub = ExtractSubmesh(mf.sharedMesh, s, allV, allUv);
                        (isBarrier ? barList : texList).Add(new CombineInstance { mesh = sub, transform = mf.transform.localToWorldMatrix });
                    }
                }
                EnsureDir(MeshDir);
                var texMesh = new Mesh { indexFormat = IndexFormat.UInt32 };
                texMesh.CombineMeshes(texList.ToArray(), true, true);
                texMesh.RecalculateBounds();
                AssetDatabase.CreateAsset(texMesh, MeshDir + "/Env_Textured.asset");
                Debug.Log($"[GhostLap] Env_Textured: {texList.Count} parts, tris {texMesh.triangles.Length / 3}, bounds {texMesh.bounds.size}");

                if (barList.Count > 0)
                {
                    var barMesh = new Mesh { indexFormat = IndexFormat.UInt32 };
                    barMesh.CombineMeshes(barList.ToArray(), true, true);
                    barMesh.RecalculateBounds();
                    AssetDatabase.CreateAsset(barMesh, MeshDir + "/Env_Barrier.asset");
                    Debug.Log($"[GhostLap] Env_Barrier: {barList.Count} parts, tris {barMesh.triangles.Length / 3}");
                }

                // atlas texture: allow full 4096 on device
                var tex = AssetDatabase.LoadAssetAtPath<Texture2D>(TrackDir + "/guia_atlas.png");
                if (tex != null)
                {
                    var ti = (TextureImporter)AssetImporter.GetAtPath(TrackDir + "/guia_atlas.png");
                    ti.maxTextureSize = 4096;
                    ti.mipmapEnabled = true;
                    ti.sRGBTexture = true;
                    ti.SaveAndReimport();
                    Debug.Log("[GhostLap] atlas texture importer set to 4096");
                }
            }
            finally { DestroyImmediate(go); }
            AssetDatabase.SaveAssets();
        }

        // ---------- 03c Vertex-color env ----------
        // ---------- 03e Texture-array env (ORIGINAL textures, original tiled UVs) ----------
        [MenuItem("GhostLap/03e Build Texture Array Env")]
        public static void BuildTextureArrayEnv()
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(EnvTex2Fbx);
            if (prefab == null) { Debug.LogError("[GhostLap] textured2 env fbx not imported: " + EnvTex2Fbx); return; }

            const int ArrSize = 256;
            const int MaxSlices = 255;

            var go = (GameObject)PrefabUtility.InstantiatePrefab(prefab);
            try
            {
                // gather submeshes + their textures; measure tri weight for the slice priority
                var entries = new List<(Mesh mesh, Matrix4x4 xf, Texture2D tex, int tris)>();  // one per submesh
                foreach (var mf in go.GetComponentsInChildren<MeshFilter>(true))
                {
                    var r = mf.GetComponent<MeshRenderer>();
                    if (r == null || mf.sharedMesh == null) continue;
                    var shared = r.sharedMaterials;
                    for (int s = 0; s < mf.sharedMesh.subMeshCount && s < shared.Length; s++)
                    {
                        var mat = shared[s];
                        var tex = mat != null ? mat.mainTexture as Texture2D : null;
                        var sub = ExtractSubmesh(mf.sharedMesh, s, null, null);
                        entries.Add((sub, mf.transform.localToWorldMatrix, tex, sub.triangles.Length / 3));
                    }
                }
                Debug.Log($"[GhostLap] texarray submeshes={entries.Count}, total tris={entries.Sum(e => e.tris)}");

                // distinct textures sorted by total tri weight desc → top MaxSlices get REAL texture slices
                var texTris = new Dictionary<long, int>();
                var texFirst = new Dictionary<long, Texture2D>();
                foreach (var e in entries)
                {
                    if (e.tex == null) continue;
                    long key = e.tex.GetInstanceID();
                    texTris[key] = texTris.TryGetValue(key, out var v) ? v + e.tris : e.tris;
                    texFirst[key] = e.tex;
                }
                var ordered = texTris.OrderByDescending(kv => kv.Value).Take(MaxSlices).ToList();
                var sliceOfTex = new Dictionary<long, int>();
                for (int i = 0; i < ordered.Count; i++) sliceOfTex[ordered[i].Key] = i;

                // build the Texture2DArray: blit each texture into a 256×256 slice
                var arr = new Texture2DArray(ArrSize, ArrSize, Mathf.Max(1, ordered.Count), TextureFormat.RGBA32, true);
                for (int i = 0; i < ordered.Count; i++)
                {
                    var srcTex = texFirst[ordered[i].Key];
                    var rt = RenderTexture.GetTemporary(ArrSize, ArrSize, 0, RenderTextureFormat.ARGB32);
                    var prev = RenderTexture.active;
                    Graphics.Blit(srcTex, rt);
                    RenderTexture.active = rt;
                    var tmp = new Texture2D(ArrSize, ArrSize, TextureFormat.RGBA32, false);
                    tmp.ReadPixels(new Rect(0, 0, ArrSize, ArrSize), 0, 0);
                    tmp.Apply();
                    RenderTexture.active = prev;
                    arr.SetPixels32(tmp.GetPixels32(), i);
                    DestroyImmediate(tmp);
                    RenderTexture.ReleaseTemporary(rt);
                }
                arr.Apply(true, false);
                AssetDatabase.CreateAsset(arr, MeshDir + "/Env_TexArrayArr.asset");
                Debug.Log($"[GhostLap] texture array created: {ordered.Count} slices @ {ArrSize}px");

                // route submeshes: textured (slice via vertex r) / barrier (flat yellow, textured barrier excluded) / vcolor rest
                var texGroups = new List<List<CombineInstance>>();   // group per slice-batch of 255
                var vcList = new List<CombineInstance>();
                var vcColors = new List<Color>();
                var barList = new List<CombineInstance>();
                foreach (var e in entries)
                {
                    if (e.tex != null && sliceOfTex.TryGetValue(e.tex.GetInstanceID(), out int slice))
                    {
                        PaintVertexColor(e.mesh, new Color(slice / 255f, 0f, 0f, 1f));
                        int batch = slice / 255;
                        while (texGroups.Count <= batch) texGroups.Add(new List<CombineInstance>());
                        texGroups[batch].Add(new CombineInstance { mesh = e.mesh, transform = e.xf });
                        continue;
                    }
                    var col = e.tex != null ? AvgTexColor(e.tex) : new Color(0.7f, 0.7f, 0.7f, 1f);
                    PaintVertexColor(e.mesh, col);
                    vcList.Add(new CombineInstance { mesh = e.mesh, transform = e.xf });
                }

                // combine textured batches (each ≤255 slices ✓ one draw call per batch)
                var texMeshNames = new List<string>();
                for (int b = 0; b < texGroups.Count; b++)
                {
                    if (texGroups[b].Count == 0) continue;
                    var combined = new Mesh { indexFormat = IndexFormat.UInt32 };
                    combined.CombineMeshes(texGroups[b].ToArray(), true, true);
                    combined.RecalculateBounds();
                    string n = b == 0 ? "Env_TexArray" : "Env_TexArray" + b;
                    AssetDatabase.CreateAsset(combined, MeshDir + $"/{n}.asset");
                    texMeshNames.Add(n);
                    Debug.Log($"[GhostLap] {n}: {texGroups[b].Count} parts, tris {combined.triangles.Length / 3}");
                }
                if (vcList.Count > 0)
                {
                    var vcm = new Mesh { indexFormat = IndexFormat.UInt32 };
                    vcm.CombineMeshes(vcList.ToArray(), true, true);
                    vcm.RecalculateBounds();
                    AssetDatabase.CreateAsset(vcm, MeshDir + "/Env_VCGrey.asset");
                    Debug.Log($"[GhostLap] Env_VC: {vcList.Count} parts, tris {vcm.triangles.Length / 3}");
                }
                if (barList.Count > 0)
                {
                    var bm4 = new Mesh { indexFormat = IndexFormat.UInt32 };
                    bm4.CombineMeshes(barList.ToArray(), true, true);
                    bm4.RecalculateBounds();
                    AssetDatabase.CreateAsset(bm4, MeshDir + "/Env_Barrier.asset");
                    Debug.Log($"[GhostLap] Env_Barrier: {barList.Count} parts, tris {bm4.triangles.Length / 3}");
                }

                // wire the material for the scene builder
                var arrMat = new Material(Shader.Find("GhostLap/TexArrayUnlit"));
                arrMat.SetTexture("_Arr", arr);
                arrMat.SetFloat("_Boost", 1.35f);
                AssetDatabase.CreateAsset(arrMat, MatDir + "/Env_TexArray.mat");
            }
            finally { DestroyImmediate(go); }
            AssetDatabase.SaveAssets();
        }

        static CombineInstance CI(Mesh m) => new CombineInstance { mesh = m, transform = Matrix4x4.identity };

        [MenuItem("GhostLap/03c Build VC Env")]
        public static void BuildVcEnv()
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(EnvVcFbx);
            if (prefab == null) { Debug.LogError("[GhostLap] vc env fbx not imported: " + EnvVcFbx); return; }
            var jsonPath = "Assets/_Project/Data/Raw/env_materials.json";
            if (!File.Exists(jsonPath)) { Debug.LogError("[GhostLap] env_materials.json missing"); return; }
            var slotBarriers = new List<bool>();
            var arr = Newtonsoft.Json.Linq.JArray.Parse(File.ReadAllText(jsonPath));
            foreach (var tok in arr) slotBarriers.Add((bool)tok["is_barrier"]);

            var go = (GameObject)PrefabUtility.InstantiatePrefab(prefab);
            try
            {
                var vcList = new List<CombineInstance>();
                var barList = new List<CombineInstance>();
                foreach (var mf in go.GetComponentsInChildren<MeshFilter>(true))
                {
                    var r = mf.GetComponent<MeshRenderer>();
                    if (r == null || mf.sharedMesh == null) continue;
                    var allV = mf.sharedMesh.vertices;
                    var shared = r.sharedMaterials;
                    for (int s = 0; s < mf.sharedMesh.subMeshCount && s < shared.Length; s++)
                    {
                        bool isBarrier = shared[s] != null && s < slotBarriers.Count && slotBarriers[s];
                        var sub = ExtractSubmesh(mf.sharedMesh, s, allV, null);
                        (isBarrier ? barList : vcList).Add(new CombineInstance { mesh = sub, transform = mf.transform.localToWorldMatrix });
                    }
                }
                EnsureDir(MeshDir);
                var vcMesh = new Mesh { indexFormat = IndexFormat.UInt32 };
                vcMesh.CombineMeshes(vcList.ToArray(), true, true);
                vcMesh.RecalculateBounds();
                AssetDatabase.CreateAsset(vcMesh, MeshDir + "/Env_VC.asset");
                Debug.Log($"[GhostLap] Env_VC: {vcList.Count} parts, tris {vcMesh.triangles.Length / 3}, bounds {vcMesh.bounds.size}");
                if (barList.Count > 0)
                {
                    var barMesh = new Mesh { indexFormat = IndexFormat.UInt32 };
                    barMesh.CombineMeshes(barList.ToArray(), true, true);
                    barMesh.RecalculateBounds();
                    AssetDatabase.CreateAsset(barMesh, MeshDir + "/Env_Barrier.asset");
                    Debug.Log($"[GhostLap] Env_Barrier: {barList.Count} parts, tris {barMesh.triangles.Length / 3}");
                }
            }
            finally { DestroyImmediate(go); }
            AssetDatabase.SaveAssets();
        }

        // ---------- 03d Atlas env (original textures packed) ----------
        // ---------- 03d Atlas env (original textures, hybrid: atlas for 0..1 UVs, avg-color for tiled) ----------
        static Color AvgTexColor(Texture2D t)
        {
            try
            {
                var px = t.GetPixels(3);   // small mip — cheap average
                if (px.Length == 0) return new Color(0.7f, 0.7f, 0.7f);
                float r = 0, g = 0, b = 0;
                foreach (var c in px) { r += c.r; g += c.g; b += c.b; }
                return new Color(Mathf.Min(1f, r / px.Length * 1.35f + 0.06f),
                                 Mathf.Min(1f, g / px.Length * 1.35f + 0.06f),
                                 Mathf.Min(1f, b / px.Length * 1.35f + 0.06f), 1f);
            }
            catch { return new Color(0.7f, 0.7f, 0.7f, 1f); }
        }

        [MenuItem("GhostLap/03d Build Atlas Env")]
        public static void BuildAtlasEnv()
        {
            Debug.Log("[GhostLap] 03d v3 (hybrid atlas+vc)");
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(EnvTex2Fbx);
            if (prefab == null) { Debug.LogError("[GhostLap] textured2 env fbx not imported: " + EnvTex2Fbx); return; }

            var go = (GameObject)PrefabUtility.InstantiatePrefab(prefab);
            try
            {
                // 1) collect distinct textures + route each submesh to its bucket
                var texList = new List<Texture2D>();
                var texKey = new Dictionary<long, int>();
                var groups = new List<List<CombineInstance>>();    // per texture: atlas-bound submeshes
                var vcList = new List<CombineInstance>();          // tiled-UV submeshes → vertex colour
                var barList = new List<CombineInstance>();         // barrier submeshes → flat yellow
                var jsonPath = "Assets/_Project/Data/Raw/env_materials.json";
                var slotBarriers = new List<bool>();
                if (File.Exists(jsonPath))
                    foreach (var tok in Newtonsoft.Json.Linq.JArray.Parse(File.ReadAllText(jsonPath)))
                        slotBarriers.Add((bool)tok["is_barrier"]);

                foreach (var mf in go.GetComponentsInChildren<MeshFilter>(true))
                {
                    var r = mf.GetComponent<MeshRenderer>();
                    if (r == null || mf.sharedMesh == null) continue;
                    var shared = r.sharedMaterials;
                    var allUv = mf.sharedMesh.uv;
                    for (int s = 0; s < mf.sharedMesh.subMeshCount && s < shared.Length; s++)
                    {
                        var mat = shared[s];
                        bool isBarrier = mat != null && s < slotBarriers.Count && slotBarriers[s];
                        var tex = mat != null ? mat.mainTexture as Texture2D : null;

                        // measure UV span of this submesh (tiled materials span > 1 tile)
                        float uMin = 1e9f, uMax = -1e9f, vMin = 1e9f, vMax = -1e9f;
                        var tris = mf.sharedMesh.GetTriangles(s);
                        bool uvOk = allUv != null && allUv.Length == mf.sharedMesh.vertexCount;
                        if (uvOk)
                            foreach (var idx in tris)
                            {
                                var uv = allUv[idx];
                                uMin = Mathf.Min(uMin, uv.x); uMax = Mathf.Max(uMax, uv.x);
                                vMin = Mathf.Min(vMin, uv.y); vMax = Mathf.Max(vMax, uv.y);
                            }
                        float spanU = uMax - uMin, spanV = vMax - vMin;
                        bool tiled = uvOk && (spanU > 1.05f || spanV > 1.05f);

                        if (isBarrier)
                        {
                            var subB = ExtractSubmesh(mf.sharedMesh, s, null, null);
                            barList.Add(new CombineInstance { mesh = subB, transform = mf.transform.localToWorldMatrix });
                            continue;
                        }
                        if (tex == null || !uvOk || tiled)
                        {
                            // vertex-colour bucket with the material's average texture colour
                            var subV = ExtractSubmesh(mf.sharedMesh, s, null, null);
                            var col = tex != null ? AvgTexColor(tex) : new Color(0.7f, 0.7f, 0.7f, 1f);
                            PaintVertexColor(subV, col);
                            vcList.Add(new CombineInstance { mesh = subV, transform = mf.transform.localToWorldMatrix });
                            continue;
                        }
                        // atlas-bound: texture with sane 0..1 UVs
                        long key = tex.GetInstanceID();
                        int gi;
                        if (!texKey.TryGetValue(key, out gi))
                        {
                            texList.Add(tex);
                            gi = texList.Count - 1;
                            texKey[key] = gi;
                            groups.Add(new List<CombineInstance>());
                        }
                        var subA = ExtractSubmesh(mf.sharedMesh, s, null, null);
                        groups[gi].Add(new CombineInstance { mesh = subA, transform = mf.transform.localToWorldMatrix });
                    }
                }
                Debug.Log($"[GhostLap] atlas textures={texList.Count}, vc parts={vcList.Count}, barrier parts={barList.Count}");

                // 2) readability for PackTextures
                foreach (var t in texList)
                {
                    var path = AssetDatabase.GetAssetPath(t);
                    if (string.IsNullOrEmpty(path)) continue;
                    var ti = (TextureImporter)AssetImporter.GetAtPath(path);
                    if (ti != null && !ti.isReadable) { ti.isReadable = true; ti.SaveAndReimport(); }
                }

                // 3) pack atlases (chunks of 224 per 4096 atlas) and remap+combine
                int chunk = 224;
                int atlasCount = Mathf.CeilToInt(texList.Count / (float)chunk);
                EnsureDir(MeshDir);
                for (int a = 0; a < atlasCount; a++)
                {
                    int start = a * chunk;
                    int count = Mathf.Min(chunk, texList.Count - start);
                    var chunkTex = texList.GetRange(start, count).ToArray();
                    var atlas = new Texture2D(4096, 4096, TextureFormat.RGBA32, true);
                    var rects = atlas.PackTextures(chunkTex, 2, 4096);
                    atlas.Apply(false, false);
                    byte[] png = atlas.EncodeToPNG();
                    string apath = TrackDir + $"/guia_atlas_{a}.png";
                    File.WriteAllBytes(apath, png);
                    AssetDatabase.ImportAsset(apath);
                    var ti = (TextureImporter)AssetImporter.GetAtPath(apath);
                    ti.maxTextureSize = 4096;
                    ti.SaveAndReimport();

                    // remap ALL of this atlas chunk's submesh UVs (wrap into [0,1) then scale into their rects)
                    int gstart = a * chunk;
                    int gcount = Mathf.Min(chunk, groups.Count - gstart);
                    var cis = new List<CombineInstance>();
                    for (int g = gstart; g < gstart + gcount; g++)
                        cis.AddRange(groups[g].ToArray());
                    // per-group rect assignment: group g ↔ chunkTex[g - gstart] ↔ rects[g - gstart]
                    for (int g = gstart; g < gstart + gcount; g++)
                    {
                        var rect = rects[g - gstart];
                        foreach (var c in groups[g])
                        {
                            var m = c.mesh;
                            var uvs = new List<Vector2>();
                            m.GetUVs(0, uvs);
                            for (int i = 0; i < uvs.Count; i++)
                            {
                                float u = uvs[i].x - Mathf.Floor(uvs[i].x);
                                float v = uvs[i].y - Mathf.Floor(uvs[i].y);
                                uvs[i] = new Vector2(rect.x + u * rect.width, rect.y + v * rect.height);
                            }
                            m.SetUVs(0, uvs);
                        }
                    }
                    var combined = new Mesh { indexFormat = IndexFormat.UInt32 };
                    combined.CombineMeshes(cis.ToArray(), true, true);
                    combined.RecalculateBounds();
                    AssetDatabase.CreateAsset(combined, MeshDir + $"/Env_Atlas{a}.asset");
                    Debug.Log($"[GhostLap] Env_Atlas{a}: {combined.triangles.Length / 3} tris from {gcount} textures");
                }
                if (vcList.Count > 0)
                {
                    var vcm = new Mesh { indexFormat = IndexFormat.UInt32 };
                    vcm.CombineMeshes(vcList.ToArray(), true, true);
                    vcm.RecalculateBounds();
                    AssetDatabase.CreateAsset(vcm, MeshDir + "/Env_VCGrey.asset");
                    Debug.Log($"[GhostLap] Env_VC: {vcList.Count} parts, tris {vcm.triangles.Length / 3}");
                }
                if (barList.Count > 0)
                {
                    var bm3 = new Mesh { indexFormat = IndexFormat.UInt32 };
                    bm3.CombineMeshes(barList.ToArray(), true, true);
                    bm3.RecalculateBounds();
                    AssetDatabase.CreateAsset(bm3, MeshDir + "/Env_Barrier.asset");
                    Debug.Log($"[GhostLap] Env_Barrier: {barList.Count} parts, tris {bm3.triangles.Length / 3}");
                }
            }
            finally { DestroyImmediate(go); }
            AssetDatabase.SaveAssets();
        }

        static void PaintVertexColor(Mesh m, Color c)
        {
            int n = m.vertexCount;
            var cols = new Color[n];
            for (int i = 0; i < n; i++) cols[i] = c;
            m.SetColors(cols);
        }

        // ---------- 03f SMC combined env (user's Material-Combiner result) ----------
        [MenuItem("GhostLap/03f Build Combined Env")]
        public static void BuildCombinedEnv()
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(EnvCombinedFbx);
            if (prefab == null) { Debug.LogError("[GhostLap] combined env fbx not imported: " + EnvCombinedFbx); return; }

            var go = (GameObject)PrefabUtility.InstantiatePrefab(prefab);
            try
            {
                // bake the FIRST mesh through its node transform (x100 fileScale compensation + axis fix)
                var mf = go.GetComponentInChildren<MeshFilter>(true);
                if (mf == null || mf.sharedMesh == null) { Debug.LogError("[GhostLap] no mesh in combined fbx"); return; }
                var src = mf.sharedMesh;
                var l2w = mf.transform.localToWorldMatrix;
                var baked = new Mesh { indexFormat = IndexFormat.UInt32 };
                baked.vertices = src.vertices.Select(v => l2w.MultiplyPoint3x4(v)).ToArray();
                var nrm = src.normals;
                if (nrm != null && nrm.Length == src.vertexCount)
                    baked.normals = nrm.Select(n => l2w.MultiplyVector(n).normalized).ToArray();
                baked.uv = src.uv;
                baked.triangles = src.triangles;
                baked.RecalculateBounds();
                EnsureDir(MeshDir);
                AssetDatabase.CreateAsset(baked, MeshDir + "/Env_Combined.asset");
                Debug.Log($"[GhostLap] Env_Combined: tris {baked.triangles.Length / 3}, bounds {baked.bounds.size}, center {baked.bounds.center}");
            }
            finally { DestroyImmediate(go); }
            AssetDatabase.SaveAssets();
        }

        // ---------- 03g Direct textured env (original model, original 751 materials) ----------
        [MenuItem("GhostLap/03g Build Direct Env")]
        public static void BuildDirectEnv()
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(EnvTex2Fbx);
            if (prefab == null) { Debug.LogError("[GhostLap] textured2 env fbx not imported: " + EnvTex2Fbx); return; }
            // nothing to build — the scene builder instantiates the FBX prefab DIRECTLY,
            // keeping all 751 original materials + textures (1 material = 1 texture, tiled UVs intact)
            Debug.Log("[GhostLap] direct env: use prefab as-is (751 materials, tiled UVs intact)");
        }

        // ---------- 03 Env buckets ----------
        [MenuItem("GhostLap/03 Build Env Buckets")]
        public static void BuildEnvBuckets()
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(EnvFbx);
            if (prefab == null) { Debug.LogError("[GhostLap] env fbx not imported yet: " + EnvFbx); return; }
            var go = (GameObject)PrefabUtility.InstantiatePrefab(prefab);
            try
            {
                // NOTE: keep the prefab's own node transforms — they carry the fileScale compensation (×100)
                // and the FBX axis conversion. localToWorldMatrix already maps verts to real-meter Unity space.
                var buckets = new Dictionary<string, List<CombineInstance>>();
                var mats = new Dictionary<string, Material>();
                foreach (var mf in go.GetComponentsInChildren<MeshFilter>(true))
                {
                    var r = mf.GetComponent<MeshRenderer>();
                    if (r == null || mf.sharedMesh == null) continue;
                    var allV = mf.sharedMesh.vertices;      // copy once per mesh
                    var allUv = mf.sharedMesh.uv;
                    var shared = r.sharedMaterials;
                    for (int s = 0; s < mf.sharedMesh.subMeshCount && s < shared.Length; s++)
                    {
                        string bucket = BucketOf(shared[s] != null ? shared[s].name : "mat");
                        if (!buckets.TryGetValue(bucket, out var list)) { list = new List<CombineInstance>(); buckets[bucket] = list; }
                        var sub = ExtractSubmesh(mf.sharedMesh, s, allV, allUv);
                        buckets[bucket].Add(new CombineInstance { mesh = sub, transform = mf.transform.localToWorldMatrix });
                    }
                }
                EnsureDir(MeshDir); EnsureDir(MatDir);
                foreach (var kv in buckets)
                {
                    var mesh = new Mesh();
                    mesh.indexFormat = IndexFormat.UInt32;
                    // merge=true → single submesh per bucket; a renderer with one material renders ALL of it
                    mesh.CombineMeshes(kv.Value.ToArray(), true, true);
                    mesh.RecalculateBounds();
                    string mp = $"{MeshDir}/Env_{kv.Key}.asset";
                    AssetDatabase.CreateAsset(mesh, mp);
                    var mat = new Material(Shader.Find("Unlit/Color"));
                    mat.name = "Env_" + kv.Key;
                    mat.color = BucketColor(kv.Key);
                    string cp = $"{MatDir}/Env_{kv.Key}.mat";
                    AssetDatabase.CreateAsset(mat, cp);
                    mats[kv.Key] = mat;
                    Debug.Log($"[GhostLap] env bucket {kv.Key}: {kv.Value.Count} parts, tris {mesh.triangles.Length / 3}");
                }
                Debug.Log("[GhostLap] env buckets done: " + string.Join(",", buckets.Keys));
            }
            finally { DestroyImmediate(go); }
            AssetDatabase.SaveAssets();
        }

        static string BucketOf(string matName)
        {
            string n = matName.ToLower();
            if (n.Contains("road") || n.Contains("kerb") || n.Contains("curb")) return "Road";
            if (n.Contains("barrier") || n.Contains("fence") || n.Contains("wall") || n.Contains("armco")) return "Barrier";
            if (n.Contains("grass") || n.Contains("hill") || n.Contains("ground") || n.Contains("terrain") || n.Contains("sand") || n.Contains("tree") || n.Contains("water")) return "Terrain";
            return "Buildings";
        }

        static Color BucketColor(string b)
        {
            switch (b)
            {
                case "Road": return new Color(0.10f, 0.10f, 0.11f);
                case "Barrier": return new Color(1.00f, 0.84f, 0.15f);   // Guia yellow
                case "Terrain": return new Color(0.30f, 0.38f, 0.30f);
                default: return new Color(0.55f, 0.54f, 0.52f);
            }
        }

        static Mesh ExtractSubmesh(Mesh src, int sub, Vector3[] allV = null, Vector2[] allUv = null)
        {
            if (allV == null || allV.Length != src.vertexCount) allV = src.vertices;
            if (allUv == null || allUv.Length != src.vertexCount) allUv = src.uv;
            var allC = src.colors;   // vertex colors (may be empty)
            int[] tris = src.GetTriangles(sub);
            var used = new HashSet<int>(tris);
            var map = new Dictionary<int, int>(used.Count);
            var verts = new List<Vector3>(used.Count);
            var uvs = new List<Vector2>(used.Count);
            var cols = (allC != null && allC.Length == src.vertexCount) ? new List<Color>(used.Count) : null;
            foreach (int idx in used)
            {
                map[idx] = verts.Count;
                verts.Add(allV[idx]);
                uvs.Add(allUv != null && allUv.Length == src.vertexCount ? allUv[idx] : Vector2.zero);
                if (cols != null) cols.Add(allC[idx]);
            }
            var mapped = new int[tris.Length];
            for (int i = 0; i < tris.Length; i++) mapped[i] = map[tris[i]];
            var m = new Mesh { indexFormat = IndexFormat.UInt32 };
            m.SetVertices(verts);
            m.SetUVs(0, uvs);
            if (cols != null && cols.Count > 0) m.SetColors(cols);
            m.SetTriangles(mapped, 0);
            return m;
        }

        // ---------- 04 Bake elevation ----------
        [MenuItem("GhostLap/04 Bake Centerline Elevation")]
        public static void BakeElevation()
        {
            // AC points already carry road elevation; a fresh raycast would re-introduce noise.
            if (!_forceFbxPipeline && HasAcCenterline())
            {
                Debug.LogWarning("[GhostLap] AC centerline detected — skip 04 Bake Centerline Elevation (AC Y is already road elevation; use 01b to force the FBX pipeline)");
                return;
            }
            var track = AssetDatabase.LoadAssetAtPath<TrackCenterline>(CenterlineAsset);
            if (track == null) { Debug.LogError("[GhostLap] run 01 first"); return; }
            var go = new GameObject("GhostLap_ElevBake_Temp");
            int added = 0;
            foreach (var kv in new[] { "Env_Combined", "Env_TexArray", "Env_VCGrey" })
            {
                var mesh = AssetDatabase.LoadAssetAtPath<Mesh>($"{MeshDir}/{kv}.asset");
                if (mesh == null) continue;   // add EVERY available env mesh as a raycast target
                var child = new GameObject(kv);
                child.transform.SetParent(go.transform, false);   // bucket meshes are already real-meter Unity frame
                var mf = child.AddComponent<MeshFilter>(); mf.sharedMesh = mesh;
                var mc = child.AddComponent<MeshCollider>(); mc.sharedMesh = mesh;
                added++;
            }
            if (added == 0) { Debug.LogError("[GhostLap] no env bucket meshes — run 03 first"); DestroyImmediate(go); return; }
            Physics.SyncTransforms();
            int resolved = 0;
            var pts = track.points;
            for (int i = 0; i < pts.Length; i++)
            {
                var origin = pts[i] + Vector3.up * 320f;
                if (Physics.Raycast(origin, Vector3.down, out var hit, 620f, ~0, QueryTriggerInteraction.Ignore))
                {
                    pts[i].y = hit.point.y + 0.03f;
                    resolved++;
                }
            }
            track.points = pts;
            EditorUtility.SetDirty(track);
            AssetDatabase.SaveAssets();
            DestroyImmediate(go);
            Debug.Log($"[GhostLap] elevation baked: {resolved}/{pts.Length} points resolved; Y range {MinY(pts):F1}..{MaxY(pts):F1} m");
        }

        static float MinY(Vector3[] p) { float m = float.MaxValue; foreach (var q in p) m = Mathf.Min(m, q.y); return m; }
        static float MaxY(Vector3[] p) { float m = float.MinValue; foreach (var q in p) m = Mathf.Max(m, q.y); return m; }

        // ---------- 05 Neon ribbons ----------
        enum RibbonSide { Center, Left, Right }

        [MenuItem("GhostLap/05 Build Neon Ribbons")]
        public static void BuildRibbons()
        {
            var track = AssetDatabase.LoadAssetAtPath<TrackCenterline>(CenterlineAsset);
            if (track == null) { Debug.LogError("[GhostLap] run 01 first"); return; }
            if (track.points == null || track.points.Length < 2) { Debug.LogError("[GhostLap] centerline has < 2 points"); return; }
            EnsureDir(MeshDir);
            SaveRibbon("NeonCenterline", track, RibbonSide.Center, 0.7f, 0.08f);
            SaveRibbon("NeonEdgeLeft", track, RibbonSide.Left, 0.18f, 0.08f);
            SaveRibbon("NeonEdgeRight", track, RibbonSide.Right, 0.18f, 0.08f);
            SaveGate(track);
            // sign check for the main agent: left/right widths must not be swapped
            LogWidths("s=0", track, 0f);
            LogWidths("s=totalLength*0.5", track, track.totalLength * 0.5f);
            if (track.cornerIndices != null && track.cornerIndices.Length > 2)
                LogWidths("Lisboa", track, track.ArcAt(track.cornerIndices[2]));
            Debug.Log("[GhostLap] neon ribbons saved");
        }

        static void LogWidths(string label, TrackCenterline track, float s)
        {
            track.SampleWidths(s, out float wl, out float wr);
            Debug.Log($"[GhostLap] widths {label} (s={s:F1} m): wallLeft {wl:F2} m, wallRight {wr:F2} m");
        }

        /// <summary>TWO-STRIP ribbon along the centerline (Center) or along a barrier line at the
        /// interpolated wall distance (Left = -side, Right = +side, side = cross(up, tangent) = travel right).
        /// Asset name / UVs / triangle topology / UInt32 index format unchanged from the fixed-offset version.</summary>
        static void SaveRibbon(string name, TrackCenterline track, RibbonSide sideKind, float halfWidth, float lift)
        {
            int n = track.points.Length;
            var verts = new Vector3[(n + 1) * 2];
            var uvs = new Vector2[(n + 1) * 2];
            var tris = new int[n * 6];
            for (int i = 0; i <= n; i++)
            {
                int idx = i % n;
                float s = track.ArcAt(idx);
                var p = track.points[idx];
                var t = track.GetTangent(s);
                var side = Vector3.Cross(Vector3.up, t).normalized;           // travel-direction RIGHT
                track.SampleWidths(s, out float wl, out float wr);            // 4.5/4.5 when arrays absent
                Vector3 center = p + Vector3.up * lift;
                if (sideKind == RibbonSide.Left) center -= side * wl;         // left barrier line
                else if (sideKind == RibbonSide.Right) center += side * wr;   // right barrier line
                verts[2 * i] = center - side * halfWidth;
                verts[2 * i + 1] = center + side * halfWidth;
                uvs[2 * i] = new Vector2(0f, (float)i / n);
                uvs[2 * i + 1] = new Vector2(1f, (float)i / n);
                if (i < n)
                {
                    int b = 2 * i;
                    tris[6 * i] = b; tris[6 * i + 1] = b + 2; tris[6 * i + 2] = b + 1;
                    tris[6 * i + 3] = b + 1; tris[6 * i + 4] = b + 2; tris[6 * i + 5] = b + 3;
                }
            }
            var path = $"{MeshDir}/{name}.asset";
            var mesh = AssetDatabase.LoadAssetAtPath<Mesh>(path);
            if (mesh != null)
            {
                // In-place update: the scene's MeshFilters already point at this object. Recreating
                // the asset would null them (NeonCenterline/EdgeLeft/EdgeRight/StartGate).
                mesh.Clear();
                mesh.indexFormat = IndexFormat.UInt32;
                mesh.SetVertices(new List<Vector3>(verts));
                mesh.SetUVs(0, new List<Vector2>(uvs));
                mesh.SetTriangles(new List<int>(tris), 0);
                mesh.RecalculateBounds();
                EditorUtility.SetDirty(mesh);
                AssetDatabase.SaveAssets();
            }
            else
            {
                mesh = new Mesh { indexFormat = IndexFormat.UInt32 };
                mesh.SetVertices(new List<Vector3>(verts));
                mesh.SetUVs(0, new List<Vector2>(uvs));
                mesh.SetTriangles(new List<int>(tris), 0);
                mesh.RecalculateBounds();
                AssetDatabase.CreateAsset(mesh, path);
            }
        }

        static void SaveGate(TrackCenterline track)
        {
            int n = track.points.Length;
            int sf = Mathf.Clamp(track.startFinishIndex, 0, n - 1);
            var p = track.points[sf];
            var t = track.GetTangent(track.ArcAt(sf));
            var side = Vector3.Cross(Vector3.up, t).normalized;
            // width at the line + 0.5 m clearance per side; without width data keep the old fixed ±5 m
            // (SampleWidths' 4.5 m fallback + 0.5 m margin equals 5 m anyway).
            float wl = 5f, wr = 5f;
            bool hasWidths = track.wallLeft != null && track.wallRight != null
                             && track.wallLeft.Length == n && track.wallRight.Length == n
                             && track.totalLength > 0f;
            if (hasWidths)
            {
                track.SampleWidths(track.ArcAt(sf), out wl, out wr);
                wl = Mathf.Max(0f, wl) + 0.5f;
                wr = Mathf.Max(0f, wr) + 0.5f;
            }
            var verts = new List<Vector3>
            {
                p - side * wl + Vector3.up * 0.24f, p + side * wr + Vector3.up * 0.24f,
                p + t * 1.0f - side * wl + Vector3.up * 0.24f, p + t * 1.0f + side * wr + Vector3.up * 0.24f
            };
            var gatePath = $"{MeshDir}/NeonStartGate.asset";
            var gate = AssetDatabase.LoadAssetAtPath<Mesh>(gatePath);
            if (gate != null)
            {
                gate.Clear();
                gate.SetVertices(verts);
                gate.SetTriangles(new[] { 0, 2, 1, 1, 2, 3 }, 0);
                gate.RecalculateBounds();
                EditorUtility.SetDirty(gate);
                AssetDatabase.SaveAssets();
            }
            else
            {
                gate = new Mesh();
                gate.SetVertices(verts);
                gate.SetTriangles(new[] { 0, 2, 1, 1, 2, 3 }, 0);
                AssetDatabase.CreateAsset(gate, gatePath);
            }
        }

        // ---------- 06 Car mesh ----------
        [MenuItem("GhostLap/06 Build Car Mesh")]
        public static void BuildCarMesh()
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(CarFbx);
            if (prefab == null) { Debug.LogError("[GhostLap] car fbx not imported: " + CarFbx); return; }
            var go = (GameObject)PrefabUtility.InstantiatePrefab(prefab);
            try
            {
                // keep prefab node transforms (fileScale compensation + axis conversion baked in matrices)
                var list = new List<CombineInstance>();
                foreach (var mf in go.GetComponentsInChildren<MeshFilter>(true))
                {
                    if (mf.sharedMesh == null) continue;
                    var allV = mf.sharedMesh.vertices;
                    var allUv = mf.sharedMesh.uv;
                    for (int s = 0; s < mf.sharedMesh.subMeshCount; s++)
                    {
                        var sub = ExtractSubmesh(mf.sharedMesh, s, allV, allUv);
                        list.Add(new CombineInstance { mesh = sub, transform = mf.transform.localToWorldMatrix });
                    }
                }
                var mesh = new Mesh { indexFormat = IndexFormat.UInt32 };
                mesh.CombineMeshes(list.ToArray(), true, true);   // single submesh → single hologram material covers all
                mesh.RecalculateBounds();
                EnsureDir(MeshDir);
                AssetDatabase.CreateAsset(mesh, MeshDir + "/Car_Mesh.asset");
                Debug.Log($"[GhostLap] car mesh combined: {list.Count} parts, tris {mesh.triangles.Length / 3}, bounds {mesh.bounds.size}");
            }
            finally { DestroyImmediate(go); }
            AssetDatabase.SaveAssets();
        }

        // ---------- utils ----------
        static void DestroyImmediate(Object o) => Object.DestroyImmediate(o);

        static T LoadOrCreateSO<T>(string path) where T : ScriptableObject
        {
            var so = AssetDatabase.LoadAssetAtPath<T>(path);
            if (so == null) { so = ScriptableObject.CreateInstance<T>(); AssetDatabase.CreateAsset(so, path); }
            return so;
        }

        static void EnsureDir(string dir)
        {
            if (!AssetDatabase.IsValidFolder(dir))
            {
                string parent = Path.GetDirectoryName(dir)?.Replace('\\', '/');
                EnsureDir(parent);
                AssetDatabase.CreateFolder(parent, Path.GetFileName(dir));
            }
        }
    }
}
