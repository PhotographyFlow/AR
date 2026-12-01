using UnityEngine;
using Rokid.UXR.Module;

namespace GhostLap
{
    /// <summary>
    /// Station 2 controller input via Rokid UXR SDK: gaze ray + trigger select, touchpad swipe drag,
    /// left stick analog walk (gamepad) and D-pad digital walk, right stick horizontal = yaw,
    /// right stick vertical = elevate (+1 up / -1 down).
    /// Swipes are never mapped to movement.
    /// Falls back gracefully in the editor (no native bridge → all events false).
    /// </summary>
    public class RokidInput : IUXInput
    {
        /// <summary>Radial dead zone for the analog stick; values below this read as zero.</summary>
        const float StickDeadzone = 0.15f;

        /// <summary>Right stick vertical reads as elevation: a slightly wider dead zone keeps a
        /// resting thumb from drifting the camera up/down.</summary>
        const float ElevateDeadzone = 0.20f;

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

        /// <summary>Left stick (AxisEvent.Horizontal_Left/Vertical_Left) plus digital KEY_LEFT/RIGHT/UP/DOWN.
        /// Touchpad swipes are deliberately excluded: they feed DragDelta/PullDelta.</summary>
        public Vector2 MoveAxis
        {
            get
            {
                // Direct try/catch (instead of Safe(Func)) so the per-frame walk read allocates nothing.
                try { return ReadMoveAxis(); }
                catch { return Vector2.zero; }
            }
        }

        /// <summary>Right stick vertical (AxisEvent.Vertical_Right) = elevation: +1 up, -1 down.
        /// Same dead zone/rescale style as the yaw axis, with a wider 0.20 dead zone. Digital
        /// KEY_LEFT/RIGHT and RR_UP/DOWN stay off this axis (D-pad walk / unknown conflicts).</summary>
        public float ElevateAxis
        {
            get
            {
                // Direct try/catch (instead of Safe(Func)) so the per-frame read allocates nothing.
                // SDK convention matches Vertical_Left (positive = up on the stick). If a device
                // ever reports the opposite sign, negate the result here: CameraLocomotion adds
                // this value straight to world-up.
                try { return ReadSingleAxis(AxisEvent.Vertical_Right, ElevateDeadzone); }
                catch { return 0f; }
            }
        }

        /// <summary>Right stick horizontal (AxisEvent.Horizontal_Right) turned into a yaw rate.
        /// Same dead zone / rescale as the walk stick so just past 0.15 is a slow turn and a
        /// full throw reads 1. KEY_LEFT/RIGHT stay on MoveAxis (D-pad walk), never on turn.</summary>
        public float TurnAxis
        {
            get
            {
                // Direct try/catch (instead of Safe(Func)) so the per-frame turn read allocates nothing.
                try { return ReadSingleAxis(AxisEvent.Horizontal_Right, StickDeadzone); }
                catch { return 0f; }
            }
        }

        /// <summary>Single-axis stick read: NaN/Inf → 0, linear rescale out of the given dead zone,
        /// result clamped to [-1,1]. Raw sign is preserved (the caller owns the meaning of +1).</summary>
        static float ReadSingleAxis(AxisEvent axis, float deadzone)
        {
            float x = RKNativeInput.Instance.GetAxis(axis);
            if (float.IsNaN(x) || float.IsInfinity(x)) return 0f;

            float mag = Mathf.Abs(x);
            if (mag < deadzone) return 0f;

            float t = Mathf.Clamp01((mag - deadzone) / (1f - deadzone));
            return Mathf.Clamp(x < 0f ? -t : t, -1f, 1f);
        }

        /// <summary>Analog stick with a radial dead zone, summed with the D-pad, clamped to a unit circle.</summary>
        static Vector2 ReadMoveAxis()
        {
            float ax = RKNativeInput.Instance.GetAxis(AxisEvent.Horizontal_Left);
            float ay = RKNativeInput.Instance.GetAxis(AxisEvent.Vertical_Left);
            if (float.IsNaN(ax) || float.IsNaN(ay) || float.IsInfinity(ax) || float.IsInfinity(ay))
                return Vector2.zero;

            // Rescale the dead zone: just outside 0.15 counts as a tiny nudge, full throw stays 1.
            Vector2 analog = new Vector2(ax, ay);
            float mag = analog.magnitude;
            if (mag < StickDeadzone)
            {
                analog = Vector2.zero;
            }
            else
            {
                float t = Mathf.Clamp01((mag - StickDeadzone) / (1f - StickDeadzone));
                analog *= t / mag;
            }

            float x = analog.x, y = analog.y;
            if (RKNativeInput.Instance.GetKey(RKKeyEvent.KEY_LEFT)) x -= 1f;
            if (RKNativeInput.Instance.GetKey(RKKeyEvent.KEY_RIGHT)) x += 1f;
            if (RKNativeInput.Instance.GetKey(RKKeyEvent.KEY_UP)) y += 1f;
            if (RKNativeInput.Instance.GetKey(RKKeyEvent.KEY_DOWN)) y -= 1f;

            x = Mathf.Clamp(x, -1f, 1f);
            y = Mathf.Clamp(y, -1f, 1f);
            return Vector2.ClampMagnitude(new Vector2(x, y), 1f);   // diagonals keep full speed, not 1.41x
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
