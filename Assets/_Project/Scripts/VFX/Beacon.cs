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
        Transform pillar;
        TextMesh label;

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

            // selectable disc at base
            var disc = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            disc.name = "Target_" + data.id;
            disc.transform.SetParent(transform, false);
            disc.transform.localScale = new Vector3(9f, 0.08f, 9f);
            disc.transform.localPosition = new Vector3(0f, 0.06f, 0f);
            var dc = disc.GetComponent<Collider>();
            dc.isTrigger = true;
            var dr = disc.GetComponent<MeshRenderer>();
            dr.sharedMaterial = pillarMat;
            dr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            target = disc.AddComponent<ButtonTarget>();
            target.highlight = dr;

            // label (legacy TextMesh renders CJK reliably via the embedded font)
            var lgo = new GameObject("Label_" + data.id);
            lgo.transform.SetParent(transform, false);
            label = lgo.AddComponent<TextMesh>();
            label.font = cjkFont;
            label.fontSize = 96;
            label.characterSize = 0.1f;
            label.anchor = TextAnchor.MiddleCenter;
            label.alignment = TextAlignment.Center;
            label.richText = true;
            label.text = isTheater
                ? $"<size=60>{data.nameEn}</size>\n{data.nameZh}"
                : $"{data.nameZh}\n<size=60>{data.nameEn}</size>";
            label.color = isTheater ? new Color(1f, 0.55f, 0.25f) : new Color(0.55f, 0.95f, 1f);
            var lmr = lgo.GetComponent<MeshRenderer>();
            if (lmr != null && label.font != null) lmr.sharedMaterial = label.font.material;
            lmr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            lgo.AddComponent<Billboard>();
            lgo.transform.localPosition = new Vector3(0f, height + 3.5f, 0f);
        }

        public void SetVisible(bool v)
        {
            gameObject.SetActive(v);
        }

        /// <summary>Size the pillar and one label line in WORLD meters. The diorama parent is
        /// scaled 1:1500, so a plain local scale would leave the beacon microscopic; divide the
        /// parent's world scale out of the local scale. The label gets its own scale because it
        /// would otherwise inherit the pillar's (huge) local scale.</summary>
        public void SetWorldHeights(float pillarWorld, float labelWorld)
        {
            float parent = transform.parent != null ? transform.parent.lossyScale.y : 1f;
            // keep a tiny floor (not 0.01): height*parent is ~0.0093 at 1:1500, and clamping
            // there would silently shrink the requested 0.5 m pillar to 0.467 m.
            float k = pillarWorld / Mathf.Max(0.0001f, height * parent);
            transform.localScale = Vector3.one * k;

            if (label == null) return;
            // A dynamic TextMesh font renders a line at ~characterSize * fontSize / 10
            // local units — characterSize alone (0.1 here, fontSize 96) is NOT the glyph
            // height. Account for it so labelWorld is the real rendered line height; static
            // fonts keep the plain characterSize semantics.
            float glyphLocal = label.characterSize;
            if (label.font != null && label.font.dynamic && label.fontSize > 0)
                glyphLocal *= label.fontSize / 10f;
            float labelLocal = labelWorld / Mathf.Max(0.001f, glyphLocal * k * parent);
            label.transform.localScale = Vector3.one * labelLocal;
        }

        void Update()
        {
            if (target != null && target.hovered)
            {
                // pulsing while hovered
                float p = 1f + 0.12f * Mathf.Sin(Time.time * 6f);
                if (pillar != null) pillar.localScale = new Vector3(pillarRadius * 2f * p, height * 0.5f, pillarRadius * 2f * p);
            }
        }
    }

    /// <summary>Face the main camera (yaw only).</summary>
    public class Billboard : MonoBehaviour
    {
        void LateUpdate()
        {
            var cam = Camera.main;
            if (cam == null) return;
            Vector3 dir = cam.transform.position - transform.position;
            dir.y = 0f;
            if (dir.sqrMagnitude > 0.001f)
                transform.rotation = Quaternion.LookRotation(dir, Vector3.up);
        }
    }
}
