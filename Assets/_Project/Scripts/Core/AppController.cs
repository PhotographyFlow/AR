using System.Collections;
using UnityEngine;

namespace GhostLap
{
    public enum AppState { Intro, Overview, Theater, Guide }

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
            }
            else
            {
                Debug.LogWarning("[GhostLap] AppController: cameraHead missing — camera locomotion disabled.");
            }

            if (raySelector == null) raySelector = GetComponentInChildren<RaySelector>();
            raySelector.input = input;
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
            ApplyLocomotionProfile(AppState.Intro);
            if (hud != null && theater != null)
            {
                hud.BindFollowToggle(theater.ToggleFollowCar);
                hud.SetFollowActive(theater.FollowCar);
            }
            EnterIntro();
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
                case AppState.Overview:
                    if (input.BackPressed && State == AppState.Intro) ToOverview();
                    break;
                case AppState.Theater:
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
            // Overview point-focus also owns the camera translation: drop it before re-placing
            // the table so Recenter restores the global sand-table view, not the focused corner.
            if (State != AppState.Theater && locomotion != null) locomotion.ClearFollowTarget(false);
            // Zero the locomotion offset FIRST: ResetOffset also drops the accumulated turn yaw
            // (CameraLocomotion contract), and every placement below anchors on cameraHead's
            // position/yaw — content must be re-placed against the rested head, not the
            // walked-off or turned-away one. Do not reorder, and never write root rotation here.
            if (locomotion != null) locomotion.ResetOffset();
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
            StartCoroutine(RepositionContent(q));
        }

        IEnumerator RepositionContent(Quaternion headYaw)
        {
            yield return null;
            overview.PlaceInFront(headYaw);
        }

        /// <summary>Per-state movement + turn envelope. Intro/Overview/Guide share the close
        /// tabletop profile; Theater opens up to a wide 1:1 radius once the zoom has landed.
        /// Turn speed rides the same call so in-place yaw can never lag a mode switch.</summary>
        public void ApplyLocomotionProfile(AppState state)
        {
            if (locomotion == null) return;
            switch (state)
            {
                case AppState.Theater:
                    locomotion.SetProfile(4.5f, 1.5f, 35f, true);
                    locomotion.SetTurnProfile(75f, true);
                    break;
                default:   // Intro / Overview / Guide
                    locomotion.SetProfile(0.85f, 0.5f, 2.5f, true);
                    locomotion.SetTurnProfile(65f, true);
                    break;
            }
        }

        public void EnterIntro()
        {
            State = AppState.Intro;
            if (locomotion != null) locomotion.ClearFollowTarget(false);   // no cross-state tug-of-war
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
            else if (locomotion != null) locomotion.ClearFollowTarget(false);   // overview focus follow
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
            overview.Enter();
        }

        public void ToTheater()
        {
            ClearSubtitle();
            // Drop any Overview beacon-focus follow before the 1:1 zoom owns the camera.
            if (locomotion != null) locomotion.ClearFollowTarget(false);
            State = AppState.Theater;
            overview.Exit();
            // Profile BEFORE Enter: Enter -> Sequence immediately freezes movement for the
            // zoom, and a trailing profile call here would undo that freeze.
            ApplyLocomotionProfile(State);
            theater.Enter();
        }

        public void ToGuide()
        {
            ClearSubtitle();
            if (State == AppState.Theater) theater.Exit();   // Exit clears follow + HUD toggle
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
