using System.Collections;
using System.Reflection;
using UnityEngine;

namespace GhostLap
{
    public enum AppState { Intro, Overview, Theater, Guide, Driver }

    /// <summary>App-level state machine and service wiring. One instance in the scene, refs assigned by the scene builder.</summary>
    public class AppController : MonoBehaviour
    {
        public static AppController I { get; private set; }

        [Header("Services")]
        public IUXInput input;
        public RaySelector raySelector;
        public NarrationPlayer narration;
        public HudController hud;

        [Header("Rigs")]
        public Transform cameraHead;      // tracked head (or editor camera)
        public Transform dioramaRoot;     // env + track + cars, transforms between overview/theater scales
        public OverviewMode overview;
        public TheaterMode theater;
        public GuideMode guide;
        public DriverMode driver;

        [Header("Locomotion")]
        [Tooltip("运行时自动挂载到本物体（Start），TheaterMode 的 1:1 转场会临时把速度设为 0")]
        public CameraLocomotion locomotion;

        [Header("Content")]
        public TrackCenterline track;
        public TelemetryClip clip;
        public StringsData strings;

        [Header("Shared Materials / Font (assigned by scene builder)")]
        public Material pillarMat;
        public Material labelMat;
        public Material fenceMat;
        public Material hologramA;   // Schumacher cyan
        public Material hologramB;   // Häkkinen red
        public Font uiFont;          // embedded CJK font for legacy UI Text

        public AppState State { get; private set; } = AppState.Intro;

        void Awake()
        {
            I = this;
        }

        void Start()
        {
            if (input == null)
                input = Application.isEditor && Camera.main != null ? (IUXInput)new EditorInput(Camera.main) : new RokidInput();
            if (cameraHead == null && Camera.main != null) cameraHead = Camera.main.transform;

            // Attach locomotion at runtime instead of relying on the scene: a rebuilt
            // Main scene (09 Build Main Scene) would silently drop a manual component.
            if (cameraHead != null)
            {
                locomotion = GetComponent<CameraLocomotion>();
                if (locomotion == null) locomotion = gameObject.AddComponent<CameraLocomotion>();
                locomotion.Init(input, cameraHead, cameraHead);

                // Sprint 9: the laser rides the LocomotionRoot (not the tracked rig), so the
                // pointer moves/turns with the same wrapper that owns camera locomotion.
                if (input != null)
                    input.SetLocomotionReference(cameraHead, locomotion.LocomotionRoot);

                // The app owns Back (B/Q/Esc) for in-app mode changes; the SDK's escape-exit
                // policy must not consume the same key to quit/reload.
                DisableDeviceEscapeExit(cameraHead);
            }
            else
            {
                Debug.LogWarning("[GhostLap] AppController: cameraHead missing — camera locomotion disabled.");
            }

            if (raySelector == null) raySelector = GetComponentInChildren<RaySelector>();
            if (raySelector != null) raySelector.input = input;
            if (hud == null) hud = GetComponentInChildren<HudController>();
            if (narration != null)
            {
                // single forwarding handler; -= first so a repeated Start can't double-subscribe
                if (_subtitleHandler == null) _subtitleHandler = OnNarrationSubtitle;
                narration.OnSubtitle -= _subtitleHandler;
                narration.OnSubtitle += _subtitleHandler;
            }
            overview.Init();
            theater.Init();
            guide.Init();
            if (driver == null)
            {
                driver = GetComponent<DriverMode>();
                if (driver == null) driver = gameObject.AddComponent<DriverMode>();
            }
            if (hud != null) hud.BindDriverModeActions(ToDriver, ToOverview);
            // TheaterMode.Init only turns the second car's MESH off; its root and ribbon are
            // still live until the first theater entry. OverviewMode owns only CarA, so park
            // CarB here: the tabletop must be a pure city with no car/ribbon until
            // TheaterMode.Enter activates both cars.
            if (theater != null && theater.carB != null) theater.carB.gameObject.SetActive(false);
            if (theater != null && theater.trailB != null) theater.trailB.enabled = false;
            ApplyLocomotionProfile(AppState.Intro);
            if (hud != null && theater != null)
            {
                // Btn_Follow now cycles the theater view: Follow -> Classic -> Free -> Follow.
                hud.BindFollowToggle(theater.CycleCameraMode);
                hud.SetFollowActive(theater.FollowCar);
                // Default theater view is Follow; the mode cycle re-labels the button itself.
                hud.SetCameraModeLabel("视角: 追随", true);
            }
            if (hud != null && locomotion != null)
            {
                // Sprint 9 elevation pad: a tap = gentle 4 cm step; holding = smooth controlled
                // climb/descent (CameraLocomotion adds the hold to ElevateAxis).
                hud.BindElevationActions(
                    () => locomotion.AddVerticalStep(0.04f),
                    () => locomotion.SetHoldElevation(1f),
                    () => locomotion.SetHoldElevation(0f),
                    () => locomotion.AddVerticalStep(-0.04f),
                    () => locomotion.SetHoldElevation(-1f),
                    () => locomotion.SetHoldElevation(0f));
            }
            EnterIntro();
        }

