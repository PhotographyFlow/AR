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
            // 3DoF: re-anchor content in front of the current head yaw
            if (cameraHead == null) return;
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

        public void EnterIntro()
        {
            State = AppState.Intro;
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
            if (State == AppState.Theater) theater.Exit();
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
            overview.Enter();
        }

        public void ToTheater() { ClearSubtitle(); State = AppState.Theater; overview.Exit(); theater.Enter(); }
        public void ToGuide() { ClearSubtitle(); if (State == AppState.Theater) theater.Exit(); State = AppState.Guide; guide.Enter(); }
        public void FromGuideToOverview() { ClearSubtitle(); guide.Exit(); State = AppState.Overview; overview.Enter(); }
    }
}
