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

        [Header("开场运镜（0DoF 俯视 → 推近 → 倾斜 → 3DoF）")]
        [Tooltip("0DoF 俯视起始距离（米，相机前方）")]
        public float introStartDistance = 2.1f;
        [Tooltip("推近结束距离（米）")]
        public float introZoomDistance = 1.55f;
        [Tooltip("俯视定格时长（秒）")]
        public float introHoldSeconds = 0.5f;
        [Tooltip("推近时长（秒）")]
        public float introZoomSeconds = 2.0f;
        [Tooltip("倾斜时长（秒）")]
        public float introTiltSeconds = 2.2f;
        [Tooltip("倾斜结束时角（度，-90=正俯视，0=水平）——此姿态是 3DoF 起始视角")]
        public float introTiltEndDeg = -38f;
        [Tooltip("3DoF 交还后把地图放平到桌面的时长（秒）；0 = 保持斜板不动")]
        public float introSettleSeconds = 3.0f;

        Transform _worldParent;
        bool _introAnchored;      // intro already froze the pose; Enter() must not re-place it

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
            EnsureWorldParent();
            dioramaRoot.rotation = Quaternion.Euler(pitchDeg, yawOffsetDeg, 0f);
            dioramaRoot.localScale = Vector3.one * Scale;
            dioramaRoot.position = OverviewPos(headYaw);
            AimPreviewHead(headYaw);
        }

        /// <summary>If a previous intro left the diorama parented to the camera (e.g. the
        /// user skipped mid-cinematic), put it back under its world parent first.</summary>
        void EnsureWorldParent()
        {
            if (_worldParent != null && dioramaRoot != null && dioramaRoot.parent != _worldParent)
                dioramaRoot.SetParent(_worldParent, true);
        }

        /// <summary>Where the tabletop diorama sits for a given head yaw (world space).</summary>
        Vector3 OverviewPos(Quaternion headYaw)
        {
            Vector3 head = app.cameraHead != null ? app.cameraHead.position : Vector3.zero;
            Vector3 fwd = Vector3.ProjectOnPlane(headYaw * Vector3.forward, Vector3.up).normalized;
            // slightly below eye level, like looking onto a table
            return head + fwd * viewDistance + Vector3.down * eyeDrop
                   - Quaternion.Euler(pitchDeg, yawOffsetDeg, 0f) * (Scale * trackCenter);
        }

        /// <summary>PC preview has no real head: aim it at the map. On device the SDK owns the pose.</summary>
        void AimPreviewHead(Quaternion headYaw)
        {
#if UNITY_EDITOR
            var headRot = app.cameraHead != null ? app.cameraHead.GetComponent<EditorHeadRotator>() : null;
            if (headRot != null)
            {
                float lookDown = Mathf.Atan2(eyeDrop, viewDistance) * Mathf.Rad2Deg + pitchDeg;
                headRot.SetPreviewLook(lookDown, headYaw.eulerAngles.y);
            }
#endif
        }

        /// <summary>Preview head pitch right now (0 before any look was set).</summary>
        float PreviewPitchNow()
        {
            var headRot = app.cameraHead != null ? app.cameraHead.GetComponent<EditorHeadRotator>() : null;
            return headRot != null && headRot.HasPreviewPose ? headRot.PreviewPitch : 0f;
        }

        /// <summary>Ramp the preview head from its settle-start pitch to the table view.</summary>
        void AimPreviewHeadRamp(Quaternion headYaw, float startPitch, float k)
        {
#if UNITY_EDITOR
            var headRot = app.cameraHead != null ? app.cameraHead.GetComponent<EditorHeadRotator>() : null;
            if (headRot == null) return;
            float lookDown = Mathf.Atan2(eyeDrop, viewDistance) * Mathf.Rad2Deg + pitchDeg;
            headRot.SetPreviewLook(Mathf.LerpAngle(startPitch, lookDown, k), headYaw.eulerAngles.y);
#endif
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
            EnsureWorldParent();
            var head = app.cameraHead;
            Quaternion yaw = head != null ? Quaternion.Euler(0f, head.eulerAngles.y, 0f) : Quaternion.identity;
            if (_introAnchored) _introAnchored = false;   // keep the exact pose the intro handed over
            else PlaceInFront(yaw);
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

        /// <summary>Opening sequence: 0DoF head-locked top-down map of the circuit →
        /// camera pushes in → map tilts into 3D → hand-over to 3DoF (world-anchored
        /// tabletop the player can look around).</summary>
        public IEnumerator PlayIntro()
        {
            var hud = app.hud;
            hud.ShowMode(0);
            hud.SetGhostLabel(app.strings.Ui("edition_tag", false), app.strings.Ui("edition_tag", true));
            var head = app.cameraHead;
            if (head == null) yield break;
            _worldParent = dioramaRoot.parent;
            var origParent = _worldParent;

            // ---- phase 1 (0DoF): glued to the view, map face-on = top-down circuit ----
            dioramaRoot.SetParent(head, false);
            dioramaRoot.localRotation = Quaternion.Euler(-90f, 0f, 0f);   // top face toward the viewer
            dioramaRoot.localPosition = new Vector3(0f, 0.02f, introStartDistance);
            dioramaRoot.localScale = Vector3.one * (Scale * introStartScaleK);
            for (float t = 0f; t < introHoldSeconds; t += Time.deltaTime) yield return null;

            // ---- phase 2: dolly in + grow to full scale (still 0DoF) ----
            for (float t = 0f; t < introZoomSeconds; t += Time.deltaTime)
            {
                float k = Mathf.SmoothStep(0f, 1f, t / introZoomSeconds);
                dioramaRoot.localPosition = new Vector3(0f, 0.02f, Mathf.Lerp(introStartDistance, introZoomDistance, k));
                dioramaRoot.localScale = Vector3.one * Mathf.Lerp(Scale * introStartScaleK, Scale, k);
                yield return null;
            }
            dioramaRoot.localPosition = new Vector3(0f, 0.02f, introZoomDistance);
            dioramaRoot.localScale = Vector3.one * Scale;

            // narration starts here and plays through the tilt / settle.
            // Prefer the single continuous recording (Assets/_Project/Resources/intro_full.wav);
            // subtitles still step per cue using the original VO lengths as weights.
            var introFull = Resources.Load<AudioClip>("intro_full");
            if (introFull != null) app.narration.PlayIntroFull(app.strings.intro, introFull);
            else app.narration.PlayCues(app.strings.intro);

            // ---- phase 3: tilt out of top-down into oblique 3D (still glued) ----
            var tiltFrom = Quaternion.Euler(-90f, 0f, 0f);
            var tiltTo = Quaternion.Euler(introTiltEndDeg, 0f, 0f);
            for (float t = 0f; t < introTiltSeconds; t += Time.deltaTime)
            {
                float k = Mathf.SmoothStep(0f, 1f, t / introTiltSeconds);
                dioramaRoot.localRotation = Quaternion.Slerp(tiltFrom, tiltTo, k);
                yield return null;
            }

            // ---- phase 4a: hand over to 3DoF at the EXACT pose (no jump) ----
            _worldParent = origParent;
            Vector3 startPos = dioramaRoot.position;
            Quaternion startRot = dioramaRoot.rotation;
            dioramaRoot.SetParent(origParent, true);   // world pose preserved -> pixel-identical switch
            dioramaRoot.localScale = Vector3.one * Scale;
            _introAnchored = true;                     // Enter() must not re-place it afterwards

            // ---- phase 4b: settle the map FLAT onto the table. A world-anchored tilted
            // plane reads as a diagonal "roll" as soon as the player turns their head;
            // laying it horizontal keeps the horizon level from every yaw. ----
            if (introSettleSeconds > 0.01f)
            {
                float startPreviewPitch = PreviewPitchNow();
                for (float t = 0f; t < introSettleSeconds; t += Time.deltaTime)
                {
                    float k = Mathf.SmoothStep(0f, 1f, t / introSettleSeconds);
                    Quaternion hy = Quaternion.Euler(0f, head.eulerAngles.y, 0f);
                    dioramaRoot.position = Vector3.Lerp(startPos, OverviewPos(hy), k);
                    dioramaRoot.rotation = Quaternion.Slerp(startRot, Quaternion.Euler(pitchDeg, yawOffsetDeg, 0f), k);
                    AimPreviewHeadRamp(hy, startPreviewPitch, k);
                    yield return null;
                }
                Quaternion yawEnd = Quaternion.Euler(0f, head.eulerAngles.y, 0f);
                dioramaRoot.position = OverviewPos(yawEnd);
                dioramaRoot.rotation = Quaternion.Euler(pitchDeg, yawOffsetDeg, 0f);
                AimPreviewHead(yawEnd);
            }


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
