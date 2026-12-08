using System.Collections;
using UnityEngine;
using UnityEngine.UI;

namespace GhostLap
{
    /// <summary>Head-locked bilingual HUD (legacy UI Text + embedded CJK font). Widgets are created by the scene builder.</summary>
    public class HudController : MonoBehaviour
    {
        [Header("Panels")]
        public GameObject overviewPanel, theaterPanel, guidePanel, cornerCardPanel, aftermathPanel, introPanel;

        [Header("Shared")]
        public Text subtitleZh, subtitleEn, hintZh, hintEn, titleChip;

        [Header("Overview")]
        public Text speedNum, latG, lapTime, ghostLabel;
        public RectTransform throttleBar, brakeBar;
        public Text cardNameZh, cardNameEn, cardNamePt, cardBlurbZh, cardBlurbEn;
        public ButtonTarget enterTheaterBtn;
        public GameObject enterTheaterBtnGo;

        [Header("Theater")]
        public Text beatTitle, factChips, timelineLabel;
        // Display-only progress bar (scale-x on an Image, not a Slider). Seeking is owned by
        // TheaterMode's touchpad scrub in the free phase — do not add a draggable Slider here.
        public RectTransform timelineFill;
        public ButtonTarget replayBtn, slowmoBtn, theaterBackBtn;
        public Text aftermathTextZh, aftermathTextEn, aftermathTitle;

        [Header("Guide")]
        public Text stationName, stationDesc, stationDist;
        public RectTransform compassArrow;
        public ButtonTarget arrivedBtn, guideBackBtn;

        [Header("Depth")]
        [Tooltip("HUD 平面距离（米）——必须小于沙盘/城市最近距离，文字才会画在模型前面")]
        public float hudDistance = 0.9f;
        [Tooltip("场景构建时 HUD 平面的原始距离（用于等比缩放，保持屏幕字号不变）")]
        public float hudBuiltDistance = 2.0f;
        [Tooltip("场景构建时 HUD 的原始缩放")]
        public float hudBuiltScale = 0.000294f;
        [Tooltip("场景构建时 HUD 的原始 Y 偏移")]
        public float hudBuiltY = -0.26f;

        [Header("Debug")]
        [SerializeField] bool showInputDebug = true;

        void Awake()
        {
            ApplyHudPlane();
            ApplyOverlayShader();
            BuildRuntimeDecorations();
            // The theater timeline/buttons were serialized around the canvas CENTER (y≈940–1030),
            // which is inside the new subtitle band. Move that row to the true bottom safe area
            // (y≈55–185) so the subtitle sits above it. TheaterMode itself is untouched.
            ApplyTheaterControlAnchors();
            EnhanceInteractiveButtons();
            // Runtime migration of the old serialized subtitle strip happens AFTER the decorative
            // edge rules exist (they must be told to ignore the new layout group) and BEFORE the
            // colors are cached, so the fade logic uses the new white / light-cyan palette.
            EnsureSubtitleLayout();
            CacheSubtitleColors();
            ApplyTextLegibility();
            // A loaded/cloned HUD must never show the Overview speed/lap cluster, not even
            // for the first frame before Start or a mode transition runs.
            SetTelemetryVisible(false);
            HideTitleChip();
        }

        void Start()
        {
            // ShowMode can run before this Start (AppController.Start -> EnterIntro), so the
            // clean state is enforced twice; repeated calls are a no-op after the first.
            SetTelemetryVisible(false);
            HideTitleChip();
            EnhanceInteractiveButtons();
            EnsureAllButtonColliders();
            if (Application.isPlaying) EnsureInputDebugStrip();
        }

        void Update()
        {
            if (!Application.isPlaying) return;
            if (_inputDebugText == null) return;
            if (_inputDebugText.gameObject.activeSelf != showInputDebug)
                _inputDebugText.gameObject.SetActive(showInputDebug);
            if (!showInputDebug) return;

            var app = AppController.I;
            string ptr = "-";
            string btn = "-";
            if (app != null && app.input is RokidInput ri)
            {
                ptr = ri.DebugPoseSource;
                btn = ri.DebugLastButton;
            }
            else if (app != null && app.input is EditorInput ei)
            {
                ptr = ei.DebugPoseSource;
                btn = ei.DebugLastButton;
            }
            string hit = (app != null && app.raySelector != null) ? app.raySelector.DebugHitName : "NONE";

            string line = $"PTR:{ptr} | HIT:{hit} | BTN:{btn}";
            if (line != _lastDebugLine)
            {
                _lastDebugLine = line;
                _inputDebugText.text = line;
            }
        }

        Material _overlayMat;

        // --- runtime-only polish state (never serialized back into the scene) ---
        Color _subZhBaseColor = Color.white;
        Color _subEnBaseColor = Color.white;
        bool _subtitleColorsCached;
        float _subtitleAlpha = 1f;
        Coroutine _subtitleFade;

        // --- subtitle strip: Chinese primary on top, English secondary below ---
        // The old scene serialized two fixed-height texts with EN above ZH (wrapped EN covered
        // ZH; wrapped ZH pierced the bottom cyan rule). At runtime we reparent both labels into
        // one bottom-pivoted backing with a VerticalLayoutGroup + ContentSizeFitter, so the box
        // grows UPWARD from a fixed bottom edge and the 8-unit cyan rules hug its real edges.
        RectTransform _subtitleBackingRect;
        bool _subtitleLayoutReady;
        bool _introCardShifted;
        float _subtitleBaseY = SubtitleBaseYDefault;

        const float SubtitleWidth = 2560f;            // 3200 canvas, 320 each side; 64 padding inside
        const float SubtitleBaseYDefault = 470f;      // above ControlHint (top 72) and theater rows (top 130)
        const float SubtitleBaseYTheater = 500f;      // theater timeline/buttons sit at y≈40..130
        const int SubtitleZhFontSize = 74;            // primary: white, bold, strong outline
        const int SubtitleEnFontSize = 48;            // secondary: light cyan-grey
        const float IntroCardShiftY = 200f;           // lifts BigTitle/BigSub/Tag above a 5-line subtitle

        CanvasGroup _cornerGroup;
        Coroutine _cornerFade;

        GameObject _slowMoBadge;
        bool _slowMoOn;
        Text _controlHint;
        Text _inputDebugText;
        string _lastDebugLine;

        // --- elevation pad (runtime-created; the caller owns CameraLocomotion) ---
        // Two right-edge buttons, bottom-right of the canvas: clear of the subtitle box (bottom
        // 470/500), the right-center corner card (y 640-1160) and the theater bottom row
        // (y 40-130). The listeners read the stored actions at click/hold time, so a rebind
        // never rewires anything. holdEnabled marks ONLY these two buttons as hold-capable.
        ButtonTarget _elevationUpButton, _elevationDownButton;
        System.Action _elevationStepUp, _elevationHoldUpStart, _elevationHoldUpEnd;
        System.Action _elevationStepDown, _elevationHoldDownStart, _elevationHoldDownEnd;
        bool _elevationButtonsBuilt;

        static readonly Color ElevationIdleBg = new Color(0.04f, 0.14f, 0.20f, 0.88f);
        static readonly Color ElevationHoverBg = new Color(0.14f, 0.48f, 0.62f, 1.0f);
        static readonly Color ElevationUpAccent = new Color(0.25f, 0.95f, 1f, 0.95f);      // cyan
        static readonly Color ElevationDownAccent = new Color(1f, 0.72f, 0.35f, 0.95f);    // warm amber
        static readonly Color ElevationLabelInk = new Color(0.95f, 0.98f, 1f, 1f);

        const float ElevationButtonWidth = 320f;
        const float ElevationButtonHeight = 116f;
        const float ElevationButtonX = 40f;         // bottom-left edge, 40 units in (clear of right CornerCard)
        const float ElevationUpY = 330f;            // y in [272, 388]
        const float ElevationDownY = 190f;          // y in [132, 248], clear of ControlHint (30..72)
        const int ElevationFontSize = 44;

        // --- Overview telemetry visibility (Speed/Kmh/LatG/Throttle/Brake/LapTime) ---
        // Scene default is "visible"; the flag starts applied=false so the first call always
        // writes, then repeated calls with the same state return immediately.
        bool _telemetryVisible = true;
        bool _telemetryStateApplied;
        GameObject _kmhLabel;   // Kmh is a builder child, not serialized on any HudController field

        // --- follow toggle (runtime-created; the caller owns the actual follow state) ---
        ButtonTarget _followButton;
        Image _followBg;
        Image _followAccent;
        Text _followLabel;
        System.Action _followToggle;
        bool _followActive;
        bool _followClickWired;
        // Camera-mode label is owned by SetCameraModeLabel; SetFollowActive only drives the
        // highlight, so the two APIs never clobber each other's part of the button.
        string _cameraModeLabel;
        bool _cameraModeLabelSet;

        // --- corner card (runtime-created rows; the caller owns the orbit state) ---
        // Two rows under the builder's Btn_EnterTheater: an orbit/free-roam toggle and 返回全貌.
        // Built on first play-mode use only; the scene keeps the builder's persistent buttons.
        ButtonTarget _cornerFreeRoamButton, _cornerBackButton;
        Image _cornerFreeRoamBg, _cornerBackBg;
        Image _cornerFreeRoamAccent, _cornerBackAccent;
        Text _cornerFreeRoamLabel, _cornerBackLabel;
        System.Action _cornerFreeRoamToggle, _cornerBackAction;
        bool _cornerHasEvent;        // corner carries the theater beat (data.theater, only Lisboa)
        bool _cornerOrbiting;        // CameraLocomotion is circling the beacon right now
        bool _cornerButtonsBuilt;
        // Serialized event-card body (blurb rects + font sizes), cached before the first text-only
        // re-flow so an event card always renders exactly as built, whatever cards came before.
        bool _cornerBodyRectsCached;
        Vector2 _bodyZhMin, _bodyZhMax, _bodyEnMin, _bodyEnMax;
        int _bodyZhFontSize, _bodyEnFontSize;

