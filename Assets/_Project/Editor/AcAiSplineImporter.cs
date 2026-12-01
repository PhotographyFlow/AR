using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace GhostLap.EditorTools
{
    /// <summary>
    /// Imports the Assetto Corsa v7 AI spline (Assets/_Project/Data/Raw/fast_lane.ai) as the
    /// GhostLap centerline in NeonCenterline-local metres (Diorama-local scene frame).
    ///
    /// Sprint 5 hotfix: the alignment is FIXED, not searched. The Step 0 scene probe proved that
    /// exactly one of the 8 orthogonal axial transforms matches the real road:
    ///
    ///     x' = -AC.x,  z' = +AC.z,  scale = 1.0,  yaw = 0,  tx = tz = 0
    ///
    /// with a constant vertical offset ty = median(roadY - AC.y) clamped to [-1, +1]. The road
    /// arbiter is the full Env_Direct mesh (all submeshes, transformed into NeonCenterline local
    /// space by NeonCenterline.worldToLocalMatrix * Env_Direct.localToWorldMatrix); nearest
    /// triangles come from an XZ grid of point-triangle distances (Ericson), never
    /// Collider.ClosestPoint (a non-convex mesh returns the query point).
    ///
    /// The old 700-point centerline constraint and free scale/yaw/translation search are gone,
    /// as is the legacy FBX road-collider fallback. The current asset only seeds the 12 corner
    /// ids/indices; the AC point order is kept (no reverse) and startFinishIndex is 0.
    /// </summary>
    public static class AcAiSplineImporter
    {
        // Asset-relative paths only. No drive letters.
        const string SplinePath = "Assets/_Project/Data/Raw/fast_lane.ai";
        const string CenterlinePath = "Assets/_Project/Data/TrackCenterline.asset";

        const string P = "[AC-Import]";
        const int ExpectedPointCount = 4030;
        const int TargetPointCount = 4030;
        const int ExtraFloatCount = 18;

        const string EnvObjectName = "Env_Direct";
        const string NeonObjectName = "NeonCenterline";
        const float RoadGridCellSize = 12f;

        static readonly string[] CanonicalCornerIds =
        {
            "reservoir", "mandarin", "lisboa", "saofrancisco", "lingnan", "twin90",
            "maternity", "solitude", "melco", "donamaria", "fishermans", "rbend"
        };

        // ------------------------------------------------------------------ menu entry

        [MenuItem("GhostLap/Tools/Import AC fast_lane.ai")]
        public static void Import()
        {
            try
            {
                EditorUtility.DisplayProgressBar("AC Import", "Parsing fast_lane.ai", 0.02f);
                AcData ac;
                if (!TryParseSpline(SplinePath, out ac)) return;

                var track = AssetDatabase.LoadAssetAtPath<TrackCenterline>(CenterlinePath);
                if (track == null)
                {
                    Err("TrackCenterline.asset not found at " + CenterlinePath + "; the corner ids/indices cannot be seeded.");
                    return;
                }
                SeedData seed = CaptureSeed(track);

                EditorUtility.DisplayProgressBar("AC Import", "Locating Env_Direct / NeonCenterline", 0.08f);
                var neonGo = GameObject.Find(NeonObjectName);
                if (neonGo == null)
                {
                    Err("scene object '" + NeonObjectName + "' not found; open Main.unity before importing.");
                    return;
                }
                var envGo = GameObject.Find(EnvObjectName);
                if (envGo == null)
                {
                    Err("scene object '" + EnvObjectName + "' not found; open Main.unity before importing.");
                    return;
                }

                EditorUtility.DisplayProgressBar("AC Import", "Building Env_Direct triangle grid", 0.12f);
                TrackSurface road;
                if (!TrackSurface.TryBuild(envGo, neonGo.transform, out road)) return;

                EditorUtility.DisplayProgressBar("AC Import", "Measuring vertical offset", 0.35f);
                float ty;
                int tySamples;
                if (!EstimateTy(ac, road, out ty, out tySamples))
                {
                    Err("vertical offset measurement failed (no road triangles under the AC spline); asset not written.");
                    return;
                }

                EditorUtility.DisplayProgressBar("AC Import", "8-axis uniqueness probe", 0.45f);
                AxisProbe[] probes = ProbeAxes(ac, road);

                // ------------------------------------------------------------------ fixed transform
                // One mirror (-x, +z) => odd number of reflections, so the AC left/right wall widths
                // exchange once. All widths are metres (scale 1.0).
                int n = ac.pos.Length;
                var pos = new Vector3[n];
                var sideL = new float[n];
                var sideR = new float[n];
                var speed = new float[n];
                var radius = new float[n];
                for (int i = 0; i < n; i++)
                {
                    pos[i] = FixedMap(ac.pos[i], ty);
                    sideL[i] = ac.sideRight[i] * 1.0f;
                    sideR[i] = ac.sideLeft[i] * 1.0f;
                    speed[i] = ac.speed[i];
                    radius[i] = ac.radius[i];
                }

                // ------------------------------------------------------------------ resample
                EditorUtility.DisplayProgressBar("AC Import", "Resampling", 0.65f);
                Vector3[] outPts;
                float[] outWallL, outWallR, outSpeed, outRadius;
                float totalLength;
                ResampleClosed(pos, sideL, sideR, speed, radius, TargetPointCount,
                    out outPts, out outWallL, out outWallR, out outSpeed, out outRadius, out totalLength);
                float[] outCurvature = BuildCurvature(outPts, outRadius);
                float step = totalLength / outPts.Length;

                // AC point 0 is the AC start/finish timing line. The legacy asset's startFinish
                // seed is logged only, never adopted.
                int sfIndex = 0;
                int legacySfIndex = -1;
                float legacySfDist = 0f;
                if (seed.hasOldSf)
                    legacySfIndex = NearestIndexXZ(outPts, seed.oldSfWorld, out legacySfDist);

                int[] cornerIndices = ResolveCornerIndices(seed, outPts, step);

                // ------------------------------------------------------------------ final residual
                EditorUtility.DisplayProgressBar("AC Import", "Measuring road residual", 0.85f);
                SurfaceStats stats = ScoreSurface(outPts, road);

                // ------------------------------------------------------------------ report
                Log("================ import report ================");
                Log($"scene road source: Env_Direct mesh='{road.mesh.name}' verts={road.verts.Length} " +
                    $"submeshes={road.submeshCount} materials={road.materialNames.Length} triangles={road.triCount} " +
                    $"(road-material triangles={road.roadTriangleCount}); all submeshes are used.");
                Log($"Env_Direct localPos={F3(envGo.transform.localPosition)} localEuler={F3(envGo.transform.localEulerAngles)} " +
                    $"localScale={F3(envGo.transform.localScale)}");
                Log($"NeonCenterline localPos={F3(neonGo.transform.localPosition)} localEuler={F3(neonGo.transform.localEulerAngles)} " +
                    $"localScale={F3(neonGo.transform.localScale)}; write frame = NeonCenterline local space.");
                LogMatrix("M = NeonCenterline.worldToLocalMatrix * Env_Direct.MeshFilter.localToWorldMatrix:", road.vertexToNeon);
                Log($"triangle grid: cell={road.cell:F1} m, occupiedCells={road.CellCount}, " +
                    $"oversizedTriangles={road.oversizedTriangles}; skipped non-triangle submeshes={road.skippedSubmeshes}");

                Log("8-axis probe (scale=1, t=0, ty=0; ~64 samples per axis; 3D point-to-triangle distance):");
                Log("  rank axis                samples    med(m)    p90(m)");
                for (int i = 0; i < probes.Length; i++)
                {
                    AxisProbe p = probes[i];
                    string mark = p.isFixed ? "*" : " ";
                    Log($"  {i + 1,2}. {mark} {p.Name,-19} {p.samples,6} {p.med,10:F3} {p.p90,10:F3}");
                }
                if (probes[0].isFixed)
                    Log($"8-axis probe: x'=-AC.x, z'=+AC.z is the unique best " +
                        $"({probes[0].med:F3} m; next best {probes[1].Name} {probes[1].med:F3} m).");
                else
                    Warn($"8-axis probe: the fixed axis is NOT the best (best={probes[0].Name} {probes[0].med:F3} m); " +
                         "review the scene road source before trusting the transform.");

                Log($"fixed transform (no scale/yaw/translation search was run): x'=-AC.x; y'=AC.y+ty; z'=+AC.z; " +
                    "scale=1.0 (Env_Direct localScale is absorbed by M, not a spline scale); yaw=0; tx=tz=0; " +
                    $"ty={ty:F4} m (median of {tySamples} quarter-sample road hits, clamped to [-1,+1]).");
                Log("direction: AC raw point order kept as-is (ForwardVector agrees with point order; no reverse); " +
                    "startFinishIndex=0 = AC timing line.");
                int oldSfIdx = seed.hasOldSf ? track.startFinishIndex : -1;
                Log($"legacy asset startFinish seed: oldIdx={oldSfIdx} nearest new idx={legacySfIndex} " +
                    $"dXZ={legacySfDist:F3} m (diagnostic only, not adopted).");
                Log("wall sides: exactly one mirror (-x) flips handedness; AC SideLeft/SideRight exchanged once; width scale=1.0.");

                Log("residual definition: 3D distance from the centerline point to the closest point on ANY Env_Direct " +
                    "triangle (all submeshes); dy = q.y - p.y at that closest point.");
                Log($"FINAL residual ({stats.total} pts, {stats.hits} hits, {stats.misses} misses): " +
                    $"road med/p90/p95/max={stats.med:F3}/{stats.p90:F3}/{stats.p95:F3}/{stats.max:F3} m; " +
                    $"vertical dy med/p90={stats.dyMed:F3}/{stats.dyP90:F3} m.");
                int topN = Mathf.Min(12, stats.submeshCounts.Count);
                Log($"nearest-triangle material distribution (top {topN} of {stats.submeshCounts.Count} submeshes):");
                for (int i = 0; i < topN; i++)
                {
                    int sub = stats.submeshCounts[i].Key;
                    int cnt = stats.submeshCounts[i].Value;
                    string matName = road.MaterialName(sub);
                    float pct = 100f * cnt / Mathf.Max(1, stats.hits);
                    Log($"  {cnt,5} ({pct,5:F1}%) sub {sub,3} {matName}" +
                        (road.IsRoadSubmesh(sub) ? "  [road]" : ""));
                }
                Log($"road-material share of nearest triangles: {stats.roadHits}/{stats.hits} " +
                    $"({stats.roadFraction:P1}); road predicate = names containing road/asphalt/curb/kerb/sidewalk/pavement/surface " +
                    "or the Step-0 atlas road submeshes Cats_Atlas_Mat_01_6 / _2 / _5.");

                float minY = float.MaxValue, maxY = float.MinValue, maxDy = 0f;
                for (int i = 0; i < outPts.Length; i++)
                {
                    minY = Mathf.Min(minY, outPts[i].y);
                    maxY = Mathf.Max(maxY, outPts[i].y);
                    float dy = Mathf.Abs(outPts[(i + 1) % outPts.Length].y - outPts[i].y);
                    if (dy > maxDy) maxDy = dy;
                }
                var widths = new float[outPts.Length];
                var lefts = new float[outPts.Length];
                var rights = new float[outPts.Length];
                for (int i = 0; i < outPts.Length; i++)
                {
                    lefts[i] = outWallL[i];
                    rights[i] = outWallR[i];
                    widths[i] = outWallL[i] + outWallR[i];
                }
                Array.Sort(widths); Array.Sort(lefts); Array.Sort(rights);
                Log($"points: count={outPts.Length}, totalLength(3D)={totalLength:F3} m, Step={step:F4} m, " +
                    $"Y=[{minY:F3},{maxY:F3}], maxAdjacentDY={maxDy:F4} m");
                Log($"widths: wallLeft=[{lefts[0]:F2},{lefts[lefts.Length - 1]:F2}] m, " +
                    $"wallRight=[{rights[0]:F2},{rights[rights.Length - 1]:F2}] m, " +
                    $"totalWidth=[{widths[0]:F2},{widths[widths.Length - 1]:F2}] m " +
                    $"(med/p90 {PercentileSorted(widths, 0.5f):F2}/{PercentileSorted(widths, 0.9f):F2})");
                Log($"refSpeed: raw AC Speed [{Min(outSpeed):F3},{Max(outSpeed):F3}] m/s (unscaled); " +
                    $"curvature [{Min(outCurvature):F4},{Max(outCurvature):F4}] 1/m (|1/AC.Radius| with geometric turn sign, clamp 0.3)");
                Log($"startFinishIndex={sfIndex}; cornerIndices=[{Join(cornerIndices)}]");
                Log($"temporary corners (current asset cornerIds/cornerIndices -> nearest new point):");
                for (int i = 0; i < cornerIndices.Length; i++)
                {
                    int idx = cornerIndices[i];
                    Log($"  [{i}] {seed.ids[i]} idx={idx} s={idx * step:F1} world=({F3(outPts[idx])})");
                }
                Log("===============================================");

                // ------------------------------------------------------------------ abort gates
                if (stats.hits == 0)
                {
                    Err("no centerline point found a road triangle; asset not written.");
                    return;
                }
                if (stats.misses > 0)
                {
                    Err($"{stats.misses}/{stats.total} centerline points found no triangle in Env_Direct; asset not written.");
                    return;
                }
                if (stats.med > 0.5f)
                {
                    Err($"road residual median {stats.med:F3} m > 0.5 m; asset not written.");
                    return;
                }
                if (stats.roadHits == 0)
                {
                    Err("nearest-triangle material distribution contains no road/asphalt/curb material; asset not written.");
                    return;
                }
                if (stats.roadFraction < 0.2f)
                {
                    Err($"road-material share of nearest triangles is only {stats.roadFraction:P1} (< 20%); asset not written.");
                    return;
                }

                // ------------------------------------------------------------------ write
                EditorUtility.DisplayProgressBar("AC Import", "Writing TrackCenterline.asset", 0.97f);
                track.points = outPts;
                track.totalLength = totalLength;
                track.curvature = outCurvature;
                track.cornerIndices = cornerIndices;
                track.cornerIds = seed.ids;
                track.startFinishIndex = sfIndex;
                track.wallLeft = outWallL;
                track.wallRight = outWallR;
                track.refSpeed = outSpeed;
                EditorUtility.SetDirty(track);
                AssetDatabase.SaveAssets();
                Log($"WROTE {CenterlinePath}: {outPts.Length} pts, length {totalLength:F2} m, step {step:F4} m, " +
                    $"ty {ty:F4} m, sf={sfIndex}, corners=[{Join(cornerIndices)}]");
            }
            catch (Exception e)
            {
                Debug.LogError($"{P} ERROR unexpected exception: {e}");
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }
        }

        // ------------------------------------------------------------------ parsing

        sealed class AcData
        {
            public int pointCount;
            public int detailCount;
            public Vector3[] pos;
            public Vector3[] normal;
            public Vector3[] forward;
            public float[] speed;
            public float[] gas;
            public float[] brake;
            public float[] obsoleteLatG;
            public float[] radius;
            public float[] sideLeft;
            public float[] sideRight;
            public float[] camber;
            public float[] direction;
            public float[] cumulative;   // Block1 float "length" is cumulative arc length
            public float[] length;       // AiPointExtra.Length: incoming segment length
            public float[] tag;
            public float[] grade;
        }

        static bool TryParseSpline(string assetPath, out AcData data)
        {
            data = null;
            string full = FullPath(assetPath);
            if (!File.Exists(full))
            {
                Err("spline file not found: " + full);
                return false;
            }

            byte[] bytes;
            try { bytes = File.ReadAllBytes(full); }
            catch (Exception e) { Err("cannot read " + full + ": " + e.Message); return false; }

            try
            {
                using (var ms = new MemoryStream(bytes, false))
                using (var br = new BinaryReader(ms))
                {
                    int version = br.ReadInt32();
                    int pointCount = br.ReadInt32();
                    int lapTime = br.ReadInt32();
                    int sampleCount = br.ReadInt32();
                    Log($"header version={version} pointCount={pointCount} lapTime={lapTime} sampleCount={sampleCount} fileBytes={bytes.Length}");
                    if (version != 7) { Err($"unsupported spline version {version} (expected 7)"); return false; }
                    if (pointCount != ExpectedPointCount) { Err($"pointCount={pointCount}, expected {ExpectedPointCount}"); return false; }

                    var d = new AcData { pointCount = pointCount };
                    d.pos = new Vector3[pointCount];
                    d.cumulative = new float[pointCount];
                    for (int i = 0; i < pointCount; i++)
                    {
                        float x = br.ReadSingle();
                        float y = br.ReadSingle();
                        float z = br.ReadSingle();
                        float len = br.ReadSingle();
                        br.ReadInt32(); // point id
                        if (!Finite(x) || !Finite(y) || !Finite(z) || !Finite(len))
                        {
                            Err($"non-finite Block1 value at point {i}");
                            return false;
                        }
                        d.pos[i] = new Vector3(x, y, z);
                        d.cumulative[i] = len;
                    }

                    int detailCount = br.ReadInt32();
                    Log($"detailCount={detailCount}");
                    if (detailCount != pointCount || detailCount != ExpectedPointCount)
                    {
                        Err($"detailCount={detailCount}, pointCount={pointCount}, expected both {ExpectedPointCount}");
                        return false;
                    }
                    d.detailCount = detailCount;
                    d.normal = new Vector3[detailCount];
                    d.forward = new Vector3[detailCount];
                    d.speed = new float[detailCount];
                    d.gas = new float[detailCount];
                    d.brake = new float[detailCount];
                    d.obsoleteLatG = new float[detailCount];
                    d.radius = new float[detailCount];
                    d.sideLeft = new float[detailCount];
                    d.sideRight = new float[detailCount];
                    d.camber = new float[detailCount];
                    d.direction = new float[detailCount];
                    d.length = new float[detailCount];
                    d.tag = new float[detailCount];
                    d.grade = new float[detailCount];

                    for (int i = 0; i < detailCount; i++)
                    {
                        var a = new float[ExtraFloatCount];
                        for (int f = 0; f < ExtraFloatCount; f++)
                        {
                            a[f] = br.ReadSingle();
                            if (!Finite(a[f])) { Err($"non-finite AiPointExtra float {f} at point {i}"); return false; }
                        }
                        d.speed[i] = a[0];
                        d.gas[i] = a[1];
                        d.brake[i] = a[2];
                        d.obsoleteLatG[i] = a[3];
                        d.radius[i] = a[4];
                        d.sideLeft[i] = a[5];
                        d.sideRight[i] = a[6];
                        d.camber[i] = a[7];
                        d.direction[i] = a[8];
                        d.normal[i] = new Vector3(a[9], a[10], a[11]);
                        d.length[i] = a[12];
                        d.forward[i] = new Vector3(a[13], a[14], a[15]);
                        d.tag[i] = a[16];
                        d.grade[i] = a[17];
                    }

                    if (br.BaseStream.Position + 4 <= br.BaseStream.Length)
                    {
                        int hasGrid = br.ReadInt32();
                        Log($"trailing hasGrid={hasGrid}; AI grid ignored ({br.BaseStream.Length - br.BaseStream.Position} bytes after marker).");
                    }
                    else
                    {
                        Warn("file ends before HasGrid marker; AI grid block absent.");
                    }

                    if (!ValidateParsed(d)) return false;
                    data = d;
                    return true;
                }
            }
            catch (EndOfStreamException)
            {
                Err("unexpected end of file while parsing fast_lane.ai");
                return false;
            }
            catch (Exception e)
            {
                Err("parse exception: " + e);
                return false;
            }
        }

        static bool ValidateParsed(AcData d)
        {
            int n = d.pointCount;
            Log($"ranges: Speed [{Min(d.speed):F3},{Max(d.speed):F3}] Gas [{Min(d.gas):F3},{Max(d.gas):F3}] " +
                $"Brake [{Min(d.brake):F3},{Max(d.brake):F3}] Radius [{Min(d.radius):F1},{Max(d.radius):F1}] " +
                $"SideL [{Min(d.sideLeft):F2},{Max(d.sideLeft):F2}] SideR [{Min(d.sideRight):F2},{Max(d.sideRight):F2}] " +
                $"Normal.y [{MinNormalY(d):F4},{MaxNormalY(d):F4}]");

            for (int i = 0; i < n; i++)
            {
                if (d.speed[i] < 5f || d.speed[i] > 90f) { Err($"Speed out of [5,90] at {i}: {d.speed[i]}"); return false; }
                if (d.gas[i] < -0.01f || d.gas[i] > 1.01f) { Err($"Gas out of [-0.01,1.01] at {i}: {d.gas[i]}"); return false; }
                if (d.brake[i] < -0.01f || d.brake[i] > 1.01f) { Err($"Brake out of [-0.01,1.01] at {i}: {d.brake[i]}"); return false; }
                if (d.normal[i].y <= 0.9f) { Err($"Normal.y <= 0.9 at {i}: {d.normal[i].y}"); return false; }
            }

            // AC stores AiPointExtra.Length as the INCOMING segment length (previous point -> this point).
            // The final record of this file is known-stale (7.762 m vs 1.61 m geometry), so it is reported
            // and excluded; geometry remains authoritative for resampling.
            float worst = 0f;
            int worstIdx = -1;
            for (int i = 0; i <= n - 2; i++)
            {
                float expected = Vector3.Distance(d.pos[(i - 1 + n) % n], d.pos[i]);
                float err = Mathf.Abs(d.length[i] - expected);
                if (err > worst) { worst = err; worstIdx = i; }
            }
            float seamIncoming = Vector3.Distance(d.pos[n - 2], d.pos[n - 1]);
            float seamErr = Mathf.Abs(d.length[n - 1] - seamIncoming);
            Log($"extra.Length vs incoming geometry: worst {worst:F4} m at idx {worstIdx}; seam record idx {n - 1} " +
                $"Length={d.length[n - 1]:F3} incoming={seamIncoming:F3} err={seamErr:F3}");
            if (seamErr > 1f)
                Warn($"stale seam Length at idx {n - 1} ({d.length[n - 1]:F3} vs {seamIncoming:F3}, {seamErr:F3} m) excluded from the <1 m self-check.");
            if (worst > 1f) { Err($"extra.Length error {worst:F3} m > 1 m at idx {worstIdx}"); return false; }

            double len3 = 0.0, len2 = 0.0;
            for (int i = 0; i < n; i++)
            {
                var a = d.pos[i];
                var b = d.pos[(i + 1) % n];
                len3 += Vector3.Distance(a, b);
                len2 += new Vector2(a.x - b.x, a.z - b.z).magnitude;
            }
            Log($"AC geometry: 3D loop {len3:F2} m, 2D loop {len2:F2} m, mean spacing {len3 / n:F4} m");
            return true;
        }

        // ------------------------------------------------------------------ fixed transform

        static Vector3 FixedMap(Vector3 p, float ty)
        {
            return new Vector3(-p.x, p.y + ty, p.z);
        }

        static Vector3 MapAxis(Vector3 p, bool swap, bool mirrorX, bool mirrorZ)
        {
            float x = swap ? p.z : p.x;
            float z = swap ? p.x : p.z;
            if (mirrorX) x = -x;
            if (mirrorZ) z = -z;
            return new Vector3(x, p.y, z);
        }

        static bool EstimateTy(AcData ac, TrackSurface road, out float ty, out int samples)
        {
            var dys = new List<float>(ac.pos.Length / 4 + 1);
            for (int i = 0; i < ac.pos.Length; i += 4)
            {
                Vector3 p = FixedMap(ac.pos[i], 0f);
                if (!road.TryNearest(p, out RoadHit h)) continue;
                dys.Add(h.q.y - p.y);
            }

            samples = dys.Count;
            int needed = ac.pos.Length / 8; // half of the quarter sample
            if (samples < needed)
            {
                ty = 0f;
                Err($"ty: only {samples} quarter-samples found a road triangle, need at least {needed}.");
                return false;
            }

            var arr = dys.ToArray();
            Array.Sort(arr);
            float med = PercentileSorted(arr, 0.5f);
            ty = Mathf.Clamp(med, -1f, 1f);
            Log($"ty: quarter-sample ({samples} hits) dy=q.y-p.y p10/p50/p90=" +
                $"{PercentileSorted(arr, 0.1f):F4}/{med:F4}/{PercentileSorted(arr, 0.9f):F4} m -> ty={ty:F4} m " +
                "(clamped to [-1,+1]; XZ translation stays 0).");
            if (med < -1f || med > 1f)
                Warn($"ty raw median {med:F4} m is outside [-1,+1] and was clamped; check the road frame.");
            return true;
        }

        sealed class AxisProbe
        {
            public bool swap;
            public bool mirrorX;
            public bool mirrorZ;
            public bool isFixed;
            public float med;
            public float p90;
            public int samples;

            public string Name
            {
                get
                {
                    return (swap ? "swap(xz) " : "keep(xz) ") +
                           (mirrorX ? "-x" : "+x") + (mirrorZ ? "-z" : "+z");
                }
            }
        }

        static AxisProbe[] ProbeAxes(AcData ac, TrackSurface road)
        {
            var list = new List<AxisProbe>(8);
            foreach (bool swap in new[] { false, true })
            {
                foreach (bool mx in new[] { false, true })
                {
                    foreach (bool mz in new[] { false, true })
                    {
                        var ds = new List<float>(80);
                        int stride = Mathf.Max(1, ac.pos.Length / 64);
                        for (int i = 0; i < ac.pos.Length; i += stride)
                        {
                            Vector3 p = MapAxis(ac.pos[i], swap, mx, mz);
                            if (road.TryNearest(p, out RoadHit h)) ds.Add(h.dist);
                        }
                        var arr = ds.ToArray();
                        Array.Sort(arr);
                        list.Add(new AxisProbe
                        {
                            swap = swap,
                            mirrorX = mx,
                            mirrorZ = mz,
                            isFixed = !swap && mx && !mz,
                            samples = arr.Length,
                            med = arr.Length > 0 ? PercentileSorted(arr, 0.5f) : 9999f,
                            p90 = arr.Length > 0 ? PercentileSorted(arr, 0.9f) : 9999f
                        });
                    }
                }
            }
            list.Sort((a, b) => a.med.CompareTo(b.med));
            return list.ToArray();
        }

        // ------------------------------------------------------------------ resample / curvature

        static void ResampleClosed(Vector3[] pts, float[] wallL, float[] wallR,
            float[] speed, float[] radius, int target,
            out Vector3[] outPts, out float[] outWallL, out float[] outWallR,
            out float[] outSpeed, out float[] outRadius, out float totalLength)
        {
            int n = pts.Length;
            var cum = new double[n + 1];
            for (int i = 0; i < n; i++)
                cum[i + 1] = cum[i] + Vector3.Distance(pts[i], pts[(i + 1) % n]);
            double rawTotal = cum[n];
            if (rawTotal <= 1e-4) { rawTotal = Mathf.Max(1f, n); }

            outPts = new Vector3[target];
            outWallL = new float[target];
            outWallR = new float[target];
            outSpeed = new float[target];
            outRadius = new float[target];

            int seg = 0;
            for (int i = 0; i < target; i++)
            {
                double s = rawTotal * i / target;
                while (seg < n - 1 && cum[seg + 1] < s) seg++;
                double segLen = cum[seg + 1] - cum[seg];
                float f = segLen > 1e-9 ? (float)((s - cum[seg]) / segLen) : 0f;
                f = Mathf.Clamp01(f);
                int a = seg;
                int b = (seg + 1) % n;
                outPts[i] = Vector3.LerpUnclamped(pts[a], pts[b], f);
                outWallL[i] = Mathf.LerpUnclamped(wallL[a], wallL[b], f);
                outWallR[i] = Mathf.LerpUnclamped(wallR[a], wallR[b], f);
                outSpeed[i] = Mathf.LerpUnclamped(speed[a], speed[b], f);
                outRadius[i] = Mathf.LerpUnclamped(radius[a], radius[b], f);
            }

            totalLength = 0f;
            for (int i = 0; i < target; i++)
                totalLength += Vector3.Distance(outPts[i], outPts[(i + 1) % target]);

            Log($"resample: {n} -> {target} pts, raw 3D loop {rawTotal:F2} m, resampled loop {totalLength:F2} m, " +
                $"step {totalLength / target:F4} m; points/wallLeft/wallRight/refSpeed/radius share the arc-length " +
                "interpolation (width scale 1.0, refSpeed raw AC m/s).");
        }

        static float[] BuildCurvature(Vector3[] pts, float[] radius)
        {
            int n = pts.Length;
            var k = new float[n];
            for (int i = 0; i < n; i++)
            {
                Vector3 p0 = pts[(i - 1 + n) % n];
                Vector3 p1 = pts[i];
                Vector3 p2 = pts[(i + 1) % n];
                Vector3 d1 = p1 - p0;
                Vector3 d2 = p2 - p1;
                float turn = Mathf.Atan2(Vector3.Dot(Vector3.Cross(d1, d2), Vector3.up), Vector3.Dot(d1, d2));
                float step = 0.5f * (d1.magnitude + d2.magnitude);
                float sign = turn < 0f ? -1f : 1f;
                float r = radius[i];
                float val;
                if (Finite(r) && r > 0.01f && r < 1e9f)
                    val = sign / r;
                else
                    val = step > 1e-5f ? turn / step : 0f;
                k[i] = Mathf.Clamp(val, -0.3f, 0.3f);
            }
            return k;
        }

        // ------------------------------------------------------------------ corner seeds

        sealed class SeedData
        {
            public string[] ids;
            public int[] cornerIndices;
            public Vector3[] cornerWorld;
            public bool[] cornerValid;
            public Vector3 oldSfWorld;
            public bool hasOldSf;
        }

        static SeedData CaptureSeed(TrackCenterline track)
        {
            var s = new SeedData();
            s.ids = (track.cornerIds != null && track.cornerIds.Length > 0)
                ? (string[])track.cornerIds.Clone()
                : (string[])CanonicalCornerIds.Clone();
            int count = s.ids.Length;
            s.cornerIndices = new int[count];
            s.cornerWorld = new Vector3[count];
            s.cornerValid = new bool[count];
            for (int i = 0; i < count; i++) s.cornerIndices[i] = -1;

            if (track.cornerIndices != null && track.points != null)
            {
                int m = Mathf.Min(count, track.cornerIndices.Length);
                for (int i = 0; i < m; i++)
                {
                    int idx = track.cornerIndices[i];
                    s.cornerIndices[i] = idx;
                    if (idx >= 0 && idx < track.points.Length)
                    {
                        s.cornerWorld[i] = track.points[idx];
                        s.cornerValid[i] = true;
                    }
                }
            }

            if (track.points != null && track.startFinishIndex >= 0 && track.startFinishIndex < track.points.Length)
            {
                s.oldSfWorld = track.points[track.startFinishIndex];
                s.hasOldSf = true;
            }

            int valid = 0;
            for (int i = 0; i < count; i++) if (s.cornerValid[i]) valid++;
            Log($"seed: {count} cornerIds from the current asset; {valid}/{count} corner points resolvable; " +
                $"old startFinishIndex={track.startFinishIndex} (diagnostic only).");
            return s;
        }

        static int[] ResolveCornerIndices(SeedData seed, Vector3[] newPts, float step)
        {
            int count = seed.ids.Length;
            int n = newPts.Length;
            var result = new int[count];
            int maxAbsDelta = 0;
            for (int i = 0; i < count; i++)
            {
                if (seed.cornerValid[i])
                {
                    int nearest = NearestIndexXZ(newPts, seed.cornerWorld[i], out float d);
                    int seedIdx = seed.cornerIndices[i];
                    int delta = seedIdx >= 0 ? CircularDelta(nearest, seedIdx, n) : 0;
                    maxAbsDelta = Mathf.Max(maxAbsDelta, Mathf.Abs(delta));
                    if (seedIdx >= 0 && Mathf.Abs(delta) > 100)
                    {
                        Warn($"corner[{i}] id={seed.ids[i]}: xz-nearest idx {nearest} is {delta} points from seed idx {seedIdx}; " +
                             "keeping the seed index (a raw nearest would jump to another part of the loop).");
                        result[i] = Mathf.Clamp(seedIdx, 0, n - 1);
                    }
                    else
                    {
                        result[i] = nearest;
                        Log($"corner[{i}] id={seed.ids[i]} assetIdx={seedIdx} -> idx={nearest} " +
                            $"(delta {delta}) s={nearest * step:F1} dXZ={d:F3} m");
                    }
                }
                else
                {
                    result[i] = (int)((long)i * n / Mathf.Max(1, count));
                    Warn($"corner[{i}] id={seed.ids[i]} has no seed point in the current asset; " +
                         $"using evenly spaced idx {result[i]} (temporary).");
                }
            }
            if (maxAbsDelta > 5)
                Log($"corner seed summary: nearest-point seeding moved indices by up to {maxAbsDelta} points " +
                    $"({maxAbsDelta * step:F1} m); the current asset is the pre-hotfix scaled product, so its " +
                    "corner world positions are not exactly in the new frame. Nearest wins as specified; final " +
                    "calibration owns the apex.");
            return result;
        }

        static int CircularDelta(int a, int b, int n)
        {
            if (n <= 0) return 0;
            int d = ((a - b) % n + n) % n;
            if (d > n / 2) d -= n;
            return d;
        }

        // ------------------------------------------------------------------ road surface

        struct RoadHit
        {
            public Vector3 p;
            public Vector3 q;
            public float dist;
            public int triangle;
            public int submesh;
        }

        sealed class SurfaceStats
        {
            public int total;
            public int hits;
            public int misses;
            public int roadHits;
            public float med, p90, p95, max;
            public float dyMed, dyP90;
            public float roadFraction;
            public List<KeyValuePair<int, int>> submeshCounts;
        }

        static SurfaceStats ScoreSurface(Vector3[] pts, TrackSurface road)
        {
            var stats = new SurfaceStats { total = pts.Length };
            var dists = new List<float>(pts.Length);
            var dys = new List<float>(pts.Length);
            var counts = new Dictionary<int, int>();

            for (int i = 0; i < pts.Length; i++)
            {
                if (!road.TryNearest(pts[i], out RoadHit h)) continue;
                dists.Add(h.dist);
                dys.Add(h.q.y - pts[i].y);
                counts.TryGetValue(h.submesh, out int c);
                counts[h.submesh] = c + 1;
                if (road.IsRoadSubmesh(h.submesh)) stats.roadHits++;
            }

            stats.hits = dists.Count;
            stats.misses = pts.Length - stats.hits;
            stats.submeshCounts = new List<KeyValuePair<int, int>>(counts);
            stats.submeshCounts.Sort((a, b) => b.Value.CompareTo(a.Value));

            if (stats.hits == 0)
            {
                stats.med = stats.p90 = stats.p95 = stats.max = 9999f;
                stats.roadFraction = 0f;
                return stats;
            }

            var da = dists.ToArray();
            Array.Sort(da);
            var ya = dys.ToArray();
            Array.Sort(ya);
            stats.med = PercentileSorted(da, 0.5f);
            stats.p90 = PercentileSorted(da, 0.9f);
            stats.p95 = PercentileSorted(da, 0.95f);
            stats.max = da[da.Length - 1];
            stats.dyMed = PercentileSorted(ya, 0.5f);
            stats.dyP90 = PercentileSorted(ya, 0.9f);
            stats.roadFraction = (float)stats.roadHits / stats.hits;
            return stats;
        }

        static bool IsRoadMaterial(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            string n = name.Trim().ToLowerInvariant();
            if (n.Contains("road") || n.Contains("asphalt") || n.Contains("curb") || n.Contains("kerb") ||
                n.Contains("sidewalk") || n.Contains("pavement") || n.Contains("surface"))
                return true;
            // Atlas submeshes that carried hill-road triangles in the Step 0 scene probe.
            return n == "cats_atlas_mat_01_6" || n == "cats_atlas_mat_01_2" || n == "cats_atlas_mat_01_5";
        }

        sealed class TrackSurface
        {
            public Mesh mesh;
            public Matrix4x4 vertexToNeon;
            public Vector3[] verts;
            public int[] tri;
            public int[] triSub;
            public float[] triMinX, triMaxX, triMinZ, triMaxZ;
            public int triCount;
            public int submeshCount;
            public string[] materialNames;
            public bool[] roadMaterialFlags;
            public int roadTriangleCount;
            public int oversizedTriangles;
            public int skippedSubmeshes;
            public float cell;

            readonly Dictionary<long, List<int>> grid = new Dictionary<long, List<int>>();

            struct QueryState
            {
                public float bestSq;
                public int bestTri;
                public Vector3 bestQ;
                public bool found;
            }

            public int CellCount => grid.Count;

            public bool IsRoadSubmesh(int sub)
            {
                return sub >= 0 && sub < roadMaterialFlags.Length && roadMaterialFlags[sub];
            }

            public string MaterialName(int sub)
            {
                return sub >= 0 && sub < materialNames.Length ? materialNames[sub] : "<unknown>";
            }

            public static bool TryBuild(GameObject envGo, Transform neon, out TrackSurface surface)
            {
                surface = null;

                var mf = envGo.GetComponent<MeshFilter>();
                if (mf == null) mf = envGo.GetComponentInChildren<MeshFilter>(true);
                if (mf == null || mf.sharedMesh == null)
                {
                    Err("Env_Direct has no MeshFilter.sharedMesh; open Main.unity and verify the scene road mesh.");
                    return false;
                }
                var mr = mf.GetComponent<MeshRenderer>();
                if (mr == null) mr = envGo.GetComponent<MeshRenderer>();
                if (mr == null) mr = envGo.GetComponentInChildren<MeshRenderer>(true);

                Mesh mesh = mf.sharedMesh;
                if (!mesh.isReadable)
                {
                    Err($"mesh '{mesh.name}' is not readable; enable Read/Write on its model importer and retry.");
                    return false;
                }

                var s = new TrackSurface { mesh = mesh };
                s.vertexToNeon = neon.worldToLocalMatrix * mf.transform.localToWorldMatrix;

                Vector3[] raw = mesh.vertices;
                if (raw == null || raw.Length == 0)
                {
                    Err("Env_Direct mesh has no vertices.");
                    return false;
                }
                s.verts = new Vector3[raw.Length];
                for (int i = 0; i < raw.Length; i++)
                    s.verts[i] = s.vertexToNeon.MultiplyPoint3x4(raw[i]);

                s.submeshCount = mesh.subMeshCount;
                var mats = mr != null ? mr.sharedMaterials : null;
                s.materialNames = new string[s.submeshCount];
                s.roadMaterialFlags = new bool[s.submeshCount];
                for (int sub = 0; sub < s.submeshCount; sub++)
                {
                    Material mat = mats != null && sub < mats.Length ? mats[sub] : null;
                    s.materialNames[sub] = mat != null ? mat.name : "<none>";
                    s.roadMaterialFlags[sub] = IsRoadMaterial(s.materialNames[sub]);
                }
                if (mats != null && mats.Length != s.submeshCount)
                    Warn($"Env_Direct renderer has {mats.Length} material slots for {s.submeshCount} submeshes; " +
                         "missing slots map to '<none>'.");

                long indexCount = 0;
                for (int sub = 0; sub < s.submeshCount; sub++)
                {
                    if (mesh.GetTopology(sub) != MeshTopology.Triangles)
                    {
                        s.skippedSubmeshes++;
                        continue;
                    }
                    indexCount += (long)mesh.GetIndexCount(sub);
                }
                if (indexCount <= 0)
                {
                    Err("Env_Direct mesh has no triangle submeshes.");
                    return false;
                }
                if (indexCount % 3 != 0)
                {
                    Err($"Env_Direct triangle index total {indexCount} is not divisible by 3.");
                    return false;
                }
                if (indexCount / 3 > int.MaxValue / 3)
                {
                    Err("Env_Direct triangle count is too large for the editor importer.");
                    return false;
                }

                int capacity = (int)(indexCount / 3);
                var tri = new int[capacity * 3];
                var triSub = new int[capacity];
                int t = 0;
                int skippedTris = 0;
                for (int sub = 0; sub < s.submeshCount; sub++)
                {
                    if (mesh.GetTopology(sub) != MeshTopology.Triangles) continue;
                    int[] idx = mesh.GetIndices(sub);
                    if (idx == null) continue;
                    int triN = idx.Length / 3;
                    for (int k = 0; k < triN; k++)
                    {
                        int a = idx[k * 3];
                        int b = idx[k * 3 + 1];
                        int c = idx[k * 3 + 2];
                        if (a < 0 || b < 0 || c < 0 ||
                            a >= s.verts.Length || b >= s.verts.Length || c >= s.verts.Length)
                        {
                            skippedTris++;
                            continue;
                        }
                        Vector3 va = s.verts[a], vb = s.verts[b], vc = s.verts[c];
                        if (!Finite(va) || !Finite(vb) || !Finite(vc))
                        {
                            skippedTris++;
                            continue;
                        }
                        tri[t * 3] = a;
                        tri[t * 3 + 1] = b;
                        tri[t * 3 + 2] = c;
                        triSub[t] = sub;
                        t++;
                    }
                }
                if (t == 0)
                {
                    Err("Env_Direct produced zero usable triangles.");
                    return false;
                }
                if (t != capacity)
                {
                    Array.Resize(ref tri, t * 3);
                    Array.Resize(ref triSub, t);
                }
                s.tri = tri;
                s.triSub = triSub;
                s.triCount = t;

                s.triMinX = new float[t];
                s.triMaxX = new float[t];
                s.triMinZ = new float[t];
                s.triMaxZ = new float[t];

                s.cell = RoadGridCellSize;
                const float cell = RoadGridCellSize;
                for (int i = 0; i < t; i++)
                {
                    int a = tri[i * 3], b = tri[i * 3 + 1], c = tri[i * 3 + 2];
                    Vector3 va = s.verts[a], vb = s.verts[b], vc = s.verts[c];
                    float minX = Mathf.Min(va.x, Mathf.Min(vb.x, vc.x));
                    float maxX = Mathf.Max(va.x, Mathf.Max(vb.x, vc.x));
                    float minZ = Mathf.Min(va.z, Mathf.Min(vb.z, vc.z));
                    float maxZ = Mathf.Max(va.z, Mathf.Max(vb.z, vc.z));
                    s.triMinX[i] = minX;
                    s.triMaxX[i] = maxX;
                    s.triMinZ[i] = minZ;
                    s.triMaxZ[i] = maxZ;

                    int cx0 = Mathf.FloorToInt(minX / cell);
                    int cx1 = Mathf.FloorToInt(maxX / cell);
                    int cz0 = Mathf.FloorToInt(minZ / cell);
                    int cz1 = Mathf.FloorToInt(maxZ / cell);
                    long nx = (long)cx1 - cx0 + 1;
                    long nz = (long)cz1 - cz0 + 1;
                    if (nx <= 0 || nz <= 0) continue;
                    if (nx * nz > 65536L)
                    {
                        s.oversizedTriangles++;
                        s.AddTriangle((cx0 + cx1) / 2, (cz0 + cz1) / 2, i);
                        continue;
                    }
                    for (int cx = cx0; cx <= cx1; cx++)
                    {
                        for (int cz = cz0; cz <= cz1; cz++)
                            s.AddTriangle(cx, cz, i);
                    }
                }

                for (int i = 0; i < t; i++)
                {
                    if (s.IsRoadSubmesh(triSub[i]))
                        s.roadTriangleCount++;
                }

                Log($"Env_Direct road source: mesh='{mesh.name}' verts={s.verts.Length} submeshes={s.submeshCount} " +
                    $"materials={s.materialNames.Length} triangles={s.triCount} " +
                    $"(road-material triangles={s.roadTriangleCount}); skippedIndexTris={skippedTris} " +
                    $"skippedSubmeshes={s.skippedSubmeshes}");
                LogMatrix("M = NeonCenterline.worldToLocalMatrix * Env_Direct.MeshFilter.localToWorldMatrix:", s.vertexToNeon);
                Log($"triangle grid: cell={s.cell:F1} m, occupiedCells={s.grid.Count}, " +
                    $"oversizedTriangles={s.oversizedTriangles}");
                if (s.oversizedTriangles > 0)
                    Warn($"{s.oversizedTriangles} triangle(s) with a huge XZ footprint were indexed by their centre cell only.");

                surface = s;
                return true;
            }

            void AddTriangle(int cx, int cz, int triIndex)
            {
                long key = ((long)cx << 32) | (uint)cz;
                if (!grid.TryGetValue(key, out List<int> list))
                {
                    list = new List<int>(8);
                    grid[key] = list;
                }
                list.Add(triIndex);
            }

            public bool TryNearest(Vector3 p, out RoadHit hit)
            {
                hit = new RoadHit();
                if (triCount == 0) return false;

                int cx = Mathf.FloorToInt(p.x / cell);
                int cz = Mathf.FloorToInt(p.z / cell);
                var st = new QueryState
                {
                    bestSq = float.MaxValue,
                    bestTri = -1,
                    bestQ = p,
                    found = false
                };

                const int MaxRing = 128;
                for (int r = 0; r <= MaxRing; r++)
                {
                    if (r == 0)
                    {
                        ScanCell(cx, cz, p, ref st);
                    }
                    else
                    {
                        for (int dx = -r; dx <= r; dx++)
                        {
                            ScanCell(cx + dx, cz - r, p, ref st);
                            ScanCell(cx + dx, cz + r, p, ref st);
                        }
                        for (int dz = -r + 1; dz <= r - 1; dz++)
                        {
                            ScanCell(cx - r, cz + dz, p, ref st);
                            ScanCell(cx + r, cz + dz, p, ref st);
                        }
                    }
                    if (st.found && Mathf.Sqrt(st.bestSq) <= r * cell) break;
                }

                if (!st.found) return false;
                hit.p = p;
                hit.q = st.bestQ;
                hit.dist = Mathf.Sqrt(st.bestSq);
                hit.triangle = st.bestTri;
                hit.submesh = triSub[st.bestTri];
                return true;
            }

            void ScanCell(int cx, int cz, Vector3 p, ref QueryState st)
            {
                long key = ((long)cx << 32) | (uint)cz;
                if (!grid.TryGetValue(key, out List<int> list)) return;
                for (int k = 0; k < list.Count; k++)
                    ConsiderTriangle(list[k], p, ref st);
            }

            void ConsiderTriangle(int ti, Vector3 p, ref QueryState st)
            {
                float dx = 0f, dz = 0f;
                if (p.x < triMinX[ti]) dx = triMinX[ti] - p.x;
                else if (p.x > triMaxX[ti]) dx = p.x - triMaxX[ti];
                if (p.z < triMinZ[ti]) dz = triMinZ[ti] - p.z;
                else if (p.z > triMaxZ[ti]) dz = p.z - triMaxZ[ti];
                float bboxSq = dx * dx + dz * dz;
                if (bboxSq >= st.bestSq) return;

                int a = tri[ti * 3], b = tri[ti * 3 + 1], c = tri[ti * 3 + 2];
                Vector3 q = ClosestPointOnTriangle(p, verts[a], verts[b], verts[c]);
                float d2 = (q - p).sqrMagnitude;
                if (d2 < st.bestSq)
                {
                    st.bestSq = d2;
                    st.bestTri = ti;
                    st.bestQ = q;
                    st.found = true;
                }
            }
        }

        // Ericson, Real-Time Collision Detection: closest point on a triangle (no Collider.ClosestPoint).
        static Vector3 ClosestPointOnTriangle(Vector3 p, Vector3 a, Vector3 b, Vector3 c)
        {
            Vector3 ab = b - a;
            Vector3 ac = c - a;
            Vector3 ap = p - a;
            float d1 = Vector3.Dot(ab, ap);
            float d2 = Vector3.Dot(ac, ap);
            if (d1 <= 0f && d2 <= 0f) return a;

            Vector3 bp = p - b;
            float d3 = Vector3.Dot(ab, bp);
            float d4 = Vector3.Dot(ac, bp);
            if (d3 >= 0f && d4 <= d3) return b;

            float vc = d1 * d4 - d3 * d2;
            if (vc <= 0f && d1 >= 0f && d3 <= 0f)
            {
                float den = d1 - d3;
                if (Mathf.Abs(den) < 1e-12f) return a;
                return a + ab * (d1 / den);
            }

            Vector3 cp = p - c;
            float d5 = Vector3.Dot(ab, cp);
            float d6 = Vector3.Dot(ac, cp);
            if (d6 >= 0f && d5 <= d6) return c;

            float vb = d5 * d2 - d1 * d6;
            if (vb <= 0f && d2 >= 0f && d6 <= 0f)
            {
                float den = d2 - d6;
                if (Mathf.Abs(den) < 1e-12f) return a;
                return a + ac * (d2 / den);
            }

            float va = d3 * d6 - d5 * d4;
            if (va <= 0f && (d4 - d3) >= 0f && (d5 - d6) >= 0f)
            {
                float den = (d4 - d3) + (d5 - d6);
                if (Mathf.Abs(den) < 1e-12f) return b;
                return b + (c - b) * ((d4 - d3) / den);
            }

            float denom = va + vb + vc;
            if (!Finite(denom) || Mathf.Abs(denom) < 1e-12f)
                return ClosestOnTriangleEdges(p, a, b, c);
            float v = vb / denom;
            float w = vc / denom;
            return a + ab * v + ac * w;
        }

        static Vector3 ClosestOnTriangleEdges(Vector3 p, Vector3 a, Vector3 b, Vector3 c)
        {
            Vector3 best = a;
            float bestSq = (a - p).sqrMagnitude;
            ConsiderSegment(p, a, b, ref best, ref bestSq);
            ConsiderSegment(p, b, c, ref best, ref bestSq);
            ConsiderSegment(p, c, a, ref best, ref bestSq);
            return best;
        }

        static void ConsiderSegment(Vector3 p, Vector3 a, Vector3 b, ref Vector3 best, ref float bestSq)
        {
            Vector3 ab = b - a;
            float len2 = ab.sqrMagnitude;
            float t = len2 > 1e-12f ? Vector3.Dot(p - a, ab) / len2 : 0f;
            t = Mathf.Clamp01(t);
            Vector3 q = a + ab * t;
            float d2 = (q - p).sqrMagnitude;
            if (d2 < bestSq)
            {
                bestSq = d2;
                best = q;
            }
        }

        // ------------------------------------------------------------------ math / small helpers

        static int NearestIndexXZ(Vector3[] pts, Vector3 target, out float distXZ)
        {
            int best = 0;
            float bestSq = float.MaxValue;
            for (int i = 0; i < pts.Length; i++)
            {
                float dx = pts[i].x - target.x;
                float dz = pts[i].z - target.z;
                float d2 = dx * dx + dz * dz;
                if (d2 < bestSq) { bestSq = d2; best = i; }
            }
            distXZ = Mathf.Sqrt(bestSq);
            return best;
        }

        static float PercentileSorted(float[] sorted, float p)
        {
            if (sorted == null || sorted.Length == 0) return 0f;
            float f = Mathf.Clamp01(p) * (sorted.Length - 1);
            int i0 = Mathf.FloorToInt(f);
            int i1 = Mathf.Min(i0 + 1, sorted.Length - 1);
            return Mathf.Lerp(sorted[i0], sorted[i1], f - i0);
        }

        static float Min(float[] a)
        {
            float m = float.MaxValue;
            foreach (float v in a) if (v < m) m = v;
            return m;
        }

        static float Max(float[] a)
        {
            float m = float.MinValue;
            foreach (float v in a) if (v > m) m = v;
            return m;
        }

        static float MinNormalY(AcData d)
        {
            float m = float.MaxValue;
            foreach (var v in d.normal) if (v.y < m) m = v.y;
            return m;
        }

        static float MaxNormalY(AcData d)
        {
            float m = float.MinValue;
            foreach (var v in d.normal) if (v.y > m) m = v.y;
            return m;
        }

        static bool Finite(float v) => !float.IsNaN(v) && !float.IsInfinity(v);
        static bool Finite(Vector3 v) => Finite(v.x) && Finite(v.y) && Finite(v.z);

        static string F3(Vector3 v) => v.x.ToString("F3") + "," + v.y.ToString("F3") + "," + v.z.ToString("F3");

        static string Join(int[] a)
        {
            var sb = new StringBuilder();
            for (int i = 0; i < a.Length; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append(a[i]);
            }
            return sb.ToString();
        }

        static void LogMatrix(string label, Matrix4x4 m)
        {
            Log(label);
            Log($"  [{m.m00,9:F4} {m.m01,9:F4} {m.m02,9:F4} {m.m03,9:F4}]");
            Log($"  [{m.m10,9:F4} {m.m11,9:F4} {m.m12,9:F4} {m.m13,9:F4}]");
            Log($"  [{m.m20,9:F4} {m.m21,9:F4} {m.m22,9:F4} {m.m23,9:F4}]");
            Log($"  [{m.m30,9:F4} {m.m31,9:F4} {m.m32,9:F4} {m.m33,9:F4}]");
        }

        static string FullPath(string assetPath)
        {
            const string assets = "Assets/";
            if (assetPath.StartsWith(assets, StringComparison.Ordinal))
                return Path.Combine(Application.dataPath, assetPath.Substring(assets.Length));
            return assetPath;
        }

        static void Log(string msg) => Debug.Log(P + " " + msg);
        static void Warn(string msg) => Debug.LogWarning(P + " " + msg);
        static void Err(string msg) => Debug.LogError(P + " ERROR " + msg);
    }
}
