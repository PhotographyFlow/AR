using System.Collections;
using UnityEngine;

namespace GhostLap
{
    /// <summary>Tabletop 1:1500 diorama — full-lap ghost comet, corner beacons, intro reveal.</summary>
    public class OverviewMode : MonoBehaviour
    {
        public const float Scale = 1f / 1500f;
        /// <summary>默认摆放距离（米）——俯视构图：贴近+压低，剧场模式进出时沿用。</summary>
        public const float DefaultViewDistance = 1.8f;

        [Header("开场构图（沙盘相对头部）")]
        [Tooltip("沙盘中心离头部多远（米）")]
        public float viewDistance = DefaultViewDistance;
        [Tooltip("沙盘低于视线多少（米）——越大越像从上方俯视")]
        public float eyeDrop = 0.9f;
        [Tooltip("沙盘绕竖轴旋转（度）——改变开场看到城市的哪一侧")]
        public float yawOffsetDeg = 0f;
        [Tooltip("沙盘俯仰（度）——0 = 水平放置")]
        public float pitchDeg = 0f;
        [Tooltip("开场生长动画的起始缩放（1 = 不放大，0.5 = 由小放大一倍）")]
        public float introStartScaleK = 0.5f;

        public Transform dioramaRoot;
        public GhostCar ghost;
        public TrailRibbon trail;
        public GameObject carMesh;
        public Beacon beaconPrefab;
        Beacon[] beacons;
        Vector3 trackCenter;
        AppController app => AppController.I;
        public bool BeaconsBuilt { get; private set; }

        public void Init()
        {
            var track = app.track;
            var strings = app.strings;
            trackCenter = Vector3.zero;
            foreach (var p in track.points) trackCenter += p;
            trackCenter /= track.Count;

            beacons = new Beacon[strings.corners.Length];
            for (int i = 0; i < strings.corners.Length; i++)
            {
                var data = strings.corners[i];
                if (i >= track.cornerIndices.Length) break;
                var b = Instantiate(beaconPrefab);
                b.transform.SetParent(dioramaRoot, false);
                b.transform.localPosition = track.points[track.cornerIndices[i]];
                b.Build(data, app.pillarMat, app.uiFont, data.theater);
                b.target.onClick.AddListener(() => OnBeacon(b));
                beacons[i] = b;
            }
            BeaconsBuilt = true;
            SetBeaconWorldHeight(0.5f, 0.4f);
            if (dioramaRoot != null)
            {
                dioramaRoot.localScale = Vector3.one * Scale;
            }
            if (carMesh != null) carMesh.SetActive(false);
            if (ghost != null) ghost.Playing = false;
        }

        /// <summary>Resize beacons so pillars stand ~heightWorld meters in world space.</summary>
        void SetBeaconWorldHeight(float pillarWorld, float labelWorld)
        {
            if (beacons == null) return;
            foreach (var b in beacons)
            {
                if (b == null) continue;
                float k = pillarWorld / Mathf.Max(0.01f, b.height);
                b.transform.localScale = new Vector3(k, k, k);
            }
        }

        public void PlaceInFront(Quaternion headYaw)
        {
            dioramaRoot.rotation = Quaternion.Euler(pitchDeg, yawOffsetDeg, 0f);
            dioramaRoot.localScale = Vector3.one * Scale;
            Vector3 head = app.cameraHead != null ? app.cameraHead.position : Vector3.zero;
            Vector3 fwd = Vector3.ProjectOnPlane(headYaw * Vector3.forward, Vector3.up).normalized;
            // slightly below eye level, like looking onto a table
            dioramaRoot.position = head + fwd * viewDistance + Vector3.down * eyeDrop - dioramaRoot.rotation * (Scale * trackCenter);
        }

        void Update()
        {
            if (app == null || app.hud == null || ghost == null) return;
            if (app.State == AppState.Overview || app.State == AppState.Intro)
            {
                app.hud.SetSpeed(ghost.SpeedKmh, ghost.ax, ghost.ay);
                app.hud.SetLap(ghost.time);
            }
        }

        public void Enter()
        {
            if (!BeaconsBuilt && app != null) Init();   // defensive: Start may have failed earlier
            var head = app.cameraHead;
            Quaternion yaw = head != null ? Quaternion.Euler(0f, head.eulerAngles.y, 0f) : Quaternion.identity;
            PlaceInFront(yaw);
            SetBeaconWorldHeight(0.5f, 0.4f);
            if (beacons != null) foreach (var b in beacons) if (b != null) b.SetVisible(true);
            if (dioramaRoot != null)
                foreach (var n in new[] { "NeonCenterline", "NeonEdgeLeft", "NeonEdgeRight" })
                {
                    var t = dioramaRoot.Find(n);
                    if (t != null) t.gameObject.SetActive(true);
                }
            if (carMesh != null) carMesh.SetActive(false);
            if (trail != null) trail.enabled = true;
            if (ghost != null) { ghost.Playing = true; ghost.TimeScale = 1f; }
            app.hud.ShowMode(1);
            app.hud.SetGhostLabel(app.strings.Ui("ghost_label", false), app.strings.Ui("ghost_label", true));
            app.hud.SetHint(app.strings.Ui("select_hint", false), app.strings.Ui("select_hint", true));
            app.hud.HideCornerCard();
        }

        public void Exit()
        {
            foreach (var b in beacons) if (b != null) b.SetVisible(false);
            app.hud.HideCornerCard();
        }

        void OnBeacon(Beacon b)
        {
            app.hud.ShowCornerCard(b.corner, false);
            // the "enter theater" button's persistent listener (AppController.ToTheater) is wired by the scene builder
        }

        void EnterTheater() => app.ToTheater();

        /// <summary>Intro reveal: diorama grows in while intro narration plays.</summary>
        public IEnumerator PlayIntro()
        {
            var hud = app.hud;
            hud.ShowMode(0);
            hud.SetGhostLabel(app.strings.Ui("edition_tag", false), app.strings.Ui("edition_tag", true));
            var head = app.cameraHead;
            Quaternion yaw = head != null ? Quaternion.Euler(0f, head.eulerAngles.y, 0f) : Quaternion.identity;
            PlaceInFront(yaw);
            dioramaRoot.localScale = Vector3.one * (Scale * introStartScaleK);
            dioramaRoot.rotation = Quaternion.Euler(pitchDeg, yawOffsetDeg, 0f);
            float dur = 2.2f;
            for (float t = 0f; t < dur; t += Time.deltaTime)
            {
                float k = Mathf.SmoothStep(introStartScaleK, 1f, t / dur);
                dioramaRoot.localScale = Vector3.one * (Scale * k);
                yield return null;
            }
            dioramaRoot.localScale = Vector3.one * Scale;
            app.narration.PlayCues(app.strings.intro);
            // light the corners one by one while narration runs
            float step = Mathf.Max(0.6f, app.narration.TotalIntroLength() / Mathf.Max(1, beacons.Length));
            float next = 1.5f;
            float timer = 0f;
            for (int i = 0; i < beacons.Length; i++)
            {
                while (timer < next) { timer += Time.deltaTime; yield return null; }
                next += step;
                if (beacons[i] != null) beacons[i].SetVisible(true);
            }
        }
    }
}