        /// <summary>Clears ONLY the SDK's private escape-exit flag: Back/Esc must stay inside the
        /// app (AppController.Update owns it). USB-disconnect quit and the system-version checks
        /// are left intact. Reflection is used because the field is private in Rokid's assembly;
        /// a missing component/field only logs and leaves the policy untouched.</summary>
        static void DisableDeviceEscapeExit(Transform head)
        {
            if (head == null) return;

            var handler = head.GetComponent<Rokid.UXR.Module.DeviceEventHandler>();
            if (handler == null)
            {
                Debug.LogWarning("[GhostLap] AppController: DeviceEventHandler not found on cameraHead — escape-exit policy unchanged.");
                return;
            }

            var field = typeof(Rokid.UXR.Module.DeviceEventHandler)
                .GetField("responseToEscape", BindingFlags.Instance | BindingFlags.NonPublic);
            if (field == null || field.FieldType != typeof(bool))
            {
                Debug.LogWarning("[GhostLap] AppController: DeviceEventHandler.responseToEscape not found — escape-exit policy unchanged.");
                return;
            }

            field.SetValue(handler, false);
            Debug.Log("[GhostLap] AppController: DeviceEventHandler.responseToEscape = false (Back stays in-app).");
        }

        System.Action<string, string> _subtitleHandler;

        void OnNarrationSubtitle(string zh, string en)
        {
            if (hud != null) hud.SetSubtitle(zh, en);
        }

        /// <summary>Wipe the shared subtitle line on mode changes so a line from the
        /// previous mode never lingers over the new scene.</summary>
        void ClearSubtitle()
        {
            if (hud != null) hud.SetSubtitle("", "");
        }

        void OnDestroy()
        {
            if (narration != null && _subtitleHandler != null)
                narration.OnSubtitle -= _subtitleHandler;
            _subtitleHandler = null;
        }

        void Update()
        {
            if (input == null) return;
            if (input.RecenterPressed && cameraHead != null) Recenter();
            switch (State)
            {
                case AppState.Intro:
                    if (input.BackPressed) ToOverview();
                    break;
                case AppState.Overview:
                    // Back closes the corner card first (which also hands the orbit back and
                    // smooth-returns to the pre-orbit base). Overview has no other Back action,
                    // so a press with no card open does nothing — it never leaves the mode.
                    if (input.BackPressed && overview != null && overview.HasCornerFocus)
                        overview.DismissCorner(true);
                    break;
                case AppState.Theater:
                    if (input.BackPressed) ToOverview();
                    break;
                case AppState.Driver:
                    if (input.BackPressed) ToOverview();
                    break;
            }
        }

