using System;
using System.Collections.Generic;
using Rokid.UXR.Module;
using Rokid.UXR.Native;
using UnityEngine;
using UnityEngine.XR;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Controls;
#endif

namespace GhostLap
{
    /// <summary>
    /// Rokid remote input for every hardware path this project ships on:
    /// - OpenXR RokidController (Rokid Controller Profile) pose/buttons/thumbstick;
    /// - UXR native phone/Station2 3DoF pose (NativeInterface.NativeAPI.GetPhonePose) + touchpad D-pad/swipes;
    /// - legacy/native key state, touch screen deltas, and a bluetooth gamepad.
    /// The interactive ray comes from the remote's 3DoF pose, composed with the LocomotionRoot
    /// yaw and anchored at a comfortable virtual grip; it falls back smoothly to head gaze when
    /// no controller pose is tracked. Movement/turn never come from the head gaze.
    /// </summary>
    public class RokidInput : IUXInput
    {
        // ---- tuning ----
        const float StickDeadzone = 0.15f;
        const float ElevateDeadzone = 0.20f;
        const float TouchDeadzonePixels = 2.5f;
        const float TouchTurnGain = 6.0f;          // screen-fraction -> turn rate
        const float TouchMoveGain = 6.0f;          // screen-fraction -> walk rate
        const float TouchDecayPerSecond = 8f;      // rate -> 0 after the finger stops
        const float TouchTapMaxSeconds = 0.30f;
        const float TouchDragPixels = 12f;
        const float SelectDebounceSeconds = 0.18f; // a select tap must not jerk the camera
        const float SwipePulseSeconds = 0.18f;
        const float XrSearchInterval = 0.5f;
        const float SceneRaySearchInterval = 1.0f;

        // Virtual grip when the remote reports rotation only (3DoF): right/lower/front of the eye.
        static readonly Vector3 VirtualGripLocal = new Vector3(0.18f, -0.20f, 0.12f);

        // ---- references ----
        Transform _head;
        Transform _locoRoot;

        // ---- OpenXR controller pose (old XR InputDevices API) ----
        UnityEngine.XR.InputDevice _xrDevice;
        float _nextXrSearch;

        // ---- native phone/Station2 pose ----
        readonly float[] _poseData = new float[4];
        bool _phoneTrackerOpened;

        // ---- scene ray fallback ----
        Transform _sceneRayTransform;
        float _nextSceneRaySearch;

        // ---- diagnostics ----
        string _lastButtonName = "-";
        float _lastButtonTime = -10f;

        public string DebugPoseSource { get; private set; } = "Init";
        public string DebugLastButton => (_lastButtonTime > 0f && Time.unscaledTime - _lastButtonTime <= 1.0f) ? _lastButtonName : "-";

        void RecordButton(string name)
        {
            _lastButtonName = name;
            _lastButtonTime = Time.unscaledTime;
        }

        // ---- pointer state ----
        Quaternion _pointerYawOffset = Quaternion.identity;
        bool _hasPointer;
        Ray _lastControllerRay;
        float _lastControllerTime;
        bool _recenterSeen;
        const float CircleDoubleClickWindow = 0.40f;
        bool _circlePrevHeld;
        float _lastCirclePressTime = -10f;
        int _circleTickFrame = -1;

        // ---- touch / tap / swipe state ----
        int _touchFrame = -1;
        bool _touchActive;
        bool _touchDragged;
        int _selectTapFrame = -1;
        int _selectPressedFrame = -1;   // latch: SelectPressed stays true for the whole frame
        float _touchStartTime;
        Vector2 _touchStartPos;
        float _touchMove;
        float _touchTurn;
        float _touchLastMoveTime;
        float _selectDebounceUntil;
        float _swipeMove;
        float _swipeTurn;
        float _swipeUntil;

        public RokidInput()
        {
            // Phone / Station2 3DoF IMU. Guarded by Utils.IsAndroidPlatform inside the SDK; on
            // desktop it is a no-op and the editor normally uses EditorInput instead.
            try
            {
                NativeInterface.NativeAPI.OpenPhoneTracker();
                _phoneTrackerOpened = true;
            }
            catch { _phoneTrackerOpened = false; }
        }

        // ------------------------------------------------------------------ select

