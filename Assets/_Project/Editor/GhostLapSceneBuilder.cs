using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.Events;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.UI;
using TMPro;

namespace GhostLap.EditorTools
{
    /// <summary>Content import, CJK font, HUD construction and one-click scene assembly.</summary>
    public static class GhostLapSceneBuilder
    {
        const string ContentJson = "F:/AR/Tools/Content/strings.json";
        const string VOAssetDir = "Assets/_Project/Content/VO";
        const string DataDir = "Assets/_Project/Data";
        const string FontTtf = "Assets/_Project/Art/Fonts/simhei.ttf";
        const string FontAssetPath = DataDir + "/SimHeiSDF.asset";
        const string StringsAssetPath = DataDir + "/StringsData.asset";
        const string ScenePath = "Assets/_Project/Scenes/Main.unity";
        const string MeshDir = "Assets/_Project/Art/Meshes";
        const string MatDir = "Assets/_Project/Art/Materials";

        // ---------- 07 Strings ----------
        [MenuItem("GhostLap/07 Import Strings + VO")]
        public static void ImportStrings()
        {
            if (!File.Exists(ContentJson)) { Debug.LogError("[GhostLap] strings.json missing: " + ContentJson); return; }
            var root = JObject.Parse(File.ReadAllText(ContentJson));
            var so = ScriptableObject.CreateInstance<StringsData>();
            so.titleZh = S(root["app"], "title_zh"); so.titleEn = S(root["app"], "title_en");
            so.subtitleZh = S(root["app"], "subtitle_zh"); so.subtitleEn = S(root["app"], "subtitle_en");

            so.intro = root["intro"].Select(t => new StringsData.Cue
            {
                id = S(t, "id"), zh = S(t, "sub_zh"), en = S(t, "sub_en"),
                vo = LoadClip(S(t, "id"), out float len), voLen = len
            }).ToArray();

            so.corners = root["corners"].Select(t => new StringsData.Corner
            {
                id = S(t, "id"), order = (int?)t["order"] ?? 0,
                nameZh = S(t, "name_zh"), nameEn = S(t, "name_en"), namePt = S(t, "name_pt"),
                blurbZh = S(t, "blurb_zh"), blurbEn = S(t, "blurb_en"),
                theater = (bool?)t["theater"] ?? false
            }).ToArray();

            var lis = root["lisboa"];
            so.lisboaBeats = lis["beats"].Select(t => new StringsData.Beat
            {
                id = S(t, "id"), zh = S(t, "sub_zh"), en = S(t, "sub_en"),
                vo = LoadClip(S(t, "id"), out float len), voLen = len
            }).ToArray();
            var am = lis["aftermath"];
            so.aftermath = new StringsData.Aftermath
            {
                titleZh = S(am, "title_zh"), titleEn = S(am, "title_en"),
                linesZh = am["lines_zh"].Select(x => (string)x).ToArray(),
                linesEn = am["lines_en"].Select(x => (string)x).ToArray()
            };
            so.factTagsZh = lis["fact_tags_zh"].Select(x => (string)x).ToArray();
            so.factTagsEn = lis["fact_tags_en"].Select(x => (string)x).ToArray();
            so.lisboaCardZh = S(lis, "card_zh"); so.lisboaCardEn = S(lis, "card_en");

            so.guide = root["guide"].Select(t => new StringsData.Station
            {
                id = S(t, "id"), nameZh = S(t, "name_zh"), nameEn = S(t, "name_en"),
                descZh = S(t, "desc_zh"), descEn = S(t, "desc_en")
            }).ToArray();

            var uiList = new System.Collections.Generic.List<StringsData.Str>();
            foreach (var prop in (JObject)root["ui"])
            {
                string key = prop.Key;
                string val = prop.Value.Value<string>() ?? "";
                if (key.EndsWith("_zh")) uiList.Add(new StringsData.Str { key = key.Substring(0, key.Length - 3), zh = val, en = "" });
                else if (key.EndsWith("_en"))
                {
                    string baseKey = key.Substring(0, key.Length - 3);
                    var existing = uiList.FirstOrDefault(x => x.key == baseKey);
                    if (existing != null) existing.en = val;
                    else uiList.Add(new StringsData.Str { key = baseKey, zh = "", en = val });
                }
            }
            so.ui = uiList.ToArray();

            AssetDatabase.CreateAsset(so, StringsAssetPath);
            AssetDatabase.SaveAssets();
            Debug.Log($"[GhostLap] StringsData: {so.intro.Length} intro cues, {so.corners.Length} corners, {so.lisboaBeats.Length} beats, {so.guide.Length} stations");
        }

