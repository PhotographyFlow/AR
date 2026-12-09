using UnityEngine;
#if UNITY_EDITOR
using Rokid.UXR.Utility;
#endif
#if UNITY_ANDROID && !UNITY_EDITOR
using Rokid.UXR.Module;
#endif

namespace GhostLap
{
    /// <summary>
    /// 3DoF-safe camera locomotion.
    /// Head tracking owns the camera rig's local pose, so this component never writes
    /// headCamera.localPosition. Instead it inserts a "LocomotionRoot" transform above the rig
    /// and moves only that parent; the tracked rig keeps its local pose untouched.
    /// </summary>
    [DisallowMultipleComponent]
    public class CameraLocomotion : MonoBehaviour
    {
        // Runtime vertical envelope. SetProfile(...) writes the per-mode range; the old public
        // MinVerticalOffset/MaxVerticalOffset consts (-0.6/+1.5) are gone because SetProfile now
        // carries the range explicitly (grep showed no external references to them).
        const float DefaultMinVerticalOffset = -1.5f;
        const float DefaultMaxVerticalOffset = 2.0f;
        const float PreferredNearClipPlane = 0.03f;   // close-up diorama: SDK default clips through it

        const float SmoothTime = 0.12f;
        const float DefaultFollowSmoothTime = 0.25f;
        const float MinFollowSmoothTime = 0.05f;
        const float MaxFollowSmoothTime = 2f;
        const float AutoAimManualPauseSeconds = 2.5f;   // manual turn owns the view this long
        const float FollowMaxAcceleration = 6f;        // m/s² at tabletop scale — gentle start/stop
        const float FollowAccelerationPerSpeed = 12f;  // 1/s — lets a fast (1:1 theater) target be tracked tightly
        const float MaxFollowMoveSpeed = 120f;
        const float MinForwardLengthSqr = 1e-8f;    // (1e-4)^2, per the degenerate-look contract
        const float EditorSprintMultiplier = 1.8f;
        const float EditorPrecisionMultiplier = 0.35f;   // Ctrl = fine vertical tweaks
        const float DefaultTurnSpeedDegPerSec = 65f;
        const float TurnSmoothTime = 0.12f;
        const float TurnSpeedEpsilon = 1e-3f;       // deg/s, below this the yaw step is skipped
        const float MinYawStepDeg = 1e-4f;          // smaller deltas are float noise, ignored
        const float ClassicAimSmoothTime = 0.18f;   // broadcast pan damping (yaw only)
        // A look target that moves this far between two frames is a cut, not a car passing:
        // snap the aim instead of whipping the whole rig around after it.
        const float ClassicAimJumpSnapDistance = 40f;

        // ---- Corner orbit tuning ----
        // Overview sand table: the eye walks a horizontal circle around a focus point and is
        // yaw-aimed at it. One 360° lap takes 36 s at the default 10°/s — slow, comfortable.
        const float MinOrbitRadius = 0.2f;
        const float MaxOrbitRadius = 4f;
        const float MaxOrbitHeightOffset = 2f;
        const float MaxOrbitAngularSpeedDeg = 45f;
        const float MinOrbitSmoothTime = 0.05f;
        const float MaxOrbitSmoothTime = 2f;
        const float MaxOrbitMoveSpeed = 2.4f;
        const float OrbitHeadTurnPauseDegPerSec = 45f;
        const float OrbitReturnSmoothTime = 0.35f;         // root glide back to the global base, s
        const float OrbitReturnYawSmoothTime = 0.25f;      // heading glide back to it, s
        const float OrbitReturnPositionEpsilon = 0.002f;   // 2 mm residual: snap it away
        const float OrbitReturnYawEpsilon = 0.05f;         // 0.05° residual: same for the yaw
        const float OrbitInputMoveThresholdSqr = 0.02f;    // MoveAxis.sqrMagnitude dead zone
        const float OrbitInputAxisThreshold = 0.15f;       // ElevateAxis / TurnAxis dead zone

        IUXInput _input;
        Transform _headCamera;
        Transform _rigRoot;
        Transform _locomotionRoot;
        Vector3 _baseWorldPosition;
        Vector3 _initialRootWorldPosition;
        bool _ready;

        float _moveSpeed = 0.85f;
        float _verticalSpeed = 0.5f;
        float _maxRadius = 2.5f;
        bool _allowVertical = true;
        float _minVerticalOffset = DefaultMinVerticalOffset;
        float _maxVerticalOffset = DefaultMaxVerticalOffset;
        float? _worldFloorY;          // null = no world floor; runtime wins over maxVerticalOffset

        // ---- In-place yaw ----
        // Only ever a rotation around world up, pivoting on the eyes; the rig is never pitched
        // or rolled here (head tracking owns that), so VR sickness can't come from locomotion.
        float _turnSpeedDegPerSec = DefaultTurnSpeedDegPerSec;
        bool _allowTurn = true;
        float _turnVelocity;            // smoothed yaw speed, deg/s
        float _turnVelocityDerivative;  // SmoothDamp state for _turnVelocity
        Quaternion _initialRootRotation = Quaternion.identity;
        bool _hasInitialRootRotation;

        // Player-driven offset. In free mode it is relative to _baseWorldPosition; while
        // following it is an additional relative offset on top of the follow target.
        Vector3 _manualOffset;
        Vector3 _velocity;            // smoothed input velocity, m/s
        Vector3 _velocityDerivative;  // SmoothDamp state for _velocity

        // HUD elevation pad hold: -1 descending, +1 climbing, 0 released. Added to the input
        // ElevateAxis in LateUpdate so the existing damper/clamp/world-floor own the motion.
        // Classic and the corner orbit return before that block and simply ignore it.
        float _holdElevation;

        // ---- Follow target (point-select focus) ----
        Vector3 _followTarget;              // world anchor (e.g. a beacon)
        Vector3 _followCameraOffset;        // desired head offset from the anchor, world space
        float _followSmoothTime = DefaultFollowSmoothTime;
        Vector3 _followVelocity;            // damper state for the root position
        Vector3 _followAppliedVelocity;     // velocity actually applied last frame (accel cap)
        Vector3 _freeBaseBeforeFollow;      // free-mode base saved on entering follow

        // ---- Auto-aim (theater chase framing) ----
        // Purely horizontal: the head keeps its tracked pitch/roll, only the shared root yaw is
        // driven so the horizontal gaze projection points at the target every frame.
        Vector3 _autoAimTarget;
        bool _autoAimActive;
        float _autoAimSmoothTime = DefaultFollowSmoothTime;
        float _autoAimYawVelocity;          // SmoothDampAngle state, deg/s
        float _autoAimPauseUntil;           // Time.time until which a manual turn owns the view

        // ---- Classic broadcast camera (theater 3-state view: Follow / Classic / Free) ----
        // While active this mode owns head TRANSLATION and root YAW only: the head is parked
        // exactly on the supplied tripod position and the shared root is yawed so the
        // horizontal gaze follows the look target. Pitch/roll (head tracking) are untouched.
        bool _classicActive;
        Vector3 _classicHeadPosition;
        Vector3 _classicLookTarget;
        float _classicYawVelocity;          // SmoothDampAngle state, deg/s

        // ---- Corner orbit ----
        // AR sand-table mode: the root walks a horizontal circle around a focus point while the
        // eye (whose local pose belongs to head tracking) is yaw-aimed at it. The driver owns
        // root translation and yaw exactly like classic, so every other owner is dropped on
        // start. _orbitBasePosition/_orbitBaseRotation are the "return to global view" target.
        //
        // SESSION LIFETIME: the saved base belongs to a corner SESSION, not to one activation.
        // It is captured by the first StartOrbit call and stays valid across free-roam handovers
        // (StopOrbit(true)) and re-entries, so click corner → walk around → resume corner →
        // "return to global view" still lands on the original sand-table pose. It is invalidated
        // by a completed return, a return interrupted by the user, ResetOffset, Init, and any
        // other camera-owner handover (follow / auto-aim / classic): those end the session, so
        // the next orbit captures a fresh target instead of inheriting a stale global pose.
        bool _orbitReturnActive;            // smooth return phase; IsOrbiting is false while it runs
        bool _orbitBaseValid;               // saved base still owns this corner session
        Vector3 _orbitFocus;                // world focus point (sand-table centre)
        float _orbitRadius = 0.72f;         // horizontal circle radius, m
        float _orbitHeightOffset = 0.36f;   // eye height above the focus, m
        float _orbitAngularSpeedDeg = 10f;  // deg/s, clockwise seen from above
        float _orbitSmoothTime = 0.35f;     // root position damper, s
        float _orbitAzimuthDeg;             // current orbit angle; 0 = +Z from the focus
        Vector3 _orbitPositionVelocity;     // SmoothDamp state for the root position
        float _orbitInitialDistance;
        float _prevHeadLocalYaw;
        bool _hasPrevHeadLocalYaw;
        float _smoothedHeadYawSpeed;
        float _orbitCurrentRadius;
        float _orbitCurrentHeight;
        float _orbitIgnoreInputUntil;
        Vector3 _orbitBasePosition;         // root world position saved on the first start
        Quaternion _orbitBaseRotation = Quaternion.identity;   // root world rotation saved then
        Vector3 _orbitReturnPositionVelocity;   // SmoothDamp state for the return glide
        float _orbitReturnYawVelocity;          // SmoothDampAngle state for the return yaw

        /// <summary>True between a successful SetFollowWorldTarget and ClearFollowTarget.</summary>
        public bool IsFollowing { get; private set; }

