using UnityEngine;

namespace GhostLap
{
    /// <summary>Corner hotspot: neon pillar + world-space bilingual label (TextMesh) + selectable target.</summary>
    public class Beacon : MonoBehaviour
    {
        public StringsData.Corner corner;
        public float height = 14f;
        public float pillarRadius = 0.55f;
        [HideInInspector] public ButtonTarget target;

        // TextMesh.fontSize is the dynamic-font glyph ATLAS resolution (sharpness), NOT the world
        // size. The world line height comes from SetWorldHeights(labelWorld), which divides this
        // beacon's local scale and the 1:1500 diorama scale out of the label's local scale.
        const int LabelFontSize = 128;            // 96 → 128: sharper glyphs, same 0.048 m line
        const int LabelEnglishSize = 84;          // rich-text size of the English line (84/128 of Chinese)
        const float LabelHoverScale = 1.35f;      // hover pop of the label only
        const float LabelHoverLerpSpeed = 8f;     // 0 → 1.35 in ~0.17 s

        // The ray target stays a compact pad: it is sized in world metres in SetWorldHeights()
        // and no longer grows with the pillar-height tiers.
        const float DiscWorldDiameter = 0.12f;
        const float DiscWorldThickness = 0.003f;  // cylinder mesh height = 2 × this

        Transform pillar;
        Transform disc;
        TextMesh label;

        string idleText, hoverText;               // idle = one Chinese line, hover = bilingual
        Color idleColor, hoverColor;
        Vector3 labelBaseScale = Vector3.one;     // always positive (mirror is fixed by rotation, never -scale)
        float hoverT;                             // 0 = idle, 1 = hovered (smoothed)
        bool lastHovered;

        public void Build(StringsData.Corner data, Material pillarMat, Font cjkFont, bool isTheater)
        {
            corner = data;
            // pillar
            var go = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            DestroyImmediate(go.GetComponent<Collider>());
            go.name = "Pillar_" + data.id;
            pillar = go.transform;
            pillar.SetParent(transform, false);
            pillar.localScale = new Vector3(pillarRadius * 2f, height * 0.5f, pillarRadius * 2f);  // unity cylinder height=2*sy
            pillar.localPosition = new Vector3(0f, height * 0.5f, 0f);
            var mr = pillar.GetComponent<MeshRenderer>();
            mr.sharedMaterial = pillarMat;
            mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;

            // selectable disc at base (provisional local scale; SetWorldHeights() shrinks it to
            // DiscWorldDiameter in world space so it does not follow the pillar height)
            var discGo = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            discGo.name = "Target_" + data.id;
            disc = discGo.transform;
            disc.SetParent(transform, false);
            disc.localScale = new Vector3(9f, 0.08f, 9f);
            disc.localPosition = new Vector3(0f, 0.06f, 0f);
            var dc = discGo.GetComponent<Collider>();
            dc.isTrigger = true;
            var dr = discGo.GetComponent<MeshRenderer>();
            dr.sharedMaterial = pillarMat;
            dr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            target = discGo.AddComponent<ButtonTarget>();
            target.highlight = dr;

            // label (legacy TextMesh renders CJK reliably via the embedded font)
            var lgo = new GameObject("Label_" + data.id);
            lgo.transform.SetParent(transform, false);
            label = lgo.AddComponent<TextMesh>();
            label.font = cjkFont;
            label.fontSize = LabelFontSize;
            label.characterSize = 0.1f;
            label.anchor = TextAnchor.MiddleCenter;
            label.alignment = TextAlignment.Center;
            label.richText = true;

            idleText = data.nameZh;
            hoverText = data.nameZh + "\n<size=" + LabelEnglishSize + ">" + data.nameEn + "</size>";
            label.text = idleText;
            idleColor = isTheater ? new Color(1f, 0.62f, 0.32f, 0.78f) : new Color(0.55f, 0.95f, 1f, 0.75f);
            hoverColor = isTheater ? new Color(1f, 0.95f, 0.85f, 1f) : new Color(1f, 1f, 1f, 1f);
            label.color = idleColor;

            var lmr = lgo.GetComponent<MeshRenderer>();
            if (lmr != null && label.font != null) lmr.sharedMaterial = label.font.material;
            lmr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            lgo.AddComponent<Billboard>();
            // pillar top + offset (4.5 local = 0.32 × pillar height) so the hovered two-line
            // block still clears the pillar head on the shortest 0.24 m tier.
            lgo.transform.localPosition = new Vector3(0f, height + 4.5f, 0f);
        }

        public void SetVisible(bool v)
        {
            if (!v) ResetHover();   // don't keep bilingual text / 1.35× scale for the next reveal
            gameObject.SetActive(v);
        }

