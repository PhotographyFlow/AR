using UnityEngine;
using TMPro;

namespace GhostLap
{
    /// <summary>Head-locked bilingual HUD. Widgets are created by the scene builder; this class drives them.</summary>
    public class HudController : MonoBehaviour
    {
        [Header("Panels")]
        public GameObject overviewPanel, theaterPanel, guidePanel, cornerCardPanel, aftermathPanel, introPanel;

        [Header("Shared")]
        public TMP_Text subtitleZh, subtitleEn, hintZh, hintEn, titleChip;

        [Header("Overview")]
        public TMP_Text speedNum, latG, lapTime, ghostLabel;
        public RectTransform throttleBar, brakeBar;
        public TMP_Text cardNameZh, cardNameEn, cardNamePt, cardBlurbZh, cardBlurbEn;
        public ButtonTarget enterTheaterBtn;
        public GameObject enterTheaterBtnGo;

        [Header("Theater")]
        public TMP_Text beatTitle, factChips, timelineLabel;
        public RectTransform timelineFill;
        public ButtonTarget replayBtn, slowmoBtn, theaterBackBtn;
        public TMP_Text aftermathTextZh, aftermathTextEn, aftermathTitle;

        [Header("Guide")]
        public TMP_Text stationName, stationDesc, stationDist;
        public RectTransform compassArrow;
        public ButtonTarget arrivedBtn, guideBackBtn;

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
            if (ghostLabel) ghostLabel.text = zh;   // zh primary; en in tooltip line
        }

        public void ShowCornerCard(StringsData.Corner c, StringsData strings, bool en)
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