        static string S(JToken t, string key) => t?[key]?.Value<string>() ?? "";
        static string S(JObject t, string key) => t?[key]?.Value<string>() ?? "";

        static AudioClip LoadClip(string id, out float len)
        {
            var clip = AssetDatabase.LoadAssetAtPath<AudioClip>($"{VOAssetDir}/{id}.wav");
            len = clip != null ? clip.length : 0f;
            return clip;
        }

        // ---------- 08 CJK font ----------
        [MenuItem("GhostLap/08 Build CJK Font")]
        public static void BuildFont()
        {
            var font = AssetDatabase.LoadAssetAtPath<Font>(FontTtf);
            if (font == null) { Debug.LogError("[GhostLap] simhei.ttf missing at " + FontTtf); return; }
            // TMP essentials provide the default TMP shader/settings required by CreateFontAsset
            if (AssetDatabase.LoadAssetAtPath<TMP_Settings>("Assets/Settings/TMP Settings.asset") == null)
            {
                string essentials = "F:/AR/Tools/Convert/TMP Essential Resources.unitypackage";
                if (File.Exists(essentials)) AssetDatabase.ImportPackage(essentials, false);
                else Debug.LogWarning("[GhostLap] TMP essentials package not found at " + essentials);
            }
            var tmp = TMP_FontAsset.CreateFontAsset(font, 90, 9, UnityEngine.TextCore.LowLevel.GlyphRenderMode.SDFAA, 1024, 1024, AtlasPopulationMode.Dynamic, true);
            tmp.name = "SimHei SDF Dynamic";
            AssetDatabase.CreateAsset(tmp, FontAssetPath);
            AssetDatabase.SaveAssets();
            Debug.Log("[GhostLap] CJK font asset created: " + FontAssetPath);
        }