        const int FollowLabelFontSize = 42;
        const int CameraModeLabelFontSize = 38;

        // Corner rows live in card-local UI units. At runtime CornerCard is enlarged to
        // 740×700 at top-right (y_center=1390 -> y in [1040, 1740]); buttons sit immediately
        // below the card (row1 at y_local=-414, row2 at y_local=-532 -> bottom y=806).
        const float CornerCardWidth = 740f;
        const float CornerCardHeight = 700f;
        static readonly Vector2 CornerCardAnchoredPos = new Vector2(-400f, 490f);
        const float CornerButtonHeight = 104f;
        const float CornerEventEnterWidth = 740f;
        const float CornerFreeRoamWidth = 410f;
        const float CornerBackWidth = 310f;
        const float CornerFreeRoamX = -165f;
        const float CornerBackX = 215f;
        const float CornerEventEnterY = -414f;
        const float CornerEventRow2Y = -532f;
        const float CornerTextRow2Y = -414f;
        const int CornerFreeRoamFontSize = 34;   // "自由观察中 · 点此环绕" stays one line in 410-wide button
        const int CornerBackFontSize = 40;

        static readonly Color FollowOnBg = new Color(1f, 0.72f, 0.35f, 0.94f);       // warm amber
        static readonly Color FollowOnBgHover = new Color(1f, 0.87f, 0.58f, 1f);
        static readonly Color FollowOnInk = new Color(0.07f, 0.045f, 0.01f, 1f);
        static readonly Color FollowOffBg = new Color(0.04f, 0.12f, 0.18f, 0.88f);   // high-contrast OST dark teal
        static readonly Color FollowOffBgHover = new Color(0.14f, 0.36f, 0.46f, 1f);
        static readonly Color FollowOffInk = new Color(0.92f, 0.96f, 1f, 1f);
        static readonly Color FollowOnAccent = new Color(1f, 0.96f, 0.78f, 1f);
        static readonly Color FollowOffAccent = new Color(0.26f, 0.85f, 0.95f, 0.95f);

        /// <summary>Add Outline + Shadow to every HUD label. Both effects write vertex
        /// colours, which the GhostLap/UiOverlay shader already reads, so the always-on-top
        /// material keeps working. Adding them is idempotent.</summary>
        void ApplyTextLegibility()
        {
            foreach (var t in GetComponentsInChildren<Text>(true))
                AddTextLegibility(t);
        }

        static void AddTextLegibility(Text t)
        {
            if (t == null) return;

            // Outline derives from Shadow, so inspect the concrete types instead of
            // GetComponent<Shadow>() (which would also match an existing Outline).
            bool hasOutline = false, hasShadow = false;
            foreach (var s in t.GetComponents<Shadow>())
            {
                if (s is Outline) hasOutline = true;
                else hasShadow = true;
            }

            if (!hasOutline)
            {
                var outline = t.gameObject.AddComponent<Outline>();
                outline.effectColor = new Color(0.02f, 0.025f, 0.03f, 0.9f);
                outline.effectDistance = new Vector2(1.5f, -1.5f);
                outline.useGraphicAlpha = true;
            }
            if (!hasShadow)
            {
                var shadow = t.gameObject.AddComponent<Shadow>();
                shadow.effectColor = new Color(0f, 0f, 0f, 0.55f);
                shadow.effectDistance = new Vector2(1f, -1f);
                shadow.useGraphicAlpha = true;
            }
        }

        /// <summary>Thin bright rules + slow-mo badge. Created at runtime because the
        /// scene builder (and Main.unity) are out of scope this sprint.</summary>
        void BuildRuntimeDecorations()
        {
            AddEdgeRules(transform.Find("SubBacking_Backing") as RectTransform,
                         new Color(0.25f, 0.95f, 1f, 0.9f));      // cyan
            AddEdgeRules(transform.Find("CornerCard") as RectTransform,
                         new Color(1f, 0.72f, 0.35f, 0.85f));     // warm amber
            AddEdgeRules(transform.Find("TheaterPanel") as RectTransform,
                         new Color(1f, 0.72f, 0.35f, 0.85f));     // warm amber
            EnsureSlowMoBadge();
            EnsureFollowButton();
            EnsureControlHint();
            EnsureElevationButtons();
        }

        /// <summary>Dim one-line control reminder in the bottom-left corner. It sits below the
        /// bottom-left speed cluster (its lowest row, latG, ends at y≈70) and left of the
        /// bottom-center buttons/timeline, so it never covers subtitles (y 470-630), the
        /// timeline or the interaction buttons.</summary>
        void EnsureControlHint()
        {
            if (_controlHint != null) return;

            var go = new GameObject("ControlHint", typeof(RectTransform), typeof(Text));
            go.transform.SetParent(transform, false);
            var rt = (RectTransform)go.transform;
            rt.anchorMin = new Vector2(0f, 0f);
            rt.anchorMax = new Vector2(0f, 0f);
            rt.pivot = new Vector2(0f, 0f);
            rt.anchoredPosition = new Vector2(56f, 30f);
            rt.sizeDelta = new Vector2(880f, 42f);

            var t = go.GetComponent<Text>();
            t.font = FindHudFont();
            t.fontSize = 26;
            t.fontStyle = FontStyle.Normal;
            t.alignment = TextAnchor.MiddleLeft;
            t.color = new Color(0.62f, 0.70f, 0.78f, 0.6f);   // dim cool grey — present, not loud
            t.raycastTarget = false;
            t.supportRichText = false;
            t.horizontalOverflow = HorizontalWrapMode.Overflow;   // always one line
            t.verticalOverflow = VerticalWrapMode.Overflow;
            // Sprint 9 input map. Editor preview: mouse builds the laser pointer, WASD walks,
            // ←→/J L turns in place, LMB confirms, R recenters. Device: the controller's ray
            // points/interacts, the D-pad/touchpad walks and turns, OK confirms, Y recenters.
            // Both variants fit the 880-unit strip: bottom-left, below the speed cluster's
            // latG row (y≥70), left of the bottom-center lap time / timeline / buttons, and
            // far below the subtitle band (y 470-630).
            t.text = Application.isEditor
                ? "鼠标指点交互 · WASD 移动 · ←→/J L 转向 · 确认选择 · R 复位"
                : "遥控器指点交互 · 方向键/滑动移动与转向 · 确认选择 · 复位归位";
            if (_overlayMat != null) t.material = _overlayMat;
            AddTextLegibility(t);
            _controlHint = t;
        }

        /// <summary>Top-left single-line input diagnostic strip (play mode only, toggleable via
        /// showInputDebug) displaying live pointer pose source, ray hit target, and last button.</summary>
        void EnsureInputDebugStrip()
        {
            if (!Application.isPlaying || _inputDebugText != null) return;

            var go = new GameObject("InputDebugStrip", typeof(RectTransform), typeof(Text));
            go.transform.SetParent(transform, false);
            var rt = (RectTransform)go.transform;
            rt.anchorMin = new Vector2(0f, 1f);
            rt.anchorMax = new Vector2(0f, 1f);
            rt.pivot = new Vector2(0f, 1f);
            rt.anchoredPosition = new Vector2(40f, -24f);
            rt.sizeDelta = new Vector2(820f, 42f);

            var t = go.GetComponent<Text>();
            t.font = FindHudFont();
            t.fontSize = 26;
            t.fontStyle = FontStyle.Bold;
            t.alignment = TextAnchor.MiddleLeft;
            t.color = new Color(0.75f, 0.96f, 1f, 0.92f);
            t.raycastTarget = false;
            t.supportRichText = false;
            t.horizontalOverflow = HorizontalWrapMode.Overflow;
            t.verticalOverflow = VerticalWrapMode.Overflow;
            if (_overlayMat != null) t.material = _overlayMat;
            AddTextLegibility(t);

            go.SetActive(showInputDebug);
            _inputDebugText = t;
        }

        /// <summary>▲/▼ elevation pad on the canvas's bottom-right edge. Runtime-only (same rule
        /// as Btn_Follow / the corner rows: no scene objects from edit-time calls). Both buttons
        /// sit below the subtitle box and left of the corner card, and above the theater bottom
        /// control row, so they stay reachable in Intro/Overview/Theater/Guide alike.</summary>
        void EnsureElevationButtons()
        {
            if (_elevationButtonsBuilt || !Application.isPlaying) return;
            _elevationButtonsBuilt = true;

            _elevationUpButton = CreateElevationButton("Btn_ElevateUp", "▲ 升高", ElevationUpAccent,
                                                       ElevationUpY);
            _elevationDownButton = CreateElevationButton("Btn_ElevateDown", "▼ 降低", ElevationDownAccent,
                                                         ElevationDownY);

            // Runtime listeners only; persistent listeners stay untouched. A tap is one 12 cm
            // step, press-and-hold is the smooth climb/descent — both read the stored actions.
            _elevationUpButton.onClick.AddListener(OnElevationStepUpClicked);
            _elevationUpButton.onHold.AddListener(OnElevationHoldUpStarted);
            _elevationUpButton.onHoldEnd.AddListener(OnElevationHoldUpEnded);
            _elevationDownButton.onClick.AddListener(OnElevationStepDownClicked);
            _elevationDownButton.onHold.AddListener(OnElevationHoldDownStarted);
            _elevationDownButton.onHoldEnd.AddListener(OnElevationHoldDownEnded);
            EnsureAllButtonColliders();
        }