        /// <summary>True while the corner-orbit driver actively owns the camera. False during
        /// the smooth return-to-global-view phase even though the driver still owns that phase
        /// (use StopOrbit to leave it early).</summary>
        public bool IsOrbiting { get; private set; }

        /// <summary>The wrapper this component inserts above the tracked rig (null before Init).
        /// It is the transform the laser should ride: moving the root is what moves the head.</summary>
        public Transform LocomotionRoot => _locomotionRoot;
        public Vector3 OrbitFocus => _orbitFocus;

        /// <summary>Raised exactly once when real user input (move / elevate / turn axis)
        /// interrupts an active orbit. StopOrbit, Init, ResetOffset and every mode switch never
        /// raise it.</summary>
        public event System.Action OnOrbitInterruptedByUser;

#if UNITY_EDITOR
        bool _legacyPreviewSuppressed;
#endif
#if UNITY_ANDROID && !UNITY_EDITOR
        RKCameraRig _cachedRig;
        Component _cachedDriver;
        System.Reflection.PropertyInfo _cachedTrackingTypeProp;
        object _cachedRotationOnlyEnum;
        bool _androidLocalPosAligned;
#endif

        /// <summary>
        /// Wraps rigRoot in a LocomotionRoot parent (same parent, identity local transform, rig local
        /// pose preserved) and starts following the input. Safe to call again with the same rig.
        /// </summary>
        public void Init(IUXInput input, Transform headCamera, Transform rigRoot)
        {
            _input = input;
            _headCamera = headCamera;
            _ready = false;

            // A re-Init may target a different rig or scene; an aim captured for the old one is
            // meaningless. The caller re-issues SetAutoAimTarget on its next follow frame.
            ClearAutoAim();
            ClearClassic();   // a classic pose belongs to the old rig/scene too

            // A corner orbit belongs to the old rig/scene as well. Cut it WITHOUT moving the
            // root: park the live pose as the free base so the ApplyOffset calls below are
            // identity writes instead of snapping back to a stale pre-orbit pose. The whole
            // corner session (including its saved return target) dies with the rig.
            if (IsOrbiting || _orbitReturnActive)
            {
                ClearOrbitState();
                if (_locomotionRoot != null)
                {
                    _baseWorldPosition = _locomotionRoot.position;
                    _manualOffset = Vector3.zero;
                }
            }
            _orbitBaseValid = false;

            if (input == null || headCamera == null || rigRoot == null)
            {
                Debug.LogWarning("[GhostLap] CameraLocomotion.Init: input/headCamera/rigRoot is null — locomotion disabled.", this);
                return;
            }

            // Focus mode parks the eyes centimetres from the diorama; make sure the near plane
            // doesn't slice it open. Runs on every Init (mode switches re-Init the same rig).
            EnsureNearClip();

            // Already wrapped this rig: keep the existing root (and an active follow) alive,
            // just refresh the references. The yaw already applied (and the rotation recorded
            // as "initial") must survive a repeated Init.
            if (_locomotionRoot != null && _rigRoot == rigRoot)
            {
                if (!_hasInitialRootRotation)
                {
                    _initialRootRotation = _locomotionRoot.rotation;
                    _hasInitialRootRotation = true;
                }
                _ready = true;
                ApplyOffset();
                EnsureDeviceRotationOnlyTracking();
                return;
            }

            // Re-init against a different rig: unwrap the old one without disturbing its local pose.
            if (_locomotionRoot != null)
            {
                if (_rigRoot != null && _rigRoot.parent == _locomotionRoot)
                    _rigRoot.SetParent(_locomotionRoot.parent, false);
                if (_locomotionRoot.childCount == 0)
                    Destroy(_locomotionRoot.gameObject);
                _locomotionRoot = null;
            }

            // A follow anchor is only meaningful for the rig it was captured against.
            IsFollowing = false;
            _followVelocity = Vector3.zero;
            _followAppliedVelocity = Vector3.zero;
#if UNITY_ANDROID && !UNITY_EDITOR
            _cachedRig = null;
            _cachedDriver = null;
            _cachedTrackingTypeProp = null;
            _cachedRotationOnlyEnum = null;
            _androidLocalPosAligned = false;
#endif

            _rigRoot = rigRoot;

            // Reuse a wrapper that is already above the rig (e.g. component re-added at runtime).
            Transform existing = rigRoot.parent;
            if (existing != null && existing.name == "LocomotionRoot")
            {
                _locomotionRoot = existing;
            }
            else
            {
                var wrapper = new GameObject("LocomotionRoot");
                Transform wrapperTransform = wrapper.transform;
                wrapperTransform.SetParent(rigRoot.parent, false);
                wrapperTransform.localPosition = Vector3.zero;
                wrapperTransform.localRotation = Quaternion.identity;
                wrapperTransform.localScale = Vector3.one;

                // worldPositionStays:false keeps rigRoot's local position/rotation/scale. Because the
                // wrapper started with an identity local transform under the same parent, the rig's
                // world pose is preserved bit-for-bit; only the hierarchy depth changes.
                rigRoot.SetParent(wrapperTransform, false);
                _locomotionRoot = wrapperTransform;
            }

            _baseWorldPosition = _locomotionRoot.position;
            _initialRootWorldPosition = _locomotionRoot.position;
            _manualOffset = Vector3.zero;
            _velocity = Vector3.zero;
            _velocityDerivative = Vector3.zero;

            // A fresh rig starts at its own heading: that pose is what ResetOffset returns to.
            _initialRootRotation = _locomotionRoot.rotation;
            _hasInitialRootRotation = true;
            _turnVelocity = 0f;
            _turnVelocityDerivative = 0f;

            _ready = true;
            ApplyOffset();
            EnsureDeviceRotationOnlyTracking();

#if UNITY_EDITOR
            SuppressLegacyPreviewController();
#endif
        }

        /// <summary>Per-mode movement envelope. Shrinking maxRadius clamps the current offset in place.
        /// min/maxVerticalOffset are the runtime vertical range (positive = up); a world floor set
        /// through SetWorldFloorY always wins when the two conflict.</summary>
        public void SetProfile(float moveSpeed, float verticalSpeed, float maxRadius, bool allowVertical,
                               float minVerticalOffset = DefaultMinVerticalOffset,
                               float maxVerticalOffset = DefaultMaxVerticalOffset)
        {
            if (float.IsNaN(minVerticalOffset) || float.IsInfinity(minVerticalOffset))
                minVerticalOffset = DefaultMinVerticalOffset;
            if (float.IsNaN(maxVerticalOffset) || float.IsInfinity(maxVerticalOffset))
                maxVerticalOffset = DefaultMaxVerticalOffset;

            _moveSpeed = Mathf.Max(0f, moveSpeed);
            _verticalSpeed = Mathf.Max(0f, verticalSpeed);
            _maxRadius = Mathf.Max(0f, maxRadius);
            _allowVertical = allowVertical;
            _minVerticalOffset = Mathf.Min(minVerticalOffset, maxVerticalOffset);
            _maxVerticalOffset = Mathf.Max(minVerticalOffset, maxVerticalOffset);

            if (!allowVertical)
            {
                _manualOffset.y = 0f;
                _velocity.y = 0f;
                _velocityDerivative.y = 0f;
            }

            _manualOffset = ClampOffset(_manualOffset);
            ApplyOffset();
        }

        /// <summary>
        /// World-space height the HEAD may never sink below (null = no extra floor: only
        /// minVerticalOffset applies). Free mode pushes offset.y up in ClampOffset; follow mode
        /// lifts the UpdateFollow root target, so both paths stay smooth. Re-clamps and re-applies
        /// the current offset immediately, which can lift the base pose (no-op while following).
        /// NaN/Inf is treated as null.
        /// </summary>
        public void SetWorldFloorY(float? minWorldY)
        {
            if (minWorldY.HasValue && (float.IsNaN(minWorldY.Value) || float.IsInfinity(minWorldY.Value)))
                minWorldY = null;

            _worldFloorY = minWorldY;
            _manualOffset = ClampOffset(_manualOffset);
            ApplyOffset();
        }

        /// <summary>Per-mode turn envelope. allowYaw = false treats TurnAxis as 0 and lets the
        /// current yaw rate decay to rest, but KEEPS the heading (no snap back). AddYawDegrees
        /// remains usable while disabled, so an explicit zoom/rubber-band lock still works.</summary>
        public void SetTurnProfile(float yawSpeedDegPerSec, bool allowYaw = true)
        {
            if (float.IsNaN(yawSpeedDegPerSec) || float.IsInfinity(yawSpeedDegPerSec))
                yawSpeedDegPerSec = 0f;

            _turnSpeedDegPerSec = Mathf.Max(0f, yawSpeedDegPerSec);
            _allowTurn = allowYaw;
            // _turnVelocity is deliberately untouched: it eases to 0 in LateUpdate instead of
            // stopping dead, and the accumulated root rotation is never rewound here.
        }

        /// <summary>
        /// Instantly yaw the rig by deltaDeg (positive = clockwise seen from above / turn right)
        /// around world up, pivoting on the current eye position. Rotation only: pitch and roll of
        /// the rig are never touched, and the head's world position is preserved exactly.
        /// Works even when SetTurnProfile(..., false) disabled input turning; NaN/Inf is ignored.
        /// </summary>
        public void AddYawDegrees(float deltaDeg)
        {
            ApplyYaw(deltaDeg, true);
        }