        // ---------- 09 Scene ----------
        [MenuItem("GhostLap/09 Build Main Scene")]
        public static void BuildScene()
        {
            var track = AssetDatabase.LoadAssetAtPath<TrackCenterline>(GhostLapTrackPipeline.CenterlineAsset);
            var clip = AssetDatabase.LoadAssetAtPath<TelemetryClip>(GhostLapTrackPipeline.TelemetryAsset);
            var strings = AssetDatabase.LoadAssetAtPath<StringsData>(StringsAssetPath);
            var font = AssetDatabase.LoadAssetAtPath<TMP_FontAsset>(FontAssetPath);
            var carMesh = AssetDatabase.LoadAssetAtPath<Mesh>(MeshDir + "/Car_Mesh.asset");
            if (track == null || clip == null || strings == null || font == null || carMesh == null)
            {
                Debug.LogError($"[GhostLap] missing assets — track {track != null} clip {clip != null} strings {strings != null} font {font != null} car {carMesh != null}");
                return;
            }

            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

            // Head rig
            var camGo = new GameObject("Main Camera", typeof(Camera), typeof(AudioListener), typeof(EditorHeadRotator));
            camGo.tag = "MainCamera";
            var cam = camGo.GetComponent<Camera>();
            cam.fieldOfView = 50f;
            cam.nearClipPlane = 0.03f;
            cam.farClipPlane = 900f;
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = Color.black;
            cam.allowHDR = false;
            cam.allowMSAA = false;
            camGo.transform.position = new Vector3(0f, 1.6f, 0f);

            // Root
            var root = new GameObject("GhostLapRoot");
            var services = new GameObject("Services");
            services.transform.SetParent(root.transform, false);
            var app = services.AddComponent<AppController>();
            var narration = services.AddComponent<NarrationPlayer>();
            var raySel = services.AddComponent<RaySelector>();

            // Beacon template
            var beaconTpl = new GameObject("BeaconTemplate");
            beaconTpl.AddComponent<Beacon>();
            beaconTpl.transform.SetParent(services.transform, false);
            beaconTpl.SetActive(false);

            // Diorama
            var diorama = new GameObject("Diorama");
            diorama.transform.SetParent(root.transform, false);
            foreach (var b in new[] { "Env_Road", "Env_Barrier", "Env_Terrain", "Env_Buildings" })
            {
                var mesh = AssetDatabase.LoadAssetAtPath<Mesh>($"{MeshDir}/{b}.asset");
                var mat = AssetDatabase.LoadAssetAtPath<Material>($"{MatDir}/{b}.mat");
                if (mesh == null || mat == null) { Debug.LogWarning("[GhostLap] env bucket missing: " + b); continue; }
                var go = new GameObject(b, typeof(MeshFilter), typeof(MeshRenderer));
                go.GetComponent<MeshFilter>().sharedMesh = mesh;
                var mr = go.GetComponent<MeshRenderer>();
                mr.sharedMaterial = mat;
                mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                mr.receiveShadows = false;
                go.transform.SetParent(diorama.transform, false);
                go.transform.localRotation = Quaternion.Euler(-90f, 0f, 0f);   // env frame: heights on Z → Unity Y up
            }

            // Neon track visuals
            var centerRibbon = Ribbon(diorama.transform, "NeonCenterline", new Color(0.10f, 0.85f, 1f), 2.4f);
            Ribbon(diorama.transform, "NeonEdgeLeft", new Color(1f, 0.9f, 0.5f), 0.9f);
            Ribbon(diorama.transform, "NeonEdgeRight", new Color(1f, 0.9f, 0.5f), 0.9f);
            Ribbon(diorama.transform, "NeonStartGate", new Color(1f, 1f, 1f), 2.6f);

            // Materials
            var holoShader = Shader.Find("GhostLap/Hologram");
            var neonShader = Shader.Find("GhostLap/NeonRibbon");
            var holoA = new Material(holoShader); holoA.color = new Color(0.25f, 0.92f, 1f, 1f);
            var holoB = new Material(holoShader); holoB.color = new Color(1f, 0.32f, 0.22f, 1f);
            var pillarMat = new Material(neonShader); pillarMat.color = new Color(0.35f, 0.85f, 1f); pillarMat.SetFloat("_Intensity", 1.6f);
            var theaterPillar = new Material(neonShader); theaterPillar.color = new Color(1f, 0.5f, 0.2f); theaterPillar.SetFloat("_Intensity", 1.6f);
            var fenceMat = new Material(neonShader); fenceMat.color = new Color(1f, 0.8f, 0.1f); fenceMat.SetFloat("_Intensity", 1.8f);
            var trailA = new Material(neonShader); trailA.color = new Color(0.2f, 0.9f, 1f); trailA.SetFloat("_Intensity", 1.8f);
            var trailB = new Material(neonShader); trailB.color = new Color(1f, 0.35f, 0.25f); trailB.SetFloat("_Intensity", 1.8f);

            // Cars
            var carA = MakeCar(diorama.transform, "CarA", carMesh, holoA, trailA, track, clip);
            var carB = MakeCar(diorama.transform, "CarB", carMesh, holoB, trailB, track, clip);
            var impact = new GameObject("Impact");
            impact.transform.SetParent(diorama.transform, false);
            impact.AddComponent<ImpactFlash>();

            // Modes
            var modes = new GameObject("Modes");
            modes.transform.SetParent(root.transform, false);
            var overview = modes.AddComponent<OverviewMode>();
            var theater = modes.AddComponent<TheaterMode>();
            var guide = modes.AddComponent<GuideMode>();

            // HUD
            var hud = HudBuilder.Build(camGo.transform, font, strings, app, theater, guide);

            // Wire AppController
            app.cameraHead = camGo.transform;
            app.dioramaRoot = diorama.transform;
            app.overview = overview; app.theater = theater; app.guide = guide;
            app.narration = narration; app.raySelector = raySel; app.hud = hud;
            app.track = track; app.clip = clip; app.strings = strings;
            app.uiFont = font;
            app.pillarMat = pillarMat; app.labelMat = font.material; app.fenceMat = fenceMat;
            app.hologramA = holoA; app.hologramB = holoB;

            overview.dioramaRoot = diorama.transform;
            overview.ghost = carA; overview.trail = carA.GetComponent<TrailRibbon>(); overview.carMesh = carA.GetComponentInChildren<MeshRenderer>()?.gameObject;
            overview.beaconPrefab = beaconTpl.GetComponent<Beacon>();

            theater.dioramaRoot = diorama.transform;
            theater.carA = carA; theater.carB = carB;
            theater.trailA = carA.GetComponent<TrailRibbon>(); theater.trailB = carB.GetComponent<TrailRibbon>();
            theater.flash = impact.GetComponent<ImpactFlash>();
            theater.carMeshA = carA.GetComponentInChildren<MeshRenderer>()?.gameObject;
            theater.carMeshB = carB.GetComponentInChildren<MeshRenderer>()?.gameObject;

            guide.dioramaRoot = diorama.transform;
            guide.beaconPrefab = beaconTpl.GetComponent<Beacon>();
            guide.fenceMat = fenceMat;

            raySel.hoverVisual = MakeHoverVisual(services.transform);

            // Persist non-scene-built materials (they are scene objects, that's fine — saved with scene)

            Directory.CreateDirectory("Assets/_Project/Scenes");
            EditorSceneManager.SaveScene(EditorSceneManager.GetActiveScene(), ScenePath);
            EditorBuildSettings.scenes = new[] { new EditorBuildSettingsScene(ScenePath, true) };
            Debug.Log("[GhostLap] Main scene built and saved: " + ScenePath);
        }

