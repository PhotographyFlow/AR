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
        public const string CarFbx = "Assets/_Project/Art/Cars/Schumacher.fbx";
        public const string CarFbxHakkinen = "Assets/_Project/Art/Cars/Hakkinen.fbx";
        public const string CenterlineAsset = DataDir + "/TrackCenterline.asset";
        public const string TelemetryAsset = DataDir + "/TelemetryClip.asset";

        // ---------- 00a Import scales ----------
        /// <summary>Asset-mesh verts are baked at fileScale 0.01; FBX node transforms compensate ×100 in scene.
        /// When reading asset meshes directly, multiply by this to reach real meters.</summary>
        public const float AssetToMeters = 100f;

        [MenuItem("GhostLap/00a Fix FBX Import Scales")]
        public static void EnsureImportScales()
        {
            // The original default (useFileScale=true, globalScale=1) yields exact real-meter scene sizes
            // (verified: env scene footprint 2143m). Restore it everywhere.
            foreach (var path in new[] { RoadFbx, EnvFbx, CarFbx, CarFbxHakkinen })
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
        [MenuItem("GhostLap/01 Build Track Data")]
        public static void BuildTrackData()
        {
            var roadMesh = FindRoadMesh();
            if (roadMesh == null) { Debug.LogError("[GhostLap] road mesh not found in " + RoadFbx); return; }
            var centers = ExtractCenterline(roadMesh, out float rawLen);
            Debug.Log($"[GhostLap] road centerline: {centers.Count} sections, raw length {rawLen:F1} m");

            var pts = ResampleClosed(centers, 700);
            NormalizeDirection(pts);
            var curv = ComputeCurvature(pts, out float total);
            int sf = FindStartFinish(curv, pts.ToArray());
            var cornerIdx = DetectCorners(curv, sf, total / pts.Count);

            var so = LoadOrCreateSO<TrackCenterline>(CenterlineAsset);
            so.points = pts.ToArray();
            so.curvature = curv;
            so.totalLength = total;
            so.startFinishIndex = sf;
            so.cornerIndices = cornerIdx;
            so.cornerIds = CanonicalCornerIds();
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

        static float[] ComputeCurvature(List<Vector3> pts, out float total)
        {
            int n = pts.Count;
            var k = new float[n];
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
                foreach (int c in chosen) { int d = Mathf.Abs(((p.idx - c + n) % n)); if (Mathf.Min(d, n - d) < 14) { near = true; break; } }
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

        // ---------- 02 Telemetry ----------
        [MenuItem("GhostLap/02 Build Telemetry Clip")]
        public static void BuildTelemetry()
        {
            var track = AssetDatabase.LoadAssetAtPath<TrackCenterline>(CenterlineAsset);
            if (track == null) { Debug.LogError("[GhostLap] run 01 first"); return; }
            // 1990 Macau F3: Häkkinen pole 2:20.88, fastest lap 2:20.81 → calibrate to 140.81 s
            var clip = TelemetryBuilder.Build(track, 140.81f);
            AssetDatabase.CreateAsset(clip, TelemetryAsset);
            float vmax = 0f, vmin = float.MaxValue;
            foreach (float v in clip.v) { vmax = Mathf.Max(vmax, v); vmin = Mathf.Min(vmin, v); }
            Debug.Log($"[GhostLap] TelemetryClip saved: lap {clip.lapTime:F2}s  vMax {vmax * 3.6f:F0} km/h  vMin {vmin * 3.6f:F0} km/h");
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
            int[] tris = src.GetTriangles(sub);
            var used = new HashSet<int>(tris);
            var map = new Dictionary<int, int>(used.Count);
            var verts = new List<Vector3>(used.Count);
            var uvs = new List<Vector2>(used.Count);
            foreach (int idx in used)
            {
                map[idx] = verts.Count;
                verts.Add(allV[idx]);
                uvs.Add(allUv != null && allUv.Length == src.vertexCount ? allUv[idx] : Vector2.zero);
            }
            var mapped = new int[tris.Length];
            for (int i = 0; i < tris.Length; i++) mapped[i] = map[tris[i]];
            var m = new Mesh { indexFormat = IndexFormat.UInt32 };
            m.SetVertices(verts);
            m.SetUVs(0, uvs);
            m.SetTriangles(mapped, 0);
            return m;
        }

        // ---------- 04 Bake elevation ----------
        [MenuItem("GhostLap/04 Bake Centerline Elevation")]
        public static void BakeElevation()
        {
            var track = AssetDatabase.LoadAssetAtPath<TrackCenterline>(CenterlineAsset);
            if (track == null) { Debug.LogError("[GhostLap] run 01 first"); return; }
            var go = new GameObject("GhostLap_ElevBake_Temp");
            int added = 0;
            foreach (var kv in new[] { "Env_Road", "Env_Terrain", "Env_Buildings", "Env_Barrier" })
            {
                var mesh = AssetDatabase.LoadAssetAtPath<Mesh>($"{MeshDir}/{kv}.asset");
                if (mesh == null) continue;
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
        [MenuItem("GhostLap/05 Build Neon Ribbons")]
        public static void BuildRibbons()
        {
            var track = AssetDatabase.LoadAssetAtPath<TrackCenterline>(CenterlineAsset);
            if (track == null) { Debug.LogError("[GhostLap] run 01 first"); return; }
            EnsureDir(MeshDir);
            SaveRibbon("NeonCenterline", track, 0.7f, 0.22f);
            SaveRibbon("NeonEdgeLeft", track, 0.18f, 0.20f, 4.4f);
            SaveRibbon("NeonEdgeRight", track, 0.18f, 0.20f, -4.4f);
            SaveGate(track);
            Debug.Log("[GhostLap] neon ribbons saved");
        }

        static void SaveRibbon(string name, TrackCenterline track, float halfWidth, float lift, float sideOffset = 0f)
        {
            int n = track.points.Length;
            var verts = new Vector3[(n + 1) * 2];
            var uvs = new Vector2[(n + 1) * 2];
            var tris = new int[n * 6];
            for (int i = 0; i <= n; i++)
            {
                var p = track.points[i % n];
                var t = track.GetTangent(track.ArcAt(i % n));
                var side = Vector3.Cross(Vector3.up, t).normalized * (sideOffset == 0f ? 1f : 1f);
                Vector3 center = p + side * sideOffset + Vector3.up * lift;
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
            var mesh = new Mesh { indexFormat = IndexFormat.UInt32 };
            mesh.SetVertices(new List<Vector3>(verts));
            mesh.SetUVs(0, new List<Vector2>(uvs));
            mesh.SetTriangles(new List<int>(tris), 0);
            mesh.RecalculateBounds();
            AssetDatabase.CreateAsset(mesh, $"{MeshDir}/{name}.asset");
        }

        static void SaveGate(TrackCenterline track)
        {
            var p = track.points[track.startFinishIndex];
            var t = track.GetTangent(track.ArcAt(track.startFinishIndex));
            var side = Vector3.Cross(Vector3.up, t).normalized;
            var verts = new List<Vector3>
            {
                p - side * 5f + Vector3.up * 0.24f, p + side * 5f + Vector3.up * 0.24f,
                p + t * 1.0f - side * 5f + Vector3.up * 0.24f, p + t * 1.0f + side * 5f + Vector3.up * 0.24f
            };
            var mesh = new Mesh();
            mesh.SetVertices(verts);
            mesh.SetTriangles(new[] { 0, 2, 1, 1, 2, 3 }, 0);
            AssetDatabase.CreateAsset(mesh, $"{MeshDir}/NeonStartGate.asset");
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