        /// <summary>
        /// Single yaw entry point. manual = true marks the turn as player-driven: any active
        /// auto-aim is paused for AutoAimManualPauseSeconds so the user owns the view, then
        /// resumes by itself. Programmatic framing (AlignFacingWorldPoint / auto-aim) passes
        /// manual = false and therefore never triggers the pause.
        /// hardSnap additionally drops the follow damper state instead of rotating it.
        /// </summary>
        void ApplyYaw(float deltaDeg, bool manual, bool hardSnap = false)
        {
            if (float.IsNaN(deltaDeg) || float.IsInfinity(deltaDeg)) return;
            if (!_ready || _locomotionRoot == null || _headCamera == null) return;
            if (Mathf.Abs(deltaDeg) < MinYawStepDeg) return;

            // Classic owns the yaw: a manual turn / touchpad drag / AlignFacingWorldPoint must
            // not fight the broadcast frame. TheaterMode switches to Free before enabling look.
            if (_classicActive) return;

            if (manual)
            {
                _autoAimPauseUntil = Time.time + AutoAimManualPauseSeconds;
                _autoAimYawVelocity = 0f;   // resume from rest, never from the pre-pause rate
            }
            if (hardSnap) _autoAimYawVelocity = 0f;   // instant align: no residual aim rate

            RotateYawAroundHead(deltaDeg, hardSnap);
            ApplyOffset();   // no-op while following; keeps the free pose consistent right away
        }

        /// <summary>
        /// Turn the rig so the head looks straight at worldPoint, horizontally (yaw only).
        /// The target is projected onto the head's horizontal plane; a point directly above/below
        /// or a degenerate head forward is ignored. A hard snap: while following it clears the
        /// chase damper state, so the instant heading change cannot be pulled sideways next frame.
        /// </summary>
        public void AlignFacingWorldPoint(Vector3 worldPoint)
        {
            if (!_ready || _locomotionRoot == null || _headCamera == null) return;
            if (!IsFinite(worldPoint)) return;

            Vector3 toTarget = worldPoint - _headCamera.position;
            toTarget.y = 0f;

            Vector3 forward = _headCamera.forward;
            forward.y = 0f;

            if (toTarget.sqrMagnitude < MinForwardLengthSqr) return;
            if (forward.sqrMagnitude < MinForwardLengthSqr) return;

            float angle = Vector3.SignedAngle(forward, toTarget, Vector3.up);
            if (float.IsNaN(angle) || float.IsInfinity(angle)) return;
            ApplyYaw(angle, false, true);
        }

        /// <summary>
        /// Damped, horizontal-only auto-aim: every frame the shared root is yawed (about the
        /// eyes, never pitched or rolled) so the horizontal projection of the head's forward
        /// points at worldTarget. worldTarget == null clears it. yawSmoothTime is clamped to the
        /// follow range; NaN/Inf falls back to the default. Safe to call every frame.
        ///
        /// Manual turning (AddYawDegrees, TurnAxis) pauses the auto-aim for 2.5 s and then it
        /// resumes by itself; the auto-aim's own yaw is applied through the non-manual path and
        /// therefore never pauses itself. ClearFollowTarget/Init clear the aim state entirely.
        /// </summary>
        public void SetAutoAimTarget(Vector3? worldTarget, float yawSmoothTime = 0.25f)
        {
            if (!worldTarget.HasValue)
            {
                ClearAutoAim();
                return;
            }
            if (!IsFinite(worldTarget.Value)) return;
            if (float.IsNaN(yawSmoothTime) || float.IsInfinity(yawSmoothTime))
                yawSmoothTime = DefaultFollowSmoothTime;

            // Auto-aim is a free-roam owner: it would be ignored while an orbit drives the root
            // and then hand back a different pose. Drop the orbit and end its session first
            // (no event, no movement); the next orbit captures a fresh return target.
            if (IsOrbiting || _orbitReturnActive) ClearOrbitState();
            _orbitBaseValid = false;

            // A fresh aim must not inherit a leftover turn rate from the previous target.
            if (!_autoAimActive) _autoAimYawVelocity = 0f;

            _autoAimActive = true;
            _autoAimTarget = worldTarget.Value;
            _autoAimSmoothTime = Mathf.Clamp(yawSmoothTime, MinFollowSmoothTime, MaxFollowSmoothTime);
        }

        /// <summary>Instantly return to the base viewpoint (used by Recenter), cancelling both the
        /// walked offset and the accumulated yaw. A follow target is NOT cancelled: only the
        /// additive manual offset is cleared, the focus keeps re-centring. The yaw is rewound
        /// around the eyes, so the head's world position never jumps.</summary>
        public void ResetOffset()
        {
            // Corner orbit: a recenter always lands on the GLOBAL base, so drop the driver (and a
            // running return) before the existing reset. Restoring _baseWorldPosition first makes
            // the ApplyOffset below snap to the global view instead of a stale orbit pose.
            // A recenter also ends the corner session: the next orbit captures a fresh target.
            if (IsOrbiting || _orbitReturnActive)
            {
                ClearOrbitState();
                _baseWorldPosition = _orbitBasePosition;
            }
            _orbitBaseValid = false;

            _manualOffset = Vector3.zero;
            _velocity = Vector3.zero;
            _velocityDerivative = Vector3.zero;
            _turnVelocity = 0f;
            _turnVelocityDerivative = 0f;

            // Drop the walked offset BEFORE rewinding yaw, so the offset is really cancelled
            // instead of being baked into the new base by the rotation. (Follow mode: no-op.)
            ApplyOffset();

            // Rotate the root back to the pose recorded in Init. The delta is the yaw of the
            // quaternion difference (initial * inverse(current)), so pitch/roll are preserved.
            // Classic owns the broadcast heading: recentring the free view must not rewind it
            // (the mode's own aim re-corrects only slowly and a recenter would read as a whip).
            if (!_classicActive && _ready && _hasInitialRootRotation && _locomotionRoot != null && _headCamera != null)
            {
                float yawBack = YawOfQuaternionRelativeToInitial();
                if (Mathf.Abs(yawBack) >= MinYawStepDeg) RotateYawAroundHead(yawBack);
            }

            if (!_classicActive && !IsFollowing && _locomotionRoot != null)
                _baseWorldPosition = _locomotionRoot.position;   // rebase after the rewind

            // Re-clamp the reset (zero) offset: an active world floor can still push the base pose
            // up so the eyes never end below it (min/max only while following).
            _manualOffset = ClampOffset(_manualOffset);

            ApplyOffset();
        }

        /// <summary>One immediate vertical step from the HUD ▲/▼ buttons (metres, + = up).
        /// A tap is a discrete move: the offset is added and applied THIS frame, so the next
        /// rendered frame is already at the new height. ClampOffset enforces the active profile
        /// range and the world floor (sand table) before anything is written, so a step can never
        /// push the eye below SetWorldFloorY. While follow / classic / orbit-return owns the pose
        /// the offset is only stored; that owner re-applies it on its next frame.</summary>
        public void AddVerticalStep(float deltaY)
        {
            if (float.IsNaN(deltaY) || float.IsInfinity(deltaY)) return;
            _manualOffset.y += deltaY;
            _manualOffset = ClampOffset(_manualOffset);
            if (!IsFollowing && !_classicActive && !IsOrbiting && !_orbitReturnActive)
                ApplyOffset();
        }

        /// <summary>HUD elevation-pad hold direction: +1 climbs, -1 descends, 0 stops. LateUpdate
        /// adds it to ElevateAxis in the free / follow / overview profiles, so the existing
        /// SmoothDamp, ClampOffset and world floor still shape the motion (smooth hold, no floor
        /// penetration). Classic and the corner orbit own the pose and ignore the field.</summary>
        public void SetHoldElevation(float dir)
        {
            if (float.IsNaN(dir) || float.IsInfinity(dir)) dir = 0f;
            _holdElevation = Mathf.Clamp(dir, -1f, 1f);
        }

        /// <summary>Signed yaw (deg, around world up) that takes the root from its current
        /// rotation back to _initialRootRotation. Non-yaw content of the delta is discarded.</summary>
        float YawOfQuaternionRelativeToInitial()
        {
            Quaternion delta = _initialRootRotation * Quaternion.Inverse(_locomotionRoot.rotation);
            Vector3 f = delta * Vector3.forward;
            f.y = 0f;
            if (f.sqrMagnitude < MinForwardLengthSqr) return 0f;
            return Vector3.SignedAngle(Vector3.forward, f, Vector3.up);
        }

        /// <summary>
        /// Smoothly place the HEAD at targetWorldPos + desiredCameraOffsetFromTarget and keep it
        /// there. Safe to call every frame (e.g. while the diorama is being pulled): the first
        /// call captures the free-mode base, later calls only refresh target/offset.
        /// Never changes rotation. NaN/Inf input is ignored.
        /// </summary>
        public void SetFollowWorldTarget(Vector3 targetWorldPos, Vector3 desiredCameraOffsetFromTarget, float smoothTime = 0.25f)
        {
            if (!IsFinite(targetWorldPos) || !IsFinite(desiredCameraOffsetFromTarget)) return;
            if (float.IsNaN(smoothTime) || float.IsInfinity(smoothTime)) smoothTime = DefaultFollowSmoothTime;

            // A follow request is a different camera owner: drop a corner orbit and end its
            // session (a later orbit captures a fresh return target). No event and no extra
            // pose apply — the follow damper takes over from the live pose below.
            if (IsOrbiting || _orbitReturnActive) ClearOrbitState();
            _orbitBaseValid = false;

            _followTarget = targetWorldPos;
            _followCameraOffset = desiredCameraOffsetFromTarget;
            _followSmoothTime = Mathf.Clamp(smoothTime, MinFollowSmoothTime, MaxFollowSmoothTime);

            if (IsFollowing) return;

            // First frame of a new follow: remember where free locomotion was parked and drop
            // the free-mode walk offset/velocity (the follow offset is measured from the target).
            _freeBaseBeforeFollow = _baseWorldPosition;
            _manualOffset = Vector3.zero;
            _velocity = Vector3.zero;
            _velocityDerivative = Vector3.zero;
            _followVelocity = Vector3.zero;
            _followAppliedVelocity = Vector3.zero;
#if UNITY_ANDROID && !UNITY_EDITOR
            _cachedRig = null;
            _cachedDriver = null;
            _cachedTrackingTypeProp = null;
            _cachedRotationOnlyEnum = null;
            _androidLocalPosAligned = false;
#endif
            IsFollowing = true;
        }