        static GameObject Ribbon(Transform parent, string meshName, Color color, float intensity)
        {
            var mesh = AssetDatabase.LoadAssetAtPath<Mesh>($"{MeshDir}/{meshName}.asset");
            if (mesh == null) { Debug.LogWarning("[GhostLap] ribbon mesh missing: " + meshName); return null; }
            var mat = new Material(Shader.Find("GhostLap/NeonRibbon"));
            mat.color = color;
            mat.SetFloat("_Intensity", intensity);
            var go = new GameObject(meshName, typeof(MeshFilter), typeof(MeshRenderer));
            go.GetComponent<MeshFilter>().sharedMesh = mesh;
            var mr = go.GetComponent<MeshRenderer>();
            mr.sharedMaterial = mat;
            mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            go.transform.SetParent(parent, false);
            return go;
        }

        static GhostCar MakeCar(Transform parent, string name, Mesh mesh, Material holo, Material trailMat, TrackCenterline track, TelemetryClip clip)
        {
            var root = new GameObject(name);
            root.transform.SetParent(parent, false);
            var gc = root.AddComponent<GhostCar>();
            gc.track = track; gc.clip = clip;
            var tr = root.AddComponent<TrailRibbon>();
            tr.material = trailMat;
            var meshGo = new GameObject("Mesh", typeof(MeshFilter), typeof(MeshRenderer));
            meshGo.GetComponent<MeshFilter>().sharedMesh = mesh;
            var mr = meshGo.GetComponent<MeshRenderer>();
            mr.sharedMaterial = holo;
            mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            meshGo.transform.SetParent(root.transform, false);
            meshGo.transform.localRotation = Quaternion.Euler(-90f, 0f, 0f);   // car FBX: height on Z → Unity Y up
            return gc;
        }

        static GameObject MakeHoverVisual(Transform parent)
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            UnityEngine.Object.DestroyImmediate(go.GetComponent<Collider>());
            go.name = "HoverCursor";
            go.transform.SetParent(parent, false);
            go.transform.localScale = Vector3.one * 0.06f;
            var mat = new Material(Shader.Find("GhostLap/NeonRibbon"));
            mat.color = Color.white;
            mat.SetFloat("_Intensity", 3f);
            go.GetComponent<MeshRenderer>().sharedMaterial = mat;
            go.SetActive(false);
            return go;
        }