        /// <summary>One elevation button: dark idle / cyan-tinged hover Image (+ 6-unit accent
        /// stripe), bold centered label and the same 30-unit BoxCollider trigger the builder's
        /// HUD buttons use. holdEnabled = true is set only here, so no other ButtonTarget starts
        /// a press-and-hold.</summary>
        ButtonTarget CreateElevationButton(string name, string text, Color accentColor, float y)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Image), typeof(BoxCollider));
            go.transform.SetParent(transform, false);
            var rt = (RectTransform)go.transform;
            rt.anchorMin = new Vector2(0f, 0f);
            rt.anchorMax = new Vector2(0f, 0f);
            rt.pivot = new Vector2(0f, 0.5f);
            rt.anchoredPosition = new Vector2(ElevationButtonX, y);
            rt.sizeDelta = new Vector2(ElevationButtonWidth, ElevationButtonHeight);

            var bg = go.GetComponent<Image>();
            bg.color = ElevationIdleBg;
            bg.raycastTarget = true;
            if (_overlayMat != null) bg.material = _overlayMat;

            // 12-unit state stripe on the left edge (cyan = up, amber = down), like Btn_Follow.
            var accentGo = new GameObject("Accent", typeof(RectTransform), typeof(Image));
            accentGo.transform.SetParent(go.transform, false);
            var art = (RectTransform)accentGo.transform;
            art.anchorMin = new Vector2(0f, 0f);
            art.anchorMax = new Vector2(0f, 1f);
            art.pivot = new Vector2(0f, 0.5f);
            art.anchoredPosition = Vector2.zero;
            art.sizeDelta = new Vector2(12f, 0f);
            var accent = accentGo.GetComponent<Image>();
            accent.color = accentColor;
            accent.raycastTarget = false;
            if (_overlayMat != null) accent.material = _overlayMat;

            var labelGo = new GameObject("Label", typeof(RectTransform), typeof(Text));
            labelGo.transform.SetParent(go.transform, false);
            var lrt = (RectTransform)labelGo.transform;
            lrt.anchorMin = Vector2.zero;
            lrt.anchorMax = Vector2.one;
            lrt.offsetMin = new Vector2(22f, 8f);   // clear the accent stripe
            lrt.offsetMax = new Vector2(-10f, -8f);
            var label = labelGo.GetComponent<Text>();
            label.font = FindHudFont();
            label.fontSize = ElevationFontSize;
            label.fontStyle = FontStyle.Bold;
            label.alignment = TextAnchor.MiddleCenter;
            label.supportRichText = false;
            label.raycastTarget = false;
            label.horizontalOverflow = HorizontalWrapMode.Overflow;   // "▲ 升高" stays one line
            label.verticalOverflow = VerticalWrapMode.Overflow;
            label.text = text;
            label.color = ElevationLabelInk;
            if (_overlayMat != null) label.material = _overlayMat;
            AddTextLegibility(label);

            // Local-space hit volume, same convention as the builder's HUD buttons: the canvas is
            // scaled, so 210×76 UI units ≈ 28×10 mm at eye distance and the 30-unit depth ≈ 4 mm.
            var col = go.GetComponent<BoxCollider>();
            col.size = new Vector3(ElevationButtonWidth, ElevationButtonHeight, 30f);
            col.isTrigger = true;

            var btn = go.AddComponent<ButtonTarget>();
            btn.highlightUI = bg;   // ButtonTarget provides hover + press pulse
            btn.idleColor = ElevationIdleBg;
            btn.hoverColor = ElevationHoverBg;
            btn.holdEnabled = true;   // press-and-hold is exclusive to the elevation pad
            return btn;
        }

        /// <summary>Store the elevation callbacks (step = one tap, hold start/end = continuous
        /// climb or descent). The single runtime listeners read these fields at click/hold time,
        /// so re-binding is safe. Safe before the buttons exist; the creation picks them up.</summary>
        public void BindElevationActions(System.Action stepUp, System.Action holdUpStart, System.Action holdUpEnd,
                                         System.Action stepDown, System.Action holdDownStart, System.Action holdDownEnd)
        {
            _elevationStepUp = stepUp;
            _elevationHoldUpStart = holdUpStart;
            _elevationHoldUpEnd = holdUpEnd;
            _elevationStepDown = stepDown;
            _elevationHoldDownStart = holdDownStart;
            _elevationHoldDownEnd = holdDownEnd;
            if (!Application.isPlaying) return;
            EnsureElevationButtons();
        }

        void OnElevationStepUpClicked() { if (_elevationStepUp != null) _elevationStepUp(); }
        void OnElevationHoldUpStarted() { if (_elevationHoldUpStart != null) _elevationHoldUpStart(); }
        void OnElevationHoldUpEnded() { if (_elevationHoldUpEnd != null) _elevationHoldUpEnd(); }
        void OnElevationStepDownClicked() { if (_elevationStepDown != null) _elevationStepDown(); }
        void OnElevationHoldDownStarted() { if (_elevationHoldDownStart != null) _elevationHoldDownStart(); }
        void OnElevationHoldDownEnded() { if (_elevationHoldDownEnd != null) _elevationHoldDownEnd(); }

        void AddEdgeRules(RectTransform host, Color color)
        {
            if (host == null) return;
            CreateEdgeRule(host, "HudEdgeTop", true, color);
            CreateEdgeRule(host, "HudEdgeBottom", false, color);
        }

        /// <summary>Full-width 8-unit rule pinned to the host's top or bottom anchor edge.</summary>
        void CreateEdgeRule(RectTransform host, string name, bool top, Color color)
        {
            if (host.Find(name) != null) return;

            var go = new GameObject(name, typeof(RectTransform), typeof(Image));
            go.transform.SetParent(host, false);
            var rt = (RectTransform)go.transform;
            float edge = top ? 1f : 0f;
            rt.anchorMin = new Vector2(0f, edge);
            rt.anchorMax = new Vector2(1f, edge);
            rt.pivot = new Vector2(0.5f, edge);
            rt.anchoredPosition = Vector2.zero;
            rt.sizeDelta = new Vector2(0f, 8f);

            var img = go.GetComponent<Image>();
            img.color = color;
            img.raycastTarget = false;
            if (_overlayMat != null) img.material = _overlayMat;

            // The subtitle backing gets a VerticalLayoutGroup at runtime; a decorative rule that
            // participates in layout would be squashed to its 0 preferred height and inset by the
            // 64-unit text padding. Ignore layout so it always sits exactly on the host edge.
            var le = go.GetComponent<LayoutElement>();
            if (le == null) le = go.AddComponent<LayoutElement>();
            le.ignoreLayout = true;
        }

        /// <summary>Top-right "SLOW-MO 0.3×" chip inside the theater panel. Hidden by default.</summary>
        void EnsureSlowMoBadge()
        {
            if (_slowMoBadge != null || theaterPanel == null) return;

            var host = (RectTransform)theaterPanel.transform;

            var badge = new GameObject("SlowMoBadge", typeof(RectTransform));
            badge.transform.SetParent(host, false);
            var rt = (RectTransform)badge.transform;
            rt.anchorMin = new Vector2(1f, 1f);
            rt.anchorMax = new Vector2(1f, 1f);
            rt.pivot = new Vector2(1f, 1f);
            rt.anchoredPosition = new Vector2(-48f, -40f);
            rt.sizeDelta = new Vector2(380f, 80f);

            var backing = new GameObject("Backing", typeof(RectTransform), typeof(Image));
            backing.transform.SetParent(badge.transform, false);
            var brt = (RectTransform)backing.transform;
            brt.anchorMin = Vector2.zero;
            brt.anchorMax = Vector2.one;
            brt.offsetMin = Vector2.zero;
            brt.offsetMax = Vector2.zero;
            var bimg = backing.GetComponent<Image>();
            bimg.color = new Color(0.02f, 0.025f, 0.03f, 0.85f);
            bimg.raycastTarget = false;
            if (_overlayMat != null) bimg.material = _overlayMat;

            var labelGo = new GameObject("Label", typeof(RectTransform), typeof(Text));
            labelGo.transform.SetParent(badge.transform, false);
            var lrt = (RectTransform)labelGo.transform;
            lrt.anchorMin = Vector2.zero;
            lrt.anchorMax = Vector2.one;
            lrt.offsetMin = new Vector2(14f, 8f);
            lrt.offsetMax = new Vector2(-14f, -8f);
            var label = labelGo.GetComponent<Text>();
            label.font = FindHudFont();
            label.fontSize = 34;
            label.fontStyle = FontStyle.Bold;
            label.alignment = TextAnchor.MiddleCenter;
            label.color = new Color(1f, 0.72f, 0.35f, 1f);
            label.raycastTarget = false;
            label.supportRichText = false;
            label.horizontalOverflow = HorizontalWrapMode.Overflow;
            label.verticalOverflow = VerticalWrapMode.Overflow;
            label.text = "SLOW-MO 0.3×";
            if (_overlayMat != null) label.material = _overlayMat;
            AddTextLegibility(label);

            badge.SetActive(_slowMoOn);
            _slowMoBadge = badge;
        }

        Font FindHudFont()
        {
            if (beatTitle != null && beatTitle.font != null) return beatTitle.font;
            if (subtitleZh != null && subtitleZh.font != null) return subtitleZh.font;
            foreach (var t in GetComponentsInChildren<Text>(true))
                if (t.font != null) return t.font;
            return null;
        }

        /// <summary>Called by TheaterMode.ToggleSlowMo (wiring owned by the main agent).
        /// Shows/hides the SLOW-MO 0.3× chip in the theater panel.</summary>
        public void SetSlowMoActive(bool on)
        {
            _slowMoOn = on;
            if (!Application.isPlaying) return;   // never create scene objects from editor-time calls
            EnsureSlowMoBadge();
            if (_slowMoBadge != null) _slowMoBadge.SetActive(on);
        }

        /// <summary>Runtime-only follow toggle in the theater control row, immediately right of
        /// Slow-Mo (Slow-Mo ends at x=-130, Back starts at x=120, so a 220-wide button centered
        /// at x=-5 leaves 15 UI units of clearance each side). It is a child of TheaterPanel, so
        /// leaving theater hides it without touching the stored state.</summary>
        void EnsureFollowButton()
        {
            if (_followButton != null || theaterPanel == null) return;

            var host = (RectTransform)theaterPanel.transform;
            var go = new GameObject("Btn_Follow", typeof(RectTransform), typeof(Image), typeof(BoxCollider));
            go.transform.SetParent(host, false);
            var rt = (RectTransform)go.transform;
            rt.anchorMin = new Vector2(0.5f, 0f);
            rt.anchorMax = new Vector2(0.5f, 0f);
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.anchoredPosition = new Vector2(170f, 150f);
            rt.sizeDelta = new Vector2(330f, 130f);

            _followBg = go.GetComponent<Image>();
            _followBg.raycastTarget = true;
            if (_overlayMat != null) _followBg.material = _overlayMat;

            // 12-unit state stripe on the left edge; decorative only.
            var accentGo = new GameObject("Accent", typeof(RectTransform), typeof(Image));
            accentGo.transform.SetParent(go.transform, false);
            var art = (RectTransform)accentGo.transform;
            art.anchorMin = new Vector2(0f, 0f);
            art.anchorMax = new Vector2(0f, 1f);
            art.pivot = new Vector2(0f, 0.5f);
            art.anchoredPosition = Vector2.zero;
            art.sizeDelta = new Vector2(12f, 0f);
            _followAccent = accentGo.GetComponent<Image>();
            _followAccent.raycastTarget = false;
            if (_overlayMat != null) _followAccent.material = _overlayMat;

            var labelGo = new GameObject("Label", typeof(RectTransform), typeof(Text));
            labelGo.transform.SetParent(go.transform, false);
            var lrt = (RectTransform)labelGo.transform;
            lrt.anchorMin = Vector2.zero;
            lrt.anchorMax = Vector2.one;
            lrt.offsetMin = new Vector2(22f, 8f);   // clear the accent stripe
            lrt.offsetMax = new Vector2(-10f, -8f);
            _followLabel = labelGo.GetComponent<Text>();
            _followLabel.font = FindHudFont();
            _followLabel.fontSize = FollowLabelFontSize;
            _followLabel.fontStyle = FontStyle.Bold;
            _followLabel.alignment = TextAnchor.MiddleCenter;
            _followLabel.supportRichText = false;
            _followLabel.raycastTarget = false;
            _followLabel.horizontalOverflow = HorizontalWrapMode.Overflow;
            _followLabel.verticalOverflow = VerticalWrapMode.Overflow;
            if (_overlayMat != null) _followLabel.material = _overlayMat;
            AddTextLegibility(_followLabel);

            // Local-space size: the HUD canvas is uniformly scaled (≈1.323e-4 on the 0.9 m
            // plane), so 220×90 UI units ≈ 29×12 mm at eye distance and the 30-unit depth
            // ≈ 4 mm. Same conversion/pattern as the builder's persistent HUD buttons, which
            // RaySelector hits with Physics.Raycast.
            var col = go.GetComponent<BoxCollider>();
            col.size = new Vector3(rt.sizeDelta.x, rt.sizeDelta.y, 30f);
            col.isTrigger = true;

            _followButton = go.AddComponent<ButtonTarget>();
            _followButton.highlightUI = _followBg;   // ButtonTarget provides 1.05× hover + click pulse
            _followButton.idleColor = FollowOffBg;
            _followButton.hoverColor = FollowOffBgHover;

            if (!_followClickWired)
            {
                // Runtime listener only; no persistent listeners are added or modified.
                _followButton.onClick.AddListener(OnFollowClicked);
                _followClickWired = true;
            }

            ApplyFollowVisual();   // picks up a state stored before this button existed
            EnsureAllButtonColliders();
        }

        void OnFollowClicked()
        {
            if (_followToggle != null) _followToggle();
        }

        void ApplyFollowVisual()
        {
            if (_followButton == null) return;
            bool on = _followActive;

            if (_followLabel != null)
            {
                if (_cameraModeLabelSet)
                {
                    _followLabel.text = _cameraModeLabel;
                    _followLabel.fontSize = CameraModeLabelFontSize;
                }
                else
                {
                    _followLabel.text = on ? "追随: 开" : "自由视角";
                    _followLabel.fontSize = FollowLabelFontSize;
                }
                _followLabel.color = on ? FollowOnInk : FollowOffInk;
            }

            Color idle = on ? FollowOnBg : FollowOffBg;
            Color hover = on ? FollowOnBgHover : FollowOffBgHover;
            // Keep ButtonTarget's idle/hover colours in sync so un-hovering restores the
            // current state colour instead of a stale one.
            _followButton.idleColor = idle;
            _followButton.hoverColor = hover;
            if (_followBg != null) _followBg.color = _followButton.hovered ? hover : idle;
            if (_followAccent != null) _followAccent.color = on ? FollowOnAccent : FollowOffAccent;
        }

        /// <summary>Store the caller's toggle callback. The single runtime onClick listener
        /// invokes the latest callback, so re-binding is safe and persistent listeners stay intact.</summary>
        public void BindFollowToggle(System.Action onToggle)
        {
            _followToggle = onToggle;
            if (!Application.isPlaying) return;
            EnsureFollowButton();
        }

        /// <summary>Show/refresh the follow highlight. Safe before the button exists (state is
        /// stored and applied on creation). ShowMode keeps this state when leaving theater, so
        /// the next theater entry can restore the button via SetFollowActive. This only drives
        /// the highlight; the label text is owned by SetCameraModeLabel.</summary>
        public void SetFollowActive(bool active)
        {
            _followActive = active;
            if (!Application.isPlaying) return;   // never create scene objects from editor-time calls
            EnsureFollowButton();
            ApplyFollowVisual();
        }

        /// <summary>Track change from the theater view cycle: "视角: 追随" (highlighted = true
        /// when Follow is on), "视角: 经典机位" / "视角: 自由" (highlighted = false). The label
        /// text and the highlight are stored independently: a later SetFollowActive(false)
        /// (e.g. TheaterMode.Exit) only dims the button, it never relabels it.
        /// Safe before the runtime button exists (stored and applied on creation).</summary>
        public void SetCameraModeLabel(string label, bool highlighted)
        {
            if (string.IsNullOrEmpty(label)) return;
            _cameraModeLabel = label;
            _cameraModeLabelSet = true;
            _followActive = highlighted;
            if (!Application.isPlaying) return;   // never create scene objects from editor-time calls
            EnsureFollowButton();
            ApplyFollowVisual();
        }

        /// <summary>Store the corner-card mode and apply it. hasEvent = the corner carries the
        /// theater beat (StringsData.Corner.theater, only Lisboa); isOrbiting = CameraLocomotion
        /// is circling the beacon. Safe before the card/rows exist: the flags are cached and
        /// re-applied by the next ShowCornerCard / ApplyCornerCardMode. Never creates scene
        /// objects at edit time.</summary>
        public void SetCornerCardMode(bool hasEvent, bool isOrbiting)
        {
            _cornerHasEvent = hasEvent;
            _cornerOrbiting = isOrbiting;
            if (!Application.isPlaying) return;
            EnsureCornerButtons();
            ApplyCornerCardMode();
        }

        /// <summary>Store the orbit/free-roam toggle callback. The single runtime onClick
        /// listener reads the field at click time, so re-binding is safe and needs no re-wiring.</summary>
        public void BindCornerFreeRoamToggle(System.Action onToggle)
        {
            _cornerFreeRoamToggle = onToggle;
        }

        /// <summary>Store the 返回全貌 callback (dismiss the corner, smooth return to the base).</summary>
        public void BindCornerBack(System.Action onBack)
        {
            _cornerBackAction = onBack;
        }

        void OnCornerFreeRoamClicked()
        {
            if (_cornerFreeRoamToggle != null) _cornerFreeRoamToggle();
        }

        void OnCornerBackClicked()
        {
            if (_cornerBackAction != null) _cornerBackAction();
        }

        /// <summary>Create the two runtime rows under the corner card. Play mode only: an
        /// edit-time ShowCornerCard must never add components to the scene (same rule as the
        /// theater follow button). Idempotent via _cornerButtonsBuilt.</summary>
        void EnsureCornerButtons()
        {
            if (_cornerButtonsBuilt || cornerCardPanel == null) return;
            if (!Application.isPlaying) return;
            _cornerButtonsBuilt = true;

            _cornerFreeRoamButton = CreateCornerButton("Btn_CornerFreeRoam", "", CornerFreeRoamFontSize,
                                                       out _cornerFreeRoamBg, out _cornerFreeRoamAccent, out _cornerFreeRoamLabel);
            _cornerBackButton = CreateCornerButton("Btn_CornerBack", "返回全貌", CornerBackFontSize,
                                                   out _cornerBackBg, out _cornerBackAccent, out _cornerBackLabel);

            // Runtime listeners only; no persistent listeners are added or modified.
            _cornerFreeRoamButton.onClick.AddListener(OnCornerFreeRoamClicked);
            _cornerBackButton.onClick.AddListener(OnCornerBackClicked);
            EnsureAllButtonColliders();
        }

        /// <summary>Verify and repair every HUD ButtonTarget's BoxCollider so thin-plane raycasts
        /// and non-center pivots (e.g. Btn_ElevateUp/Down with pivot.x = 1) stay aligned.</summary>
        public void EnsureAllButtonColliders()
        {
            foreach (var bt in GetComponentsInChildren<ButtonTarget>(true))
            {
                if (bt == null) continue;
                var col = bt.GetComponent<BoxCollider>();
                if (col == null) col = bt.gameObject.AddComponent<BoxCollider>();
                col.enabled = true;
                col.isTrigger = true;
                if (bt.TryGetComponent<RectTransform>(out var rt))
                {
                    float w = rt.rect.width > 1f ? rt.rect.width : rt.sizeDelta.x;
                    float h = rt.rect.height > 1f ? rt.rect.height : rt.sizeDelta.y;
                    col.size = new Vector3(Mathf.Max(w, 20f), Mathf.Max(h, 20f), Mathf.Max(col.size.z, 30f));
                    col.center = new Vector3(rt.rect.center.x, rt.rect.center.y, 0f);
                }
            }
        }

        /// <summary>One corner-card row, built exactly like EnsureFollowButton's Btn_Follow: an
        /// Image background (+8-unit accent stripe) hit by a 30-unit BoxCollider, a ButtonTarget
        /// for hover/press, and a bold single-line label. Position/size come from ApplyCornerCardMode.</summary>
        ButtonTarget CreateCornerButton(string name, string text, int fontSize,
                                        out Image bg, out Image accent, out Text label)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Image), typeof(BoxCollider));
            go.transform.SetParent(cornerCardPanel.transform, false);
            var rt = (RectTransform)go.transform;
            rt.anchorMin = new Vector2(0.5f, 0.5f);
            rt.anchorMax = new Vector2(0.5f, 0.5f);
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.sizeDelta = new Vector2(CornerFreeRoamWidth, CornerButtonHeight);

            bg = go.GetComponent<Image>();
            bg.raycastTarget = true;
            if (_overlayMat != null) bg.material = _overlayMat;

            // 12-unit state stripe on the left edge; decorative only (mirrors Btn_Follow).
            var accentGo = new GameObject("Accent", typeof(RectTransform), typeof(Image));
            accentGo.transform.SetParent(go.transform, false);
            var art = (RectTransform)accentGo.transform;
            art.anchorMin = new Vector2(0f, 0f);
            art.anchorMax = new Vector2(0f, 1f);
            art.pivot = new Vector2(0f, 0.5f);
            art.anchoredPosition = Vector2.zero;
            art.sizeDelta = new Vector2(12f, 0f);
            accent = accentGo.GetComponent<Image>();
            accent.raycastTarget = false;
            if (_overlayMat != null) accent.material = _overlayMat;

            var labelGo = new GameObject("Label", typeof(RectTransform), typeof(Text));
            labelGo.transform.SetParent(go.transform, false);
            var lrt = (RectTransform)labelGo.transform;
            lrt.anchorMin = Vector2.zero;
            lrt.anchorMax = Vector2.one;
            lrt.offsetMin = new Vector2(22f, 8f);   // clear the accent stripe
            lrt.offsetMax = new Vector2(-10f, -8f);
            label = labelGo.GetComponent<Text>();
            label.font = FindHudFont();
            label.fontSize = fontSize;
            label.fontStyle = FontStyle.Bold;
            label.alignment = TextAnchor.MiddleCenter;
            label.supportRichText = false;
            label.raycastTarget = false;
            label.horizontalOverflow = HorizontalWrapMode.Overflow;   // long amber label stays one line
            label.verticalOverflow = VerticalWrapMode.Overflow;
            label.text = text;
            if (_overlayMat != null) label.material = _overlayMat;
            AddTextLegibility(label);

            // Local-space size, same conversion/pattern as the builder's HUD buttons: 400×80 UI
            // units ≈ 53×11 mm at eye distance, the 30-unit depth ≈ 4 mm.
            var col = go.GetComponent<BoxCollider>();
            col.size = new Vector3(CornerFreeRoamWidth, CornerButtonHeight, 30f);
            col.isTrigger = true;

            var btn = go.AddComponent<ButtonTarget>();
            btn.highlightUI = bg;   // ButtonTarget provides 1.05× hover + click pulse
            btn.idleColor = FollowOffBg;
            btn.hoverColor = FollowOffBgHover;
            return btn;
        }

        /// <summary>Apply the stored corner-card mode: event-row visibility, the two runtime row
        /// positions, the free-roam highlight and the body layout. Null rows are skipped, so this
        /// is safe before the buttons exist (ShowCornerCard calls it after the text).</summary>
        void EnsureCornerCardPanelLayout()
        {
            if (!Application.isPlaying || cornerCardPanel == null) return;
            var cardRt = cornerCardPanel.GetComponent<RectTransform>();
            if (cardRt != null)
            {
                cardRt.sizeDelta = new Vector2(CornerCardWidth, CornerCardHeight);
                cardRt.anchoredPosition = CornerCardAnchoredPos;
            }
            if (cornerCardPanel.GetComponent<Image>() == null)
            {
                var bg = cornerCardPanel.AddComponent<Image>();
                bg.color = new Color(0.02f, 0.03f, 0.05f, 0.78f);
                bg.raycastTarget = false;
                if (_overlayMat != null) bg.material = _overlayMat;
            }
        }

        void ApplyCornerCardMode()
        {
            if (Application.isPlaying)
            {
                EnsureCornerButtons();
                EnsureCornerCardPanelLayout();
            }

            // Theater entry is driven by data.theater, never by an index: only Lisboa has it.
            if (enterTheaterBtnGo != null)
            {
                enterTheaterBtnGo.SetActive(_cornerHasEvent);
                if (Application.isPlaying)
                {
                    var ert = enterTheaterBtnGo.GetComponent<RectTransform>();
                    if (ert != null)
                    {
                        ert.sizeDelta = new Vector2(CornerEventEnterWidth, CornerButtonHeight);
                        ert.anchoredPosition = new Vector2(0f, CornerEventEnterY);
                    }
                }
            }

            float row2Y = _cornerHasEvent ? CornerEventRow2Y : CornerTextRow2Y;
            LayoutCornerButton(_cornerFreeRoamButton, CornerFreeRoamX, row2Y, CornerFreeRoamWidth);
            LayoutCornerButton(_cornerBackButton, CornerBackX, row2Y, CornerBackWidth);

            ApplyCornerFreeRoamVisual();

            // Editor-time calls preview the card only; rewriting scene rects would dirty the
            // scene, so the body layout runs in play mode only.
            if (Application.isPlaying)
            {
                ApplyCornerCardBodyLayout(_cornerHasEvent);
                EnsureAllButtonColliders();
            }
        }

        static void LayoutCornerButton(ButtonTarget button, float x, float y, float width)
        {
            if (button == null) return;
            var rt = (RectTransform)button.transform;
            rt.sizeDelta = new Vector2(width, CornerButtonHeight);
            rt.anchoredPosition = new Vector2(x, y);
        }

        /// <summary>Free-roam row: orbiting = dim "自由移动观察" (tap to return to free walk);
        /// free roaming = amber "自由观察中 · 点此环绕" (tap to orbit again). The back row is always
        /// dim. ButtonTarget's idle/hover colours are kept in sync so un-hovering restores the
        /// current state colour instead of a stale one (same contract as SetFollowActive).</summary>
        void ApplyCornerFreeRoamVisual()
        {
            if (_cornerFreeRoamButton != null)
            {
                bool orbiting = _cornerOrbiting;
                Color idle = orbiting ? FollowOffBg : FollowOnBg;
                Color hover = orbiting ? FollowOffBgHover : FollowOnBgHover;
                _cornerFreeRoamButton.idleColor = idle;
                _cornerFreeRoamButton.hoverColor = hover;
                if (_cornerFreeRoamBg != null)
                    _cornerFreeRoamBg.color = _cornerFreeRoamButton.hovered ? hover : idle;
                if (_cornerFreeRoamAccent != null)
                    _cornerFreeRoamAccent.color = orbiting ? FollowOffAccent : FollowOnAccent;
                if (_cornerFreeRoamLabel != null)
                {
                    _cornerFreeRoamLabel.text = orbiting ? "自由移动观察" : "自由观察中 · 点此环绕";
                    _cornerFreeRoamLabel.color = orbiting ? FollowOffInk : FollowOnInk;
                }
            }

            if (_cornerBackButton != null)
            {
                _cornerBackButton.idleColor = FollowOffBg;
                _cornerBackButton.hoverColor = FollowOffBgHover;
                if (_cornerBackBg != null)
                    _cornerBackBg.color = _cornerBackButton.hovered ? FollowOffBgHover : FollowOffBg;
                if (_cornerBackAccent != null) _cornerBackAccent.color = FollowOffAccent;
                if (_cornerBackLabel != null) _cornerBackLabel.color = FollowOffInk;
            }
        }

        /// <summary>Corner body layout. Event corners (Lisboa) keep the builder's body EXACTLY as
        /// serialized — the long beat blurb and the enter row at y=-520 are untouched. A text-only
        /// corner has no enter row, so its longer editorial blurbs get the card: Chinese
        /// -275..-475 at 32 pt (top just below the card's bottom accent rule), English -485..-605
        /// at 26 pt, ending at -605 above the freed row band. The serialized values are cached on
        /// first use and written back for event cards, so a text-only corner shown earlier can
        /// never leave its re-flow on Lisboa. Play-mode only: edit-time rect writes dirty the scene.</summary>
        void ApplyCornerCardBodyLayout(bool hasEvent)
        {
            if (cardNameZh != null)
            {
                var r = cardNameZh.rectTransform;
                r.anchorMin = new Vector2(0f, 1f);
                r.anchorMax = new Vector2(1f, 1f);
                r.offsetMin = new Vector2(28f, -108f);
                r.offsetMax = new Vector2(-28f, -18f);
                cardNameZh.fontSize = 68;
                cardNameZh.fontStyle = FontStyle.Bold;
                cardNameZh.horizontalOverflow = HorizontalWrapMode.Wrap;
            }
            if (cardNameEn != null)
            {
                var r = cardNameEn.rectTransform;
                r.anchorMin = new Vector2(0f, 1f);
                r.anchorMax = new Vector2(1f, 1f);
                r.offsetMin = new Vector2(28f, -164f);
                r.offsetMax = new Vector2(-28f, -110f);
                cardNameEn.fontSize = 38;
                cardNameEn.horizontalOverflow = HorizontalWrapMode.Wrap;
            }
            if (cardNamePt != null)
            {
                var r = cardNamePt.rectTransform;
                r.anchorMin = new Vector2(0f, 1f);
                r.anchorMax = new Vector2(1f, 1f);
                r.offsetMin = new Vector2(28f, -208f);
                r.offsetMax = new Vector2(-28f, -166f);
                cardNamePt.fontSize = 30;
                cardNamePt.horizontalOverflow = HorizontalWrapMode.Wrap;
            }

            var zh = cardBlurbZh != null ? cardBlurbZh.rectTransform : null;
            var en = cardBlurbEn != null ? cardBlurbEn.rectTransform : null;
            if (zh == null && en == null) return;

            if (!_cornerBodyRectsCached)
            {
                if (zh != null)
                {
                    _bodyZhMin = zh.offsetMin;
                    _bodyZhMax = zh.offsetMax;
                    _bodyZhFontSize = cardBlurbZh.fontSize;
                }
                if (en != null)
                {
                    _bodyEnMin = en.offsetMin;
                    _bodyEnMax = en.offsetMax;
                    _bodyEnFontSize = cardBlurbEn.fontSize;
                }
                _cornerBodyRectsCached = true;
            }

            if (zh != null)
            {
                zh.anchorMin = new Vector2(0f, 1f);
                zh.anchorMax = new Vector2(1f, 1f);
                zh.offsetMin = new Vector2(28f, -488f);
                zh.offsetMax = new Vector2(-28f, -218f);
                cardBlurbZh.fontSize = 44;
                cardBlurbZh.alignment = TextAnchor.UpperLeft;
                cardBlurbZh.horizontalOverflow = HorizontalWrapMode.Wrap;
            }
            if (en != null)
            {
                en.anchorMin = new Vector2(0f, 1f);
                en.anchorMax = new Vector2(1f, 1f);
                en.offsetMin = new Vector2(28f, -688f);
                en.offsetMax = new Vector2(-28f, -496f);
                cardBlurbEn.fontSize = 32;
                cardBlurbEn.alignment = TextAnchor.UpperLeft;
                cardBlurbEn.horizontalOverflow = HorizontalWrapMode.Wrap;
            }
        }

        /// <summary>Replace every UI graphic's material with the always-on-top overlay
        /// shader (ZTest Always) so HUD text can never be occluded by the diorama.</summary>
        void ApplyOverlayShader()
        {
            var sh = Shader.Find("GhostLap/UiOverlay");
            if (sh == null)
            {
                Debug.LogWarning("[GhostLap] UiOverlay shader not found — HUD may be occluded");
                return;
            }
            if (_overlayMat == null)
            {
                _overlayMat = new Material(sh) { name = "HUD Overlay (runtime)" };
                _overlayMat.hideFlags = HideFlags.DontSave;
            }
            foreach (var g in GetComponentsInChildren<Graphic>(true))
                g.material = _overlayMat;
        }

        /// <summary>Pull the head-locked canvas closer than the diorama (and shrink it to
        /// keep the same on-screen size) so UI text is never occluded by the 3D city.</summary>
        public void ApplyHudPlane()
        {
            // fall back to the builder defaults if these fields ever deserialize as 0
            float builtDist = hudBuiltDistance > 0.01f ? hudBuiltDistance : 2.0f;
            float builtScale = hudBuiltScale > 1e-7f ? hudBuiltScale : 0.000294f;
            float builtY = Mathf.Abs(hudBuiltY) > 1e-4f ? hudBuiltY : -0.26f;
            float target = hudDistance > 0.05f ? hudDistance : 0.9f;
            float k = Mathf.Clamp(target, 0.2f, 5f) / builtDist;
            transform.localPosition = new Vector3(0f, builtY * k, target);
            transform.localScale = Vector3.one * (builtScale * k);
        }

        /// <summary>
        /// One-time runtime migration of the subtitle strip (play mode only; edit-time calls must
        /// never add components or move scene rects). The old scene has SubZh/SubEn as HUDCanvas
        /// siblings with fixed heights, EN above ZH. This reparents them into the backing in
        /// ZH→EN order, installs a VerticalLayoutGroup + ContentSizeFitter, and fixes the bottom
        /// edge at y=470 (500 in theater). The box height is then derived from the text; it grows
        /// upward, so it can never cover ControlHint (top 72) or the theater rows (top 130).
        /// Idempotent: safe on repeated Awake/Init and on scenes already built by the new builder.
        /// </summary>
        void EnsureSubtitleLayout()
        {
            if (_subtitleLayoutReady || !Application.isPlaying) return;

            var backing = transform.Find("SubBacking_Backing") as RectTransform;
            if (backing == null) return;

            _subtitleBackingRect = backing;
            backing.anchorMin = new Vector2(0.5f, 0f);
            backing.anchorMax = new Vector2(0.5f, 0f);
            backing.pivot = new Vector2(0.5f, 0f);        // bottom stays fixed while height grows
            backing.sizeDelta = new Vector2(SubtitleWidth, 160f);
            backing.anchoredPosition = new Vector2(0f, _subtitleBaseY);

            var vlg = backing.GetComponent<VerticalLayoutGroup>();
            if (vlg == null) vlg = backing.gameObject.AddComponent<VerticalLayoutGroup>();
            vlg.childAlignment = TextAnchor.UpperCenter;
            vlg.padding = new RectOffset(64, 64, 26, 26);
            vlg.spacing = 14f;
            vlg.childControlWidth = true;
            vlg.childControlHeight = true;
            vlg.childForceExpandWidth = true;
            vlg.childForceExpandHeight = false;

            var fitter = backing.GetComponent<ContentSizeFitter>();
            if (fitter == null) fitter = backing.gameObject.AddComponent<ContentSizeFitter>();
            fitter.horizontalFit = ContentSizeFitter.FitMode.Unconstrained;
            fitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            ConfigureSubtitleText(subtitleZh, true);
            ConfigureSubtitleText(subtitleEn, false);

            // Re-parent in reading order: ZH is the upper/primary child, EN the lower/secondary.
            if (subtitleZh != null)
            {
                subtitleZh.transform.SetParent(backing, false);
                subtitleZh.transform.SetAsFirstSibling();
            }
            if (subtitleEn != null)
            {
                subtitleEn.transform.SetParent(backing, false);
                subtitleEn.transform.SetAsLastSibling();
            }

            // The 8-unit cyan rules are decorative children of the backing. The layout group must
            // not touch them or the box border would no longer sit on the real text-box edge.
            foreach (var n in new[] { "HudEdgeTop", "HudEdgeBottom" })
            {
                var t = backing.Find(n);
                if (t == null) continue;
                var le = t.GetComponent<LayoutElement>();
                if (le == null) le = t.gameObject.AddComponent<LayoutElement>();
                le.ignoreLayout = true;
            }

            ShiftIntroCardAboveSubtitle();
            _subtitleLayoutReady = true;

            if (HasSubtitleText())
            {
                RebuildSubtitleLayout();
            }
            else
            {
                // No initial line: park the strip hidden instead of showing an empty dark band
                // (the backing is active in the serialized scene).
                HideSubtitleBacking();
            }
        }

        /// <summary>
        /// The scene builder anchored the theater timeline/Replay/Slow-mo/Back row to the panel
        /// CENTER (serialized y≈940–1030 in canvas units), so the old subtitle band at 470–630 was
        /// clear but the new 500–1105 box sits on top of that row. Re-anchor the row to the bottom
        /// safe area (y≈40–130): above the ControlHint's vertical band (top 72) but left of its
        /// x-range (ControlHint ends at x=936; the leftmost Replay row starts at x≈980). This is a
        /// HUD-only change — TheaterMode keeps full ownership of when those controls are shown.
        /// </summary>
        void ApplyTheaterControlAnchors()
        {
            if (!Application.isPlaying || theaterPanel == null) return;

            var t = theaterPanel.transform;
            MoveToBottom(t.Find("Btn_Replay") as RectTransform, -520f, 150f, new Vector2(310f, 130f));
            MoveToBottom(t.Find("Btn_Slowmo") as RectTransform, -180f, 150f, new Vector2(330f, 130f));
            MoveToBottom(t.Find("Btn_Follow") as RectTransform, 170f, 150f, new Vector2(330f, 130f));
            MoveToBottom(t.Find("Btn_Back") as RectTransform, 505f, 150f, new Vector2(300f, 130f));
            MoveToBottom(t.Find("TimelineFill") as RectTransform, 690f, 120f, new Vector2(520f, 22f),
                         new Vector2(0f, 0.5f));
            MoveToBottom(t.Find("TimelineLabel") as RectTransform, 830f, 178f, new Vector2(280f, 70f));
        }

        /// <summary>Enlarge and boost contrast of the builder-serialized buttons at runtime so
        /// every interactive control stays clearly legible on optical see-through glasses.</summary>
        void EnhanceInteractiveButtons()
        {
            if (!Application.isPlaying) return;

            Color stdIdle = new Color(0.05f, 0.24f, 0.34f, 0.90f);
            Color stdHover = new Color(0.20f, 0.68f, 0.82f, 1.0f);
            Color enterIdle = new Color(0.12f, 0.46f, 0.60f, 0.94f);

            EnsureCornerCardPanelLayout();

            if (enterTheaterBtn != null)
            {
                var ert = enterTheaterBtn.GetComponent<RectTransform>();
                if (ert != null)
                {
                    ert.sizeDelta = new Vector2(CornerEventEnterWidth, CornerButtonHeight);
                    ert.anchoredPosition = new Vector2(0f, CornerEventEnterY);
                }
                StyleSerializedButton(enterTheaterBtn, enterIdle, stdHover, 44, new Color(1f, 0.78f, 0.25f, 1f));
            }

            StyleSerializedButton(replayBtn, stdIdle, stdHover, 42, ElevationUpAccent);
            StyleSerializedButton(slowmoBtn, stdIdle, stdHover, 42, ElevationUpAccent);
            StyleSerializedButton(theaterBackBtn, stdIdle, stdHover, 42, ElevationUpAccent);

            if (arrivedBtn != null)
            {
                MoveToBottom(arrivedBtn.GetComponent<RectTransform>(), -260f, 150f, new Vector2(460f, 126f));
                StyleSerializedButton(arrivedBtn, stdIdle, stdHover, 44, ElevationUpAccent);
            }
            if (guideBackBtn != null)
            {
                MoveToBottom(guideBackBtn.GetComponent<RectTransform>(), 190f, 150f, new Vector2(340f, 126f));
                StyleSerializedButton(guideBackBtn, stdIdle, stdHover, 44, ElevationUpAccent);
            }

            EnsureAllButtonColliders();
        }

        void StyleSerializedButton(ButtonTarget btn, Color idle, Color hover, int fontSize, Color accentColor)
        {
            if (btn == null) return;
            btn.idleColor = idle;
            btn.hoverColor = hover;
            if (btn.highlightUI != null && !btn.hovered) btn.highlightUI.color = idle;

            var label = btn.GetComponentInChildren<Text>(true);
            if (label != null)
            {
                label.fontStyle = FontStyle.Bold;
                label.fontSize = fontSize;
                label.color = Color.white;
                label.horizontalOverflow = HorizontalWrapMode.Overflow;
                label.verticalOverflow = VerticalWrapMode.Overflow;
                AddTextLegibility(label);
            }

            if (btn.transform.Find("Accent") == null)
            {
                var accentGo = new GameObject("Accent", typeof(RectTransform), typeof(Image));
                accentGo.transform.SetParent(btn.transform, false);
                var art = (RectTransform)accentGo.transform;
                art.anchorMin = new Vector2(0f, 0f);
                art.anchorMax = new Vector2(0f, 1f);
                art.pivot = new Vector2(0f, 0.5f);
                art.anchoredPosition = Vector2.zero;
                art.sizeDelta = new Vector2(10f, 0f);
                var accent = accentGo.GetComponent<Image>();
                accent.color = accentColor;
                accent.raycastTarget = false;
                if (_overlayMat != null) accent.material = _overlayMat;
            }
        }

        static void MoveToBottom(RectTransform rt, float x, float y, Vector2 size, Vector2? pivot = null)
        {
            if (rt == null) return;
            rt.anchorMin = new Vector2(0.5f, 0f);
            rt.anchorMax = new Vector2(0.5f, 0f);
            rt.pivot = pivot ?? new Vector2(0.5f, 0.5f);
            rt.anchoredPosition = new Vector2(x, y);
            rt.sizeDelta = size;
        }

        /// <summary>Font/size/color/wrap contract for one subtitle label. Chinese is the primary
        /// white bold line (74 px, stronger outline); English is the secondary light-cyan line
        /// (48 px). Both wrap and overflow vertically; the backing's layout group supplies height.</summary>
        void ConfigureSubtitleText(Text t, bool zh)
        {
            if (t == null) return;

            var rt = t.rectTransform;
            rt.anchorMin = new Vector2(0f, 1f);
            rt.anchorMax = new Vector2(1f, 1f);
            rt.pivot = new Vector2(0.5f, 1f);

            t.fontSize = zh ? SubtitleZhFontSize : SubtitleEnFontSize;
            t.color = zh ? Color.white : new Color(0.84f, 0.91f, 0.96f, 1f);
            t.fontStyle = zh ? FontStyle.Bold : FontStyle.Normal;
            t.alignment = TextAnchor.UpperCenter;
            t.horizontalOverflow = HorizontalWrapMode.Wrap;
            t.verticalOverflow = VerticalWrapMode.Overflow;
            t.raycastTarget = false;

            if (!zh) return;

            // AddTextLegibility is idempotent; call it here so the Chinese outline is strengthened
            // before the later ApplyTextLegibility pass sees the existing components.
            AddTextLegibility(t);
            var outline = t.GetComponent<Outline>();
            if (outline != null)
            {
                outline.effectColor = new Color(0.02f, 0.025f, 0.03f, 0.95f);
                outline.effectDistance = new Vector2(2.5f, -2.5f);
            }
            foreach (var s in t.GetComponents<Shadow>())
            {
                if (s is Outline) continue;
                s.effectColor = new Color(0f, 0f, 0f, 0.6f);
                s.effectDistance = new Vector2(1.5f, -1.5f);
                break;
            }
        }

        /// <summary>The intro's branding block (BigTitle/BigSub/Tag) sits at y 760..1120 in the
        /// canvas. The longest intro subtitle needs a box up to ~876, so lift the block 200 units
        /// once at runtime; the Tag bottom becomes 1030 and keeps ~150 units of clear space above
        /// the subtitle. Runtime-only so the serialized scene is not dirtied.</summary>
        void ShiftIntroCardAboveSubtitle()
        {
            if (_introCardShifted || introPanel == null) return;
            _introCardShifted = true;

            foreach (var n in new[] { "BigTitle", "BigSub", "Tag" })
            {
                var t = introPanel.transform.Find(n) as RectTransform;
                if (t != null) t.anchoredPosition += new Vector2(0f, IntroCardShiftY);
            }
        }

        /// <summary>Move the strip's fixed bottom edge for the current mode. Theater raises it by
        /// 30 units; Intro/Overview/Guide stay at 470. The height is owned by the layout group, so
        /// this only moves the bottom and never shrinks/grows the box downward.</summary>
        void SetSubtitleBaseY(float y)
        {
            _subtitleBaseY = y;
            if (!Application.isPlaying || _subtitleBackingRect == null) return;

            Vector2 p = _subtitleBackingRect.anchoredPosition;
            if (Mathf.Abs(p.y - y) < 0.01f) return;
            _subtitleBackingRect.anchoredPosition = new Vector2(p.x, y);
            RebuildSubtitleLayout();
        }

        /// <summary>Force the layout group/fitter to resolve the backing height immediately after
        /// a text/mode change (otherwise the first screenshot/rendered frame can use last frame's
        /// height). Not per-frame: only called from SetSubtitle / ShowMode / Awake.</summary>
        void RebuildSubtitleLayout()
        {
            if (_subtitleBackingRect == null) return;
            if (!_subtitleBackingRect.gameObject.activeInHierarchy) return;
            LayoutRebuilder.ForceRebuildLayoutImmediate(_subtitleBackingRect);
        }

        void SetSubtitleTextActive(bool zhActive, bool enActive)
        {
            if (subtitleZh != null && subtitleZh.gameObject.activeSelf != zhActive)
                subtitleZh.gameObject.SetActive(zhActive);
            if (subtitleEn != null && subtitleEn.gameObject.activeSelf != enActive)
                subtitleEn.gameObject.SetActive(enActive);
        }

        void ShowSubtitleBacking()
        {
            if (_subtitleBackingRect != null && !_subtitleBackingRect.gameObject.activeSelf)
                _subtitleBackingRect.gameObject.SetActive(true);
        }

        void HideSubtitleBacking()
        {
            SetSubtitleTextActive(false, false);
            if (_subtitleBackingRect != null && _subtitleBackingRect.gameObject.activeSelf)
                _subtitleBackingRect.gameObject.SetActive(false);
        }

        void HideTitleChip()
        {
            if (titleChip != null && titleChip.gameObject.activeSelf)
                titleChip.gameObject.SetActive(false);
        }

        public void ShowMode(int mode)   // 0 intro, 1 overview, 2 theater, 3 guide
        {
            if (introPanel) introPanel.SetActive(mode == 0);
            if (overviewPanel) overviewPanel.SetActive(mode == 1);
            if (theaterPanel) theaterPanel.SetActive(mode == 2);
            if (guidePanel) guidePanel.SetActive(mode == 3);
            HideTitleChip();
            HideCornerCard();
            if (aftermathPanel) aftermathPanel.SetActive(false);
            SetSlowMoActive(false);   // every mode starts at 1×; don't leak the chip across theater entries
            // Intro (0) and Overview (1) never show the speed/lap cluster. Theater (2) and
            // Guide (3) panels don't contain those nodes, so hiding it for every mode is the
            // single switch that guarantees no transition can re-show it.
            SetTelemetryVisible(false);
            // The theater's timeline/Slow-Mo/Follow rows occupy y≈40..130; lift the subtitle's
            // fixed bottom 30 units in theater. Everything else stays at the 470 comfort line.
            SetSubtitleBaseY(mode == 2 ? SubtitleBaseYTheater : SubtitleBaseYDefault);
        }

        public void SetSubtitle(string zh, string en)
        {
            if (subtitleZh == null && subtitleEn == null) return;
            if (!_subtitleColorsCached) CacheSubtitleColors();
            zh = zh ?? "";
            en = en ?? "";
            bool empty = zh.Length == 0 && en.Length == 0;

            if (!Application.isPlaying)
            {
                ApplySubtitleText(zh, en);
                _subtitleAlpha = 1f;
                SetSubtitleAlpha(1f);
                return;
            }

            bool same = SubtitleTextEquals(zh, en);
            bool hadText = HasSubtitleText();

            if (empty)
            {
                if (same && _subtitleAlpha <= 0.001f)   // already blank
                {
                    HideSubtitleBacking();   // park the strip even if a caller re-clears it
                    return;
                }
                StopSubtitleFade();
                if (same)   // nothing visible to fade, just clear
                {
                    ApplySubtitleText("", "");
                    _subtitleAlpha = 1f;
                    SetSubtitleAlpha(1f);
                    HideSubtitleBacking();
                    return;
                }
                _subtitleFade = StartCoroutine(FadeSubtitle(0f, 0.12f, true));
                return;
            }

            // Activate the strip BEFORE the fade; deactivate an empty language so it never leaves
            // a blank line/gap inside the auto-sized box.
            ShowSubtitleBacking();
            SetSubtitleTextActive(zh.Length > 0, en.Length > 0);

            if (same && _subtitleAlpha >= 0.999f)   // unchanged and fully shown
            {
                RebuildSubtitleLayout();
                return;
            }

            StopSubtitleFade();
            if (!hadText) _subtitleAlpha = 0f;   // fresh line starts invisible and fades in
            ApplySubtitleText(zh, en);
            RebuildSubtitleLayout();             // height for THIS text before the first fade frame
            _subtitleFade = StartCoroutine(FadeSubtitle(1f, 0.15f, false));
        }

        bool HasSubtitleText()
        {
            return (subtitleZh != null && !string.IsNullOrEmpty(subtitleZh.text))
                || (subtitleEn != null && !string.IsNullOrEmpty(subtitleEn.text));
        }

        void CacheSubtitleColors()
        {
            if (subtitleZh) _subZhBaseColor = subtitleZh.color;
            if (subtitleEn) _subEnBaseColor = subtitleEn.color;
            _subtitleColorsCached = true;
        }

        void ApplySubtitleText(string zh, string en)
        {
            if (subtitleZh) subtitleZh.text = zh;
            if (subtitleEn) subtitleEn.text = en;
        }

        bool SubtitleTextEquals(string zh, string en)
        {
            bool zhSame = subtitleZh == null || subtitleZh.text == zh;
            bool enSame = subtitleEn == null || subtitleEn.text == en;
            return zhSame && enSame;
        }

        void SetSubtitleAlpha(float a)
        {
            a = Mathf.Clamp01(a);
            if (subtitleZh)
            {
                Color c = _subZhBaseColor;
                c.a *= a;
                subtitleZh.color = c;
            }
            if (subtitleEn)
            {
                Color c = _subEnBaseColor;
                c.a *= a;
                subtitleEn.color = c;
            }
        }

        void StopSubtitleFade()
        {
            if (_subtitleFade != null)
            {
                StopCoroutine(_subtitleFade);
                _subtitleFade = null;
            }
        }

        IEnumerator FadeSubtitle(float target, float duration, bool clearAtEnd)
        {
            float from = _subtitleAlpha;
            float t = 0f;
            while (t < duration)
            {
                t += Time.unscaledDeltaTime;   // HUD timing ignores slow-mo / time-scale
                _subtitleAlpha = Mathf.Lerp(from, target, Mathf.Clamp01(t / duration));
                SetSubtitleAlpha(_subtitleAlpha);
                yield return null;
            }
            _subtitleAlpha = target;
            SetSubtitleAlpha(target);
            if (clearAtEnd)
            {
                ApplySubtitleText("", "");
                HideSubtitleBacking();   // deactivate the texts + the auto-sized strip together
            }
            _subtitleFade = null;
        }

        public void SetHint(string zh, string en)
        {
            if (hintZh) hintZh.text = zh;
            if (hintEn) hintEn.text = en;
        }

        /// <summary>Single visibility switch for the whole Overview telemetry cluster:
        /// Speed, Kmh, LatG, Throttle, Brake and LapTime. Intro and the sand-table Overview
        /// never show it; the theater timeline label, corner card, guide station text and every
        /// other HUD element are untouched. Null references are skipped, so this is safe
        /// before Awake and before the scene builder has wired every field.</summary>
        public void SetTelemetryVisible(bool visible)
        {
            if (_telemetryStateApplied && _telemetryVisible == visible) return;
            _telemetryVisible = visible;
            _telemetryStateApplied = true;

            SetActiveIfPresent(speedNum != null ? speedNum.gameObject : null, visible);
            SetActiveIfPresent(latG != null ? latG.gameObject : null, visible);
            SetActiveIfPresent(lapTime != null ? lapTime.gameObject : null, visible);
            SetActiveIfPresent(throttleBar != null ? throttleBar.gameObject : null, visible);
            SetActiveIfPresent(brakeBar != null ? brakeBar.gameObject : null, visible);

            // "Kmh" is not stored on a HudController field; find it once under the panel.
            if (_kmhLabel == null && overviewPanel != null)
            {
                var kmh = overviewPanel.transform.Find("Kmh");
                if (kmh != null) _kmhLabel = kmh.gameObject;
            }
            SetActiveIfPresent(_kmhLabel, visible);
        }

        static void SetActiveIfPresent(GameObject go, bool active)
        {
            if (go != null && go.activeSelf != active) go.SetActive(active);
        }

        public void SetSpeed(float kmh, float ax, float ay)
        {
            if (speedNum) speedNum.text = ((int)kmh).ToString();
            if (throttleBar)
            {
                float k = Mathf.Clamp01(ax / 6.5f);
                throttleBar.localScale = new Vector3(Mathf.Max(0.001f, k), 1f, 1f);
            }
            if (brakeBar)
            {
                float k = Mathf.Clamp01(-ax / 26f);
                brakeBar.localScale = new Vector3(Mathf.Max(0.001f, k), 1f, 1f);
            }
            if (latG) latG.text = $"{Mathf.Abs(ay / 9.81f):F1} G";
        }

        public void SetLap(float seconds)
        {
            if (lapTime == null) return;
            int m = (int)(seconds / 60f);
            int s = (int)(seconds % 60f);
            int cs = (int)((seconds * 100f) % 100f);
            lapTime.text = $"{m:00}:{s:00}.{cs:00}";
        }

        public void SetGhostLabel(string zh, string en)
        {
            if (ghostLabel) ghostLabel.text = zh;
        }

        public void ShowCornerCard(StringsData.Corner c, bool en)
        {
            if (cornerCardPanel == null) return;
            _cornerHasEvent = c != null && c.theater;
            bool wasActive = cornerCardPanel.activeSelf;
            if (cardNameZh) cardNameZh.text = c.nameZh;
            if (cardNameEn) cardNameEn.text = c.nameEn;
            if (cardNamePt) cardNamePt.text = string.IsNullOrEmpty(c.namePt) ? "" : c.namePt;
            if (cardBlurbZh) cardBlurbZh.text = c.blurbZh;
            if (cardBlurbEn) cardBlurbEn.text = c.blurbEn;
            // Event-row visibility + the free-roam row + the text-only re-flow are one mode call,
            // so the card can never show a theater button that belongs to another corner.
            ApplyCornerCardMode();

            if (!Application.isPlaying)
            {
                cornerCardPanel.SetActive(true);
                return;
            }

            StopCornerFade();
            var g = EnsureCornerGroup();
            if (g == null)
            {
                cornerCardPanel.SetActive(true);
                return;
            }

            cornerCardPanel.SetActive(true);
            if (!wasActive)
            {
                g.alpha = 0f;   // opening from hidden: always fade in
                _cornerFade = StartCoroutine(FadeCornerGroup(g, 0f, 1f, 0.15f, false));
            }
            else if (g.alpha < 0.999f)
            {
                // interrupting a fade-out (rapid beacon switching): continue from current alpha
                _cornerFade = StartCoroutine(FadeCornerGroup(g, g.alpha, 1f, 0.15f, false));
            }
            else
            {
                g.alpha = 1f;
            }
        }

        public void HideCornerCard()
        {
            if (cornerCardPanel == null) return;
            if (!Application.isPlaying)   // editor-time calls must not add components to the scene
            {
                cornerCardPanel.SetActive(false);
                return;
            }

            StopCornerFade();
            if (!cornerCardPanel.activeSelf) return;

            var g = EnsureCornerGroup();
            if (g == null || g.alpha <= 0.001f)
            {
                if (g != null) g.alpha = 0f;
                cornerCardPanel.SetActive(false);
                return;
            }
            _cornerFade = StartCoroutine(FadeCornerGroup(g, g.alpha, 0f, 0.15f, true));
        }

        CanvasGroup EnsureCornerGroup()
        {
            if (cornerCardPanel == null) return null;
            if (_cornerGroup == null)
            {
                _cornerGroup = cornerCardPanel.GetComponent<CanvasGroup>();
                if (_cornerGroup == null) _cornerGroup = cornerCardPanel.AddComponent<CanvasGroup>();
            }
            return _cornerGroup;
        }

        void StopCornerFade()
        {
            if (_cornerFade != null)
            {
                StopCoroutine(_cornerFade);
                _cornerFade = null;
            }
        }

        IEnumerator FadeCornerGroup(CanvasGroup g, float from, float to, float duration, bool hideAtEnd)
        {
            float t = 0f;
            while (t < duration)
            {
                if (g == null) yield break;
                t += Time.unscaledDeltaTime;
                g.alpha = Mathf.Lerp(from, to, Mathf.Clamp01(t / duration));
                yield return null;
            }
            if (g == null) yield break;
            g.alpha = to;
            if (hideAtEnd && cornerCardPanel != null)
            {
                cornerCardPanel.SetActive(false);
                g.alpha = 1f;   // parked hidden; ShowCornerCard explicitly starts the next fade at 0
            }
            _cornerFade = null;
        }

        public void ShowAftermath(StringsData strings, bool en)
        {
            if (aftermathPanel == null) return;
            aftermathPanel.SetActive(true);
            var a = strings.aftermath;
            if (aftermathTitle) aftermathTitle.text = en ? a.titleEn : a.titleZh;
            string zj = string.Join("\n", a.linesZh);
            string je = string.Join("\n", a.linesEn);
            if (aftermathTextZh) aftermathTextZh.text = en ? je : zj;
            if (aftermathTextEn) aftermathTextEn.text = en ? je : "";
            string tags = en ? string.Join("  ·  ", strings.factTagsEn) : string.Join("  ·  ", strings.factTagsZh);
            if (factChips) factChips.text = tags;
        }

        public void SetBeatTitle(string zh, string en)
        {
            if (beatTitle) beatTitle.text = zh;
        }

        public void SetFactChips(string joined) { if (factChips) factChips.text = joined; }

        public void SetTimeline(float frac, float tSec)
        {
            if (timelineFill) timelineFill.localScale = new Vector3(Mathf.Clamp01(frac), 1f, 1f);
            if (timelineLabel) timelineLabel.text = $"{tSec:F1}s";
        }

        public void SetStation(string zh, string en, string descZh, string descEn, bool useEn)
        {
            if (stationName) stationName.text = useEn ? en : zh;
            if (stationDesc) stationDesc.text = useEn ? descEn : descZh;
        }

        public void SetStationDistance(float metersReal)
        {
            if (stationDist) stationDist.text = $"{(int)metersReal} m";
        }

        public void SetCompass(float signedAngleDeg)
        {
            if (compassArrow) compassArrow.localRotation = Quaternion.Euler(0f, 0f, -signedAngleDeg);
        }
    }
}