        /// <summary>Cut the follow rig to its target immediately (cinematic beat changes and
        /// timeline scrubs need "follow exactly this frame", not a multi-second glide).
        /// Translation only; rotation is never touched.</summary>
        public void SnapFollowNow()
        {
            if (!IsFollowing || !_ready || _locomotionRoot == null || _headCamera == null) return;
            Vector3 headDelta = _headCamera.position - _locomotionRoot.position;
            _locomotionRoot.position = _followTarget + _followCameraOffset - headDelta + _manualOffset;
            _followVelocity = Vector3.zero;
            _followAppliedVelocity = Vector3.zero;
#if UNITY_ANDROID && !UNITY_EDITOR
            _cachedRig = null;
            _cachedDriver = null;
            _cachedTrackingTypeProp = null;
            _cachedRotationOnlyEnum = null;
            _androidLocalPosAligned = false;
#endif
        }

        /// <summary>
        /// Fixed broadcast ("classic") camera for the theater view toggle.
        /// active = true parks the HEAD exactly on worldPosition (same head-delta compensation
        /// as UpdateFollow) and yaw-only smooth-aims the shared root at worldLookTarget. Pitch
        /// and roll are never written: the tracked head keeps its own pitch, only the shared
        /// root turns about world up. While active, manual walking/turning, auto-aim and the
        /// follow/free translation damper are ignored (their velocities are dropped), so a
        /// touchpad/joystick turn can never fight the broadcast frame — TheaterMode switches
        /// to Free before enabling manual look.
        /// snap = true cuts translation and aim immediately (first classic frame, beat cut).
        /// active = false only leaves the mode; the caller re-issues SetFollowWorldTarget or
        /// ClearFollowTarget on its next frame. NaN/Inf input is ignored.
        /// </summary>
        public void SetClassicCamera(bool active, Vector3 worldPosition, Vector3 worldLookTarget, bool snap = false)
        {
            if (!active)
            {
                ClearClassic();
                return;
            }
            if (!IsFinite(worldPosition) || !IsFinite(worldLookTarget)) return;
            if (!_ready || _locomotionRoot == null || _headCamera == null) return;

            // Classic is a different camera owner: drop a corner orbit and end its session before
            // taking the root. No event and no extra move — the first classic pose is a cut.
            if (IsOrbiting || _orbitReturnActive) ClearOrbitState();
            _orbitBaseValid = false;

            bool entering = !_classicActive;

            // A look target that teleports between frames is a cut, not a fast car: snap the
            // aim instead of dragging the whole rig around after it (cut protection).
            if (!entering
                && (_classicLookTarget - worldLookTarget).sqrMagnitude
                   > ClassicAimJumpSnapDistance * ClassicAimJumpSnapDistance)
                snap = true;

            _classicActive = true;
            _classicHeadPosition = worldPosition;
            _classicLookTarget = worldLookTarget;

            // First frame of the mode is always a cut: the free/follow pose is far away and a
            // smooth glide there would read as a long fly-to, not a broadcast cut.
            if (entering || snap)
            {
                _classicYawVelocity = 0f;
                ApplyClassicPose(0f, true);
            }
        }

        /// <summary>Cuts classic mode without touching the follow target or the free base:
        /// TheaterMode re-issues SetFollowWorldTarget / ClearFollowTarget itself next frame.</summary>
        void ClearClassic()
        {
            _classicActive = false;
            _classicYawVelocity = 0f;
            _classicHeadPosition = Vector3.zero;
            _classicLookTarget = Vector3.zero;
        }

        /// <summary>
        /// One classic frame: translation is exact (a fixed tripod, so no damper), the aim is
        /// yaw-only around the eyes. The head delta is measured BEFORE the move, exactly like
        /// UpdateFollow, so headCamera.position lands on _classicHeadPosition bit-for-bit.
        /// RotateYawAroundHead pivots on the head, so the rotation never moves it.
        /// </summary>
        void ApplyClassicPose(float dt, bool snap)
        {
            if (!_ready || _locomotionRoot == null || _headCamera == null) return;

            Vector3 headDelta = _headCamera.position - _locomotionRoot.position;
            _locomotionRoot.position = _classicHeadPosition - headDelta;

            // Classic uses neither the follow nor the free damper. Drop their state every frame
            // so the first frame after leaving the mode cannot inherit a stale glide/velocity.
            _followVelocity = Vector3.zero;
            _followAppliedVelocity = Vector3.zero;
#if UNITY_ANDROID && !UNITY_EDITOR
            _cachedRig = null;
            _cachedDriver = null;
            _cachedTrackingTypeProp = null;
            _cachedRotationOnlyEnum = null;
            _androidLocalPosAligned = false;
#endif
            _velocity = Vector3.zero;
            _velocityDerivative = Vector3.zero;
            _turnVelocity = 0f;
            _turnVelocityDerivative = 0f;
            _autoAimYawVelocity = 0f;

            Vector3 toTarget = _classicLookTarget - _headCamera.position;
            toTarget.y = 0f;
            Vector3 forward = _headCamera.forward;
            forward.y = 0f;

            if (toTarget.sqrMagnitude < MinForwardLengthSqr || forward.sqrMagnitude < MinForwardLengthSqr)
            {
                _classicYawVelocity = 0f;
                return;
            }

            float remaining = Vector3.SignedAngle(forward, toTarget, Vector3.up);
            if (float.IsNaN(remaining) || float.IsInfinity(remaining)) return;

            if (snap || dt <= 0f)
            {
                _classicYawVelocity = 0f;
                if (Mathf.Abs(remaining) >= MinYawStepDeg) RotateYawAroundHead(remaining);
                return;
            }

            // Same absolute-yaw damper as ApplyAutoAim: damp the CURRENT horizontal gaze yaw
            // toward the aim yaw, then apply the difference. Yaw only — never pitch or roll.
            float currentYaw = Mathf.Atan2(forward.x, forward.z) * Mathf.Rad2Deg;
            float aimYaw = currentYaw + remaining;
            float dampedYaw = Mathf.SmoothDampAngle(currentYaw, aimYaw, ref _classicYawVelocity,
                                                    ClassicAimSmoothTime, Mathf.Infinity, dt);
            float step = Mathf.DeltaAngle(currentYaw, dampedYaw);
            if (Mathf.Abs(step) < MinYawStepDeg) return;
            RotateYawAroundHead(step);
        }

        /// <summary>
        /// Stop following. keepCurrentPosition = true turns the current root position into the new
        /// free base (no pop); false returns to the free base saved when the follow started.
        /// Follow state and velocities are cleared either way. Also drops a safety classic mode.
        /// </summary>
        public void ClearFollowTarget(bool keepCurrentPosition = false)
        {
            ClearClassic();
            ClearAutoAim();

            // A corner orbit / return is another camera owner: cut it first and let the restored
            // free base win. Any follow handover also ENDS the corner session: callers are mode
            // switches (Overview.Exit / ToTheater / ToOverview), so the next orbit must capture a
            // fresh return target instead of inheriting a stale global pose.
            bool wasOrbiting = IsOrbiting || _orbitReturnActive;
            if (wasOrbiting)
            {
                ClearOrbitState();
                _manualOffset = Vector3.zero;
                _velocity = Vector3.zero;
                _velocityDerivative = Vector3.zero;
                _baseWorldPosition = keepCurrentPosition && _locomotionRoot != null
                    ? _locomotionRoot.position
                    : _orbitBasePosition;
            }
            _orbitBaseValid = false;

            if (!IsFollowing)
            {
                _followVelocity = Vector3.zero;
                _followAppliedVelocity = Vector3.zero;
                if (wasOrbiting) ApplyOffset();   // apply the restored base exactly once
                return;
            }

            IsFollowing = false;
            _followVelocity = Vector3.zero;
            _followAppliedVelocity = Vector3.zero;
#if UNITY_ANDROID && !UNITY_EDITOR
            _cachedRig = null;
            _cachedDriver = null;
            _cachedTrackingTypeProp = null;
            _cachedRotationOnlyEnum = null;
            _androidLocalPosAligned = false;
#endif
            _velocity = Vector3.zero;
            _velocityDerivative = Vector3.zero;
            _manualOffset = Vector3.zero;

            _baseWorldPosition = keepCurrentPosition && _locomotionRoot != null
                ? _locomotionRoot.position
                : _freeBaseBeforeFollow;

            ApplyOffset();
        }