        public bool SelectPressed
        {
            get
            {
                if (_selectPressedFrame == Time.frameCount) return true;   // second consumer this frame
                TickTouch();

                string matched = null;
                if (_selectTapFrame == Time.frameCount) matched = "TouchTap";
                else if (Safe(() => RKNativeInput.Instance.GetStation2EventTrigger(RKStation2KeyEvent.KEY_LIGHT_SINGLE_TAP))) matched = "RK_Tap";
                else if (Safe(() => RKNativeInput.Instance.GetKeyDown(RKKeyEvent.KEY_OK))) matched = "RK_OK";
                else if (Safe(() => RKNativeInput.Instance.GetKeyDown(RKKeyEvent.KEY_SELECT))) matched = "RK_Select";
                else if (Safe(() => RKNativeInput.Instance.GetKeyDown(RKKeyEvent.KEY_MOUSE_FIRST))) matched = "RK_Mouse";
                else if (XrSelectPressed()) matched = "XR_Select";
                else if (GamepadSouthPressed()) matched = "GamepadSouth";
                else if (KeyboardEnterPressed()) matched = "KB_Enter";
                else if (Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter)) matched = "Return";
                else if (Input.GetKeyDown(KeyCode.JoystickButton0)) matched = "Joystick0";
                else if (!Application.isEditor && Input.GetMouseButtonDown(0)) matched = "Mouse0";

                if (matched != null)
                {
                    RecordButton(matched);
                    _selectPressedFrame = Time.frameCount;
                    _selectDebounceUntil = Time.unscaledTime + SelectDebounceSeconds;
                    return true;
                }
                return false;
            }
        }

        public bool SelectHeld
        {
            get
            {
                TickTouch();
                bool touchHeld = _touchActive && !_touchDragged;
                bool keyHeld = Safe(() => RKNativeInput.Instance.GetKey(RKKeyEvent.KEY_OK)
                                        || RKNativeInput.Instance.GetKey(RKKeyEvent.KEY_SELECT)
                                        || RKNativeInput.Instance.GetKey(RKKeyEvent.KEY_MOUSE_FIRST));
                bool legacyHeld = Input.GetKey(KeyCode.Return)
                                  || Input.GetKey(KeyCode.KeypadEnter)
                                  || Input.GetKey(KeyCode.JoystickButton0)
                                  || (!Application.isEditor && Input.GetMouseButton(0));
                return touchHeld || keyHeld || XrSelectHeld() || GamepadSouthHeld() || KeyboardEnterHeld() || legacyHeld;
            }
        }

        public bool BackPressed
        {
            get
            {
                bool hit = Safe(() => RKNativeInput.Instance.GetKeyDown(RKKeyEvent.KEY_BACK)
                                     || RKNativeInput.Instance.GetKeyDown(RKKeyEvent.KEY_B))
                           || Input.GetKeyDown(KeyCode.Escape)
                           || XrButtonPressed("Menu", "menuButton")
                           || GamepadBack();
                if (hit) RecordButton("Back");
                return hit;
            }
        }

        public bool ConfirmPressed
        {
            get
            {
                bool hit = Safe(() => RKNativeInput.Instance.GetKeyDown(RKKeyEvent.KEY_A)
                                     || RKNativeInput.Instance.GetKeyDown(RKKeyEvent.KEY_X))
                           || XrButtonPressed("X", "xButton")
                           || GamepadConfirm();
                if (hit) RecordButton("Confirm");
                return hit;
            }
        }

        public bool RecenterPressed
        {
            get
            {
                bool hit = Safe(() => RKNativeInput.Instance.GetKeyDown(RKKeyEvent.KEY_Y)
                                     || RKNativeInput.Instance.GetKeyDown(RKKeyEvent.KEY_RESET_RAY));
                if (hit) RecordButton("Recenter");
                return hit;
            }
        }

        // ------------------------------------------------------------------ pointer

        public Ray PointerRay
        {
            get
            {
                var head = _head != null ? _head : (Camera.main != null ? Camera.main.transform : null);
                if (head == null)
                {
                    _hasPointer = false;
                    DebugPoseSource = "GazeFallback";
                    return new Ray(Vector3.zero, Vector3.forward);
                }

                // A Recenter edge also recalibrates the laser zero in the input layer, so a
                // recenter can never leave the beam pointing at the old head forward.
                bool recenter = RecenterPressed;
                if (recenter && !_recenterSeen)
                {
                    _recenterSeen = true;
                    ResetPointerZero();
                }
                if (!recenter) _recenterSeen = false;

                TickCirclePointerReset();

                if (TryReadNativePose(out Quaternion nativeRot))
                {
                    var ray = BuildRigRay(head, nativeRot, false, Vector3.zero);
                    _lastControllerRay = ray;
                    _lastControllerTime = Time.unscaledTime;
                    _hasPointer = true;
                    DebugPoseSource = "UXR-3DoF";
                    return ray;
                }

                if (TryReadXrPose(out Quaternion xrRot, out Vector3 xrPos, out bool hasPosition))
                {
                    var ray = BuildRigRay(head, xrRot, hasPosition, xrPos);
                    _lastControllerRay = ray;
                    _lastControllerTime = Time.unscaledTime;
                    _hasPointer = true;
                    DebugPoseSource = "OpenXR-Hand";
                    return ray;
                }

                if (TryReadSceneRayTransform(out Ray sceneRay))
                {
                    _lastControllerRay = sceneRay;
                    _lastControllerTime = Time.unscaledTime;
                    _hasPointer = true;
                    DebugPoseSource = "SceneRay";
                    return sceneRay;
                }

                _hasPointer = false;
                DebugPoseSource = "GazeFallback";
                Ray headRay = new Ray(head.position, head.forward);

                // Smoothly blend the last controller ray into the head gaze instead of snapping.
                if (_lastControllerTime > 0f)
                {
                    float k = Mathf.Clamp01((Time.unscaledTime - _lastControllerTime) / 0.2f);
                    if (k < 1f)
                    {
                        Vector3 dir = Vector3.Slerp(_lastControllerRay.direction, headRay.direction, k);
                        if (dir.sqrMagnitude < 1e-6f) dir = headRay.direction;
                        Vector3 origin = Vector3.Lerp(_lastControllerRay.origin, headRay.origin, k);
                        return new Ray(origin, dir.normalized);
                    }
                }
                return headRay;
            }
        }

