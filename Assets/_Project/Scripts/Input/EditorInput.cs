using UnityEngine;

namespace GhostLap
{
    /// <summary>PC preview input: mouse aims the ray, left click selects, right-drag = touchpad swipe, B/Q/Esc = back.</summary>
    public class EditorInput : IUXInput
    {
        readonly Camera cam;
        Vector2 drag;

        public EditorInput(Camera cam) { this.cam = cam; }

        Camera ActiveCam => cam != null ? cam : Camera.main;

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

        /// <summary>Right-drag up = pull the diorama closer (same convention as the touchpad).</summary>
        public float PullDelta => Input.GetMouseButton(1) ? Input.GetAxis("Mouse Y") * 0.01f : 0f;

        public Ray GetRay()
        {
            var c = ActiveCam;
            if (c == null) return new Ray(Vector3.zero, Vector3.forward);
            return c.ScreenPointToRay(Input.mousePosition);
        }
    }
}