        /// <summary>
        /// Starts (or re-targets) the AR "corner orbit": the visible HEAD is carried around
        /// focusWorldPos on a horizontal circle, yaw-only aimed at it. Pitch/roll stay with head
        /// tracking and the head's local transform is never written. radius/heightOffset/
        /// angularSpeedDeg/smoothTime are sanitised (NaN/Inf → defaults, then clamped). A
        /// re-target while already orbiting KEEPS the base pose saved by the first call, so
        /// StopOrbit(false) still returns to the original global view. Safe to call every frame;
        /// the first circle point is approached by the damper, never snapped.
        /// </summary>
        public void StartOrbitAroundWorldPoint(Vector3 focusWorldPos, float radius = 0.55f,
                                               float heightOffset = 0.30f, float angularSpeedDeg = 18f,
                                               float smoothTime = 0.28f)
        {
            if (!IsFinite(focusWorldPos)) return;
            if (!_ready || _locomotionRoot == null || _headCamera == null || _input == null) return;
            if (Vector3.Distance(_headCamera.position, focusWorldPos) > 10.0f)
            {
                Debug.LogWarning($"[GhostLap] StartOrbitAroundWorldPoint ignored: focusWorldPos {focusWorldPos} is too far from head {_headCamera.position}.", this);
                return;
            }

            // NaN/Inf must fall back to the documented defaults BEFORE the clamp (Clamp(NaN)
            // is implementation-defined and would poison every later frame).
            if (float.IsNaN(radius) || float.IsInfinity(radius)) radius = 0.55f;
            if (float.IsNaN(heightOffset) || float.IsInfinity(heightOffset)) heightOffset = 0.30f;
            if (float.IsNaN(angularSpeedDeg) || float.IsInfinity(angularSpeedDeg)) angularSpeedDeg = 18f;
            if (float.IsNaN(smoothTime) || float.IsInfinity(smoothTime)) smoothTime = 0.28f;

            radius = Mathf.Clamp(radius, MinOrbitRadius, MaxOrbitRadius);
            heightOffset = Mathf.Clamp(heightOffset, 0f, MaxOrbitHeightOffset);
            angularSpeedDeg = Mathf.Clamp(angularSpeedDeg, 0f, MaxOrbitAngularSpeedDeg);
            smoothTime = Mathf.Clamp(smoothTime, MinOrbitSmoothTime, MaxOrbitSmoothTime);

            // Capture the return target only once per corner session. A re-target, a restart
            // after free-roam play, or a restart while the return is still easing all keep the
            // ORIGINAL base: the global view must not drift with every focus change. While
            // following, the free base is the one captured when the follow started.
            if (!_orbitBaseValid)
            {
                _orbitBasePosition = IsFollowing ? _freeBaseBeforeFollow : _baseWorldPosition;
                _orbitBaseRotation = _locomotionRoot.rotation;
                _orbitBaseValid = true;
            }

            // One camera owner per frame: drop follow / auto-aim / classic state without moving
            // the root. The orbit driver below takes over translation and yaw immediately.
            IsFollowing = false;
            _followVelocity = Vector3.zero;
            _followAppliedVelocity = Vector3.zero;
#if UNITY_ANDROID && !UNITY_EDITOR
            _cachedRig = null;
            _cachedDriver = null;
            _cachedTrackingTypeProp = null;
            _cachedRotationOnlyEnum = null;
            _androidLocalPosAligned = false;
#endif
            ClearAutoAim();
            ClearClassic();
            _manualOffset = Vector3.zero;
            _velocity = Vector3.zero;
            _velocityDerivative = Vector3.zero;
            _turnVelocity = 0f;
            _turnVelocityDerivative = 0f;

            // Start from the visible HEAD, not the root: the head is what the player sees on the
            // circle and the root absorbs the tracked head offset. Degenerate cases (head exactly
            // on the focus, then looking straight up) fall back to the head forward, then to 0°.
            Vector3 flat = _headCamera.position - focusWorldPos;
            flat.y = 0f;
            if (flat.sqrMagnitude < MinForwardLengthSqr)
            {
                flat = _headCamera.forward;
                flat.y = 0f;
            }

            float startAzimuthDeg = 0f;
            if (flat.sqrMagnitude >= MinForwardLengthSqr)
            {
                startAzimuthDeg = Mathf.Atan2(flat.x, flat.z) * Mathf.Rad2Deg;
                if (float.IsNaN(startAzimuthDeg) || float.IsInfinity(startAzimuthDeg)) startAzimuthDeg = 0f;
            }

            _orbitFocus = focusWorldPos;
            _orbitRadius = radius;
            _orbitHeightOffset = heightOffset;
            _orbitAngularSpeedDeg = angularSpeedDeg;
            _orbitSmoothTime = smoothTime;
            _orbitAzimuthDeg = startAzimuthDeg;
            _orbitInitialDistance = Vector3.Distance(_headCamera.position, focusWorldPos);
            _orbitCurrentRadius = Mathf.Clamp(flat.magnitude, MinOrbitRadius, 6.0f);
            _orbitCurrentHeight = _headCamera.position.y - focusWorldPos.y;
            _orbitIgnoreInputUntil = Time.unscaledTime + 0.45f;
            _prevHeadLocalYaw = _headCamera.localEulerAngles.y;
            _hasPrevHeadLocalYaw = true;
            _smoothedHeadYawSpeed = 0f;

            // A fresh start cancels a running return and every damper: the first circle point is
            // approached monotonically from the current polar coordinates, with no velocity memory.
            _orbitReturnActive = false;
            _orbitPositionVelocity = Vector3.zero;
            _orbitReturnPositionVelocity = Vector3.zero;
            _orbitReturnYawVelocity = 0f;

            IsOrbiting = true;   // synchronous: the caller can rely on it right after this line
        }

        /// <summary>
        /// Leaves the corner orbit. keepCurrentPosition = true is the free-roam handover: the
        /// current root pose becomes the FREE base (an identity ApplyOffset, so no visual jump)
        /// and the player walks from there. The corner session stays alive: the saved return
        /// target is untouched, so a later StopOrbit(false) still goes back to the original
        /// global pose. false is "return to global view": the root eases back to that saved pose
        /// — position damped, heading damped around the eyes, never pitch/roll. This works both
        /// while orbiting and from free-roam play inside a live corner session (the driver is
        /// off then, but _orbitBaseValid still owns the return target).
        /// IsOrbiting stays false while that return phase runs even though the driver still owns
        /// the camera; the session ends when the phase lands (or is interrupted).
        /// Never raises OnOrbitInterruptedByUser: only detected user input does.
        /// </summary>
        public void StopOrbit(bool keepCurrentPosition = true)
        {
            // A live corner SESSION is enough: after a free-roam handover (StopOrbit(true)) the
            // driver is off but _orbitBaseValid stays true, and "return to global view" must
            // still start the return phase to the original base. Once that phase lands the
            // session ends (_orbitBaseValid = false), so a later call is a no-op again.
            if (!IsOrbiting && !_orbitReturnActive && !_orbitBaseValid) return;

            _orbitPositionVelocity = Vector3.zero;
            _orbitReturnPositionVelocity = Vector3.zero;
            _orbitReturnYawVelocity = 0f;

            if (keepCurrentPosition)
            {
                // Park the live root pose as the free base. Re-applying is then an identity write.
                // _orbitBaseValid and the saved global pose are deliberately KEPT: the corner
                // session continues across free-roam play.
                Vector3 parked = _locomotionRoot != null ? _locomotionRoot.position : _baseWorldPosition;

                IsOrbiting = false;
                _orbitReturnActive = false;

                _baseWorldPosition = parked;
                _manualOffset = Vector3.zero;
                _velocity = Vector3.zero;
                _velocityDerivative = Vector3.zero;

                ApplyOffset();
                return;
            }

            // Keep the root where the driver left it; LateUpdate eases it to _orbitBasePosition.
            // _orbitBaseValid stays true until the phase actually lands (or is interrupted).
            IsOrbiting = false;
            _orbitReturnActive = true;
            _manualOffset = Vector3.zero;
            _velocity = Vector3.zero;
            _velocityDerivative = Vector3.zero;
        }