        // ---------- 00 Build all ----------
        [MenuItem("GhostLap/00 Build All")]
        public static void BuildAll()
        {
            GhostLapTrackPipeline.EnsureImportScales();
            GhostLapTrackPipeline.BuildTrackData();
            ImportStrings();
            BuildFont();
            GhostLapTrackPipeline.BuildTelemetry();
            GhostLapTrackPipeline.BuildEnvBuckets();
            GhostLapTrackPipeline.BakeElevation();
            GhostLapTrackPipeline.BuildRibbons();
            GhostLapTrackPipeline.BuildCarMesh();
            BuildScene();
            Debug.Log("[GhostLap] ===== BUILD ALL COMPLETE =====");
        }
    }

    /// <summary>World-space HUD construction (all widgets in code, wired into HudController).</summary>
    public static class HudBuilder
    {
        static void DestroyImmediate(UnityEngine.Object o) => UnityEngine.Object.DestroyImmediate(o);

        public static HudController Build(Transform head, TMP_FontAsset font, StringsData strings, AppController app, TheaterMode theater, GuideMode guide)
        {
            var canvasGo = new GameObject("HUDCanvas", typeof(Canvas));
            var canvas = canvasGo.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.WorldSpace;
            canvas.worldCamera = head.GetComponent<Camera>();
            var rt = canvasGo.GetComponent<RectTransform>();
            rt.sizeDelta = new Vector2(1600, 900);
            canvasGo.transform.localScale = Vector3.one * 0.001f;
            canvasGo.transform.SetParent(head, false);
            canvasGo.transform.localPosition = new Vector3(0f, -0.30f, 3.4f);
            canvasGo.transform.localRotation = Quaternion.identity;
            var hud = canvasGo.AddComponent<HudController>();
            Color cyan = new Color(0.45f, 0.95f, 1f);
            Color white = new Color(0.95f, 0.97f, 1f);
            Color dim = new Color(0.75f, 0.82f, 0.9f);

            var overview = Panel(canvasGo.transform, "OverviewPanel");
            hud.overviewPanel = overview;
            hud.titleChip = Text(overview.transform, "Title", new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(-700, -150), new Vector2(700, -90), 44, cyan, "GhostLap");
            hud.titleChip.text = $"{strings.titleZh} · {strings.subtitleZh}   <size=60%>{strings.titleEn} · {strings.subtitleEn}</size>";
            hud.ghostLabel = Text(overview.transform, "GhostLabel", new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(-700, -230), new Vector2(700, -160), 52, new Color(1f, 0.8f, 0.3f), "");
            hud.speedNum = Text(overview.transform, "Speed", new Vector2(0f, 0f), new Vector2(0f, 0f), new Vector2(70, 130), new Vector2(430, 340), 130, white, "0");
            Text(overview.transform, "Kmh", new Vector2(0f, 0f), new Vector2(0f, 0f), new Vector2(300, 130), new Vector2(460, 200), 40, dim, "km/h");
            hud.latG = Text(overview.transform, "LatG", new Vector2(0f, 0f), new Vector2(0f, 0f), new Vector2(70, 70), new Vector2(430, 130), 44, cyan, "0.0 G");
            hud.throttleBar = Bar(overview.transform, "Throttle", new Vector2(70, 46), 260f, new Color(0.2f, 1f, 0.45f));
            hud.brakeBar = Bar(overview.transform, "Brake", new Vector2(70, 14), 260f, new Color(1f, 0.25f, 0.2f));
            hud.lapTime = Text(overview.transform, "LapTime", new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(-260, 120), new Vector2(260, 260), 72, white, "00:00.00");
            hud.hintZh = Text(overview.transform, "HintZh", new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(-700, 320), new Vector2(700, 380), 36, cyan, "");
            hud.hintEn = Text(overview.transform, "HintEn", new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(-700, 390), new Vector2(700, 440), 26, dim, "");
            hud.subtitleZh = Text(canvasGo.transform, "SubZh", new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(-760, 480), new Vector2(760, 560), 48, white, "");
            hud.subtitleEn = Text(canvasGo.transform, "SubEn", new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(-760, 560), new Vector2(760, 620), 30, dim, "");

            // corner card
            var card = Panel(canvasGo.transform, "CornerCard");
            card.SetActive(false);
            hud.cornerCardPanel = card;
            hud.cardNameZh = Text(card.transform, "NameZh", new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(30, -160), new Vector2(-30, -60), 62, new Color(1f, 0.85f, 0.4f), "");
            hud.cardNameEn = Text(card.transform, "NameEn", new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(30, -210), new Vector2(-30, -165), 40, white, "");
            hud.cardNamePt = Text(card.transform, "NamePt", new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(30, -260), new Vector2(-30, -215), 30, dim, "");
            hud.cardBlurbZh = Text(card.transform, "BlurbZh", new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(30, -330), new Vector2(-30, -90), 34, cyan, "");
            hud.cardBlurbEn = Text(card.transform, "BlurbEn", new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(30, -470), new Vector2(-30, -340), 26, dim, "");
            var cardRect = card.GetComponent<RectTransform>();
            cardRect.anchorMin = new Vector2(1f, 0.5f); cardRect.anchorMax = new Vector2(1f, 0.5f);
            cardRect.sizeDelta = new Vector2(430, 520); cardRect.anchoredPosition = new Vector2(-260, 0);
            var enterBtn = Button(card.transform, "EnterTheater", "进入葡京弯剧场", new Vector2(-200, -560), new Vector2(200, -480), font);
            hud.enterTheaterBtn = enterBtn; hud.enterTheaterBtnGo = enterBtn.gameObject;
            UnityEventTools.AddPersistentListener(enterBtn.onClick, new UnityEngine.Events.UnityAction(app.ToTheater));

            // theater panel
            var theaterP = Panel(canvasGo.transform, "TheaterPanel");
            hud.theaterPanel = theaterP;
            hud.beatTitle = Text(theaterP.transform, "BeatTitle", new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(-700, -150), new Vector2(700, -80), 56, new Color(1f, 0.7f, 0.35f), "");
            hud.factChips = Text(theaterP.transform, "FactChips", new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(-700, -230), new Vector2(700, -165), 32, cyan, "");
            hud.timelineFill = Bar(theaterP.transform, "TimelineFill", new Vector2(500, 60), 600f, cyan);
            hud.timelineLabel = Text(theaterP.transform, "TimelineLabel", new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(420, 60), new Vector2(700, 130), 30, dim, "0.0s");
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
            hud.aftermathTitle = Text(after.transform, "Title", new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(30, -110), new Vector2(-30, -20), 52, new Color(1f, 0.8f, 0.35f), "");
            hud.aftermathTextZh = Text(after.transform, "BodyZh", new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(30, -280), new Vector2(-30, -130), 34, white, "");
            hud.aftermathTextEn = Text(after.transform, "BodyEn", new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(30, -420), new Vector2(-30, -290), 26, dim, "");

            // guide panel
            var guideP = Panel(canvasGo.transform, "GuidePanel");
            hud.guidePanel = guideP;
            hud.stationName = Text(guideP.transform, "StationName", new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(-700, -150), new Vector2(700, -80), 56, cyan, "");
            hud.stationDesc = Text(guideP.transform, "StationDesc", new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(-700, -260), new Vector2(700, -160), 34, white, "");
            hud.compassArrow = Bar(guideP.transform, "CompassArrow", new Vector2(450, 300), 300f, new Color(1f, 0.85f, 0.3f));
            hud.stationDist = Text(guideP.transform, "Dist", new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(-200, -320), new Vector2(200, -270), 34, dim, "");
            var arrivedBtn = Button(guideP.transform, "Arrived", "下一站 Next", new Vector2(-200, 40), new Vector2(200, 130), font);
            var gBackBtn = Button(guideP.transform, "GuideBack", "返回 Back", new Vector2(120, 160), new Vector2(360, 250), font);
            hud.arrivedBtn = arrivedBtn; hud.guideBackBtn = gBackBtn;
            UnityEventTools.AddPersistentListener(arrivedBtn.onClick, new UnityEngine.Events.UnityAction(guide.NextStation));
            UnityEventTools.AddPersistentListener(gBackBtn.onClick, new UnityEngine.Events.UnityAction(app.FromGuideToOverview));

            // intro panel
            var introP = Panel(canvasGo.transform, "IntroPanel");
            hud.introPanel = introP;
            var bigTitle = Text(introP.transform, "BigTitle", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(-700, 60), new Vector2(700, 220), 110, cyan, "");
            bigTitle.text = $"{strings.titleZh} · {strings.subtitleZh}";
            var sub = Text(introP.transform, "BigSub", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(-700, -40), new Vector2(700, 40), 46, white, "");
            sub.text = $"{strings.titleEn} · {strings.subtitleEn}";
            var tag = Text(introP.transform, "Tag", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(-700, -140), new Vector2(700, -70), 34, new Color(1f, 0.8f, 0.3f), "");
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

        static TMP_Text Text(Transform parent, string name, Vector2 aMin, Vector2 aMax, Vector2 oMin, Vector2 oMax, float size, Color color, string initial)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent, false);
            var rt = (RectTransform)go.transform;
            rt.anchorMin = aMin; rt.anchorMax = aMax;
            rt.offsetMin = oMin; rt.offsetMax = oMax;
            var t = go.AddComponent<TextMeshProUGUI>();
            t.fontSize = size;
            t.color = color;
            t.alignment = TextAlignmentOptions.Center;
            t.enableWordWrapping = true;
            t.text = initial;
            t.raycastTarget = false;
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

        static ButtonTarget Button(Transform parent, string name, string label, Vector2 min, Vector2 max, TMP_FontAsset font)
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
            var t = Text(go.transform, "Label", Vector2.zero, Vector2.one, new Vector2(8, 8), new Vector2(-8, -8), 34, Color.white, label);
            t.font = font;
            var bt = go.AddComponent<ButtonTarget>();
            bt.highlightUI = img;
            return bt;
        }
    }
}
