using UnityEditor;
using UnityEditor.Events;
using UnityEngine;
using UnityEngine.UI;

namespace GhostLap.EditorTools
{
    /// <summary>World-space HUD construction (legacy UI Text + embedded CJK font), wired into HudController.</summary>
    public static class HudBuilder
    {
        public static HudController Build(Transform head, Font font, StringsData strings, AppController app, TheaterMode theater, GuideMode guide)
        {
            var canvasGo = new GameObject("HUDCanvas", typeof(Canvas));
            var canvas = canvasGo.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.WorldSpace;
            canvas.worldCamera = head.GetComponent<Camera>();
            var rt = canvasGo.GetComponent<RectTransform>();
            rt.sizeDelta = new Vector2(3200, 1800);
            canvasGo.transform.localScale = Vector3.one * 0.00011836f;
            canvasGo.transform.SetParent(head, false);
            canvasGo.transform.localPosition = new Vector3(0f, 0f, 0.9f);
            canvasGo.transform.localRotation = Quaternion.identity;
            var hud = canvasGo.AddComponent<HudController>();
            Color cyan = new Color(0.45f, 0.95f, 1f);
            Color white = new Color(0.95f, 0.97f, 1f);
            Color dim = new Color(0.75f, 0.82f, 0.9f);

            var overview = Panel(canvasGo.transform, "OverviewPanel");
            hud.overviewPanel = overview;
            hud.titleChip = Text(overview.transform, "Title", font, new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(-700, -150), new Vector2(700, -90), 44, cyan, "");
            hud.titleChip.text = $"{strings.titleZh} · {strings.subtitleZh}   <size=30>{strings.titleEn} · {strings.subtitleEn}</size>";
            hud.ghostLabel = Text(overview.transform, "GhostLabel", font, new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(-700, -230), new Vector2(700, -160), 50, new Color(1f, 0.8f, 0.3f), "");
            hud.speedNum = Text(overview.transform, "Speed", font, new Vector2(0f, 0f), new Vector2(0f, 0f), new Vector2(70, 130), new Vector2(430, 340), 130, white, "0");
            Text(overview.transform, "Kmh", font, new Vector2(0f, 0f), new Vector2(0f, 0f), new Vector2(300, 130), new Vector2(460, 200), 40, dim, "km/h");
            hud.latG = Text(overview.transform, "LatG", font, new Vector2(0f, 0f), new Vector2(0f, 0f), new Vector2(70, 70), new Vector2(430, 130), 44, cyan, "0.0 G");
            hud.throttleBar = Bar(overview.transform, "Throttle", new Vector2(70, 46), 260f, new Color(0.2f, 1f, 0.45f));
            hud.brakeBar = Bar(overview.transform, "Brake", new Vector2(70, 14), 260f, new Color(1f, 0.25f, 0.2f));
            hud.lapTime = Text(overview.transform, "LapTime", font, new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(-260, 120), new Vector2(260, 260), 72, white, "00:00.00");
            hud.hintZh = Text(overview.transform, "HintZh", font, new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(-700, 140), new Vector2(700, 190), 36, cyan, "");
            hud.hintEn = Text(overview.transform, "HintEn", font, new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(-700, 195), new Vector2(700, 235), 26, dim, "");
            // Subtitle strip: ZH (primary) stacked above EN (secondary) inside one auto-sized
            // backing so the two lines can never overlap; bottom edge stays fixed at y=470.
            var subBacking = TextBacking(canvasGo.transform, "SubBacking", new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(-1160, 120), new Vector2(1160, 240));
            var subBackingImg = subBacking.GetComponent<Image>();
            if (subBackingImg != null) subBackingImg.color = new Color(0.02f, 0.03f, 0.05f, 0.38f);
            var subRect = (RectTransform)subBacking.transform;
            subRect.pivot = new Vector2(0.5f, 0f);
            subRect.sizeDelta = new Vector2(2320, 120);
            subRect.anchoredPosition = new Vector2(0f, 120f);
            var subLayout = subBacking.AddComponent<VerticalLayoutGroup>();
            subLayout.childAlignment = TextAnchor.UpperCenter;
            subLayout.padding = new RectOffset(36, 36, 12, 12);
            subLayout.spacing = 6f;
            subLayout.childControlWidth = true;
            subLayout.childControlHeight = true;
            subLayout.childForceExpandWidth = true;
            subLayout.childForceExpandHeight = false;
            var subFitter = subBacking.AddComponent<ContentSizeFitter>();
            subFitter.horizontalFit = ContentSizeFitter.FitMode.Unconstrained;
            subFitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            hud.subtitleZh = SubtitleText(subBacking.transform, "SubZh", font, 44f, Color.white, FontStyle.Bold);
            hud.subtitleEn = SubtitleText(subBacking.transform, "SubEn", font, 30f, new Color(0.84f, 0.91f, 0.96f, 1f), FontStyle.Normal);

            // corner card
            var card = Panel(canvasGo.transform, "CornerCard");
            card.SetActive(false);
            hud.cornerCardPanel = card;
            hud.cardNameZh = Text(card.transform, "NameZh", font, new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(30, -160), new Vector2(-30, -60), 62, new Color(1f, 0.85f, 0.4f), "");
            hud.cardNameEn = Text(card.transform, "NameEn", font, new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(30, -210), new Vector2(-30, -165), 40, white, "");
            hud.cardNamePt = Text(card.transform, "NamePt", font, new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(30, -260), new Vector2(-30, -215), 30, dim, "");
            hud.cardBlurbZh = Text(card.transform, "BlurbZh", font, new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(30, -330), new Vector2(-30, -90), 34, cyan, "");
            hud.cardBlurbEn = Text(card.transform, "BlurbEn", font, new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(30, -470), new Vector2(-30, -340), 26, dim, "");
            var cardRect = card.GetComponent<RectTransform>();
            cardRect.anchorMin = new Vector2(1f, 0.5f); cardRect.anchorMax = new Vector2(1f, 0.5f);
            cardRect.sizeDelta = new Vector2(430, 520); cardRect.anchoredPosition = new Vector2(-260, 0);
            var enterBtn = Button(card.transform, "EnterTheater", "进入葡京弯剧场", new Vector2(-200, -560), new Vector2(200, -480), font);
            hud.enterTheaterBtn = enterBtn; hud.enterTheaterBtnGo = enterBtn.gameObject;
            UnityEventTools.AddPersistentListener(enterBtn.onClick, new UnityEngine.Events.UnityAction(app.ToTheater));

            // theater panel
            var theaterP = Panel(canvasGo.transform, "TheaterPanel");
            hud.theaterPanel = theaterP;
            var theaterTop = TextBacking(theaterP.transform, "TheaterTopBacking", new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(-860, -186), new Vector2(860, -66));
            var theaterTopImg = theaterTop.GetComponent<Image>();
            if (theaterTopImg != null) theaterTopImg.color = new Color(0.02f, 0.03f, 0.05f, 0.38f);
            hud.beatTitle = Text(theaterP.transform, "BeatTitle", font, new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(-840, -124), new Vector2(840, -72), 42, new Color(1f, 0.7f, 0.35f), "");
            hud.factChips = Text(theaterP.transform, "FactChips", font, new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(-840, -182), new Vector2(840, -126), 21, cyan, "");
            hud.factChips.alignment = TextAnchor.UpperCenter;
            hud.timelineFill = Bar(theaterP.transform, "TimelineFill", new Vector2(500, 60), 600f, cyan);
            hud.timelineLabel = Text(theaterP.transform, "TimelineLabel", font, new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(420, 60), new Vector2(700, 130), 30, dim, "0.0s");
            var replayBtn = Button(theaterP.transform, "Replay", "重放 Replay", new Vector2(-620, 40), new Vector2(-380, 130), font);
            var slowBtn = Button(theaterP.transform, "Slowmo", "慢放 Slow-mo", new Vector2(-370, 40), new Vector2(-130, 130), font);
            var backBtn = Button(theaterP.transform, "Back", "返回 Back", new Vector2(120, 40), new Vector2(360, 130), font);
            hud.replayBtn = replayBtn; hud.slowmoBtn = slowBtn; hud.theaterBackBtn = backBtn;
            UnityEventTools.AddPersistentListener(backBtn.onClick, new UnityEngine.Events.UnityAction(app.ToOverview));
            UnityEventTools.AddPersistentListener(replayBtn.onClick, new UnityEngine.Events.UnityAction(theater.Replay));
            UnityEventTools.AddPersistentListener(slowBtn.onClick, new UnityEngine.Events.UnityAction(theater.ToggleSlowMo));

            // aftermath
            var after = Panel(canvasGo.transform, "AftermathPanel");
            after.SetActive(false);
            hud.aftermathPanel = after;
            var aRect = after.GetComponent<RectTransform>();
            aRect.anchorMin = new Vector2(0.5f, 0.5f); aRect.anchorMax = new Vector2(0.5f, 0.5f);
            aRect.sizeDelta = new Vector2(760, 560); aRect.anchoredPosition = new Vector2(0, 40);
            hud.aftermathTitle = Text(after.transform, "Title", font, new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(30, -110), new Vector2(-30, -20), 52, new Color(1f, 0.8f, 0.35f), "");
            hud.aftermathTextZh = Text(after.transform, "BodyZh", font, new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(30, -280), new Vector2(-30, -130), 34, white, "");
            hud.aftermathTextEn = Text(after.transform, "BodyEn", font, new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(30, -420), new Vector2(-30, -290), 26, dim, "");

            // guide panel
            var guideP = Panel(canvasGo.transform, "GuidePanel");
            hud.guidePanel = guideP;
            hud.stationName = Text(guideP.transform, "StationName", font, new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(-700, -150), new Vector2(700, -80), 56, cyan, "");
            hud.stationDesc = Text(guideP.transform, "StationDesc", font, new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(-700, -260), new Vector2(700, -160), 34, white, "");
            hud.compassArrow = Bar(guideP.transform, "CompassArrow", new Vector2(450, 300), 300f, new Color(1f, 0.85f, 0.3f));
            hud.stationDist = Text(guideP.transform, "Dist", font, new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(-200, -320), new Vector2(200, -270), 34, dim, "");
            var arrivedBtn = Button(guideP.transform, "Arrived", "下一站 Next", new Vector2(-200, 40), new Vector2(200, 130), font);
            var gBackBtn = Button(guideP.transform, "GuideBack", "返回 Back", new Vector2(120, 160), new Vector2(360, 250), font);
            hud.arrivedBtn = arrivedBtn; hud.guideBackBtn = gBackBtn;
            UnityEventTools.AddPersistentListener(arrivedBtn.onClick, new UnityEngine.Events.UnityAction(guide.NextStation));
            UnityEventTools.AddPersistentListener(gBackBtn.onClick, new UnityEngine.Events.UnityAction(app.FromGuideToOverview));

            // intro panel
            var introP = Panel(canvasGo.transform, "IntroPanel");
            hud.introPanel = introP;
            var bigTitle = Text(introP.transform, "BigTitle", font, new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(-900, -138), new Vector2(900, -68), 62, cyan, "");
            bigTitle.text = $"{strings.titleZh} · {strings.subtitleZh}";
            var sub = Text(introP.transform, "BigSub", font, new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(-900, -178), new Vector2(900, -140), 30, white, "");
            sub.text = $"{strings.titleEn} · {strings.subtitleEn}";
            var tag = Text(introP.transform, "Tag", font, new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(-900, -212), new Vector2(900, -180), 22, new Color(1f, 0.8f, 0.3f), "");
            tag.text = strings.Ui("edition_tag", false) + "   " + strings.Ui("edition_tag", true);

            hud.ShowMode(0);
            return hud;
        }