        Ray BuildRigRay(Transform head, Quaternion deviceRot, bool hasPosition, Vector3 xrPos)
        {
            Quaternion world = _pointerYawOffset * ComposeRig(deviceRot);
            Vector3 origin = head.TransformPoint(VirtualGripLocal);
            if (hasPosition)
            {
                Vector3 p = _locoRoot != null ? _locoRoot.TransformPoint(xrPos) : xrPos;
                if (IsFinite(p)) origin = p;
            }

            Vector3 dir = world * Vector3.forward;
            if (dir.sqrMagnitude < 1e-6f) dir = head.forward;
            return new Ray(origin, dir.normalized);
        }

        public bool HasControllerPointer => _hasPointer;

        public Ray GetRay() => PointerRay;

        /// <summary>Store the tracked head + the CameraLocomotion wrapper (the XR tracking space
        /// parent). Resets the yaw zero so the Next pointer uses the fresh rig.</summary>
        public void SetLocomotionReference(Transform headCamera, Transform locomotionRoot)
        {
            _head = headCamera;
            _locoRoot = locomotionRoot;
            _pointerYawOffset = Quaternion.identity;
            _hasPointer = false;
            _lastControllerTime = 0f;
        }

        /// <summary>Recenter: zero the remote yaw against the current head forward and ask the
        /// native phone tracker to reset its own IMU axis. Safe when no controller is present.</summary>
        public void ResetPointerZero()
        {
            _pointerYawOffset = Quaternion.identity;
            _lastControllerTime = 0f;
            try { NativeInterface.NativeAPI.RecenterPhonePose(); } catch { }

            var head = _head != null ? _head : (Camera.main != null ? Camera.main.transform : null);
            if (head == null) return;

            bool hasNative = TryReadNativePose(out Quaternion nativeRot);
            Quaternion xrRot = Quaternion.identity;
            bool hasXr = !hasNative && TryReadXrPose(out xrRot, out _, out _);
            if (!hasNative && !hasXr) return;

            Quaternion deviceRot = hasNative ? nativeRot : xrRot;
            float worldYaw = ComposeRig(deviceRot).eulerAngles.y;
            float delta = Mathf.DeltaAngle(worldYaw, head.eulerAngles.y);
            if (!float.IsNaN(delta) && !float.IsInfinity(delta))
                _pointerYawOffset = Quaternion.Euler(0f, delta, 0f);
        }

        /// <summary>Double-click circle ("O") button on Rokid remote resets the pointer ray
        /// forward without resetting world content.</summary>
        void TickCirclePointerReset()
        {
            if (_circleTickFrame == Time.frameCount) return;
            _circleTickFrame = Time.frameCount;

            if (Safe(() => RKNativeInput.Instance.GetKeyDown(RKKeyEvent.KEY_RESET_RAY)))
            {
                ResetPointerZero();
                RecordButton("ResetRay");
            }

            bool circleHeld = XrButtonHeld("O", "GripButton")
                              || Safe(() => RKNativeInput.Instance.GetKey(RKKeyEvent.KEY_HOME));
            bool circleDown = XrButtonPressed("O", "GripButton")
                              || Safe(() => RKNativeInput.Instance.GetKeyDown(RKKeyEvent.KEY_HOME))
                              || (circleHeld && !_circlePrevHeld);
            _circlePrevHeld = circleHeld;

            if (circleDown)
            {
                float now = Time.unscaledTime;
                if (now - _lastCirclePressTime <= CircleDoubleClickWindow)
                {
                    _lastCirclePressTime = -10f;
                    ResetPointerZero();
                    RecordButton("O2_ResetRay");
                }
                else
                {
                    _lastCirclePressTime = now;
                }
            }
        }

