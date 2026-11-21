using System.Collections.Generic;
using UnityEngine;

namespace GhostLap
{
    /// <summary>A world-space ray target: collider + hover highlight + click callback. Works with any IUXInput ray.</summary>
    public class ButtonTarget : MonoBehaviour
    {
        public UnityEngine.Events.UnityEvent onClick = new UnityEngine.Events.UnityEvent();
        public Renderer highlight;
        public UnityEngine.UI.Graphic highlightUI;   // UGUI buttons
        public Color idleColor = new Color(0.1f, 0.5f, 0.7f, 0.5f);
        public Color hoverColor = new Color(0.4f, 1.0f, 1.0f, 0.9f);
        [HideInInspector] public bool hovered;

        Material mat;
        static readonly int Emission = Shader.PropertyToID("_EmissionColor");
        static readonly int BaseColor = Shader.PropertyToID("_BaseColor");
        static readonly int ColorProp = Shader.PropertyToID("_Color");

        void Awake()
        {
            if (highlight == null && highlightUI == null) highlight = GetComponent<Renderer>();
            if (highlight != null)
            {
                mat = highlight.material;   // instanced
                SetColor(idleColor);
            }
            else if (highlightUI != null) SetColor(idleColor);
        }

        void SetColor(Color c)
        {
            if (highlightUI != null) { highlightUI.color = c; return; }
            if (mat == null) return;
            if (mat.HasProperty(ColorProp)) mat.SetColor(ColorProp, c);
            if (mat.HasProperty(BaseColor)) mat.SetColor(BaseColor, c);
            if (mat.HasProperty(Emission)) mat.SetColor(Emission, c * 1.6f);
        }

        public void SetHover(bool on)
        {
            if (hovered == on) return;
            hovered = on;
            SetColor(on ? hoverColor : idleColor);
        }

        void OnDisable() => SetHover(false);
    }

    /// <summary>Casts the input ray against ButtonTarget colliders each frame; dispatches hover + click.</summary>
    public class RaySelector : MonoBehaviour
    {
        public IUXInput input;
        public LayerMask rayMask = ~0;
        public float maxDistance = 60f;
        public GameObject hoverVisual;    // optional cursor dot spawned at hit point

        readonly HashSet<ButtonTarget> hovered = new HashSet<ButtonTarget>();
        public ButtonTarget Current { get; private set; }

        void Update()
        {
            if (input == null) return;
            Ray ray = input.GetRay();
            RaycastHit hit;
            ButtonTarget target = null;
            if (Physics.Raycast(ray, out hit, maxDistance, rayMask, QueryTriggerInteraction.Collide))
                target = hit.collider.GetComponentInParent<ButtonTarget>();

            // hover bookkeeping
            foreach (var b in hovered)
                if (b != null && b != target) b.SetHover(false);
            hovered.Clear();
            if (target != null)
            {
                target.SetHover(true);
                hovered.Add(target);
            }
            Current = target;

            if (hoverVisual != null)
            {
                hoverVisual.SetActive(target != null);
                if (target != null) hoverVisual.transform.position = hit.point;
            }

            if (target != null && input.SelectPressed) target.onClick.Invoke();
        }
    }
}