        // LateUpdate so EditorHeadRotator / RokidTrackedPoseDriver have already written the head
        // pose this frame; the basis vectors then match what the player sees.
        void LateUpdate()
        {
            if (!_ready) return;

            if (_input == null || _headCamera == null || _rigRoot == null || _locomotionRoot == null)
            {
                _ready = false;   // a referenced object was destroyed; stay silent until Init again
                return;
            }

            EnsureDeviceRotationOnlyTracking();

#if UNITY_EDITOR
            SuppressLegacyPreviewController();
#endif

            float dt = Time.deltaTime;

            // ---- Corner orbit / return ----
            // Strictly before classic and before turn/auto-aim/walk: exactly one camera owner per
            // frame. IsOrbiting is false during the return phase, so that phase is checked first.
            if (_orbitReturnActive)
            {
                if (HasUserOrbitInput())
                {
                    // Real input ends the return instantly and hands free control back THIS frame:
                    // park the live root pose as the base first, then apply (identity write). Doing
                    // ApplyOffset against the old base instead would snap the view backwards.
                    // The user took over, so the corner session (and its saved return target) ends.
                    _orbitReturnActive = false;
                    _orbitBaseValid = false;
                    _orbitReturnPositionVelocity = Vector3.zero;
                    _orbitReturnYawVelocity = 0f;
                    _orbitPositionVelocity = Vector3.zero;
                    _baseWorldPosition = _locomotionRoot.position;
                    _manualOffset = Vector3.zero;
                    _velocity = Vector3.zero;
                    _velocityDerivative = Vector3.zero;
                    ApplyOffset();
                    // Fall through into the normal free-roam path below (immediate control).
                }
                else
                {
                    UpdateOrbitReturn(dt);
                    return;
                }
            }
            else if (IsOrbiting)
            {
                if (Time.unscaledTime >= _orbitIgnoreInputUntil && HasUserOrbitInput())
                {
                    // Park the current pose as the free base (no pop), then tell the UI exactly
                    // once. StopOrbit itself never raises the event; this is the only site.
                    StopOrbit(true);
                    System.Action interrupted = OnOrbitInterruptedByUser;
                    if (interrupted != null) interrupted();
                    return;
                }

                UpdateOrbit(dt);
                return;
            }

            // Classic owns the head pose completely: no walking, no turn input, no auto-aim and
            // no follow translation. Runs after tracking has written this frame's head pose.
            if (_classicActive)
            {
                ApplyClassicPose(dt, false);
                return;
            }

            Vector2 move = _input.MoveAxis;
            if (float.IsNaN(move.x) || float.IsInfinity(move.x)) move.x = 0f;
            if (float.IsNaN(move.y) || float.IsInfinity(move.y)) move.y = 0f;
            move.x = Mathf.Clamp(move.x, -1f, 1f);
            move.y = Mathf.Clamp(move.y, -1f, 1f);

            float elevateAxis = _allowVertical ? _input.ElevateAxis : 0f;
            if (float.IsNaN(elevateAxis) || float.IsInfinity(elevateAxis)) elevateAxis = 0f;
            float elevate = _allowVertical ? Mathf.Clamp(elevateAxis + _holdElevation, -1f, 1f) : 0f;

            float turn = _allowTurn ? _input.TurnAxis : 0f;
            if (float.IsNaN(turn) || float.IsInfinity(turn)) turn = 0f;
            turn = Mathf.Clamp(turn, -1f, 1f);

            if (!IsFollowing && !_autoAimActive
                && move.sqrMagnitude < 1e-6f
                && Mathf.Abs(elevate) < 1e-4f
                && Mathf.Abs(turn) < 1e-4f
                && _velocity.sqrMagnitude < 1e-8f
                && Mathf.Abs(_turnVelocity) < TurnSpeedEpsilon)
            {
                _velocity = Vector3.zero;
                _velocityDerivative = Vector3.zero;
                _turnVelocity = 0f;
                _turnVelocityDerivative = 0f;
                return;
            }

            // Turn first: the head pose is current (LateUpdate runs after tracking) and the walk
            // basis below must be the post-turn one. Pure yaw about the eyes, never pitch/roll.
            // Auto-aim runs after the user's turn so a manual turn pauses it in the same frame;
            // both rotate the root before the walk basis is rebuilt.
            if (dt > 0f)
            {
                ApplyTurn(dt);
                ApplyAutoAim(dt);
            }

            Vector3 forward = _headCamera.forward;
            forward.y = 0f;
            if (forward.sqrMagnitude < MinForwardLengthSqr)
            {
                // Looking straight up/down: yaw-only fallback keeps the walk direction stable.
                forward = Quaternion.Euler(0f, _headCamera.eulerAngles.y, 0f) * Vector3.forward;
            }
            else
            {
                forward.Normalize();
            }

            Vector3 right = Vector3.Cross(Vector3.up, forward);

            float strafe = move.x;
            float advance = move.y;

            float speed = _moveSpeed;
#if UNITY_EDITOR
            if (Input.GetKey(KeyCode.LeftShift)) speed *= EditorSprintMultiplier;
#endif

            Vector3 desired = (right * strafe + forward * advance) * speed;

            if (_allowVertical)
            {
                // The HUD hold rides the same axis as the stick/keys, so one path owns the
                // damper, the profile clamp and the world floor for every free/follow profile.
#if UNITY_EDITOR
                // Vertical fine control only; the walk sprint above is unchanged. Shift wins if
                // both modifiers are held, so the fast path is never silently throttled.
                if (Input.GetKey(KeyCode.LeftShift)) elevate *= EditorSprintMultiplier;
                else if (Input.GetKey(KeyCode.LeftControl)) elevate *= EditorPrecisionMultiplier;
#endif
                desired += Vector3.up * (elevate * _verticalSpeed);
            }

            _velocity = Vector3.SmoothDamp(_velocity, desired, ref _velocityDerivative, SmoothTime);

            if (dt <= 0f) return;

            _manualOffset += _velocity * dt;
            _manualOffset = ClampOffset(_manualOffset);

            if (IsFollowing) UpdateFollow(dt);
            else ApplyOffset();
        }

        /// <summary>
        /// Reads TurnAxis, damps it into a yaw rate and applies the frame's yaw step. With
        /// allowYaw = false the input reads as 0 and the residual rate decays to rest; the
        /// current heading is kept (never snapped back). AddYawDegrees bypasses this entirely.
        /// </summary>
        void ApplyTurn(float dt)
        {
            float axis = 0f;
            if (_allowTurn && _input != null)
            {
                axis = _input.TurnAxis;
                if (float.IsNaN(axis) || float.IsInfinity(axis)) axis = 0f;
                axis = Mathf.Clamp(axis, -1f, 1f);
            }

            float targetSpeed = axis * _turnSpeedDegPerSec;
            _turnVelocity = Mathf.SmoothDamp(_turnVelocity, targetSpeed, ref _turnVelocityDerivative,
                                             TurnSmoothTime, Mathf.Infinity, dt);

            if (Mathf.Abs(_turnVelocity) < TurnSpeedEpsilon) return;
            // A live axis means the player is steering: mark the turn manual so auto-aim yields.
            // The residual rate after release decays through the non-manual path.
            ApplyYaw(_turnVelocity * dt, Mathf.Abs(axis) > TurnSpeedEpsilon);
        }

        /// <summary>
        /// Damped horizontal auto-aim. While paused by a manual turn it applies nothing (and
        /// resets its rate, so the resume is smooth). The absolute gaze yaw is damped toward the
        /// absolute aim yaw every frame, which trails a moving target smoothly instead of
        /// oscillating around it; the yaw is never pitched or rolled.
        /// </summary>
        void ApplyAutoAim(float dt)
        {
            if (!_autoAimActive) return;
            if (Time.time < _autoAimPauseUntil)
            {
                _autoAimYawVelocity = 0f;
                return;
            }
            if (_headCamera == null || _locomotionRoot == null) return;

            Vector3 toTarget = _autoAimTarget - _headCamera.position;
            toTarget.y = 0f;

            Vector3 forward = _headCamera.forward;
            forward.y = 0f;

            if (toTarget.sqrMagnitude < MinForwardLengthSqr) return;
            if (forward.sqrMagnitude < MinForwardLengthSqr) return;

            float remaining = Vector3.SignedAngle(forward, toTarget, Vector3.up);
            if (float.IsNaN(remaining) || float.IsInfinity(remaining)) return;

            if (Mathf.Abs(remaining) < MinYawStepDeg)
            {
                _autoAimYawVelocity = 0f;
                return;
            }

            // Damp the ABSOLUTE gaze yaw toward the absolute aim yaw (current + remaining).
            // Feeding SmoothDampAngle a constant 0 instead would re-seed the damper every frame
            // and oscillate on a fast-moving target; the absolute form is a proper critically
            // damped follower. DeltaAngle then gives this frame's yaw step.
            float currentYaw = Mathf.Atan2(forward.x, forward.z) * Mathf.Rad2Deg;
            float aimYaw = currentYaw + remaining;
            float dampedYaw = Mathf.SmoothDampAngle(currentYaw, aimYaw, ref _autoAimYawVelocity,
                                                    _autoAimSmoothTime, Mathf.Infinity, dt);
            float step = Mathf.DeltaAngle(currentYaw, dampedYaw);
            if (Mathf.Abs(step) < MinYawStepDeg) return;
            ApplyYaw(step, false);
        }

        void ClearAutoAim()
        {
            _autoAimActive = false;
            _autoAimTarget = Vector3.zero;
            _autoAimSmoothTime = DefaultFollowSmoothTime;
            _autoAimYawVelocity = 0f;
            _autoAimPauseUntil = 0f;
        }

        /// <summary>
        /// The one place the rig is rotated. Yaw around world up only, pivoting on the eyes:
        /// the head's world position is unchanged, the whole subtree (and therefore the view)
        /// turns in place. Rotating the root is enough because the rig's local pose belongs to
        /// head tracking; nothing here writes the head's local transform.
        /// </summary>
        void RotateYawAroundHead(float deltaDeg, bool hardSnap = false)
        {
            if (_locomotionRoot == null || _headCamera == null) return;
            if (float.IsNaN(deltaDeg) || float.IsInfinity(deltaDeg)) return;

            Quaternion q = Quaternion.Euler(0f, deltaDeg, 0f);
            Vector3 pivot = _headCamera.position;
            Vector3 rp = _locomotionRoot.position;
            _locomotionRoot.position = pivot + q * (rp - pivot);
            _locomotionRoot.rotation = q * _locomotionRoot.rotation;

            // Following: UpdateFollow owns root.position (translation only) and recomputes its
            // target from the live head delta, so the rotated POSE is already consistent. The
            // damper state, however, is a world velocity captured before the turn; if it is left
            // alone the next SmoothDamp step carries the head sideways, away from the pose that
            // was just aligned (the rotation-pivot vs follow bug). Rotate the state with the same
            // quaternion so the chase keeps its speed in the new facing; an instant snap (beat
            // cut / zoom landing) drops it instead, because any residual velocity would visibly
            // pull the head for a frame.
            if (IsFollowing)
            {
                if (hardSnap)
                {
                    _followVelocity = Vector3.zero;
                    _followAppliedVelocity = Vector3.zero;
                }
                else
                {
                    _followVelocity = q * _followVelocity;
                    _followAppliedVelocity = q * _followAppliedVelocity;
                }
                return;
            }

            // Classic rotates the broadcast tripod, not the free pose: rotating _manualOffset /
            // _baseWorldPosition here would rebase the player's free view onto the tripod and
            // corrupt Free mode when the toggle leaves Classic. Classic only spins the root.
            if (_classicActive) return;

            // Corner orbit: the driver owns root translation from the live head delta, and its
            // global base lives in dedicated fields (_orbitBasePosition). Rebasing
            // _baseWorldPosition here would move the pose StopOrbit(false)/ResetOffset go back to.
            if (IsOrbiting || _orbitReturnActive) return;

            // Free mode: ApplyOffset() writes base + manual, so both have to turn with the rig or
            // the next frame would yank the root back to the pre-turn base and throw the head
            // sideways. Rotating them about the same pivot keeps base + manual == the pose above,
            // and keeps the walk radius (measured from base) unchanged.
            _manualOffset = q * _manualOffset;
            _velocity = q * _velocity;
            _baseWorldPosition = _locomotionRoot.position - _manualOffset;
        }

