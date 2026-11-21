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
            overview.Init();
            theater.Init();
            guide.Init();
            EnterIntro();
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
            // 3DoF: re-anchor all content in front of the current head yaw
            float yaw = cameraHead.eulerAngles.y;
            Quaternion q = Quaternion.Euler(0f, yaw, 0f);
            dioramaRoot.rotation = Quaternion.identity;   // content defined in world axes; rig repositions below
            dioramaRoot.position = Vector3.zero;
            StartCoroutine(RepositionContent(q));
        }

        IEnumerator RepositionContent(Quaternion headYaw)
        {
            yield return null;
            overview.PlaceInFront(headYaw);
            theater.PlaceInFront(headYaw);
        }

        public void EnterIntro()
        {
            State = AppState.Intro;
            StartCoroutine(IntroFlow());
        }

        IEnumerator IntroFlow()
        {
            yield return overview.PlayIntro();
            while (narration.Playing) yield return null;
            yield return new WaitForSeconds(0.8f);
            if (State == AppState.Intro) ToOverview();
        }

        public void ToOverview()
        {
            if (State == AppState.Theater) theater.Exit();
            if (State == AppState.Intro && narration != null) narration.StopAll();
            State = AppState.Overview;
            overview.Enter();
        }

        public void ToTheater() { State = AppState.Theater; overview.Exit(); theater.Enter(); }
        public void ToGuide() { if (State == AppState.Theater) theater.Exit(); State = AppState.Guide; guide.Enter(); }
        public void FromGuideToOverview() { guide.Exit(); State = AppState.Overview; overview.Enter(); }
    }
}
