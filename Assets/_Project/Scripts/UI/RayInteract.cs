using UnityEngine;

namespace GhostLap
{
    /// <summary>A world-space ray target: collider + hover highlight + click callback. Works with any IUXInput ray.</summary>
    public class ButtonTarget : MonoBehaviour
    {
        public UnityEngine.Events.UnityEvent onClick = new UnityEngine.Events.UnityEvent();

        /// <summary>Press-and-hold (≈0.28 s) on this target. Runtime listeners only; quick taps never fire it.</summary>
        public UnityEngine.Events.UnityEvent onHold = new UnityEngine.Events.UnityEvent();

        /// <summary>End of a press-and-hold: release, cancel, or the pointer leaving the target.</summary>
        public UnityEngine.Events.UnityEvent onHoldEnd = new UnityEngine.Events.UnityEvent();

        /// <summary>Opt-in: only targets with this flag (e.g. the elevation ▲/▼ buttons) arm the
        /// 0.28 s hold and suppress the click. Beacons and normal HUD buttons leave it false.</summary>
        public bool holdEnabled;

        public Renderer highlight;
        public UnityEngine.UI.Graphic highlightUI;   // UGUI buttons
        public Color idleColor = new Color(0.1f, 0.5f, 0.7f, 0.5f);
        public Color hoverColor = new Color(0.4f, 1.0f, 1.0f, 0.9f);
        [HideInInspector] public bool hovered;

        Material mat;
        static readonly int Emission = Shader.PropertyToID("_EmissionColor");
        static readonly int BaseColor = Shader.PropertyToID("_BaseColor");
        static readonly int ColorProp = Shader.PropertyToID("_Color");

        const float HoverScale = 1.05f;      // hover pop
        const float PressScale = 0.95f;      // click dip
        const float PressDuration = 0.08f;   // 80 ms dip + rebound

        Vector3 baseScale;
        bool baseScaleCaptured;
        Coroutine pressRoutine;
        bool uiClickWired;

        Vector3 BaseScale
        {
            get
            {
                if (!baseScaleCaptured)
                {
                    baseScale = transform.localScale;
                    baseScaleCaptured = true;
                }
                return baseScale;
            }
        }

        void Awake()
        {
            if (highlight == null && highlightUI == null) highlight = GetComponent<Renderer>();
            if (highlight != null)
            {
                mat = highlight.material;   // instanced
                SetColor(idleColor);
            }
            else if (highlightUI != null) SetColor(idleColor);

            // Runtime UI click sound; persistent listeners are left untouched.
            if (!uiClickWired && onClick != null)
            {
                onClick.AddListener(GhostAudio.PlayUiClick);
                uiClickWired = true;
            }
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
            if (on) GhostAudio.PlayUiHover();   // silent if audio is unavailable
            SetColor(on ? hoverColor : idleColor);
            if (pressRoutine == null) transform.localScale = on ? BaseScale * HoverScale : BaseScale;
        }

        /// <summary>Short click pulse (95% then rebound). Visual only — never invokes onClick.</summary>
        public void PulsePress()
        {
            if (!isActiveAndEnabled) return;
            if (pressRoutine != null) StopCoroutine(pressRoutine);
            pressRoutine = StartCoroutine(PressRoutine());
        }

        System.Collections.IEnumerator PressRoutine()
        {
            float half = PressDuration * 0.5f;
            Vector3 from = BaseScale;
            Vector3 down = from * PressScale;
            for (float t = 0f; t < half; t += Time.unscaledDeltaTime)
            {
                transform.localScale = Vector3.Lerp(from, down, t / half);
                yield return null;
            }
            transform.localScale = down;
            Vector3 up = hovered ? from * HoverScale : from;
            for (float t = 0f; t < half; t += Time.unscaledDeltaTime)
            {
                transform.localScale = Vector3.Lerp(down, up, t / half);
                yield return null;
            }
            transform.localScale = hovered ? BaseScale * HoverScale : BaseScale;
            pressRoutine = null;
        }

        void OnDisable()
        {
            if (pressRoutine != null)
            {
                StopCoroutine(pressRoutine);
                pressRoutine = null;
            }
            SetHover(false);
            if (baseScaleCaptured) transform.localScale = baseScale;
        }
    }
}
