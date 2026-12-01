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
    /// GhostLap centerline. The output is written in the same Diorama-local metre frame as the
    /// legacy TrackCenterline asset (GhostCar.trackRoot = Diorama, Env_Direct identity):
    ///
    ///   parse (v7 header / points / AiPointExtra) -> road-mesh based alignment (mirror/yaw/scale/
    ///   translation ICP) -> direction check against the previous centerline -> uniform arc-length
    ///   resample to N -> curvature/start-finish/corner anchors -> TrackCenterline.asset.
    ///
    /// Road surface is the arbiter for the final transform. The previous centerline only seeds the
    /// search and resolves the along-track ambiguity of a point-to-road distance (a racing line can
    /// slide along a wide ribbon without changing its distance to the surface).
    /// </summary>
    public static class AcAiSplineImporter
    {
        // Asset-relative paths only. No drive letters.
        const string SplinePath = "Assets/_Project/Data/Raw/fast_lane.ai";
        const string CenterlinePath = "Assets/_Project/Data/TrackCenterline.asset";
        const string RoadCatsFbx = "Assets/_Project/Art/Track/road_cats.fbx";
        const string EnvCatsFbx = "Assets/_Project/Art/Track/guia_cats.fbx";
        const string EnvRoadMeshPath = "Assets/_Project/Art/Meshes/Env_Road.asset";

        const string P = "[AC-Import]";
        const int ExpectedPointCount = 4030;
        const int TargetPointCount = 4030;
        const int ExtraFloatCount = 18;

        static readonly string[] CanonicalCornerIds =
        {
            "reservoir", "mandarin", "lisboa", "saofrancisco", "lingnan", "twin90",
            "maternity", "solitude", "melco", "donamaria", "fishermans", "rbend"
        };

        // ------------------------------------------------------------------ menu entry

        [MenuItem("GhostLap/Tools/Import AC fast_lane.ai")]
        public static void Import()
        {
            GameObject roadRoot = null;
            RoadSurface road = null;
            try
            {
                EditorUtility.DisplayProgressBar("AC Import", "Parsing fast_lane.ai", 0.02f);
                AcData ac;
                if (!TryParseSpline(SplinePath, out ac)) return;

                var track = AssetDatabase.LoadAssetAtPath<TrackCenterline>(CenterlinePath);
                if (track == null || track.points == null || track.points.Length < 4)
                {
                    Err("TrackCenterline.asset is missing or has no points; cannot align or seed indices.");
                    return;
                }
                var seed = CaptureSeed(track);

                EditorUtility.DisplayProgressBar("AC Import", "Checking environment prefab", 0.08f);
                SanityCheckEnvPrefab();

                EditorUtility.DisplayProgressBar("AC Import", "Building road surface", 0.12f);
                road = RoadSurface.Build(track.points, out roadRoot);
                if (road == null || !road.ready)
                {
                    Err("no usable road surface (road_cats MeshCollider, Env_Road MeshCollider and Env_Road vertex grid all failed).");
                    return;
                }

                EditorUtility.DisplayProgressBar("AC Import", "Searching mirror / yaw / scale", 0.2f);
                Candidate best;
                if (!TryAlign(ac, track.points, road, out best))
                {
                    Err("alignment failed; asset not written.");
                    return;
                }

                // ------------------------------------------------------------------ direction
                Vector3[] mappedOriginal = new Vector3[ac.pos.Length];
                for (int i = 0; i < ac.pos.Length; i++) mappedOriginal[i] = best.Map(ac.pos[i]);
                int inc, dec, eq;
                DetectDirection(mappedOriginal, track.points, out inc, out dec, out eq, out _);
                // The AC ForwardVector agrees with the point order at every sample (checked during parse),
                // so the raw order is the real race direction. The legacy centerline was traced in the
                // opposite direction (its corner indices were anchored under that assumption); matching it
                // would run the whole circuit backwards and turn Lisboa/San Francisco into the wrong side.
                bool reverse = false;
                Log($"direction: keeping AC race order; legacy centerline inc/dec/eq={inc}/{dec}/{eq} ignored.");

                int[] order = BuildOrder(ac.pos.Length, reverse);
                Vector3[] orderedPos = new Vector3[order.Length];
                float[] orderedSpeed = new float[order.Length];
                float[] orderedRadius = new float[order.Length];
                float[] orderedSideL = new float[order.Length];
                float[] orderedSideR = new float[order.Length];
                for (int i = 0; i < order.Length; i++)
                {
                    int o = order[i];
                    orderedPos[i] = best.Map(ac.pos[o]);
                    orderedSpeed[i] = ac.speed[o];
                    orderedRadius[i] = ac.radius[o];
                    orderedSideL[i] = ac.sideLeft[o] * best.scale;   // wall widths are metres, scaled with the track
                    orderedSideR[i] = ac.sideRight[o] * best.scale;
                }
                if (reverse)
                    Log($"rotated reversed order to start at raw AC point 0 (new[0]=raw[0], new[1]=raw[{ac.pos.Length - 1}]).");

                // ------------------------------------------------------------------ walls
                // TrackCenterline stores wall LEFT/RIGHT as scalar metres to each barrier. A reflection
                // (exactly one mirrored axis) swaps left and right; a rotation (0 or 2 mirrors) does not.
                bool swapped = best.mirrorX != best.mirrorZ;
                if (swapped)
                {
                    var tmp = orderedSideL; orderedSideL = orderedSideR; orderedSideR = tmp;
                    Log("wall sides: transform is a reflection -> wallLeft/wallRight exchanged once (AC SideLeft is scene-right after the X mirror).");
                }
                Vector3[] wallLPos = new Vector3[orderedPos.Length];
                Vector3[] wallRPos = new Vector3[orderedPos.Length];
                BuildWallPositions(orderedPos, orderedSideL, orderedSideR, wallLPos, wallRPos);

                if (road.selfCheckGrid != null)
                {
                    bool gridSwapped = WallSelfCheck(orderedPos, wallLPos, wallRPos, road.selfCheckGrid,
                        out _, out _);
                    Log($"wall self-check (diagnostic only, not applied): grid suggests {(gridSwapped ? "swapped" : "kept")}, reflection suggests {(swapped ? "swapped" : "kept")}.");
                }
                else
                    Log("wall side self-check skipped: Env_Road mesh is not readable.");

                // ------------------------------------------------------------------ resample
                EditorUtility.DisplayProgressBar("AC Import", "Resampling", 0.9f);
                Vector3[] outPts;
                float[] outWallL, outWallR;
                float[] outSpeed, outRadius, outCurvature;
                float totalLength;
                ResampleClosed(orderedPos, orderedSideL, orderedSideR, orderedSpeed, orderedRadius, TargetPointCount,
                    out outPts, out outWallL, out outWallR, out outSpeed, out outRadius, out totalLength);
                outCurvature = BuildCurvature(outPts, outRadius);
                float step = totalLength / outPts.Length;

                // ------------------------------------------------------------------ start/finish + corners
                // AC fast_lane point 0 is the AC start/finish line (lap start); the legacy FBX
                // "StartFinish" quad is an unrelated gantry on the reservoir straight. The AC timing
                // line is authoritative for a lap rebuilt from AC — using the legacy quad would put
                // the start gate 1.4 km into the lap.
                Vector3 acOriginMapped = best.Map(ac.pos[0]);
                float acOriginToLegacy = Vector3.Distance(acOriginMapped, seed.sfWorld);
                int legacySfIndex = NearestIndexXZ(outPts, seed.sfWorld, out float legacySfDist);
                int sfIndex = 0;
                Log($"start/finish: AC start line -> idx 0 world=({F3(outPts[0])}); legacy FBX StartFinish quad " +
                    $"nearest idx={legacySfIndex} dXZ={legacySfDist:F3} m, AC origin to legacy quad d3D={acOriginToLegacy:F3} m " +
                    "(legacy gantry is not used as the timing line).");

                int[] cornerIndices = ResolveCornerIndices(seed, outPts, step);
                string[] cornerIds = seed.ids;

                // ------------------------------------------------------------------ report + abort gates
                Report(ac, best, road, reverse, inc, dec, eq, swapped,
                    outPts, outWallL, outWallR, outSpeed, outCurvature, totalLength, step,
                    sfIndex, cornerIndices, cornerIds, seed);

                if (best.roadMed > 1.5f)
                {
                    Err($"best road median {best.roadMed:F3} m > 1.5 m; aborting without writing the asset.");
                    return;
                }
                if (best.oldMed > 30f)
                {
                    Err($"best previous-centerline median {best.oldMed:F3} m > 30 m (implausible transform); aborting.");
                    return;
                }
                if (best.roadMed > 0.5f)
                    Warn($"best road median {best.roadMed:F3} m is in the 0.5-1.5 m warning band; writing anyway.");

                // ------------------------------------------------------------------ write
                EditorUtility.DisplayProgressBar("AC Import", "Writing TrackCenterline.asset", 0.97f);
                var so = AssetDatabase.LoadAssetAtPath<TrackCenterline>(CenterlinePath);
                if (so == null)
                {
                    Err("TrackCenterline.asset disappeared before write; aborting.");
                    return;
                }
                so.points = outPts;
                so.totalLength = totalLength;
                so.curvature = outCurvature;
                so.cornerIndices = cornerIndices;
                so.cornerIds = cornerIds;
                so.startFinishIndex = sfIndex;
                so.wallLeft = outWallL;
                so.wallRight = outWallR;
                so.refSpeed = outSpeed;
                EditorUtility.SetDirty(so);
                AssetDatabase.SaveAssets();
                Log($"WROTE {CenterlinePath}: {outPts.Length} pts, length {totalLength:F2} m, step {step:F4} m, " +
                    $"curvature [{Min(outCurvature):F4},{Max(outCurvature):F4}] 1/m, sf={sfIndex}, corners=[{Join(cornerIndices)}]");
            }
            catch (Exception e)
            {
                Debug.LogError($"{P} ERROR unexpected exception: {e}");
            }
            finally
            {
                if (road != null) road.Dispose();
                if (roadRoot != null) UnityEngine.Object.DestroyImmediate(roadRoot);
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

        // ------------------------------------------------------------------ alignment

        sealed class Candidate
        {
            public bool mirrorX;
            public bool mirrorZ;
            public float yawDeg;
            public float scale;
            public Vector3 t;

            public float oldMed, oldP90, oldMax, oldDyMed;
            public float roadMed, roadP90, roadMax;
            public float roadHit = 1f;

            public Candidate Clone() { return (Candidate)MemberwiseClone(); }

            public Vector3 Map(Vector3 p)
            {
                float x = mirrorX ? -p.x : p.x;
                float z = mirrorZ ? -p.z : p.z;
                float yaw = yawDeg * Mathf.Deg2Rad;
                float c = Mathf.Cos(yaw), s = Mathf.Sin(yaw);
                float xr = x * c + z * s;
                float zr = -x * s + z * c;
                return new Vector3(xr * scale + t.x, p.y * scale + t.y, zr * scale + t.z);
            }

            public string MirrorName => (mirrorX ? "-x" : "+x") + "," + (mirrorZ ? "-z" : "+z");

            public string Formula =>
                "mirror=(" + MirrorName + ") yaw=" + yawDeg.ToString("F2") + "deg scale=" + scale.ToString("F4") +
                " t=(" + t.x.ToString("F3") + "," + t.y.ToString("F3") + "," + t.z.ToString("F3") + ")";
        }

        static bool TryAlign(AcData ac, Vector3[] oldPts, RoadSurface road, out Candidate best)
        {
            best = null;
            var oldTree = new KdTree2(oldPts);
            int[] quarter = SampleIds(ac.pos.Length, 4);
            int[] allIds = SampleIds(ac.pos.Length, 1);

            Vector3 acCenter = XZBoundsCenter(ac.pos);
            Vector3 oldCenter = XZBoundsCenter(oldPts);
            float acMedY = MedianY(ac.pos);
            float oldMedY = MedianY(oldPts);
            Log($"alignment seed: AC XZ center=({acCenter.x:F2},{acCenter.z:F2}) medY={acMedY:F3}; " +
                $"previous XZ center=({oldCenter.x:F2},{oldCenter.z:F2}) medY={oldMedY:F3}");

            float[] yaws = { -3f, -2.5f, -2f, -1.5f, -1f, -0.5f, 0f, 0.5f, 1f, 1.5f, 2f, 2.5f, 3f };
            float[] scales = { 0.96f, 0.97f, 0.98f, 0.99f, 1.00f, 1.01f, 1.02f, 1.03f, 1.04f };

            var coarse = new List<Candidate>(4 * yaws.Length * scales.Length);
            int done = 0;
            int total = 4 * yaws.Length * scales.Length;

            foreach (bool mx in new[] { false, true })
            {
                foreach (bool mz in new[] { false, true })
                {
                    for (int yi = 0; yi < yaws.Length; yi++)
                    {
                        for (int si = 0; si < scales.Length; si++)
                        {
                            float yaw = yaws[yi];
                            float scale = scales[si];
                            var c = new Candidate
                            {
                                mirrorX = mx,
                                mirrorZ = mz,
                                yawDeg = yaw,
                                scale = scale
                            };

                            // Bounding-box centres seed all four mirrors; the (-x,+z) / 0.98 region is
                            // the known pre-align and is therefore always in this grid.
                            float ax = mx ? -acCenter.x : acCenter.x;
                            float az = mz ? -acCenter.z : acCenter.z;
                            float rad = yaw * Mathf.Deg2Rad;
                            float co = Mathf.Cos(rad), sn = Mathf.Sin(rad);
                            float rx = ax * co + az * sn;
                            float rz = -ax * sn + az * co;
                            c.t = new Vector3(oldCenter.x - rx * scale, oldMedY - acMedY * scale, oldCenter.z - rz * scale);

                            RefineTranslation(c, ac, oldPts, oldTree, quarter, 4);
                            ScoreOld(c, ac, oldPts, oldTree, quarter, out c.oldMed, out c.oldP90, out c.oldMax, out c.oldDyMed);
                            coarse.Add(c);
                            done++;

                            Debug.Log($"{P} cand mirror={c.MirrorName} yaw={yaw:F2} scale={scale:F4} " +
                                      $"t=({c.t.x:F2},{c.t.y:F2},{c.t.z:F2}) oldMed={c.oldMed:F3} oldP90={c.oldP90:F3} oldMax={c.oldMax:F3} dyMed={c.oldDyMed:F3}");

                            if ((done & 63) == 0)
                                EditorUtility.DisplayProgressBar("AC Import", "Coarse alignment " + done + "/" + total, 0.2f + 0.35f * done / total);
                        }
                    }
                }
            }

            coarse.Sort(CompareByOldMedian);
            Log($"coarse best: mirror={coarse[0].MirrorName} yaw={coarse[0].yawDeg:F2} scale={coarse[0].scale:F4} " +
                $"oldMed={coarse[0].oldMed:F3} oldP90={coarse[0].oldP90:F3} oldMax={coarse[0].oldMax:F3} t=({F3(coarse[0].t)})");

            // Fine search around the three best coarse hypotheses; every scale is re-checked, and a
            // metric scale of exactly 1.0 is always materialised for the road comparison.
            var fine = new List<Candidate>();
            int seedCount = Mathf.Min(3, coarse.Count);
            for (int s = 0; s < seedCount; s++)
            {
                var seed = coarse[s];
                for (int dy = -6; dy <= 6; dy++)
                {
                    for (int ds = -4; ds <= 4; ds++)
                    {
                        float yaw = seed.yawDeg + dy * 0.1f;
                        float scale = Mathf.Clamp(seed.scale + ds * 0.003f, 0.95f, 1.05f);
                        var c = seed.Clone();
                        c.yawDeg = yaw;
                        c.scale = scale;
                        // Re-centre around the same bbox centres before the ICP pass.
                        float ax = c.mirrorX ? -acCenter.x : acCenter.x;
                        float az = c.mirrorZ ? -acCenter.z : acCenter.z;
                        float rad = yaw * Mathf.Deg2Rad;
                        float co = Mathf.Cos(rad), sn = Mathf.Sin(rad);
                        c.t = new Vector3(oldCenter.x - (ax * co + az * sn) * scale,
                                          oldMedY - acMedY * scale,
                                          oldCenter.z - (-ax * sn + az * co) * scale);
                        RefineTranslation(c, ac, oldPts, oldTree, quarter, 6);
                        ScoreOld(c, ac, oldPts, oldTree, quarter, out c.oldMed, out c.oldP90, out c.oldMax, out c.oldDyMed);
                        fine.Add(c);
                    }
                }
            }
            fine.Sort(CompareByOldMedian);

            var finalists = new List<Candidate>();
            AddUnique(finalists, fine[0]);
            for (int i = 1; i < fine.Count && finalists.Count < 4; i++) AddUnique(finalists, fine[i]);

            // Explicit metric-scale candidate (scale exactly 1.0), both at the fine best's yaw and yaw 0.
            var metric = fine[0].Clone();
            metric.scale = 1.0f;
            float mrad = metric.yawDeg * Mathf.Deg2Rad;
            float mco = Mathf.Cos(mrad), msn = Mathf.Sin(mrad);
            float max = metric.mirrorX ? -acCenter.x : acCenter.x;
            float maz = metric.mirrorZ ? -acCenter.z : acCenter.z;
            metric.t = new Vector3(oldCenter.x - (max * mco + maz * msn) * 1.0f,
                                   oldMedY - acMedY,
                                   oldCenter.z - (-max * msn + maz * mco) * 1.0f);
            RefineTranslation(metric, ac, oldPts, oldTree, quarter, 8);
            ScoreOld(metric, ac, oldPts, oldTree, quarter, out metric.oldMed, out metric.oldP90, out metric.oldMax, out metric.oldDyMed);
            AddUnique(finalists, metric);

            var metric0 = metric.Clone();
            metric0.yawDeg = 0f;
            RefineTranslation(metric0, ac, oldPts, oldTree, quarter, 8);
            ScoreOld(metric0, ac, oldPts, oldTree, quarter, out metric0.oldMed, out metric0.oldP90, out metric0.oldMax, out metric0.oldDyMed);
            AddUnique(finalists, metric0);

            // Explicit ~0.98 reference candidate (the pre-align scale) for the scale decision.
            var s098 = fine[0].Clone();
            s098.scale = 0.98f;
            RefineTranslation(s098, ac, oldPts, oldTree, quarter, 8);
            ScoreOld(s098, ac, oldPts, oldTree, quarter, out s098.oldMed, out s098.oldP90, out s098.oldMax, out s098.oldDyMed);
            AddUnique(finalists, s098);

            Log($"fine search: {fine.Count} candidates; finalists={finalists.Count}");

            // Road scoring on 1/4 of the points for the shortlist, after letting every finalist find
            // its best road placement. Translation-only polish uses a 1/8 sample (global 3-DOF),
            // bounded to +/-10 m so the previous centerline keeps the along-track correspondence.
            foreach (var f in finalists)
                RefineTranslationByRoad(f, ac, road, 8);

            foreach (var f in finalists)
            {
                ScoreOld(f, ac, oldPts, oldTree, quarter, out f.oldMed, out f.oldP90, out f.oldMax, out f.oldDyMed);
                ScoreRoad(f, ac, road, 4, out f.roadMed, out f.roadP90, out f.roadMax, out f.roadHit);
                Debug.Log($"{P} road-cand mirror={f.MirrorName} yaw={f.yawDeg:F2} scale={f.scale:F4} " +
                          $"oldMed={f.oldMed:F3} oldP90={f.oldP90:F3} oldMax={f.oldMax:F3} " +
                          $"roadMed={f.roadMed:F3} roadP90={f.roadP90:F3} roadMax={f.roadMax:F3} roadHit={f.roadHit:P0} t=({F3(f.t)})");
            }

            Candidate chosen = SelectByRoad(finalists, out string rationale);
            Log("scale/yaw decision: " + rationale);

            // Final full-resolution measurement (all 4030 points, as required).
            ScoreRoad(chosen, ac, road, 1, out chosen.roadMed, out chosen.roadP90, out chosen.roadMax, out chosen.roadHit);
            ScoreOld(chosen, ac, oldPts, oldTree, allIds, out chosen.oldMed, out chosen.oldP90, out chosen.oldMax, out chosen.oldDyMed);
            Log($"FINAL transform: {chosen.Formula}");
            Log($"FINAL residual: road med/p90/max={chosen.roadMed:F3}/{chosen.roadP90:F3}/{chosen.roadMax:F3} m; " +
                $"previous-centerline med/p90/max={chosen.oldMed:F3}/{chosen.oldP90:F3}/{chosen.oldMax:F3} m; dyMed={chosen.oldDyMed:F3} m");
            Log("candidate table (road-validated, 1/4 sample):");
            Log("  mirror      yaw    scale   oldMed  oldP90  oldMax  roadMed roadP90 roadMax");
            foreach (var f in finalists)
                Log($"  {f.MirrorName,-10} {f.yawDeg,5:F2} {f.scale,7:F4} {f.oldMed,7:F3} {f.oldP90,7:F3} {f.oldMax,7:F3} " +
                    $"{f.roadMed,7:F3} {f.roadP90,7:F3} {f.roadMax,7:F3}");

            best = chosen;
            return true;
        }

        static int CompareByOldMedian(Candidate a, Candidate b)
        {
            int c = a.oldMed.CompareTo(b.oldMed);
            if (c != 0) return c;
            return a.oldP90.CompareTo(b.oldP90);
        }

        static void AddUnique(List<Candidate> list, Candidate c)
        {
            string key = (c.mirrorX ? "1" : "0") + (c.mirrorZ ? "1" : "0") + "|" +
                         c.yawDeg.ToString("F2") + "|" + c.scale.ToString("F4") + "|" +
                         c.t.x.ToString("F2") + "|" + c.t.z.ToString("F2");
            foreach (var e in list)
            {
                string ek = (e.mirrorX ? "1" : "0") + (e.mirrorZ ? "1" : "0") + "|" +
                            e.yawDeg.ToString("F2") + "|" + e.scale.ToString("F4") + "|" +
                            e.t.x.ToString("F2") + "|" + e.t.z.ToString("F2");
                if (ek == key) return;
            }
            list.Add(c);
        }

        static Candidate SelectByRoad(List<Candidate> finalists, out string rationale)
        {
            // The previously accepted centerline is a traced road-centerline in the exact scene
            // frame; it owns the lateral (XZ) alignment. The AC racing line may sit a few metres
            // to one side of it, but not off the road. The road surface only contributes height
            // (and a sanity gate), because a vertical distance is blind to lateral position: a
            // 2 % larger AC spline can sit at a different road patch with an equally good |dy|.
            var best = finalists[0];
            foreach (var f in finalists)
                if (f.oldMed < best.oldMed - 1e-4f ||
                    (Mathf.Abs(f.oldMed - best.oldMed) <= 1e-4f && f.oldP90 < best.oldP90))
                    best = f;

            rationale = $"lowest previous-centerline 2D median selected: mirror={best.MirrorName} yaw={best.yawDeg:F2} " +
                        $"scale={best.scale:F4} (old med {best.oldMed:F3}, p90 {best.oldP90:F3}; " +
                        $"road vertical med {best.roadMed:F3}, p90 {best.roadP90:F3}).";
            return best;
        }

        static void RefineTranslation(Candidate c, AcData ac, Vector3[] oldPts, KdTree2 oldTree, int[] ids, int rounds)
        {
            var dx = new float[ids.Length];
            var dy = new float[ids.Length];
            var dz = new float[ids.Length];
            for (int r = 0; r < rounds; r++)
            {
                for (int k = 0; k < ids.Length; k++)
                {
                    int id = ids[k];
                    Vector3 mapped = c.Map(ac.pos[id]);
                    int oi = oldTree.Nearest(mapped, out _);
                    Vector3 d = oldPts[oi] - mapped;
                    dx[k] = d.x; dy[k] = d.y; dz[k] = d.z;
                }
                float mx = MedianInPlace(dx);
                float my = MedianInPlace(dy);
                float mz = MedianInPlace(dz);
                if (!Finite(mx) || !Finite(my) || !Finite(mz)) break;
                c.t += new Vector3(mx, my, mz);
                if (Mathf.Abs(mx) + Mathf.Abs(my) + Mathf.Abs(mz) < 0.002f) break;
            }
        }

        static void ScoreOld(Candidate c, AcData ac, Vector3[] oldPts, KdTree2 oldTree, int[] ids,
            out float med, out float p90, out float max, out float dyMed)
        {
            var dists = new float[ids.Length];
            var dys = new float[ids.Length];
            for (int k = 0; k < ids.Length; k++)
            {
                int id = ids[k];
                Vector3 mapped = c.Map(ac.pos[id]);
                int oi = oldTree.Nearest(mapped, out _);
                // Lateral alignment is measured in XZ: the previous centerline's Y carries legacy
                // bake defects (80 m spikes, 40-55 point lag) that must not steer the transform.
                dists[k] = new Vector2(oldPts[oi].x - mapped.x, oldPts[oi].z - mapped.z).magnitude;
                dys[k] = oldPts[oi].y - mapped.y;
            }
            Array.Sort(dists);
            Array.Sort(dys);
            med = PercentileSorted(dists, 0.5f);
            p90 = PercentileSorted(dists, 0.9f);
            max = dists.Length > 0 ? dists[dists.Length - 1] : 0f;
            dyMed = PercentileSorted(dys, 0.5f);
        }

        static void ScoreRoad(Candidate c, AcData ac, RoadSurface road, int stride,
            out float med, out float p90, out float max, out float hitRate)
        {
            int count = (ac.pos.Length + stride - 1) / stride;
            var hits = new List<float>(count);
            for (int i = 0; i < ac.pos.Length; i += stride)
            {
                Vector3 p = c.Map(ac.pos[i]);
                if (road.TryQuery(p, out _, out float d)) hits.Add(d);
            }
            hits.Sort();
            hitRate = count > 0 ? (float)hits.Count / count : 0f;
            med = hits.Count > 0 ? PercentileSorted(hits.ToArray(), 0.5f) : 9999f;
            p90 = hits.Count > 0 ? PercentileSorted(hits.ToArray(), 0.9f) : 9999f;
            max = hits.Count > 0 ? hits[hits.Count - 1] : 9999f;
        }

        static void RefineTranslationByRoad(Candidate c, AcData ac, RoadSurface road, int stride)
        {
            Vector3 origin = c.t;
            float best = CombinedRoadScore(c, ac, road, stride);
            float[] steps = { 4f, 2f, 1f, 0.5f, 0.2f };
            for (int sweep = 0; sweep < 2; sweep++)
            {
                foreach (float step in steps)
                {
                    // Y only: XZ is owned by the previous-centerline fit. A vertical road distance
                    // barely changes with XZ, but allowing XZ drift would let the spline slide onto
                    // a different road patch and silently lose the accepted lateral alignment.
                    for (int sign = -1; sign <= 1; sign += 2)
                    {
                        var test = c.Clone();
                        Vector3 t = test.t;
                        t.y += sign * step;
                        t.y = Mathf.Clamp(t.y, origin.y - 10f, origin.y + 10f);
                        if (t == test.t) continue;
                        test.t = t;
                        float s = CombinedRoadScore(test, ac, road, stride);
                        if (s < best - 1e-4f)
                        {
                            c.t = t;
                            best = s;
                        }
                    }
                }
            }
        }

        static float CombinedRoadScore(Candidate c, AcData ac, RoadSurface road, int stride)
        {
            ScoreRoad(c, ac, road, stride, out float med, out float p90, out _, out float hitRate);
            // Median is the mission objective; p90 breaks ties. A low hit rate means the spline
            // is not over the road mesh (coverage gap or wrong transform), so penalise it rather
            // than letting unqueryable points fall out of the percentile silently.
            return med + 0.2f * p90 + 10f * (1f - hitRate);
        }

        // ------------------------------------------------------------------ direction / walls

        static int[] BuildOrder(int n, bool reverse)
        {
            var order = new int[n];
            if (!reverse)
            {
                for (int i = 0; i < n; i++) order[i] = i;
            }
            else
            {
                // Reverse the travel direction, then rotate so raw AC point 0 (its start/finish
                // origin) stays the first sample of the new order.
                order[0] = 0;
                for (int i = 1; i < n; i++) order[i] = n - i;
            }
            return order;
        }

        static void DetectDirection(Vector3[] mapped, Vector3[] oldPts, out int inc, out int dec, out int eq, out bool reverse)
        {
            var tree = new KdTree2(mapped);
            int n = mapped.Length;
            inc = dec = eq = 0;
            int prev = -1;
            for (int i = 0; i < oldPts.Length; i++)
            {
                int idx = tree.Nearest(oldPts[i], out _);
                if (prev >= 0)
                {
                    int delta = (idx - prev + n) % n;
                    if (delta == 0) eq++;
                    else if (delta <= n / 2) inc++;
                    else dec++;
                }
                prev = idx;
            }
            reverse = dec > inc;
        }

        static void BuildWallPositions(Vector3[] pts, float[] sideLeft, float[] sideRight,
            Vector3[] wallL, Vector3[] wallR)
        {
            for (int i = 0; i < pts.Length; i++)
            {
                Vector3 t = HorizontalTangent(pts, i);
                Vector3 right = Vector3.Cross(Vector3.up, t);
                if (right.sqrMagnitude < 1e-8f) right = Vector3.right;
                right.Normalize();
                Vector3 left = -right;
                wallL[i] = pts[i] + left * sideLeft[i];
                wallR[i] = pts[i] + right * sideRight[i];
            }
        }

        static bool WallSelfCheck(Vector3[] pts, Vector3[] wallL, Vector3[] wallR, MeshVertexGrid grid,
            out float errCorrect, out float errSwapped)
        {
            const int samples = 64;
            var u = new List<float>(256);
            float sumCorrect = 0f, sumSwapped = 0f;
            int used = 0;
            for (int s = 0; s < samples; s++)
            {
                int i = (int)((long)s * pts.Length / samples);
                Vector3 t = HorizontalTangent(pts, i);
                Vector3 right = Vector3.Cross(Vector3.up, t);
                if (right.sqrMagnitude < 1e-8f) continue;
                right.Normalize();
                u.Clear();
                grid.CollectLateral(pts[i], t, right, 30f, 6f, 8f, u);
                if (u.Count < 8) continue;
                u.Sort();
                float uMin = u[Mathf.Clamp((int)(u.Count * 0.02f), 0, u.Count - 1)];
                float uMax = u[Mathf.Clamp((int)(u.Count * 0.98f), 0, u.Count - 1)];
                float leftOff = Vector3.Dot(wallL[i] - pts[i], right);   // negative
                float rightOff = Vector3.Dot(wallR[i] - pts[i], right);  // positive
                sumCorrect += Mathf.Abs(leftOff - uMin) + Mathf.Abs(rightOff - uMax);
                sumSwapped += Mathf.Abs(leftOff - uMax) + Mathf.Abs(rightOff - uMin);
                used++;
            }
            errCorrect = used > 0 ? sumCorrect / used : 0f;
            errSwapped = used > 0 ? sumSwapped / used : 0f;
            Log($"wall side self-check ({used} samples): correct avg err={errCorrect:F3} m, swapped avg err={errSwapped:F3} m");
            return used > 0 && errSwapped < errCorrect - 0.5f;
        }

        static Vector3 HorizontalTangent(Vector3[] pts, int i)
        {
            int n = pts.Length;
            Vector3 d = pts[(i + 1) % n] - pts[(i - 1 + n) % n];
            d.y = 0f;
            if (d.sqrMagnitude < 1e-8f)
            {
                d = pts[(i + 1) % n] - pts[i];
                d.y = 0f;
            }
            return d.sqrMagnitude > 1e-10f ? d.normalized : Vector3.forward;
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
                $"step {totalLength / target:F4} m; refSpeed is raw AC m/s (unscaled).");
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

        // ------------------------------------------------------------------ seeds / reports

        sealed class SeedData
        {
            public string[] ids;
            public Vector3 sfWorld;
            public bool hasSf;
            public Vector3[] cornerWorld;
            public bool[] cornerValid;
        }

        static SeedData CaptureSeed(TrackCenterline track)
        {
            var s = new SeedData();
            s.ids = (track.cornerIds != null && track.cornerIds.Length > 0)
                ? (string[])track.cornerIds.Clone()
                : (string[])CanonicalCornerIds.Clone();

            if (track.points != null && track.startFinishIndex >= 0 && track.startFinishIndex < track.points.Length)
            {
                s.sfWorld = track.points[track.startFinishIndex];
                s.hasSf = true;
            }
            else
            {
                s.sfWorld = track.points != null && track.points.Length > 0 ? track.points[0] : Vector3.zero;
                s.hasSf = track.points != null && track.points.Length > 0;
                Warn("previous asset has no valid startFinishIndex; using point 0 as SF seed.");
            }

            int count = s.ids.Length;
            s.cornerWorld = new Vector3[count];
            s.cornerValid = new bool[count];
            if (track.cornerIndices != null && track.points != null)
            {
                int m = Mathf.Min(count, track.cornerIndices.Length);
                for (int i = 0; i < m; i++)
                {
                    int idx = track.cornerIndices[i];
                    if (idx >= 0 && idx < track.points.Length)
                    {
                        s.cornerWorld[i] = track.points[idx];
                        s.cornerValid[i] = true;
                    }
                }
            }
            int valid = 0;
            foreach (bool v in s.cornerValid) if (v) valid++;
            Log($"seed: cornerIds={count}, valid corner points={valid}, SF valid={s.hasSf}");
            return s;
        }

        static int[] ResolveCornerIndices(SeedData seed, Vector3[] newPts, float step)
        {
            int count = seed.ids.Length;
            var result = new int[count];
            for (int i = 0; i < count; i++)
            {
                if (seed.cornerValid[i])
                {
                    result[i] = NearestIndexXZ(newPts, seed.cornerWorld[i], out float d);
                    Vector3 p = newPts[result[i]];
                    Log($"corner[{i}] id={seed.ids[i]} seed=({F3(seed.cornerWorld[i])}) -> idx={result[i]} " +
                        $"s={result[i] * step:F1} world=({F3(p)}) dXZ={d:F3} m");
                }
                else
                {
                    result[i] = (int)((long)i * newPts.Length / Mathf.Max(1, count));
                    Warn($"corner[{i}] id={seed.ids[i]} had no seed point; using evenly spaced idx {result[i]} (temporary).");
                }
            }
            return result;
        }

        static void Report(AcData ac, Candidate c, RoadSurface road, bool reverse, int inc, int dec, int eq, bool swapped,
            Vector3[] pts, float[] wallL, float[] wallR, float[] speed, float[] curvature, float totalLength, float step,
            int sf, int[] corners, string[] ids, SeedData seed)
        {
            float minY = float.MaxValue, maxY = float.MinValue, maxDy = 0f;
            for (int i = 0; i < pts.Length; i++)
            {
                minY = Mathf.Min(minY, pts[i].y);
                maxY = Mathf.Max(maxY, pts[i].y);
                float dy = Mathf.Abs(pts[(i + 1) % pts.Length].y - pts[i].y);
                if (dy > maxDy) maxDy = dy;
            }
            var widths = new float[pts.Length];
            var lefts = new float[pts.Length];
            var rights = new float[pts.Length];
            for (int i = 0; i < pts.Length; i++)
            {
                lefts[i] = wallL[i];
                rights[i] = wallR[i];
                widths[i] = wallL[i] + wallR[i];
            }
            Array.Sort(widths); Array.Sort(lefts); Array.Sort(rights);

            Log("================ import report ================");
            Log($"source: {ac.pointCount} AC points, detail={ac.detailCount}, direction={(reverse ? "reversed" : "as parsed")}, " +
                $"old-order inc/dec/eq={inc}/{dec}/{eq}");
            Log($"road surface: {road.mode}; wall sides {(swapped ? "SWAPPED" : "kept")}");
            Log($"transform: {c.Formula}");
            Log($"residual: road med/p90/max={c.roadMed:F3}/{c.roadP90:F3}/{c.roadMax:F3} m (hit {c.roadHit:P0}); " +
                $"previous 2D med/p90/max={c.oldMed:F3}/{c.oldP90:F3}/{c.oldMax:F3} m; dyMed={c.oldDyMed:F3}");
            Log($"write frame: x'=scale*(cos*yaw*(mirrorX*x)+sin*yaw*(mirrorZ*z))+tx, " +
                $"y'=scale*y+ty, z'=scale*(-sin*yaw*(mirrorX*x)+cos*yaw*(mirrorZ*z))+tz; " +
                $"ty(applied)={c.t.y:F4} m (asset stays in Diorama elevation frame).");
            Log($"points: count={pts.Length}, totalLength(3D)={totalLength:F3} m, Step={step:F4} m, " +
                $"Y=[{minY:F3},{maxY:F3}], maxAdjacentDY={maxDy:F3} m");
            Log($"refSpeed: raw AC Speed [{Min(speed):F3},{Max(speed):F3}] m/s (not scaled); " +
                $"wallLeft [{lefts[0]:F2},{lefts[lefts.Length - 1]:F2}] m, wallRight [{rights[0]:F2},{rights[rights.Length - 1]:F2}] m, " +
                $"total width [{widths[0]:F2},{widths[widths.Length - 1]:F2}] m (med/p90 {PercentileSorted(widths, 0.5f):F2}/{PercentileSorted(widths, 0.9f):F2})");
            Log($"curvature: [{Min(curvature):F4},{Max(curvature):F4}] 1/m, clamp=0.3");
            Log($"startFinishIndex={sf} (seed world=({F3(seed.sfWorld)}))");
            Log("temporary cornerIndices (final calibration owned by the corner-calibration step):");
            for (int i = 0; i < corners.Length; i++)
                Log($"  [{i}] {ids[i]} idx={corners[i]} s={corners[i] * step:F1} world=({F3(pts[corners[i]])})");
            Log("===============================================");
        }

        // ------------------------------------------------------------------ road surface

        sealed class RoadSurface : IDisposable
        {
            public string mode;
            public bool ready;
            public bool verticalRay;   // road_cats raw mesh: ClosestPoint is unusable on a non-convex mesh,
                                       // a downward ray gives the true road-surface height under the point
            public List<Collider> colliders = new List<Collider>();
            public MeshVertexGrid vertexGrid;
            public MeshVertexGrid selfCheckGrid;
            public GameObject root;

            public bool TryQuery(Vector3 p, out Vector3 q, out float d)
            {
                if (verticalRay)
                {
                    if (Physics.Raycast(p + Vector3.up * 5f, Vector3.down, out RaycastHit hit, 12f))
                    {
                        q = hit.point;
                        d = Mathf.Abs(hit.point.y - p.y);
                        return true;
                    }
                    q = p;
                    d = 9999f;
                    return false;
                }
                if (colliders != null && colliders.Count > 0)
                    return TryClosestColliders(colliders, p, out q, out d);
                if (vertexGrid != null)
                {
                    int idx = vertexGrid.Nearest(p, out d);
                    if (idx >= 0) { q = vertexGrid.VertexAt(idx); return true; }
                }
                q = p;
                d = float.MaxValue;
                return false;
            }

            public void Dispose()
            {
                if (root != null)
                {
                    UnityEngine.Object.DestroyImmediate(root);
                    root = null;
                }
                colliders.Clear();
                vertexGrid = null;
                selfCheckGrid = null;
            }

            public static RoadSurface Build(Vector3[] reference, out GameObject root)
            {
                root = new GameObject("AC_Import_RoadSurface_Temp");
                var r = new RoadSurface { root = root };

                // 0) road_cats raw mesh at identity. Its asset vertices are already scene metres; the
                // model-prefab node carries a bogus x100 scale, so instantiating the prefab is wrong.
                // The mesh is non-convex, so ClosestPoint returns the query point; a vertical ray gives
                // the actual road-surface height under each spline point.
                var roadCatsMesh = AssetDatabase.LoadAssetAtPath<Mesh>(RoadCatsFbx);
                if (roadCatsMesh == null)
                {
                    var imp = AssetImporter.GetAtPath(RoadCatsFbx) as ModelImporter;
                    if (imp != null && !imp.isReadable)
                    {
                        imp.isReadable = true;
                        imp.SaveAndReimport();
                        roadCatsMesh = AssetDatabase.LoadAssetAtPath<Mesh>(RoadCatsFbx);
                    }
                }
                if (roadCatsMesh != null)
                {
                    var rawGo = new GameObject("RoadCats_Raw");
                    rawGo.transform.SetParent(root.transform, false);
                    var rawMf = rawGo.AddComponent<MeshFilter>();
                    rawMf.sharedMesh = roadCatsMesh;
                    var rawMc = rawGo.AddComponent<MeshCollider>();
                    rawMc.sharedMesh = roadCatsMesh;
                    rawMc.convex = false;
                    Physics.SyncTransforms();
                    r.colliders.Add(rawMc);
                    r.verticalRay = true;
                    float hitRate = VerticalHitRate(reference, 64);
                    Log($"road_cats raw MeshCollider: vertical hit {hitRate:P0} on reference");
                    if (hitRate >= 0.5f)
                    {
                        r.mode = "road_cats raw MeshCollider (vertical ray)";
                        r.ready = true;
                        return r;
                    }
                    Warn("road_cats raw vertical hit rate too low; falling back to Env_Road.");
                    r.verticalRay = false;
                    r.colliders.Clear();
                    UnityEngine.Object.DestroyImmediate(rawGo);
                }
                else Warn("road_cats.fbx mesh not readable.");

                // Env_Road is the scene-space bucket built from guia_cats prefab transforms; keep a
                // readable vertex copy for the wall-side self-check even when road_cats colliders win.
                var envMesh = AssetDatabase.LoadAssetAtPath<Mesh>(EnvRoadMeshPath);
                if (envMesh != null)
                {
                    try { r.selfCheckGrid = new MeshVertexGrid(envMesh, 8f); }
                    catch (Exception e) { r.selfCheckGrid = null; Warn("Env_Road vertex grid unavailable: " + e.Message); }
                }

                // 1) road_cats scene prefab meshes as MeshColliders (non-readable meshes are fine for colliders).
                var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(RoadCatsFbx);
                if (prefab != null)
                {
                    GameObject inst = null;
                    bool keep = false;
                    try
                    {
                        inst = (GameObject)PrefabUtility.InstantiatePrefab(prefab);
                        inst.name = "RoadCats_Instance";
                        inst.transform.SetParent(root.transform, false);
                        AddMeshColliders(inst, r.colliders);
                        Physics.SyncTransforms();
                        int before = r.colliders.Count;
                        ValidateColliders(r.colliders);
                        Log($"road_cats: {before} MeshCollider(s), {r.colliders.Count} validated");
                        if (r.colliders.Count > 0)
                        {
                            float med = MedianRoadDistance(reference, r, 64);
                            Log($"road_cats reference XZ median distance: {med:F3} m");
                            if (med <= 5f)
                            {
                                r.mode = "road_cats MeshCollider";
                                r.ready = true;
                                keep = true;
                                return r;
                            }
                            Warn("road_cats colliders do not line up with the previous centerline; trying Env_Road.");
                        }
                    }
                    catch (Exception e)
                    {
                        Warn("road_cats prefab/MeshCollider build failed: " + e.Message);
                    }
                    finally
                    {
                        if (!keep)
                        {
                            if (inst != null) UnityEngine.Object.DestroyImmediate(inst);
                            r.colliders.Clear();
                        }
                    }
                }
                else Warn("road_cats.fbx prefab not found.");

                // 2) Env_Road mesh as a MeshCollider (readable asset, known scene frame).
                if (envMesh != null)
                {
                    GameObject go = null;
                    bool keep = false;
                    try
                    {
                        go = new GameObject("EnvRoad_Collider");
                        go.transform.SetParent(root.transform, false);
                        var mc = go.AddComponent<MeshCollider>();
                        mc.sharedMesh = envMesh;
                        mc.convex = false;
                        Physics.SyncTransforms();
                        r.colliders.Add(mc);
                        ValidateColliders(r.colliders);
                        if (r.colliders.Count > 0)
                        {
                            float med = MedianRoadDistance(reference, r, 64);
                            Log($"Env_Road MeshCollider reference XZ median distance: {med:F3} m");
                            if (med <= 5f)
                            {
                                r.mode = "Env_Road MeshCollider";
                                r.ready = true;
                                keep = true;
                                return r;
                            }
                        }
                    }
                    catch (Exception e) { Warn("Env_Road MeshCollider failed: " + e.Message); }
                    finally
                    {
                        if (!keep)
                        {
                            r.colliders.Clear();
                            if (go != null) UnityEngine.Object.DestroyImmediate(go);
                        }
                    }
                }

                // 3) Nearest-vertex grid over Env_Road (least accurate; recorded).
                if (envMesh != null)
                {
                    try
                    {
                        if (r.vertexGrid == null) r.vertexGrid = r.selfCheckGrid ?? new MeshVertexGrid(envMesh, 8f);
                        float med = MedianVertexDistance(reference, r.vertexGrid, 64);
                        Log($"Env_Road vertex-grid reference XZ median distance: {med:F3} m");
                        if (med <= 5f)
                        {
                            r.mode = "Env_Road vertex grid (fallback)";
                            r.ready = true;
                            return r;
                        }
                        Warn("Env_Road vertex grid does not line up with the previous centerline.");
                    }
                    catch (Exception e) { Warn("Env_Road vertex grid failed: " + e.Message); }
                }

                r.ready = false;
                return r;
            }

            static void AddMeshColliders(GameObject root, List<Collider> outColliders)
            {
                var filters = root.GetComponentsInChildren<MeshFilter>(true);
                foreach (var mf in filters)
                {
                    if (mf.sharedMesh == null || mf.sharedMesh.vertexCount == 0) continue;
                    var existing = mf.GetComponent<MeshCollider>();
                    if (existing != null)
                    {
                        existing.sharedMesh = mf.sharedMesh;
                        existing.convex = false;
                        outColliders.Add(existing);
                        continue;
                    }
                    var mc = mf.gameObject.AddComponent<MeshCollider>();
                    mc.sharedMesh = mf.sharedMesh;
                    mc.convex = false;
                    outColliders.Add(mc);
                }
            }

            static void ValidateColliders(List<Collider> list)
            {
                for (int i = list.Count - 1; i >= 0; i--)
                {
                    var c = list[i];
                    bool ok = c != null;
                    if (ok && c is MeshCollider mc && mc.sharedMesh == null) ok = false;
                    if (ok)
                    {
                        Bounds b = c.bounds;
                        if (b.size.sqrMagnitude < 1e-6f) ok = false;
                    }
                    if (ok)
                    {
                        try
                        {
                            Bounds b = c.bounds;
                            Vector3 probe = b.center + Vector3.up * (b.extents.magnitude + 100f);
                            Vector3 q = c.ClosestPoint(probe);
                            if (!Finite(q) || (q - probe).sqrMagnitude < 1e-6f) ok = false;
                            else if (!Finite(c.ClosestPoint(b.center))) ok = false;
                        }
                        catch
                        {
                            ok = false;
                        }
                    }
                    if (!ok) list.RemoveAt(i);
                }
            }

            static bool TryClosestColliders(List<Collider> list, Vector3 p, out Vector3 q, out float d)
            {
                float best = float.MaxValue;
                q = p;
                bool found = false;
                foreach (var c in list)
                {
                    if (c == null) continue;
                    Bounds b = c.bounds;
                    if (best < float.MaxValue)
                    {
                        Vector3 bc = b.ClosestPoint(p);
                        if ((bc - p).sqrMagnitude >= best) continue;
                    }
                    Vector3 cq;
                    try { cq = c.ClosestPoint(p); }
                    catch { continue; }
                    if (!Finite(cq)) continue;
                    float sq = (cq - p).sqrMagnitude;
                    // A ClosestPoint API that returns the query point for points outside the
                    // collider bounds is unusable; skip it instead of reporting a false zero.
                    if (sq < 1e-12f && !b.Contains(p)) continue;
                    if (sq < best) { best = sq; q = cq; found = true; }
                }
                d = found ? Mathf.Sqrt(best) : float.MaxValue;
                return found;
            }

            static float VerticalHitRate(Vector3[] pts, int samples)
            {
                int hits = 0;
                for (int i = 0; i < samples; i++)
                {
                    int idx = (int)((long)i * pts.Length / samples);
                    if (Physics.Raycast(pts[idx] + Vector3.up * 5f, Vector3.down, out RaycastHit _, 12f)) hits++;
                }
                return samples > 0 ? (float)hits / samples : 0f;
            }

            static float MedianRoadDistance(Vector3[] pts, RoadSurface r, int samples)
            {
                // For the raw road_cats mode this is the median vertical |dy| to the road surface;
                // otherwise the XZ distance to the nearest collider/vertex.
                var ds = new float[samples];
                for (int i = 0; i < samples; i++)
                {
                    int idx = (int)((long)i * pts.Length / samples);
                    if (r.TryQuery(pts[idx], out Vector3 q, out float d))
                        ds[i] = r.verticalRay ? d : new Vector2(q.x - pts[idx].x, q.z - pts[idx].z).magnitude;
                    else
                        ds[i] = 9999f;
                }
                Array.Sort(ds);
                return PercentileSorted(ds, 0.5f);
            }

            static float MedianVertexDistance(Vector3[] pts, MeshVertexGrid grid, int samples)
            {
                var ds = new float[samples];
                for (int i = 0; i < samples; i++)
                {
                    int idx = (int)((long)i * pts.Length / samples);
                    int vi = grid.Nearest(pts[idx], out _);
                    if (vi >= 0)
                    {
                        Vector3 v = grid.VertexAt(vi);
                        ds[i] = new Vector2(v.x - pts[idx].x, v.z - pts[idx].z).magnitude;
                    }
                    else ds[i] = 9999f;
                }
                Array.Sort(ds);
                return PercentileSorted(ds, 0.5f);
            }
        }

        sealed class MeshVertexGrid
        {
            readonly Vector3[] verts;
            readonly Dictionary<Vector2Int, List<int>> cells = new Dictionary<Vector2Int, List<int>>();
            readonly float cell;

            public MeshVertexGrid(Mesh mesh, float cellSize)
            {
                cell = cellSize;
                verts = mesh.vertices;
                if (verts == null || verts.Length == 0) throw new InvalidOperationException("mesh has no readable vertices");
                for (int i = 0; i < verts.Length; i++)
                {
                    var key = new Vector2Int(Mathf.FloorToInt(verts[i].x / cell), Mathf.FloorToInt(verts[i].z / cell));
                    if (!cells.TryGetValue(key, out var l)) cells[key] = l = new List<int>();
                    l.Add(i);
                }
            }

            public Vector3 VertexAt(int idx) => verts[idx];

            public int Nearest(Vector3 p, out float dist)
            {
                int cx = Mathf.FloorToInt(p.x / cell), cz = Mathf.FloorToInt(p.z / cell);
                int bestIdx = -1;
                float best = float.MaxValue;
                for (int radius = 0; radius <= 256; radius++)
                {
                    for (int dx = -radius; dx <= radius; dx++)
                    {
                        for (int dz = -radius; dz <= radius; dz++)
                        {
                            if (Mathf.Max(Mathf.Abs(dx), Mathf.Abs(dz)) != radius) continue;
                            if (!cells.TryGetValue(new Vector2Int(cx + dx, cz + dz), out var l)) continue;
                            foreach (int i in l)
                            {
                                float d2 = (verts[i] - p).sqrMagnitude;
                                if (d2 < best) { best = d2; bestIdx = i; }
                            }
                        }
                    }
                    if (bestIdx >= 0 && Mathf.Sqrt(best) <= radius * cell) break;
                }
                dist = bestIdx >= 0 ? Mathf.Sqrt(best) : float.MaxValue;
                return bestIdx;
            }

            public void CollectLateral(Vector3 center, Vector3 tangent, Vector3 right,
                float radius, float halfLength, float yTolerance, List<float> uOut)
            {
                int minX = Mathf.FloorToInt((center.x - radius) / cell);
                int maxX = Mathf.FloorToInt((center.x + radius) / cell);
                int minZ = Mathf.FloorToInt((center.z - radius) / cell);
                int maxZ = Mathf.FloorToInt((center.z + radius) / cell);
                for (int cx = minX; cx <= maxX; cx++)
                {
                    for (int cz = minZ; cz <= maxZ; cz++)
                    {
                        if (!cells.TryGetValue(new Vector2Int(cx, cz), out var l)) continue;
                        foreach (int i in l)
                        {
                            Vector3 d = verts[i] - center;
                            if (Mathf.Abs(d.y) > yTolerance) continue;
                            if (Mathf.Abs(Vector3.Dot(d, tangent)) > halfLength) continue;
                            uOut.Add(Vector3.Dot(d, right));
                        }
                    }
                }
            }
        }

        // ------------------------------------------------------------------ environment sanity

        static void SanityCheckEnvPrefab()
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(EnvCatsFbx);
            if (prefab == null) { Warn("guia_cats.fbx prefab missing; env footprint sanity skipped."); return; }
            GameObject go = null;
            try
            {
                go = (GameObject)PrefabUtility.InstantiatePrefab(prefab);
                Physics.SyncTransforms();
                var renderers = go.GetComponentsInChildren<Renderer>(true);
                if (renderers.Length == 0) { Warn("guia_cats prefab has no renderers."); return; }
                Bounds b = new Bounds();
                bool hasBounds = false;
                for (int i = 0; i < renderers.Length; i++)
                {
                    var rb = renderers[i].bounds;
                    if (rb.size.sqrMagnitude < 1e-6f) continue;
                    if (!hasBounds) { b = rb; hasBounds = true; }
                    else b.Encapsulate(rb);
                }
                if (!hasBounds) { Warn("guia_cats prefab renderers have empty bounds."); return; }
                float footprint = Mathf.Max(b.size.x, b.size.z);
                Log($"guia_cats scene-prefab bounds: size=({b.size.x:F0},{b.size.y:F0},{b.size.z:F0}) m " +
                    $"footprint={footprint:F0} m, Y=[{b.min.y:F0},{b.max.y:F0}]");
                if (footprint < 500f || footprint > 10000f)
                    Warn($"guia_cats footprint {footprint:F0} m is outside the expected ~2 km scale.");
            }
            catch (Exception e) { Warn("guia_cats sanity failed: " + e.Message); }
            finally
            {
                if (go != null) UnityEngine.Object.DestroyImmediate(go);
            }
        }

        // ------------------------------------------------------------------ math / small helpers

        sealed class KdTree2
        {
            sealed class Node
            {
                public Vector2 p;
                public int index;
                public int left = -1, right = -1;
                public int axis;
            }

            readonly List<Node> nodes = new List<Node>();
            readonly int root;

            public KdTree2(Vector3[] pts)
            {
                var ids = new List<int>(pts.Length);
                for (int i = 0; i < pts.Length; i++) ids.Add(i);
                root = Build(ids, pts, 0);
            }

            int Build(List<int> ids, Vector3[] pts, int depth)
            {
                if (ids.Count == 0) return -1;
                int axis = depth & 1;
                ids.Sort((a, b) => axis == 0
                    ? pts[a].x.CompareTo(pts[b].x)
                    : pts[a].z.CompareTo(pts[b].z));
                int mid = ids.Count / 2;
                int ni = nodes.Count;
                var node = new Node
                {
                    p = new Vector2(pts[ids[mid]].x, pts[ids[mid]].z),
                    index = ids[mid],
                    axis = axis
                };
                nodes.Add(node);
                var left = ids.GetRange(0, mid);
                var right = ids.GetRange(mid + 1, ids.Count - mid - 1);
                node.left = Build(left, pts, depth + 1);
                node.right = Build(right, pts, depth + 1);
                return ni;
            }

            public int Nearest(Vector3 p, out float dist)
            {
                float best = float.MaxValue;
                int bestIdx = -1;
                NearestRec(new Vector2(p.x, p.z), root, ref best, ref bestIdx);
                dist = bestIdx >= 0 ? Mathf.Sqrt(best) : float.MaxValue;
                return bestIdx;
            }

            void NearestRec(Vector2 q, int ni, ref float best, ref int bestIdx)
            {
                if (ni < 0) return;
                var n = nodes[ni];
                float d = (n.p - q).sqrMagnitude;
                if (d < best) { best = d; bestIdx = n.index; }
                float diff = n.axis == 0 ? q.x - n.p.x : q.y - n.p.y;
                int first = diff < 0 ? n.left : n.right;
                int second = diff < 0 ? n.right : n.left;
                NearestRec(q, first, ref best, ref bestIdx);
                if (diff * diff < best) NearestRec(q, second, ref best, ref bestIdx);
            }
        }

        static int[] SampleIds(int n, int stride)
        {
            var ids = new List<int>((n + stride - 1) / stride);
            for (int i = 0; i < n; i += stride) ids.Add(i);
            return ids.ToArray();
        }

        static Vector3 XZBoundsCenter(Vector3[] pts)
        {
            float minX = float.MaxValue, maxX = float.MinValue, minZ = float.MaxValue, maxZ = float.MinValue;
            foreach (var p in pts)
            {
                minX = Mathf.Min(minX, p.x); maxX = Mathf.Max(maxX, p.x);
                minZ = Mathf.Min(minZ, p.z); maxZ = Mathf.Max(maxZ, p.z);
            }
            return new Vector3((minX + maxX) * 0.5f, 0f, (minZ + maxZ) * 0.5f);
        }

        static float MedianY(Vector3[] pts)
        {
            var ys = new float[pts.Length];
            for (int i = 0; i < pts.Length; i++) ys[i] = pts[i].y;
            Array.Sort(ys);
            return PercentileSorted(ys, 0.5f);
        }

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

        static float MedianInPlace(float[] a)
        {
            Array.Sort(a);
            return PercentileSorted(a, 0.5f);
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