        static GameObject Panel(Transform parent, string name)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent, false);
            var rt = (RectTransform)go.transform;
            rt.anchorMin = Vector2.zero; rt.anchorMax = Vector2.one;
            rt.offsetMin = Vector2.zero; rt.offsetMax = Vector2.zero;
            return go;
        }

        static GameObject TextBacking(Transform parent, string name, Vector2 aMin, Vector2 aMax, Vector2 oMin, Vector2 oMax)
        {
            var go = new GameObject(name + "_Backing", typeof(RectTransform), typeof(Image));
            go.transform.SetParent(parent, false);
            var rt = (RectTransform)go.transform;
            rt.anchorMin = aMin; rt.anchorMax = aMax;
            rt.offsetMin = oMin; rt.offsetMax = oMax;
            var img = go.GetComponent<Image>();
            img.color = new Color(0f, 0f, 0f, 0.5f);   // thin dark strip: OST-legible text over bright walls
            img.raycastTarget = false;
            return go;
        }

        static Text Text(Transform parent, string name, Font font, Vector2 aMin, Vector2 aMax, Vector2 oMin, Vector2 oMax, float size, Color color, string initial)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent, false);
            var rt = (RectTransform)go.transform;
            rt.anchorMin = aMin; rt.anchorMax = aMax;
            rt.offsetMin = oMin; rt.offsetMax = oMax;
            var t = go.AddComponent<Text>();
            t.font = font;
            t.fontSize = (int)size;
            t.color = color;
            t.alignment = TextAnchor.MiddleCenter;
            t.horizontalOverflow = HorizontalWrapMode.Wrap;
            t.verticalOverflow = VerticalWrapMode.Overflow;
            t.text = initial;
            t.raycastTarget = false;
            t.supportRichText = true;
            return t;
        }

        /// <summary>Child label for the subtitle strip; the backing's VerticalLayoutGroup drives its final rect.</summary>
        static Text SubtitleText(Transform parent, string name, Font font, float size, Color color, FontStyle style)
        {
            var t = Text(parent, name, font, new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0f, -100f), new Vector2(0f, 0f), size, color, "");
            var rt = (RectTransform)t.transform;
            rt.pivot = new Vector2(0.5f, 1f);
            rt.offsetMin = new Vector2(0f, -100f);   // placeholder height until the layout group sizes it
            rt.offsetMax = new Vector2(0f, 0f);
            t.alignment = TextAnchor.UpperCenter;
            t.horizontalOverflow = HorizontalWrapMode.Wrap;
            t.verticalOverflow = VerticalWrapMode.Overflow;
            t.fontStyle = style;
            return t;
        }

        static RectTransform Bar(Transform parent, string name, Vector2 pos, float width, Color color)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Image));
            go.transform.SetParent(parent, false);
            var rt = (RectTransform)go.transform;
            rt.anchorMin = new Vector2(0.5f, 0.5f); rt.anchorMax = new Vector2(0.5f, 0.5f);
            rt.sizeDelta = new Vector2(width, 16f);
            rt.anchoredPosition = pos;
            rt.pivot = new Vector2(0f, 0.5f);
            var img = go.GetComponent<Image>();
            img.color = color;
            img.raycastTarget = false;
            return rt;
        }

        static ButtonTarget Button(Transform parent, string name, string label, Vector2 min, Vector2 max, Font font)
        {
            var go = new GameObject("Btn_" + name, typeof(RectTransform), typeof(Image), typeof(BoxCollider));
            go.transform.SetParent(parent, false);
            var rt = (RectTransform)go.transform;
            rt.anchorMin = new Vector2(0.5f, 0.5f); rt.anchorMax = new Vector2(0.5f, 0.5f);
            rt.offsetMin = min; rt.offsetMax = max;
            var img = go.GetComponent<Image>();
            img.color = new Color(0.0f, 0.35f, 0.45f, 0.55f);
            var col = go.GetComponent<BoxCollider>();
            col.size = new Vector3(max.x - min.x, max.y - min.y, 30f);
            col.isTrigger = true;
            Text(go.transform, "Label", font, Vector2.zero, Vector2.one, new Vector2(8, 8), new Vector2(-8, -8), 34, Color.white, label);
            var bt = go.AddComponent<ButtonTarget>();
            bt.highlightUI = img;
            return bt;
        }
    }
}
