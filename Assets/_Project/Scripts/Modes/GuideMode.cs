using System.Collections;
using System.Collections.Generic;
using UnityEngine;

namespace GhostLap
{
    /// <summary>Track-guide mode: glowing safety fences, station beacons, head-relative compass to the next station.</summary>
    public class GuideMode : MonoBehaviour
    {
        public Transform dioramaRoot;
        public Beacon beaconPrefab;
        public Material fenceMat;
        public int metersPerDioramaUnit = 1500;   // display distance scale

        Beacon[] stations;
        int current = -1;
        Mesh fenceMesh;
        GameObject fenceGo;
        AppController app => AppController.I;

        public void Init()
        {
            var strings = app.strings;
            var track = app.track;
            stations = new Beacon[strings.guide.Length];
            // station anchor points: map to track landmarks where possible
            Vector3 lighthouse = track.points[HighestPointIdx()];
            Vector3 sf = track.points[track.startFinishIndex];
            for (int i = 0; i < strings.guide.Length; i++)
            {
                var st = strings.guide[i];
                var fake = new StringsData.Corner
                {
                    id = st.id, order = i + 1,
                    nameZh = st.nameZh, nameEn = st.nameEn,
                    namePt = "", blurbZh = st.descZh, blurbEn = st.descEn, theater = false
                };
                var b = Instantiate(beaconPrefab);
                b.transform.SetParent(dioramaRoot, false);
                b.transform.localPosition = StationPos(st.id, track, sf, lighthouse);
                b.Build(fake, app.pillarMat, app.uiFont, false);
                var idx = i;
                b.target.onClick.AddListener(() => SelectStation(idx));
                stations[i] = b;
            }
            BuildFences();
            if (fenceGo != null) fenceGo.SetActive(false);
            foreach (var b in stations) if (b != null) b.SetVisible(false);   // hidden until guide mode
        }

        Vector3 StationPos(string id, TrackCenterline track, Vector3 sf, Vector3 lighthouse)
        {
            int theaterCorner = app.strings.GetTheaterCorner() != null
                ? System.Array.FindIndex(app.strings.corners, c => c.theater) : 2;
            switch (id)
            {
                case "st1": return track.points[track.cornerIndices[theaterCorner]];                    // 葡京弯看台A
                case "st2": return track.points[track.cornerIndices[1]];                                // 东方弯
                case "st3": return track.points[track.cornerIndices[8]];                                // 水塘发夹弯(美高)
                case "st4": return track.points[track.cornerIndices[10]];                               // 渔翁弯
                case "st5": return sf;                                                                  // 主看台/大直路
                case "st6": return lighthouse;                                                          // 东望洋灯塔
                default: return sf;
            }
        }

        int HighestPointIdx()
        {
            int best = 0;
            for (int i = 0; i < app.track.Count; i++)
                if (app.track.points[i].y > app.track.points[best].y) best = i;
            return best;
        }

        /// <summary>Vertical glowing fence strips along the track edge near three danger zones.</summary>
        void BuildFences()
        {
            var track = app.track;
            int theaterCorner = System.Array.FindIndex(app.strings.corners, c => c.theater);
            float sLisboa = track.ArcAt(track.cornerIndices[Mathf.Max(0, theaterCorner)]);
            float sMelco = track.ArcAt(track.cornerIndices[8]);
            float sSolitude = track.ArcAt(track.cornerIndices[7]);
            float[][] zones =
            {
                new[] { sLisboa - 220f, sLisboa + 40f },
                new[] { sMelco - 45f, sMelco + 45f },
                new[] { sSolitude - 60f, sSolitude + 60f }
            };
            List<Vector3> verts = new List<Vector3>();
            List<int> tris = new List<int>();
            foreach (var z in zones)
            {
                for (int side = -1; side <= 1; side += 2)
                {
                    float s = z[0];
                    float sEnd = z[1];
                    int seg = 0;
                    while (s < sEnd)
                    {
                        Vector3 p = track.GetPosition(s);
                        Vector3 t = track.GetTangent(s);
                        Vector3 outDir = Vector3.Cross(Vector3.up, t).normalized * side;
                        Vector3 baseA = p + outDir * 5.5f;
                        Vector3 baseB = track.GetPosition(Mathf.Min(s + 4f, sEnd)) + outDir * 5.5f;
                        verts.Add(baseA); verts.Add(baseA + Vector3.up * 1.4f);
                        verts.Add(baseB); verts.Add(baseB + Vector3.up * 1.4f);
                        int bIdx = seg * 4;
                        tris.AddRange(new[] { bIdx, bIdx + 2, bIdx + 1, bIdx + 1, bIdx + 2, bIdx + 3 });
                        seg++;
                        s += 4f;
                    }
                }
            }
            fenceMesh = new Mesh();
            fenceMesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
            fenceMesh.SetVertices(verts);
            fenceMesh.SetTriangles(tris, 0);
            fenceGo = new GameObject("SafetyFences");
            fenceGo.transform.SetParent(dioramaRoot, false);
            var mf = fenceGo.AddComponent<MeshFilter>();
            mf.sharedMesh = fenceMesh;
            var mr = fenceGo.AddComponent<MeshRenderer>();
            mr.sharedMaterial = fenceMat;
            mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        }

        public void Enter()
        {
            if (fenceGo != null) fenceGo.SetActive(true);
            foreach (var b in stations) if (b != null) b.SetVisible(true);
            app.hud.ShowMode(3);
            SelectStation(0);
        }

        public void Exit()
        {
            if (fenceGo != null) fenceGo.SetActive(false);
            foreach (var b in stations) if (b != null) b.SetVisible(false);
        }

        /// <summary>HUD button: advance to the next guide station.</summary>
        public void NextStation()
        {
            if (stations == null || stations.Length == 0) return;
            SelectStation((current + 1) % stations.Length);
        }

        void SelectStation(int idx)
        {
            current = idx;
            var st = app.strings.guide[idx];
            app.hud.SetStation(st.nameZh, st.nameEn, st.descZh, st.descEn, false);
            UpdateCompass();
        }

        void UpdateCompass()
        {
            if (current < 0 || app.cameraHead == null) return;
            Vector3 target = dioramaRoot.TransformPoint(stations[current].transform.localPosition);
            Vector3 head = app.cameraHead.position;
            Vector3 to = Vector3.ProjectOnPlane(target - head, Vector3.up).normalized;
            Vector3 fwd = Vector3.ProjectOnPlane(app.cameraHead.forward, Vector3.up).normalized;
            float ang = Vector3.SignedAngle(fwd, to, Vector3.up);
            app.hud.SetCompass(ang);
            float real = Vector3.Distance(head, target) / OverviewMode.Scale;
            app.hud.SetStationDistance(real);
        }

        void Update()
        {
            if (current < 0) return;
            UpdateCompass();
            if (app.input != null && app.input.ConfirmPressed)
                SelectStation((current + 1) % stations.Length);
        }
    }
}
