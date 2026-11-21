using UnityEngine;

namespace GhostLap
{
    /// <summary>PC preview input: mouse aims the ray, left click selects, right-drag = touchpad swipe, Backspace/Q = back.</summary>
    public class EditorInput : IUXInput
    {
        readonly Camera cam;
        Vector2 drag;

        public EditorInput(Camera cam) { this.cam = cam; }

        public bool SelectPressed => Input.GetMouseButtonDown(0);
        public bool BackPressed => Input.GetKeyDown(KeyCode.B) || Input.GetKeyDown(KeyCode.Q) || Input.GetKeyDown(KeyCode.Escape);
        public bool ConfirmPressed => Input.GetMouseButtonDown(2);
        public bool RecenterPressed => Input.GetKeyDown(KeyCode.R);

        public Vector2 DragDelta
        {
            get
            {
                if (Input.GetMouseButton(1)) drag = new Vector2(Input.GetAxis("Mouse X"), Input.GetAxis("Mouse Y")) * 8f;
                else drag = Vector2.zero;
                return drag;
            }
        }

        public Ray GetRay()
        {
            if (cam == null) return new Ray(Vector3.zero, Vector3.forward);
            return cam.ScreenPointToRay(Input.mousePosition);
        }
    }
}
