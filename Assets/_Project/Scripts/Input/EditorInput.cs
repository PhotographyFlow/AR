using UnityEngine;

namespace GhostLap
{
    /// <summary>PC preview input: mouse aims the ray, left click selects, right-drag = touchpad swipe,
    /// WASD / Up-Down arrows walk, Left-Right arrows (or J/L) turn in place, E/C rise/sink
    /// (LeftShift = 1.8x fast, LeftCtrl = 0.35x fine height moves, applied by CameraLocomotion),
    /// LeftShift sprints, B/Q/Esc = back, R = recenter.</summary>
    public class EditorInput : IUXInput
    {
        readonly Camera cam;
        Vector2 drag;
        string _lastButtonName = "-";
        float _lastButtonTime = -10f;

        public EditorInput(Camera cam) { this.cam = cam; }

        public string DebugPoseSource => "Editor-Mouse";
        public string DebugLastButton
        {
            get
            {
                UpdateDebugButton();
                return (_lastButtonTime > 0f && Time.unscaledTime - _lastButtonTime <= 1.0f) ? _lastButtonName : "-";
            }
        }

        void RecordButton(string name)
        {
            _lastButtonName = name;
            _lastButtonTime = Time.unscaledTime;
        }

        void UpdateDebugButton()
        {
            if (Input.GetMouseButtonDown(0)) RecordButton("LMB");
            else if (Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter)) RecordButton("Enter");
            else if (Input.GetMouseButtonDown(2)) RecordButton("MMB");
        }

        Camera ActiveCam => cam != null ? cam : Camera.main;

        public bool SelectPressed
        {
            get
            {
                if (Input.GetMouseButtonDown(0)) { RecordButton("LMB"); return true; }
                if (Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter)) { RecordButton("Enter"); return true; }
                return false;
            }
        }
        /// <summary>Mouse-down or Enter held state for the HUD press-and-hold elevation buttons.</summary>
        public bool SelectHeld => Input.GetMouseButton(0)
                               || Input.GetKey(KeyCode.Return)
                               || Input.GetKey(KeyCode.KeypadEnter);
        public bool BackPressed => Input.GetKeyDown(KeyCode.B) || Input.GetKeyDown(KeyCode.Q) || Input.GetKeyDown(KeyCode.Escape);
        public bool ConfirmPressed
        {
            get
            {
                if (Input.GetMouseButtonDown(2)) { RecordButton("MMB"); return true; }
                return false;
            }
        }
        public bool RecenterPressed => Input.GetKeyDown(KeyCode.R);

        /// <summary>PC preview: the mouse is the laser pointer. It can point directly at beacons and
        /// HUD buttons without turning the head.</summary>
        public Ray PointerRay
        {
            get
            {
                var c = ActiveCam;
                if (c == null) return new Ray(Vector3.zero, Vector3.forward);
                return c.ScreenPointToRay(Input.mousePosition);
            }
        }

        /// <summary>The editor mouse is not a tracked controller; RaySelector hides its 3D laser.</summary>
        public bool HasControllerPointer => false;

        public void SetLocomotionReference(Transform headCamera, Transform locomotionRoot) { }
        public void ResetPointerZero() { }

        /// <summary>WASD walk (A/D strafe) plus Up/Down arrows for forward/back. The Left/Right
        /// arrows are NOT strafe here: they turn (see TurnAxis). Q stays "back" and R stays
        /// "recenter", E/C stay rise/sink — none of them are used for movement or turning.</summary>
        public Vector2 MoveAxis
        {
            get
            {
                float x = 0f, y = 0f;
                if (Input.GetKey(KeyCode.A)) x -= 1f;
                if (Input.GetKey(KeyCode.D)) x += 1f;
                if (Input.GetKey(KeyCode.W) || Input.GetKey(KeyCode.UpArrow)) y += 1f;
                if (Input.GetKey(KeyCode.S) || Input.GetKey(KeyCode.DownArrow)) y -= 1f;
                return new Vector2(Mathf.Clamp(x, -1f, 1f), Mathf.Clamp(y, -1f, 1f));
            }
        }

        /// <summary>In-place yaw: Left/Right arrows or J/L, +1 = turn right (clockwise).
        /// Turn keys are digital, so the value is -1/0/+1; J/L mirror the arrows for two-handed WASD play.</summary>
        public float TurnAxis
        {
            get
            {
                float x = 0f;
                if (Input.GetKey(KeyCode.RightArrow) || Input.GetKey(KeyCode.L)) x += 1f;
                if (Input.GetKey(KeyCode.LeftArrow) || Input.GetKey(KeyCode.J)) x -= 1f;
                return Mathf.Clamp(x, -1f, 1f);
            }
        }

        /// <summary>E rises, C sinks. No modifier here so the keys never collide with
        /// back/recenter; CameraLocomotion scales the value with LeftShift (fast) or LeftCtrl
        /// (fine) in the editor.</summary>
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

        public Ray GetRay() => PointerRay;
    }
}