        /// <summary>
        /// Follow loop. Head tracking writes the rig's local pose between the root and the camera,
        /// so the root target must subtract that head delta: the HEAD lands on
        /// target + offset (+ manual), not the root. Translation only; rotation is never touched.
        /// </summary>
        void UpdateFollow(float dt)
        {
            Vector3 current = _locomotionRoot.position;
            Vector3 headDelta = _headCamera.position - current;
            Vector3 rootTarget = _followTarget + _followCameraOffset - headDelta + _manualOffset;

            // World floor: raise the TARGET (not the applied pose) so the damper still eases the
            // move and the floor never fights the SmoothDamp velocity directly (no jitter).
            if (_worldFloorY.HasValue)
            {
                float minRootY = _worldFloorY.Value - headDelta.y;
                if (rootTarget.y < minRootY) rootTarget.y = minRootY;
            }

            // SmoothDamp proposes the motion (natural ease-in/out); we then cap how fast the
            // velocity may change so a sudden retarget never starts/stops with a jolt.
            Vector3 smoothPos = Vector3.SmoothDamp(current, rootTarget, ref _followVelocity,
                                                   _followSmoothTime, Mathf.Infinity, dt);
            Vector3 desiredVelocity = (smoothPos - current) / dt;

            // The acceleration cap scales with the requested speed. At tabletop scale (Overview
            // focus) it stays at the gentle 6 m/s²; during the 1:1 theater chase the target
            // legitimately travels tens of m/s, where a fixed cap would leave the camera
            // hundreds of metres behind instead of following.
            float speed = Mathf.Max(desiredVelocity.magnitude, _followAppliedVelocity.magnitude);
            float maxDeltaV = Mathf.Max(FollowMaxAcceleration, speed * FollowAccelerationPerSpeed) * dt;
            Vector3 applied = Vector3.MoveTowards(_followAppliedVelocity, desiredVelocity, maxDeltaV);
            applied = Vector3.ClampMagnitude(applied, MaxFollowMoveSpeed);

            _followAppliedVelocity = applied;
            _followVelocity = applied;   // keep the damper state in sync with what was applied
            Vector3 nextPos = current + applied * dt;
            if (IsFinite(nextPos)) _locomotionRoot.position = nextPos;
        }

        /// <summary>
        /// One orbit frame: monotonically contract polar (radius, height) toward the target
        /// orbit circle around _orbitFocus, then smoothly rotate azimuth when the user's head
        /// is relatively steady. Stateless polar Lerp guarantees it can never overshoot or fly away.
        /// </summary>
        void UpdateOrbit(float dt)
        {
            if (_locomotionRoot == null || _headCamera == null) return;
            if (dt <= 0f) return;

            float headLocalYaw = _headCamera.localEulerAngles.y;
            float rawHeadYawSpeed = 0f;
            if (_hasPrevHeadLocalYaw)
                rawHeadYawSpeed = Mathf.Abs(Mathf.DeltaAngle(_prevHeadLocalYaw, headLocalYaw)) / Mathf.Max(dt, 1e-4f);
            _prevHeadLocalYaw = headLocalYaw;
            _hasPrevHeadLocalYaw = true;
            _smoothedHeadYawSpeed = Mathf.Lerp(_smoothedHeadYawSpeed, rawHeadYawSpeed, 1f - Mathf.Exp(-8f * dt));

            float k = 1f - Mathf.Exp(-4.5f * dt);
            _orbitCurrentRadius = Mathf.Lerp(_orbitCurrentRadius, _orbitRadius, k);
            _orbitCurrentHeight = Mathf.Lerp(_orbitCurrentHeight, _orbitHeightOffset, k);

            float dAz = 0f;
            bool convergedToOrbit = Mathf.Abs(_orbitCurrentRadius - _orbitRadius) < 0.25f;
            if (convergedToOrbit && _smoothedHeadYawSpeed < OrbitHeadTurnPauseDegPerSec && _orbitAngularSpeedDeg > 0f)
            {
                dAz = _orbitAngularSpeedDeg * dt;
                _orbitAzimuthDeg = Mathf.Repeat(_orbitAzimuthDeg + dAz, 360f);
            }

            float azRad = _orbitAzimuthDeg * Mathf.Deg2Rad;
            Vector3 targetHead = _orbitFocus + new Vector3(
                Mathf.Sin(azRad) * _orbitCurrentRadius,
                _orbitCurrentHeight,
                Mathf.Cos(azRad) * _orbitCurrentRadius);

            if (_worldFloorY.HasValue && targetHead.y < _worldFloorY.Value)
                targetHead.y = _worldFloorY.Value;

            Vector3 headLocalWorldDelta = _headCamera.position - _locomotionRoot.position;
            Vector3 nextRoot = targetHead - headLocalWorldDelta;
            if (IsFinite(nextRoot)) _locomotionRoot.position = nextRoot;

            if (Mathf.Abs(dAz) >= MinYawStepDeg)
                RotateYawAroundHead(dAz);
        }

        /// <summary>
        /// "Return to global view" frame: ease the root position toward _orbitBasePosition and its
        /// yaw (around the eyes only) back to _orbitBaseRotation. SmoothDamp/SmoothDampAngle only
        /// approach their target asymptotically, so the phase ends with an exact snap once the
        /// residual is visually zero (~2 mm / ~0.05°). Any real input cancels the phase in
        /// LateUpdate before this runs.
        /// </summary>
        void UpdateOrbitReturn(float dt)
        {
            if (_locomotionRoot == null || _headCamera == null)
            {
                _orbitReturnActive = false;
                return;
            }

            if (dt > 0f)
            {
                _locomotionRoot.position = Vector3.SmoothDamp(_locomotionRoot.position,
                                                              _orbitBasePosition,
                                                              ref _orbitReturnPositionVelocity,
                                                              OrbitReturnSmoothTime,
                                                              Mathf.Infinity, dt);

                // Damp the REMAINING yaw error toward 0 (absolute form), then apply that step
                // around the eye. The delta is reduced to its yaw component, so any residual
                // tracked pitch/roll on the root quaternion is ignored, never reintroduced.
                float yawError = YawOfRotation(_locomotionRoot.rotation, _orbitBaseRotation);
                float dampedYawError = Mathf.SmoothDampAngle(0f, yawError, ref _orbitReturnYawVelocity,
                                                             OrbitReturnYawSmoothTime,
                                                             Mathf.Infinity, dt);
                float step = Mathf.DeltaAngle(0f, dampedYawError);
                if (Mathf.Abs(step) >= MinYawStepDeg) RotateYawAroundHead(step);
            }
            ClampOverviewRootEnvelope();

            float positionErrorSqr = (_locomotionRoot.position - _orbitBasePosition).sqrMagnitude;
            float yawRemaining = Mathf.Abs(YawOfRotation(_locomotionRoot.rotation, _orbitBaseRotation));

            if (positionErrorSqr > OrbitReturnPositionEpsilon * OrbitReturnPositionEpsilon) return;
            if (yawRemaining > OrbitReturnYawEpsilon) return;

            // Snap exactly: a millimetre of residual would keep the phase (and the damper) alive
            // forever and read as drift after a recenter. The saved pose is the pre-orbit pose,
            // so restoring it wholesale cannot introduce pitch/roll.
            _locomotionRoot.position = _orbitBasePosition;
            _locomotionRoot.rotation = _orbitBaseRotation;

            // Hand the landed pose to free roam as the new base (identity ApplyOffset next frame),
            // and end the corner session: the next StartOrbit captures a fresh return target.
            _baseWorldPosition = _orbitBasePosition;
            _manualOffset = Vector3.zero;
            _orbitBaseValid = false;

            _orbitReturnPositionVelocity = Vector3.zero;
            _orbitReturnYawVelocity = 0f;
            _orbitReturnActive = false;
            IsOrbiting = false;
        }

        /// <summary>Signed yaw (deg, around world up) of the rotation that takes "from" to "to".
        /// Non-yaw content of the difference is discarded; a degenerate (vertical) difference
        /// reads as 0°.</summary>
        static float YawOfRotation(Quaternion from, Quaternion to)
        {
            Quaternion delta = to * Quaternion.Inverse(from);
            Vector3 f = delta * Vector3.forward;
            f.y = 0f;
            if (f.sqrMagnitude < MinForwardLengthSqr) return 0f;
            return Vector3.SignedAngle(Vector3.forward, f, Vector3.up);
        }