        // ------------------------------------------------------------------ axes

        public Vector2 MoveAxis
        {
            get
            {
                TickTouch();

                Vector2 analog = Safe(ReadMoveAxis, Vector2.zero);   // native left stick + native up/down
                float x = analog.x;
                float y = analog.y;

                // Legacy arrows: only up/down walk; left/right turn (see TurnAxis).
                if (Input.GetKey(KeyCode.UpArrow)) y += 1f;
                if (Input.GetKey(KeyCode.DownArrow)) y -= 1f;

                // OpenXR/StationPro D-pad: up/down walk; left/right turn.
                if (XrButtonHeld("Up", "upButton")) y += 1f;
                if (XrButtonHeld("Down", "downButton")) y -= 1f;

                Vector2 xrStick = XrStick();
                Vector2 gp = GamepadLeftStick();
                x += gp.x;
                y += gp.y;

                if (Time.unscaledTime >= _selectDebounceUntil)
                {
                    x += xrStick.x;
                    y += xrStick.y;
                    y += _touchMove;
                    if (Time.unscaledTime < _swipeUntil) y += _swipeMove;
                }

                return Vector2.ClampMagnitude(new Vector2(Mathf.Clamp(x, -1f, 1f), Mathf.Clamp(y, -1f, 1f)), 1f);
            }
        }

        public float TurnAxis
        {
            get
            {
                TickTouch();

                float turn = Safe(() => ReadSingleAxis(AxisEvent.Horizontal_Right, StickDeadzone));

                if (Safe(() => RKNativeInput.Instance.GetKey(RKKeyEvent.KEY_LEFT))) turn -= 1f;
                if (Safe(() => RKNativeInput.Instance.GetKey(RKKeyEvent.KEY_RIGHT))) turn += 1f;
                if (Input.GetKey(KeyCode.LeftArrow)) turn -= 1f;
                if (Input.GetKey(KeyCode.RightArrow)) turn += 1f;

                if (XrButtonHeld("Left", "leftButton")) turn -= 1f;
                if (XrButtonHeld("Right", "rightButton")) turn += 1f;

                turn += GamepadRightStick().x;

                if (Time.unscaledTime >= _selectDebounceUntil)
                {
                    turn += _touchTurn;
                    if (Time.unscaledTime < _swipeUntil) turn += _swipeTurn;
                }

                return Mathf.Clamp(turn, -1f, 1f);
            }
        }

        public float ElevateAxis
        {
            get
            {
                float elevate = Safe(() => ReadSingleAxis(AxisEvent.Vertical_Right, ElevateDeadzone));
                elevate += GamepadRightStick().y;
                return Mathf.Clamp(elevate, -1f, 1f);
            }
        }

        // ------------------------------------------------------------------ legacy touchpad deltas

        public Vector2 DragDelta
        {
            get
            {
                TickTouch();
                try
                {
                    if (RKTouchInput.Instance != null && RKTouchInput.Instance.GetInsideTouchCount() > 0)
                    {
                        Vector2 d = RKTouchInput.Instance.GetInsideTouchDeltaPosition(0);
                        if (Screen.width > 0) d.x /= Screen.width;
                        return d * 40f;
                    }
                }
                catch { }
                return Vector2.zero;
            }
        }

        /// <summary>Vertical swipe normalized by screen height: +1 ≈ one full-screen upward swipe.
        /// Kept for compatibility; the sand-table pull is retired, the theater scrub uses DragDelta.</summary>
        public float PullDelta
        {
            get
            {
                TickTouch();
                try
                {
                    if (RKTouchInput.Instance != null && RKTouchInput.Instance.GetInsideTouchCount() > 0)
                    {
                        float h = Mathf.Max(1, Screen.height);
                        return RKTouchInput.Instance.GetInsideTouchDeltaPosition(0).y / h;
                    }
                }
                catch { }
                return 0f;
            }
        }

        // ------------------------------------------------------------------ touch state machine