        /// <summary>Size the pillar and one label line in WORLD meters. The diorama parent is
        /// scaled 1:1500, so a plain local scale would leave the beacon microscopic; divide the
        /// parent's world scale out of the local scale. The label gets its own scale because it
        /// would otherwise inherit the pillar's (huge) local scale. The disc is sized in the same
        /// world-unit space so it can trade size for text overlap independently of pillar height.</summary>
        public void SetWorldHeights(float pillarWorld, float labelWorld)
        {
            float parent = transform.parent != null ? transform.parent.lossyScale.y : 1f;
            // keep a tiny floor (not 0.01): height*parent is ~0.0093 at 1:1500, and clamping
            // there would silently shrink the requested 0.24–0.48 m pillar tiers.
            float k = pillarWorld / Mathf.Max(0.0001f, height * parent);
            transform.localScale = Vector3.one * k;

            // world metres per Beacon-local unit (height * worldPerLocal = pillarWorld)
            float worldPerLocal = Mathf.Max(1e-6f, k * parent);

            if (disc != null)
            {
                float inv = 1f / worldPerLocal;
                float d = DiscWorldDiameter * inv;
                disc.localScale = new Vector3(d, DiscWorldThickness * inv, d);   // y = half-height (cylinder mesh is 2 units tall)
                disc.localPosition = new Vector3(0f, (DiscWorldThickness + 0.0005f) * inv, 0f);
            }

            if (label == null) return;
            // A dynamic TextMesh font renders a line at ~characterSize * fontSize / 10
            // local units — characterSize alone (0.1 here, fontSize 128) is NOT the glyph
            // height. Account for it so labelWorld is the real rendered line height; static
            // fonts keep the plain characterSize semantics.
            float glyphLocal = label.characterSize;
            if (label.font != null && label.font.dynamic && label.fontSize > 0)
                glyphLocal *= label.fontSize / 10f;
            float labelLocal = Mathf.Max(0.0001f, labelWorld) / Mathf.Max(0.001f, glyphLocal * worldPerLocal);
            // Positive by construction: the readable face is fixed by the Billboard rotation;
            // a negative scale would mirror the glyphs all over again.
            labelBaseScale = Vector3.one * Mathf.Abs(labelLocal);
            ApplyLabelScale();
        }

        void ApplyLabelScale()
        {
            if (label == null) return;
            label.transform.localScale = labelBaseScale * Mathf.Lerp(1f, LabelHoverScale, hoverT);
        }

        /// <summary>Drop hover state (text, tint, scale, pillar pulse) when the beacon is hidden.</summary>
        void ResetHover()
        {
            hoverT = 0f;
            lastHovered = false;
            if (label != null)
            {
                if (!string.IsNullOrEmpty(idleText)) label.text = idleText;
                label.color = idleColor;
            }
            ApplyLabelScale();
            if (pillar != null)
                pillar.localScale = new Vector3(pillarRadius * 2f, height * 0.5f, pillarRadius * 2f);
        }

        void Update()
        {
            bool hovered = target != null && target.hovered;

            // TextMesh rebuilds its mesh when .text changes: flip it only when hover flips.
            if (hovered != lastHovered)
            {
                lastHovered = hovered;
                if (label != null) label.text = hovered ? hoverText : idleText;
            }

            float goal = hovered ? 1f : 0f;
            if (hoverT != goal)
            {
                hoverT = Mathf.MoveTowards(hoverT, goal, Time.deltaTime * LabelHoverLerpSpeed);
                ApplyLabelScale();
                if (label != null) label.color = Color.Lerp(idleColor, hoverColor, hoverT);
            }

            // pulse the pillar while hovered; hoverT eases the pulse back out to 1.0
            if (pillar != null)
            {
                float p = 1f + 0.10f * hoverT * Mathf.Sin(Time.time * 6f);
                pillar.localScale = new Vector3(pillarRadius * 2f * p, height * 0.5f, pillarRadius * 2f * p);
            }
        }
    }

    /// <summary>Yaw-billboard facing the main camera. TextMesh glyphs are authored readable from
    /// their local -Z side, so the object's +Z must point AWAY from the viewer:
    /// dir = label.position - camera.position. (The previous camera - label aimed +Z at the camera,
    /// showed the back face and therefore the mirrored text.)</summary>
    public class Billboard : MonoBehaviour
    {
        /// <summary>Optional extra 180° yaw for a font/prefab whose readable face is +Z. Applied
        /// as rotation on purpose — a negative local scale would mirror the glyphs.</summary>
        public bool flip180;

        void LateUpdate()
        {
            var cam = Camera.main;
            if (cam == null) return;
            Vector3 dir = transform.position - cam.transform.position;
            dir.y = 0f;
            if (dir.sqrMagnitude > 0.001f)
            {
                Quaternion rot = Quaternion.LookRotation(dir, Vector3.up);
                if (flip180) rot *= Quaternion.Euler(0f, 180f, 0f);
                transform.rotation = rot;
            }
        }
    }
}
