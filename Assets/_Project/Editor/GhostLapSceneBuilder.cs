using System;
using System.Collections.Generic;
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
        /// <summary>开场/全场景相机视场角（度）——调大更广，调小更聚焦。</summary>
        public const float CameraFovDeg = 50f;

        const string VOAssetDir = "Assets/_Project/Content/VO";
        const string RawStringsPath = "Assets/_Project/Data/Raw/strings.json";
        const string VoScriptPath = "Assets/_Project/Content/VO/vo_script.txt";
        const string DataDir = "Assets/_Project/Data";
        const string FontTtf = "Assets/_Project/Art/Fonts/simhei.ttf";
        const string FontAssetPath = DataDir + "/SimHeiSDF.asset";
        const string StringsAssetPath = DataDir + "/StringsData.asset";
        const string ScenePath = "Assets/_Project/Scenes/Main.unity";
        const string MeshDir = "Assets/_Project/Art/Meshes";
        const string MatDir = "Assets/_Project/Art/Materials";

        /// <summary>Unity project root (parent of Assets/) — paths are resolved from here, never hard-coded.</summary>
        static string ProjectRoot => Path.GetFullPath(Path.Combine(Application.dataPath, ".."));

        /// <summary>Optional external content root from GHOSTLAP_CONTENT_ROOT
        /// (expects strings.json and VO/vo_script.txt). Falls back to the project's own content.</summary>
        static string ContentRootOverride
        {
            get
            {
                string env = System.Environment.GetEnvironmentVariable("GHOSTLAP_CONTENT_ROOT");
                if (string.IsNullOrEmpty(env)) return null;
                try
                {
                    string full = Path.GetFullPath(env);
                    if (Directory.Exists(full)) return full;
                    Debug.LogWarning("[GhostLap] GHOSTLAP_CONTENT_ROOT not found: " + full + " — using project content instead");
                }
                catch (System.Exception e)
                {
                    Debug.LogWarning("[GhostLap] invalid GHOSTLAP_CONTENT_ROOT: " + e.Message);
                }
                return null;
            }
        }

        /// <summary>strings.json source: project Raw copy by default, or &lt;content root&gt;/strings.json when overridden.</summary>
        static string ContentJson
        {
            get
            {
                string root = ContentRootOverride;
                return root != null ? Path.Combine(root, "strings.json") : Path.GetFullPath(Path.Combine(ProjectRoot, RawStringsPath));
            }
        }

        /// <summary>VO transcript, used only to collect extra glyphs for the font atlas.</summary>
        static string VoScriptTxt
        {
            get
            {
                string root = ContentRootOverride;
                return root != null ? Path.Combine(root, "VO", "vo_script.txt") : Path.GetFullPath(Path.Combine(ProjectRoot, VoScriptPath));
            }
        }

        /// <summary>TMP essentials package shipped with the tools checkout, if present.</summary>
        static string TmpEssentialsPackage => Path.GetFullPath(Path.Combine(ProjectRoot, "Tools/Convert/TMP Essential Resources.unitypackage"));

        // ---------- 07 Strings ----------
        [MenuItem("GhostLap/07 Import Strings + VO")]
        public static void ImportStrings()
        {
            string contentJson = ContentJson;
            Debug.Log("[GhostLap] strings source: " + contentJson);
            if (!File.Exists(contentJson)) { Debug.LogError("[GhostLap] strings.json missing: " + contentJson); return; }
            var root = JObject.Parse(File.ReadAllText(contentJson));
            // Update the existing asset IN PLACE. AssetDatabase.CreateAsset on an existing path
            // replaces the asset instance and nulls every scene reference to it (AppController.strings,
            // HUD builder refs). Loading first preserves the instance, GUID and those references.
            var so = AssetDatabase.LoadAssetAtPath<StringsData>(StringsAssetPath);
            bool created = so == null;
            if (created) so = ScriptableObject.CreateInstance<StringsData>();
            so.titleZh = S(root["app"], "title_zh"); so.titleEn = S(root["app"], "title_en");
            so.subtitleZh = S(root["app"], "subtitle_zh"); so.subtitleEn = S(root["app"], "subtitle_en");

            so.intro = root["intro"].Select(t =>
            {
                var clip = LoadClip(S(t, "id"), out float len);
                // optional explicit segment duration (seconds) — used when the intro is
                // played as ONE continuous recording and subtitles must be timed by hand
                float voLen = (float?)t["vo_len"] ?? len;
                return new StringsData.Cue { id = S(t, "id"), zh = S(t, "sub_zh"), en = S(t, "sub_en"), vo = clip, voLen = voLen };
            }).ToArray();

            so.corners = root["corners"].Select(t =>
            {
                string voId = S(t, "vo_id");
                return new StringsData.Corner
                {
                    id = S(t, "id"), order = (int?)t["order"] ?? 0,
                    nameZh = S(t, "name_zh"), nameEn = S(t, "name_en"), namePt = S(t, "name_pt"),
                    blurbZh = S(t, "blurb_zh"), blurbEn = S(t, "blurb_en"),
                    theater = (bool?)t["theater"] ?? false,
                    beaconForwardMeters = (float?)t["beacon_forward_m"] ?? 0f,
                    vo = !string.IsNullOrEmpty(voId) ? LoadClip(voId, out _) : null
                };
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

            if (created) AssetDatabase.CreateAsset(so, StringsAssetPath);
            else EditorUtility.SetDirty(so);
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
            string contentJson = ContentJson;
            string voScriptTxt = VoScriptTxt;
            Debug.Log("[GhostLap] font glyph sources: " + contentJson + " | " + voScriptTxt);
            // TMP essentials provide the default TMP shader/settings required by CreateFontAsset
            if (AssetDatabase.LoadAssetAtPath<TMP_Settings>("Assets/Settings/TMP Settings.asset") == null)
            {
                string essentials = TmpEssentialsPackage;
                if (File.Exists(essentials))
                {
                    Debug.Log("[GhostLap] importing TMP essentials from " + essentials);
                    AssetDatabase.ImportPackage(essentials, false);
                }
                else Debug.LogWarning("[GhostLap] TMP essentials package not found at " + essentials + " — skipping (font asset is still generated)");
            }
            // embed font data so dynamic glyph loading works on device
            var ttfImporter = AssetImporter.GetAtPath(FontTtf) as TrueTypeFontImporter;
            if (ttfImporter != null && !ttfImporter.includeFontData)
            {
                ttfImporter.includeFontData = true;
                ttfImporter.SaveAndReimport();
            }
            var tmp = TMP_FontAsset.CreateFontAsset(font, 64, 6, UnityEngine.TextCore.LowLevel.GlyphRenderMode.SDFAA, 2048, 2048, AtlasPopulationMode.Static, true);
            tmp.name = "SimHei SDF Static";

            // Collect every character the app can ever show and bake a static atlas
            var chars = new HashSet<char>();
            foreach (char c in "0123456789.:km/h·—、（）()[]-% G")
                chars.Add(c);
            try
            {
                var root = JObject.Parse(File.ReadAllText(contentJson));
                CollectStrings(root, chars);
                if (File.Exists(voScriptTxt))
                    foreach (char c in File.ReadAllText(voScriptTxt))
                        if (!char.IsWhiteSpace(c)) chars.Add(c);
            }
            catch (System.Exception e) { Debug.LogWarning("[GhostLap] char collection failed: " + e.Message); }
            var charStr = new string(chars.ToArray());
            string missing;
            if (!tmp.TryAddCharacters(charStr, out missing))
                Debug.LogWarning($"[GhostLap] font missing {missing?.Length ?? 0} chars: {(missing ?? "").Substring(0, Math.Min(60, missing?.Length ?? 0))}");
            tmp.ReadFontAssetDefinition();
            AssetDatabase.CreateAsset(tmp, FontAssetPath);
            // persist atlas textures + material as sub-assets, otherwise they vanish on reload
            if (tmp.atlasTextures != null)
            {
                for (int i = 0; i < tmp.atlasTextures.Length; i++)
                {
                    tmp.atlasTextures[i].name = tmp.name + " Atlas " + i;
                    AssetDatabase.AddObjectToAsset(tmp.atlasTextures[i], tmp);
                }
            }
            if (tmp.material != null)
            {
                tmp.material.name = tmp.name + " Material";
                AssetDatabase.AddObjectToAsset(tmp.material, tmp);
            }
            AssetDatabase.SaveAssets();
            Debug.Log($"[GhostLap] CJK font asset created: {FontAssetPath} glyphs={tmp.glyphTable.Count} atlas={tmp.atlasTextures?.Length ?? 0} chars requested={chars.Count}");
        }

        static void CollectStrings(JToken token, HashSet<char> into)
        {
            if (token.Type == JTokenType.String)
            {
                foreach (char c in token.Value<string>())
                    if (!char.IsWhiteSpace(c)) into.Add(c);
                return;
            }
            if (token is JObject obj)
                foreach (var prop in obj) CollectStrings(prop.Value, into);
            if (token is JArray arr)
                foreach (var item in arr) CollectStrings(item, into);
        }

        // ---------- 09 Scene ----------
        [MenuItem("GhostLap/09 Build Main Scene")]
        public static void BuildScene()
        {
            var track = AssetDatabase.LoadAssetAtPath<TrackCenterline>(GhostLapTrackPipeline.CenterlineAsset);
            var clip = AssetDatabase.LoadAssetAtPath<TelemetryClip>(GhostLapTrackPipeline.TelemetryAsset);
            var strings = AssetDatabase.LoadAssetAtPath<StringsData>(StringsAssetPath);
            var font = AssetDatabase.LoadAssetAtPath<Font>(FontTtf);
            var carMesh = AssetDatabase.LoadAssetAtPath<Mesh>(MeshDir + "/Car_Mesh.asset");
            if (track == null || clip == null || strings == null || font == null || carMesh == null)
            {
                Debug.LogError($"[GhostLap] missing assets — track {track != null} clip {clip != null} strings {strings != null} font {font != null} car {carMesh != null}");
                return;
            }

            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

            // Head rig — Rokid RKCameraRig (head tracking + stereo on device), EditorHeadRotator for PC preview
            var rigPrefab = AssetDatabase.LoadAssetAtPath<GameObject>("Packages/com.rokid.xr.unity/Runtime/Resources/Prefabs/BaseSetting/RKCameraRig.prefab");
            GameObject camGo;
            Camera cam;
            if (rigPrefab != null)
            {
                camGo = (GameObject)PrefabUtility.InstantiatePrefab(rigPrefab);
                camGo.name = "Main Camera";
            }
            else
            {
                Debug.LogWarning("[GhostLap] RKCameraRig prefab not found — falling back to plain camera");
                camGo = new GameObject("Main Camera", typeof(Camera), typeof(AudioListener));
            }
            camGo.tag = "MainCamera";
            cam = camGo.GetComponent<Camera>();
            if (cam == null) cam = camGo.AddComponent<Camera>();
            if (camGo.GetComponent<AudioListener>() == null) camGo.AddComponent<AudioListener>();
            cam.fieldOfView = CameraFovDeg;
            cam.nearClipPlane = 0.03f;
            cam.farClipPlane = 900f;
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = Color.black;
            cam.allowHDR = false;
            cam.allowMSAA = false;
            camGo.transform.position = new Vector3(0f, 1.6f, 0f);
            camGo.AddComponent<EditorHeadRotator>();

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
            var directPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(GhostLapTrackPipeline.EnvCatsFbx)
                ?? AssetDatabase.LoadAssetAtPath<GameObject>(GhostLapTrackPipeline.EnvTex2Fbx);
            if (directPrefab != null)
            {
                // CATS-merged textured city (438 materials, single draw call per material) with
                // fallback to the original textured model, original tiled UVs — direct instantiation
                var envGo = (GameObject)PrefabUtility.InstantiatePrefab(directPrefab);
                envGo.name = "Env_Direct";
                envGo.transform.SetParent(diorama.transform, false);
                int rc = 0, dm = 0;
                foreach (var mr in envGo.GetComponentsInChildren<MeshRenderer>(true))
                {
                    mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                    mr.receiveShadows = false;
                    rc++;
                    foreach (var m2 in mr.sharedMaterials) if (m2 == null) dm++;
                }
                Debug.Log($"[GhostLap] direct env: {rc} renderers, null mats={dm}");
            }
            else
            {
                Debug.LogWarning("[GhostLap] direct textured prefab missing — falling back to flat buckets");
                foreach (var b in new[] { "Env_Road", "Env_Barrier", "Env_Terrain", "Env_Buildings" })
                {
                    var mesh = AssetDatabase.LoadAssetAtPath<Mesh>($"{MeshDir}/{b}.asset");
                    var mat = AssetDatabase.LoadAssetAtPath<Material>($"{MatDir}/{b}.mat");
                    if (mesh == null || mat == null) { Debug.LogWarning("[GhostLap] env bucket missing: " + b); continue; }
                    MakeEnvGO(diorama.transform, b, mesh, mat);
                }
            }

            // Neon track visuals
            var centerRibbon = Ribbon(diorama.transform, "NeonCenterline", new Color(0.10f, 0.85f, 1f), 2.4f);
            Ribbon(diorama.transform, "NeonEdgeLeft", new Color(1f, 0.9f, 0.5f), 0.9f);
            Ribbon(diorama.transform, "NeonEdgeRight", new Color(1f, 0.9f, 0.5f), 0.9f);
            Ribbon(diorama.transform, "NeonStartGate", new Color(1f, 1f, 1f), 2.6f);

            // Materials
            var holoShader = Shader.Find("GhostLap/Hologram");
            var neonShader = Shader.Find("GhostLap/NeonRibbon");
            var holoA = new Material(holoShader); holoA.color = new Color(0.25f, 0.92f, 1f, 1f); holoA.SetFloat("_Intensity", 3.2f);
            var holoB = new Material(holoShader); holoB.color = new Color(1f, 0.32f, 0.22f, 1f); holoB.SetFloat("_Intensity", 3.2f);
            var pillarMat = new Material(neonShader); pillarMat.color = new Color(0.35f, 0.85f, 1f); pillarMat.SetFloat("_Intensity", 1.6f);
            var theaterPillar = new Material(neonShader); theaterPillar.color = new Color(1f, 0.5f, 0.2f); theaterPillar.SetFloat("_Intensity", 1.6f);
            var fenceMat = new Material(neonShader); fenceMat.color = new Color(1f, 0.8f, 0.1f); fenceMat.SetFloat("_Intensity", 1.8f);
            var trailA = new Material(neonShader); trailA.color = new Color(0.2f, 0.9f, 1f); trailA.SetFloat("_Intensity", 1.8f);
            var trailB = new Material(neonShader); trailB.color = new Color(1f, 0.35f, 0.25f); trailB.SetFloat("_Intensity", 1.8f);

            // Cars
            var engineClip = AssetDatabase.LoadAssetAtPath<AudioClip>("Assets/_Project/Content/Sfx/engine_loop.wav");
            var carA = MakeCar(diorama.transform, "CarA", carMesh, holoA, trailA, track, clip, engineClip);
            var carB = MakeCar(diorama.transform, "CarB", carMesh, holoB, trailB, track, clip, engineClip);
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

        static void MakeEnvGO(Transform parent, string name, Mesh mesh, Material mat)
        {
            var go = new GameObject(name, typeof(MeshFilter), typeof(MeshRenderer));
            go.GetComponent<MeshFilter>().sharedMesh = mesh;
            var mr = go.GetComponent<MeshRenderer>();
            mr.sharedMaterial = mat;
            mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            mr.receiveShadows = false;
            go.transform.SetParent(parent, false);   // meshes are real-meter Unity frame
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

        static GhostCar MakeCar(Transform parent, string name, Mesh mesh, Material holo, Material trailMat, TrackCenterline track, TelemetryClip clip, AudioClip engineClip)
        {
            var root = new GameObject(name);
            root.transform.SetParent(parent, false);
            var gc = root.AddComponent<GhostCar>();
            gc.track = track; gc.clip = clip;
            gc.trackRoot = parent;   // track coords are diorama-local
            var tr = root.AddComponent<TrailRibbon>();
            tr.material = trailMat;
            var ga = root.AddComponent<GhostAudio>();
            var src = root.AddComponent<AudioSource>();
            src.clip = engineClip;
            ga.source = src;
            ga.car = gc;
            var meshGo = new GameObject("Mesh", typeof(MeshFilter), typeof(MeshRenderer));
            meshGo.GetComponent<MeshFilter>().sharedMesh = mesh;
            var mr = meshGo.GetComponent<MeshRenderer>();
            mr.sharedMaterial = holo;
            mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            meshGo.transform.SetParent(root.transform, false);
            // car FBX imports already Unity-oriented (Y up, length on Z)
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
            GhostLapTrackPipeline.BuildTexturedEnv();
            GhostLapTrackPipeline.BuildVcEnv();
            GhostLapTrackPipeline.BuildAtlasEnv();
            GhostLapTrackPipeline.BakeElevation();
            GhostLapTrackPipeline.BuildRibbons();
            GhostLapTrackPipeline.BuildCarMesh();
            BuildScene();
            Debug.Log("[GhostLap] ===== BUILD ALL COMPLETE =====");
        }
    }

}
