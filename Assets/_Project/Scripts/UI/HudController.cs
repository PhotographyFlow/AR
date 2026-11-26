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

        void Awake()
        {
            ApplyHudPlane();
            ApplyOverlayShader();
        }

        Material _overlayMat;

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

        public void ShowMode(int mode)   // 0 intro, 1 overview, 2 theater, 3 guide
        {
            if (introPanel) introPanel.SetActive(mode == 0);
            if (overviewPanel) overviewPanel.SetActive(mode == 1);
            if (theaterPanel) theaterPanel.SetActive(mode == 2);
            if (guidePanel) guidePanel.SetActive(mode == 3);
            HideCornerCard();
            if (aftermathPanel) aftermathPanel.SetActive(false);
        }

        public void SetSubtitle(string zh, string en)
        {
            if (subtitleZh) subtitleZh.text = zh;
            if (subtitleEn) subtitleEn.text = en;
        }

        public void SetHint(string zh, string en)
        {
            if (hintZh) hintZh.text = zh;
            if (hintEn) hintEn.text = en;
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
            cornerCardPanel.SetActive(true);
            if (cardNameZh) cardNameZh.text = c.nameZh;
            if (cardNameEn) cardNameEn.text = c.nameEn;
            if (cardNamePt) cardNamePt.text = string.IsNullOrEmpty(c.namePt) ? "" : c.namePt;
            if (cardBlurbZh) cardBlurbZh.text = c.blurbZh;
            if (cardBlurbEn) cardBlurbEn.text = c.blurbEn;
            if (enterTheaterBtnGo) enterTheaterBtnGo.SetActive(c.theater);
        }

        public void HideCornerCard() { if (cornerCardPanel) cornerCardPanel.SetActive(false); }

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