        /// <summary>Read the touchpad once per frame: tap vs drag, movement/turn rates, Station2
        /// swipe pulses. A tap fires SelectPressed on release; a drag never clicks and never holds.</summary>
        void TickTouch()
        {
            if (_touchFrame == Time.frameCount) return;
            _touchFrame = Time.frameCount;

            Vector2 delta = Vector2.zero;
            bool gotTouch = false;
            try
            {
                if (RKTouchInput.Instance != null && RKTouchInput.Instance.GetInsideTouchCount() > 0)
                {
                    Touch t = RKTouchInput.Instance.GetInsideTouch(0);
                    delta = RKTouchInput.Instance.GetInsideTouchDeltaPosition(0);
                    ProcessTouchSample(t);
                    gotTouch = true;
                }
            }
            catch
            {
                gotTouch = false;
                delta = Vector2.zero;
            }

            if (!gotTouch && !Application.isEditor && Input.touchCount > 0)
            {
                Touch t = Input.GetTouch(0);
                delta = t.deltaPosition;
                ProcessTouchSample(t);
                gotTouch = true;
            }

            if (!gotTouch && _touchActive)
            {
                EndTouch();   // the SDK removed the Ended touch before this frame
            }

            // Continuous drag -> movement/turn rates. Horizontal = turn, vertical = walk.
            float w = Mathf.Max(1f, SafeTouchWidth());
            float h = Mathf.Max(1f, SafeTouchHeight());
            if (Mathf.Abs(delta.x) > TouchDeadzonePixels || Mathf.Abs(delta.y) > TouchDeadzonePixels)
            {
                _touchTurn = Mathf.Clamp(delta.x / w * TouchTurnGain, -1f, 1f);
                _touchMove = Mathf.Clamp(delta.y / h * TouchMoveGain, -1f, 1f);
                _touchLastMoveTime = Time.unscaledTime;
            }
            else if (Time.unscaledTime - _touchLastMoveTime > 0.10f)
            {
                float step = TouchDecayPerSecond * Time.unscaledDeltaTime;
                _touchTurn = Mathf.MoveTowards(_touchTurn, 0f, step);
                _touchMove = Mathf.MoveTowards(_touchMove, 0f, step);
            }

            // Station2 discrete swipes: a short pulse, because some firmware only emits the event
            // and no continuous touch delta. Swipe-from-bottom = upward = forward.
            bool swipeForward = Safe(() => RKNativeInput.Instance.GetStation2EventTrigger(RKStation2KeyEvent.KEY_SWIPE_FROM_BOTTOM_TAP));
            bool swipeBack = Safe(() => RKNativeInput.Instance.GetStation2EventTrigger(RKStation2KeyEvent.KEY_SWIPE_FROM_TOP_TAP));
            bool swipeRight = Safe(() => RKNativeInput.Instance.GetStation2EventTrigger(RKStation2KeyEvent.KEY_SWIPE_FROM_LEFT_TAP));
            bool swipeLeft = Safe(() => RKNativeInput.Instance.GetStation2EventTrigger(RKStation2KeyEvent.KEY_SWIPE_FROM_RIGHT_TAP));
            if (swipeForward || swipeBack || swipeRight || swipeLeft)
            {
                _swipeMove = swipeForward ? 1f : (swipeBack ? -1f : 0f);
                _swipeTurn = swipeRight ? 1f : (swipeLeft ? -1f : 0f);
                _swipeUntil = Time.unscaledTime + SwipePulseSeconds;
            }
        }

        void ProcessTouchSample(Touch t)
        {
            if (t.phase == UnityEngine.TouchPhase.Began)
            {
                _touchActive = true;
                _touchDragged = false;
                _touchStartTime = Time.unscaledTime;
                _touchStartPos = t.position;
            }
            else if ((t.phase == UnityEngine.TouchPhase.Moved || t.phase == UnityEngine.TouchPhase.Stationary) && _touchActive)
            {
                if ((t.position - _touchStartPos).sqrMagnitude > TouchDragPixels * TouchDragPixels)
                    _touchDragged = true;
            }
            else if (t.phase == UnityEngine.TouchPhase.Ended || t.phase == UnityEngine.TouchPhase.Canceled)
            {
                EndTouch();
            }
        }

        void EndTouch()
        {
            if (_touchActive && !_touchDragged && Time.unscaledTime - _touchStartTime <= TouchTapMaxSeconds)
            {
                _selectTapFrame = Time.frameCount;
                _selectDebounceUntil = Time.unscaledTime + SelectDebounceSeconds;
            }
            _touchActive = false;
            _touchDragged = false;
        }

        int SafeTouchWidth()
        {
            try { return RKTouchInput.Instance != null ? RKTouchInput.Instance.GetScreenWidth() : Screen.width; }
            catch { return Screen.width; }
        }

        int SafeTouchHeight()
        {
            try { return RKTouchInput.Instance != null ? RKTouchInput.Instance.GetScreenHeight() : Screen.height; }
            catch { return Screen.height; }
        }

        // ------------------------------------------------------------------ pose sources

