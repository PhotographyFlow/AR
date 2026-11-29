using UnityEngine;
using Rokid.UXR.Module;

namespace GhostLap
{
    /// <summary>
    /// Station 2 controller input via Rokid UXR SDK: gaze ray + trigger select, touchpad swipe drag.
    /// Falls back gracefully in the editor (no native bridge → all events false).
    /// </summary>
    public class RokidInput : IUXInput
    {
        public bool SelectPressed => Safe(() => RKNativeInput.Instance.GetKeyDown(RKKeyEvent.KEY_OK) || RKNativeInput.Instance.GetKeyDown(RKKeyEvent.KEY_MOUSE_FIRST));
        public bool BackPressed => Safe(() => RKNativeInput.Instance.GetKeyDown(RKKeyEvent.KEY_BACK) || RKNativeInput.Instance.GetKeyDown(RKKeyEvent.KEY_B));
        public bool ConfirmPressed => Safe(() => RKNativeInput.Instance.GetKeyDown(RKKeyEvent.KEY_A) || RKNativeInput.Instance.GetKeyDown(RKKeyEvent.KEY_X));
        public bool RecenterPressed => Safe(() => RKNativeInput.Instance.GetKeyDown(RKKeyEvent.KEY_Y) || RKNativeInput.Instance.GetKeyDown(RKKeyEvent.KEY_RESET_RAY));

        public Vector2 DragDelta
        {
            get
            {
                return Safe(() =>
                {
                    if (RKTouchInput.Instance != null && RKTouchInput.Instance.GetInsideTouchCount() > 0)
                    {
                        Vector2 d = RKTouchInput.Instance.GetInsideTouchDeltaPosition(0);
                        if (Screen.width > 0) d.x /= Screen.width;   // normalize swipe to screen fraction
                        return d * 40f;
                    }
                    return Vector2.zero;
                }, Vector2.zero);
            }
        }

        /// <summary>Vertical swipe normalized by screen height: +1 ≈ one full-screen upward swipe.</summary>
        public float PullDelta
        {
            get
            {
                return Safe(() =>
                {
                    if (RKTouchInput.Instance != null && RKTouchInput.Instance.GetInsideTouchCount() > 0)
                    {
                        float h = Mathf.Max(1, Screen.height);
                        return RKTouchInput.Instance.GetInsideTouchDeltaPosition(0).y / h;
                    }
                    return 0f;
                }, 0f);
            }
        }

        public Ray GetRay()
        {
            // 3DoF gaze selection: head forward is the most robust ray on camera-less glasses
            var cam = Camera.main;
            if (cam == null) return new Ray(Vector3.zero, Vector3.forward);
            return new Ray(cam.transform.position, cam.transform.forward);
        }

        static T Safe<T>(System.Func<T> f, T def = default)
        {
            try { return f(); }
            catch { return def; }
        }

        static bool Safe(System.Func<bool> f) => Safe(f, false);
    }
}
