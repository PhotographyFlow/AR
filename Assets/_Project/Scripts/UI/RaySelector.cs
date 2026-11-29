using System.Collections.Generic;
using UnityEngine;

namespace GhostLap
{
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

            if (target != null && input.SelectPressed)
            {
                target.PulsePress();
                target.onClick.Invoke();
            }
        }
    }
}