        /// <summary>OpenXR RokidController pose via the legacy XR InputDevices API (the same pose
        /// the SDK's RokidController reads). Position is used only when it is plausible; a 3DoF
        /// remote keeps the virtual grip instead.</summary>
        bool TryReadXrPose(out Quaternion rotation, out Vector3 position, out bool hasPosition)
        {
            rotation = Quaternion.identity;
            position = Vector3.zero;
            hasPosition = false;

            EnsureXrDevice();
            if (!_xrDevice.isValid) return false;
            if (!_xrDevice.TryGetFeatureValue(UnityEngine.XR.CommonUsages.deviceRotation, out rotation) || !IsFinite(rotation))
            {
                _xrDevice = default;
                return false;
            }

            if (_xrDevice.TryGetFeatureValue(UnityEngine.XR.CommonUsages.devicePosition, out position))
                hasPosition = IsFinite(position) && position.sqrMagnitude > 0.0025f && position.sqrMagnitude < 9f;
            return true;
        }

        static bool HasValidXrRotation(UnityEngine.XR.InputDevice d)
        {
            return d.isValid &&
                   d.TryGetFeatureValue(UnityEngine.XR.CommonUsages.deviceRotation, out Quaternion r) &&
                   IsFinite(r);
        }

        void EnsureXrDevice()
        {
            if (_xrDevice.isValid) return;
            if (Time.unscaledTime < _nextXrSearch) return;
            _nextXrSearch = Time.unscaledTime + XrSearchInterval;

            try
            {
                var devices = new List<UnityEngine.XR.InputDevice>();
                UnityEngine.XR.InputDevices.GetDevicesWithCharacteristics(
                    UnityEngine.XR.InputDeviceCharacteristics.HeldInHand |
                    UnityEngine.XR.InputDeviceCharacteristics.Controller, devices);

                UnityEngine.XR.InputDevice fallback = default;
                foreach (var d in devices)
                {
                    if (!HasValidXrRotation(d)) continue;
                    if (d.name != null &&
                        d.name.IndexOf("Rokid", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        _xrDevice = d;
                        return;
                    }
                    if (!fallback.isValid) fallback = d;
                }
                if (fallback.isValid)
                {
                    _xrDevice = fallback;
                    return;
                }

                var right = UnityEngine.XR.InputDevices.GetDeviceAtXRNode(UnityEngine.XR.XRNode.RightHand);
                if (HasValidXrRotation(right)) { _xrDevice = right; return; }

                var left = UnityEngine.XR.InputDevices.GetDeviceAtXRNode(UnityEngine.XR.XRNode.LeftHand);
                if (HasValidXrRotation(left)) { _xrDevice = left; return; }
            }
            catch { }
        }

        bool TryReadSceneRayTransform(out Ray sceneRay)
        {
            sceneRay = default;
            if (_sceneRayTransform == null || !_sceneRayTransform.gameObject.activeInHierarchy)
            {
                if (Time.unscaledTime >= _nextSceneRaySearch)
                {
                    _nextSceneRaySearch = Time.unscaledTime + SceneRaySearchInterval;
                    _sceneRayTransform = FindSceneRayTransform();
                }
            }

            if (_sceneRayTransform == null || !_sceneRayTransform.gameObject.activeInHierarchy)
                return false;

            Vector3 pos = _sceneRayTransform.position;
            Vector3 fwd = _sceneRayTransform.forward;
            if (!IsFinite(pos) || !IsFinite(fwd) || fwd.sqrMagnitude < 1e-6f)
                return false;

            sceneRay = new Ray(pos, fwd.normalized);
            return true;
        }

        static Transform FindSceneRayTransform()
        {
            try
            {
                var go = GameObject.Find("ThreeDofRayInteractor");
                if (go != null && !IsOwnRayObject(go.transform)) return go.transform;

                go = GameObject.Find("RokidController");
                if (go != null && !IsOwnRayObject(go.transform)) return go.transform;

                var behaviours = UnityEngine.Object.FindObjectsOfType<MonoBehaviour>();
                foreach (var mb in behaviours)
                {
                    if (mb == null || !mb.isActiveAndEnabled || !mb.gameObject.activeInHierarchy) continue;
                    if (IsOwnRayObject(mb.transform)) continue;

                    string typeName = mb.GetType().Name;
                    if (typeName == "XRRayInteractor" || typeName == "ThreeDofEventInput" || typeName == "ThreeDofRayInteractor")
                        return mb.transform;

                    if (typeName == "RKCameraRig")
                    {
                        var child = FindRigPointerChild(mb.transform);
                        if (child != null) return child;
                    }
                }
            }
            catch { }
            return null;
        }

        static Transform FindRigPointerChild(Transform root)
        {
            for (int i = 0; i < root.childCount; i++)
            {
                var c = root.GetChild(i);
                if (!c.gameObject.activeInHierarchy || IsOwnRayObject(c)) continue;
                string n = c.name;
                if (n == "ThreeDofRayInteractor" || n == "RokidController" || n == "RayInteractor" || n == "Pointer" || n == "Ray")
                    return c;

                var nested = FindRigPointerChild(c);
                if (nested != null) return nested;
            }
            return null;
        }

        static bool IsOwnRayObject(Transform t)
        {
            for (var cur = t; cur != null; cur = cur.parent)
            {
                if (cur.name == "RaySelector" || cur.name == "LaserBeam") return true;
                if (cur.GetComponent("RaySelector") != null) return true;
            }
            return false;
        }

        /// <summary>Phone/Station2 native 3DoF orientation. The SDK applies the OpenXR handedness
        /// conversion when USE_ROKID_OPENXR is defined (Android/Standalone player settings).</summary>
        bool TryReadNativePose(out Quaternion rotation)
        {
            rotation = Quaternion.identity;
            if (!_phoneTrackerOpened || Application.isEditor) return false;

            try
            {
                NativeInterface.NativeAPI.GetPhonePose(_poseData);
                float x = _poseData[0], y = _poseData[1], z = _poseData[2], w = _poseData[3];
                if (float.IsNaN(x) || float.IsNaN(y) || float.IsNaN(z) || float.IsNaN(w) ||
                    float.IsInfinity(x) || float.IsInfinity(y) || float.IsInfinity(z) || float.IsInfinity(w))
                    return false;
#if USE_ROKID_OPENXR
                rotation = new Quaternion(-x, -y, z, w);
#else
                rotation = new Quaternion(x, y, -z, w);
#endif
                if (rotation.x * rotation.x + rotation.y * rotation.y +
                    rotation.z * rotation.z + rotation.w * rotation.w < 0.01f) return false;
                rotation = Quaternion.Normalize(rotation);
                return true;
            }
            catch { return false; }
        }

        Quaternion ComposeRig(Quaternion deviceRotation)
        {
            return (_locoRoot != null ? _locoRoot.rotation : Quaternion.identity) * deviceRotation;
        }

        // ------------------------------------------------------------------ small helpers

        static bool IsFinite(Vector3 v)
        {
            return !float.IsNaN(v.x) && !float.IsNaN(v.y) && !float.IsNaN(v.z) &&
                   !float.IsInfinity(v.x) && !float.IsInfinity(v.y) && !float.IsInfinity(v.z);
        }

        static bool IsFinite(Quaternion q)
        {
            return !float.IsNaN(q.x) && !float.IsNaN(q.y) && !float.IsNaN(q.z) && !float.IsNaN(q.w) &&
                   !float.IsInfinity(q.x) && !float.IsInfinity(q.y) && !float.IsInfinity(q.z) && !float.IsInfinity(q.w) &&
                   q.x * q.x + q.y * q.y + q.z * q.z + q.w * q.w > 0.01f;
        }

        /// <summary>Single-axis stick read: NaN/Inf → 0, linear rescale out of the dead zone,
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

        /// <summary>Native left stick with a radial dead zone, plus native D-pad up/down.
        /// Left/right are deliberately NOT here: they are TurnAxis.</summary>
        static Vector2 ReadMoveAxis()
        {
            float ax = RKNativeInput.Instance.GetAxis(AxisEvent.Horizontal_Left);
            float ay = RKNativeInput.Instance.GetAxis(AxisEvent.Vertical_Left);
            if (float.IsNaN(ax) || float.IsNaN(ay) || float.IsInfinity(ax) || float.IsInfinity(ay))
                return Vector2.zero;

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
            if (RKNativeInput.Instance.GetKey(RKKeyEvent.KEY_UP)) y += 1f;
            if (RKNativeInput.Instance.GetKey(RKKeyEvent.KEY_DOWN)) y -= 1f;

            return Vector2.ClampMagnitude(new Vector2(x, y), 1f);
        }

        static T Safe<T>(Func<T> f, T def = default)
        {
            try { return f(); } catch { return def; }
        }

        static bool Safe(Func<bool> f) => Safe(f, false);

        // ------------------------------------------------------------------ Input System helpers
        // The asmdef references Unity.InputSystem. These helpers cover the OpenXR RokidController
        // device, the UXR StationProDevice (legacy-key backed) and a standard bluetooth Gamepad.

#if ENABLE_INPUT_SYSTEM
        static readonly string[] XrSelectButtonNames =
        {
            "TriggerButton", "triggerButton", "triggerPressed",
            "Select", "selectButton",
            "PrimaryButton", "primaryButton"
        };

        static bool IsRokidOrXrController(UnityEngine.InputSystem.InputDevice d)
        {
            if (d == null || !d.added) return false;
            if (d is UnityEngine.InputSystem.XR.XRController) return true;
            string n = d.name ?? "";
            string dn = d.displayName ?? "";
            return n.IndexOf("Rokid", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   dn.IndexOf("Rokid", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        static bool XrButtonCheck(string nameA, string nameB, bool checkHeld)
        {
            var devices = InputSystem.devices;
            for (int i = 0; i < devices.Count; i++)
            {
                var d = devices[i];
                if (!IsRokidOrXrController(d)) continue;
                var b = d.TryGetChildControl<ButtonControl>(nameA);
                if (b == null && !string.IsNullOrEmpty(nameB))
                    b = d.TryGetChildControl<ButtonControl>(nameB);
                if (b != null && (checkHeld ? b.isPressed : b.wasPressedThisFrame))
                    return true;
            }
            return false;
        }

        static bool XrButtonHeld(string nameA, string nameB) => XrButtonCheck(nameA, nameB, true);

        static bool XrButtonPressed(string nameA, string nameB) => XrButtonCheck(nameA, nameB, false);

        static bool AnyXrSelectButton(bool checkHeld)
        {
            var devices = InputSystem.devices;
            for (int i = 0; i < devices.Count; i++)
            {
                var d = devices[i];
                if (!IsRokidOrXrController(d)) continue;
                for (int j = 0; j < XrSelectButtonNames.Length; j++)
                {
                    var b = d.TryGetChildControl<ButtonControl>(XrSelectButtonNames[j]);
                    if (b == null) continue;
                    if (checkHeld ? b.isPressed : b.wasPressedThisFrame)
                        return true;
                }
            }
            return false;
        }

        static bool XrSelectHeld() => AnyXrSelectButton(true);

        static bool XrSelectPressed() => AnyXrSelectButton(false);

        const float AxisDeadzone = 0.22f;

        static Vector2 ApplyRadialDeadzone(Vector2 v, float deadzone)
        {
            float m = v.magnitude;
            if (float.IsNaN(m) || float.IsInfinity(m) || m < deadzone) return Vector2.zero;
            float t = Mathf.Clamp01((m - deadzone) / (1f - deadzone));
            return v * (t / m);
        }

        static Vector2 XrStick()
        {
            var devices = InputSystem.devices;
            for (int i = 0; i < devices.Count; i++)
            {
                var d = devices[i];
                if (!IsRokidOrXrController(d)) continue;
                var touch = d.TryGetChildControl<ButtonControl>("Primary2DAxisTouch");
                if (touch != null && !touch.isPressed) continue;
                var stick = d.TryGetChildControl<Vector2Control>("Primary2DAxis");
                if (stick != null)
                {
                    Vector2 val = ApplyRadialDeadzone(stick.ReadValue(), AxisDeadzone);
                    if (val.sqrMagnitude > 1e-6f) return val;
                }
            }
            return Vector2.zero;
        }

        static bool KeyboardEnterPressed()
        {
            var kb = Keyboard.current;
            return kb != null && (kb.enterKey.wasPressedThisFrame || kb.numpadEnterKey.wasPressedThisFrame);
        }

        static bool KeyboardEnterHeld()
        {
            var kb = Keyboard.current;
            return kb != null && (kb.enterKey.isPressed || kb.numpadEnterKey.isPressed);
        }

        static Vector2 GamepadLeftStick()
        {
            var gp = Gamepad.current;
            return gp != null ? ApplyRadialDeadzone(gp.leftStick.ReadValue(), AxisDeadzone) : Vector2.zero;
        }

        static Vector2 GamepadRightStick()
        {
            var gp = Gamepad.current;
            return gp != null ? ApplyRadialDeadzone(gp.rightStick.ReadValue(), AxisDeadzone) : Vector2.zero;
        }

        static bool GamepadSouthPressed()
        {
            var gp = Gamepad.current;
            return gp != null && gp.buttonSouth.wasPressedThisFrame;
        }

        static bool GamepadSouthHeld()
        {
            var gp = Gamepad.current;
            return gp != null && gp.buttonSouth.isPressed;
        }

        static bool GamepadBack()
        {
            var gp = Gamepad.current;
            return gp != null && (gp.buttonEast.wasPressedThisFrame || gp.startButton.wasPressedThisFrame);
        }

        static bool GamepadConfirm()
        {
            var gp = Gamepad.current;
            return gp != null && gp.buttonNorth.wasPressedThisFrame;
        }
#else
        static bool KeyboardEnterPressed() => false;
        static bool KeyboardEnterHeld() => false;
        static bool XrButtonHeld(string nameA, string nameB) => false;
        static bool XrButtonPressed(string nameA, string nameB) => false;
        static bool XrSelectHeld() => false;
        static bool XrSelectPressed() => false;
        static Vector2 XrStick() => Vector2.zero;
        static Vector2 GamepadLeftStick() => Vector2.zero;
        static Vector2 GamepadRightStick() => Vector2.zero;
        static bool GamepadSouthPressed() => false;
        static bool GamepadSouthHeld() => false;
        static bool GamepadBack() => false;
        static bool GamepadConfirm() => false;
#endif
    }
}