        public void Recenter()
        {
            if (cameraHead == null) return;
            // The tabletop→1:1 zoom owns the diorama pose; a recenter during those 3.6 s
            // would be overwritten on the next zoom frame (and could snap the head under it).
            if (State == AppState.Theater && theater != null && theater.IsZooming) return;
            // Follow owns the camera translation: turn it off first (keeping the current
            // pose) or the next follow frame would overwrite RecenterInFront.
            if (State == AppState.Theater && theater != null && theater.FollowCar) theater.ToggleFollowCar();
            // Overview corner focus also owns the camera translation (beacon orbit): dismiss it
            // with an instant handover — DismissCorner(false) = StopOrbit(true), keep the current
            // pose — BEFORE ResetOffset restores the global base by itself. DismissCorner(true)
            // would fly back to the pre-orbit base and then get reset again (two motions).
            if (State == AppState.Overview && overview != null && overview.HasCornerFocus)
                overview.DismissCorner(false);
            // Overview point-focus also owns the camera translation: drop it before re-placing
            // the table so Recenter restores the global sand-table view, not the focused corner.
            if (State != AppState.Theater && locomotion != null) locomotion.ClearFollowTarget(false);
            // Zero the locomotion offset FIRST: ResetOffset also drops the accumulated turn yaw
            // (CameraLocomotion contract), and every placement below anchors on cameraHead's
            // position/yaw — content must be re-placed against the rested head, not the
            // walked-off or turned-away one. Do not reorder, and never write root rotation here.
            if (locomotion != null) locomotion.ResetOffset();
            // The laser must recalibrate AFTER ResetOffset rewinds the LocomotionRoot yaw (and
            // after ClearFollowTarget above): zeroing against the pre-recenter head forward would
            // leave the pointer aiming at where the user used to look. Content re-placement below
            // does not move the head, so calibrating here is already against the final pose.
            if (input != null) input.ResetPointerZero();
            // 3DoF: re-anchor content in front of the current head yaw
            float yaw = cameraHead.eulerAngles.y;
            Quaternion q = Quaternion.Euler(0f, yaw, 0f);
            if (State == AppState.Theater)
            {
                // keep the 1:1 city anchored at the track (the overview re-placement would
                // shrink it back to the 1:1500 sand table)
                theater.RecenterInFront(q);
                return;
            }
            if (State == AppState.Driver && driver != null)
            {
                driver.RecenterInFront(q);
                return;
            }
            StartCoroutine(RepositionContent(q));
        }

        IEnumerator RepositionContent(Quaternion headYaw)
        {
            yield return null;
            overview.PlaceInFront(headYaw);
        }

        /// <summary>Per-state movement + turn envelope. Overview is a close-up sand table (slow
        /// walk, tighter radius); Theater opens up to the wide 1:1 radius. Turn speed rides the
        /// same call so in-place yaw can never lag a mode switch. The world floor belongs to
        /// Overview only — it is derived from the live diorama transform by OverviewMode and
        /// cleared everywhere else so a sand-table floor can never clamp a 1:1 theater walk.</summary>
        public void ApplyLocomotionProfile(AppState state)
        {
            if (locomotion == null) return;
            switch (state)
            {
                case AppState.Overview:
                    locomotion.SetProfile(0.45f, 0.35f, 6.5f, true, -2.0f, 2.5f);
                    locomotion.SetTurnProfile(65f, true);
                    break;
                case AppState.Theater:
                    locomotion.SetProfile(1.8f, 0.75f, 35f, true, -1.2f, 10.0f);
                    locomotion.SetTurnProfile(75f, true);
                    locomotion.SetWorldFloorY(null);   // at 1:1 the road itself is the floor
                    break;
                default:   // Intro / Guide
                    locomotion.SetProfile(0.45f, 0.35f, 5.0f, true);
                    locomotion.SetTurnProfile(65f, true);
                    locomotion.SetWorldFloorY(null);   // drop a sand-table floor left by Overview
                    break;
            }
        }