        /// <summary>Cuts the orbit driver and any running return without moving the root. The
        /// saved base position/rotation are kept: ResetOffset and a pending "return to global
        /// view" contract still read them.</summary>
        void ClearOrbitState()
        {
            IsOrbiting = false;
            _orbitReturnActive = false;
            _orbitPositionVelocity = Vector3.zero;
            _orbitReturnPositionVelocity = Vector3.zero;
            _orbitReturnYawVelocity = 0f;
            _hasPrevHeadLocalYaw = false;
        }

        /// <summary>Input that means "the player wants the camera back": any walk, vertical or turn
        /// axis. Thresholds mirror the existing dead zones so a resting stick (small drift) cannot
        /// cancel the mode. NaN comparisons are false, so a broken axis read is ignored.</summary>
        bool HasUserOrbitInput()
        {
            if (_input == null) return false;
            if (_input.MoveAxis.sqrMagnitude > OrbitInputMoveThresholdSqr) return true;
            if (Mathf.Abs(_input.ElevateAxis) > OrbitInputAxisThreshold) return true;
            if (Mathf.Abs(_input.TurnAxis) > OrbitInputAxisThreshold) return true;
            return false;
        }

        Vector3 ClampOffset(Vector3 offset)
        {
            Vector3 flat = new Vector3(offset.x, 0f, offset.z);
            if (_maxRadius <= 0f)
            {
                flat = Vector3.zero;
                _velocity.x = 0f;
                _velocity.z = 0f;
            }
            else if (flat.sqrMagnitude > _maxRadius * _maxRadius)
            {
                Vector3 normal = flat.normalized;
                flat = normal * _maxRadius;
                // Kill the outward velocity only; tangential sliding along the circle remains smooth.
                float outward = Vector3.Dot(_velocity, normal);
                if (outward > 0f) _velocity -= normal * outward;
            }

            offset.x = flat.x;
            offset.z = flat.z;

            if (_allowVertical)
            {
                float minY = _minVerticalOffset;
                float maxY = _maxVerticalOffset;

                float floorOffsetY = GetWorldFloorOffsetY();
                if (floorOffsetY > minY) minY = floorOffsetY;   // floor is stricter than the profile
                if (minY > maxY) maxY = minY;                   // a floor above the ceiling wins

                if (offset.y > maxY)
                {
                    offset.y = maxY;
                    if (_velocity.y > 0f) _velocity.y = 0f;
                }
                else if (offset.y < minY)
                {
                    offset.y = minY;
                    if (_velocity.y < 0f) _velocity.y = 0f;
                }
            }
            else
            {
                offset.y = 0f;
                _velocity.y = 0f;
            }

            return offset;
        }

        /// <summary>
        /// Lowest offset.y that keeps the HEAD at/above _worldFloorY in free mode:
        /// baseY + offset.y + headLocalY >= floor, with headLocalY = head.y - root.y (invariant
        /// under root translation). -Infinity while following: UpdateFollow clamps its own target.
        /// </summary>
        float GetWorldFloorOffsetY()
        {
            if (IsFollowing || !_worldFloorY.HasValue || _headCamera == null || _locomotionRoot == null)
                return float.NegativeInfinity;

            float headLocalY = _headCamera.position.y - _locomotionRoot.position.y;
            return _worldFloorY.Value - _baseWorldPosition.y - headLocalY;
        }

        void ApplyOffset()
        {
            if (_locomotionRoot == null) return;
            // The follow pose is driven from the live head delta in UpdateFollow; forcing the
            // free pose here would pop the player out of focus (e.g. via SetProfile/ResetOffset).
            if (IsFollowing) return;
            // Classic drives the root from _classicHeadPosition every frame; a profile/floor/
            // recenter call must not snap the rig back to the free base underneath it.
            if (_classicActive) return;
            // Corner orbit / return own the root through their own damper; a profile/floor call
            // must not snap the rig back to the free base underneath them either.
            if (IsOrbiting || _orbitReturnActive) return;
            _locomotionRoot.position = _baseWorldPosition + _manualOffset;
            ClampOverviewRootEnvelope();
        }

        void ClampOverviewRootEnvelope()
        {
            if (_locomotionRoot == null) return;
            if (_maxRadius > 5f || IsFollowing || _classicActive) return;
            float cap = Mathf.Max(8.0f, _maxRadius + 1.5f);
            Vector3 delta = _locomotionRoot.position - _initialRootWorldPosition;
            if (delta.magnitude > cap)
            {
                _locomotionRoot.position = _initialRootWorldPosition + delta.normalized * cap;
                _orbitPositionVelocity = Vector3.zero;
                _orbitReturnPositionVelocity = Vector3.zero;
                _velocity = Vector3.zero;
            }
        }

        static bool IsFinite(Vector3 v)
        {
            return !float.IsNaN(v.x) && !float.IsInfinity(v.x)
                && !float.IsNaN(v.y) && !float.IsInfinity(v.y)
                && !float.IsNaN(v.z) && !float.IsInfinity(v.z);
        }

        /// <summary>
        /// Close-up focus needs a 0.03 m near plane (the sand table is examined from a few
        /// centimetres); anything larger slices the diorama open. Falls back to Camera.main when
        /// the head transform carries no Camera. Logs whether it changed the value or not.
        /// </summary>
        void EnsureNearClip()
        {
            Camera headCam = _headCamera != null ? _headCamera.GetComponent<Camera>() : null;
            if (headCam == null) headCam = Camera.main;

            if (headCam == null)
            {
                Debug.LogWarning("[GhostLap] CameraLocomotion: no Camera found — near clip left unchanged.", this);
                return;
            }

            if (headCam.nearClipPlane > PreferredNearClipPlane)
            {
                float previous = headCam.nearClipPlane;
                headCam.nearClipPlane = PreferredNearClipPlane;
                Debug.Log("[GhostLap] CameraLocomotion: near clip " + previous.ToString("0.###")
                          + " -> " + PreferredNearClipPlane.ToString("0.###") + " (close-up diorama).", this);
            }
            else
            {
                Debug.Log("[GhostLap] CameraLocomotion: near clip already " + headCam.nearClipPlane.ToString("0.###")
                          + " (<= " + PreferredNearClipPlane.ToString("0.###") + ").", this);
            }
        }

        /// <summary>
        /// Enforces 3DoF (rotation-only) head tracking on Rokid Android builds so device head pose
        /// never injects positional drift into the rig. Runs from Init and LateUpdate until the
        /// tracked pose driver is present and locked.
        /// </summary>
        void EnsureDeviceRotationOnlyTracking()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            if (_cachedRig == null && _headCamera != null)
                _cachedRig = _headCamera.GetComponent<RKCameraRig>();
            if (_cachedRig == null && _rigRoot != null && _rigRoot != _headCamera)
                _cachedRig = _rigRoot.GetComponent<RKCameraRig>();

            if (_cachedRig != null && _cachedRig.headTrackingType != RKCameraRig.HeadTrackingType.RotationOnly)
                _cachedRig.headTrackingType = RKCameraRig.HeadTrackingType.RotationOnly;

            if (_cachedDriver == null && _headCamera != null)
                _cachedDriver = _headCamera.GetComponent("RokidTrackedPoseDriver");
            if (_cachedDriver == null && _rigRoot != null && _rigRoot != _headCamera)
                _cachedDriver = _rigRoot.GetComponent("RokidTrackedPoseDriver");

            if (_cachedDriver != null)
            {
                if (_cachedTrackingTypeProp == null)
                {
                    _cachedTrackingTypeProp = _cachedDriver.GetType().GetProperty("trackingType");
                    if (_cachedTrackingTypeProp != null)
                        _cachedRotationOnlyEnum = System.Enum.ToObject(_cachedTrackingTypeProp.PropertyType, 1);
                }
                if (_cachedTrackingTypeProp != null && _cachedTrackingTypeProp.CanWrite && _cachedRotationOnlyEnum != null)
                    _cachedTrackingTypeProp.SetValue(_cachedDriver, _cachedRotationOnlyEnum, null);

                if (_headCamera != null && (!_androidLocalPosAligned || _headCamera.localPosition.sqrMagnitude > 1e-6f))
                {
                    _headCamera.localPosition = Vector3.zero;
                    _androidLocalPosAligned = true;
                }
            }
#endif
        }

#if UNITY_EDITOR
        /// <summary>
        /// RKCameraSetting auto-adds SimpleCameraController in the editor; it writes the camera's
        /// absolute world pose every frame (WASD/QE + right-mouse look), which would cancel the parent
        /// offset and double-handle our keys. Disable it once, editor-only; device builds never add it.
        /// </summary>
        void SuppressLegacyPreviewController()
        {
            if (_legacyPreviewSuppressed) return;

            SimpleCameraController legacy = _headCamera != null ? _headCamera.GetComponent<SimpleCameraController>() : null;
            if (legacy == null && _rigRoot != null && _rigRoot != _headCamera)
                legacy = _rigRoot.GetComponent<SimpleCameraController>();

            if (legacy == null) return;

            legacy.enabled = false;
            _legacyPreviewSuppressed = true;
            Debug.Log("[GhostLap] CameraLocomotion: disabled SDK SimpleCameraController in the editor (it writes the camera pose every frame and would cancel locomotion).", this);
        }
#endif
    }
}
