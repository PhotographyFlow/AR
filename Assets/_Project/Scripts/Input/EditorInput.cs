using UnityEngine;

namespace GhostLap
{
    /// <summary>PC preview input: mouse aims the ray, left click selects, right-drag = touchpad swipe,
    /// WASD/arrows walk, E/C rise/sink, LeftShift sprints, B/Q/Esc = back, R = recenter.</summary>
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

        /// <summary>WASD or arrow keys. Q stays "back" and R stays "recenter" — never used here.</summary>
        public Vector2 MoveAxis
        {
            get
            {
                float x = 0f, y = 0f;
                if (Input.GetKey(KeyCode.A) || Input.GetKey(KeyCode.LeftArrow)) x -= 1f;
                if (Input.GetKey(KeyCode.D) || Input.GetKey(KeyCode.RightArrow)) x += 1f;
                if (Input.GetKey(KeyCode.W) || Input.GetKey(KeyCode.UpArrow)) y += 1f;
                if (Input.GetKey(KeyCode.S) || Input.GetKey(KeyCode.DownArrow)) y -= 1f;
                return new Vector2(Mathf.Clamp(x, -1f, 1f), Mathf.Clamp(y, -1f, 1f));
            }
        }

        /// <summary>E rises, C sinks. No modifier so the keys never collide with back/recenter.</summary>
        public float ElevateAxis
        {
            get
            {
                float v = 0f;
                if (Input.GetKey(KeyCode.E)) v += 1f;
                if (Input.GetKey(KeyCode.C)) v -= 1f;
                return Mathf.Clamp(v, -1f, 1f);
            }
        }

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