        public void EnterIntro()
        {
            State = AppState.Intro;
            if (locomotion != null) locomotion.ClearFollowTarget(false);   // no cross-state tug-of-war
            // The opening cinematic never shows speed/lap telemetry; make the clean state
            // explicit here so no earlier mode's HUD state can leak into the intro.
            if (hud != null) hud.SetTelemetryVisible(false);
            ApplyLocomotionProfile(State);
            _introFlow = StartCoroutine(IntroFlow());
        }

        Coroutine _introFlow;
        bool _introCinematicPlaying;

        IEnumerator IntroFlow()
        {
            _introCinematicPlaying = true;
            yield return overview.PlayIntro();
            _introCinematicPlaying = false;
            while (narration.Playing) yield return null;
            yield return new WaitForSeconds(0.8f);
            if (State == AppState.Intro) ToOverview();
        }

        public void ToOverview()
        {
            ClearSubtitle();
            if (State == AppState.Theater) theater.Exit();   // Exit clears follow + HUD toggle
            if (State == AppState.Driver && driver != null) driver.Exit();
            if (State == AppState.Guide && guide != null) guide.Exit();
            if (State == AppState.Intro)
            {
                // Skipping mid-cinematic: stop PlayIntro as well, or it keeps reparenting /
                // animating the diorama behind Overview's back (and can leave the frozen
                // 3DoF pose armed for the next Enter after the theater).
                if (_introCinematicPlaying)
                {
                    if (_introFlow != null) StopCoroutine(_introFlow);
                    _introFlow = null;
                    _introCinematicPlaying = false;
                    overview.AbortIntro();
                }
                if (narration != null) narration.StopAll();
            }
            State = AppState.Overview;
            ApplyLocomotionProfile(State);
            // Sand-table Overview is telemetry-free: re-assert the hidden cluster on every
            // entry (Overview.Enter/ShowMode do too) so a transition can never re-show it.
            if (hud != null) hud.SetTelemetryVisible(false);
            if (locomotion != null)
            {
                locomotion.StopOrbit(false);
                locomotion.ClearFollowTarget(false);
            }
            overview.Enter();
        }

        public void ToTheater()
        {
            ClearSubtitle();
            // Drop any Overview beacon-focus follow before the 1:1 zoom owns the camera.
            if (locomotion != null) locomotion.ClearFollowTarget(false);
            if (State == AppState.Driver && driver != null) driver.Exit();
            State = AppState.Theater;
            overview.Exit();
            // Profile BEFORE Enter: Enter -> Sequence immediately freezes movement for the
            // zoom, and a trailing profile call here would undo that freeze.
            ApplyLocomotionProfile(State);
            theater.Enter();
        }

        public void ToDriver()
        {
            ClearSubtitle();
            if (State == AppState.Theater) theater.Exit();
            else if (State == AppState.Guide && guide != null) guide.Exit();
            else if (State == AppState.Intro)
            {
                if (_introFlow != null) StopCoroutine(_introFlow);
                _introFlow = null;
                if (_introCinematicPlaying)
                {
                    _introCinematicPlaying = false;
                    overview.AbortIntro();
                }
                if (narration != null) narration.StopAll();
            }
            overview.Exit();
            if (locomotion != null) locomotion.ClearFollowTarget(false);
            State = AppState.Driver;
            if (driver != null) driver.Enter();
        }

        public void ToGuide()
        {
            ClearSubtitle();
            if (State == AppState.Theater) theater.Exit();   // Exit clears follow + HUD toggle
            else if (State == AppState.Driver && driver != null) driver.Exit();
            else if (locomotion != null) locomotion.ClearFollowTarget(false);   // no stale focus follow
            State = AppState.Guide;
            ApplyLocomotionProfile(State);   // guide reuses the Overview envelope
            guide.Enter();
        }

        public void FromGuideToOverview()
        {
            ClearSubtitle();
            guide.Exit();
            State = AppState.Overview;
            ApplyLocomotionProfile(State);
            overview.Enter();
        }
    }
}
