using UnityEngine;
#if UNITY_EDITOR
using Rokid.UXR.Utility;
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
        public const float MinVerticalOffset = -0.6f;
        public const float MaxVerticalOffset = 1.5f;

        const float SmoothTime = 0.18f;
        const float DefaultFollowSmoothTime = 0.25f;
        const float MinFollowSmoothTime = 0.05f;
        const float MaxFollowSmoothTime = 2f;
        const float FollowMaxAcceleration = 6f;        // m/s² at tabletop scale — gentle start/stop
        const float FollowAccelerationPerSpeed = 3f;   // 1/s — lets a fast (1:1 theater) target be tracked
        const float MinForwardLengthSqr = 1e-8f;    // (1e-4)^2, per the degenerate-look contract
        const float EditorSprintMultiplier = 1.8f;

        IUXInput _input;
        Transform _headCamera;
        Transform _rigRoot;
        Transform _locomotionRoot;
        Vector3 _baseWorldPosition;
        bool _ready;

        float _moveSpeed = 0.85f;
        float _verticalSpeed = 0.5f;
        float _maxRadius = 2.5f;
        bool _allowVertical = true;

        // Player-driven offset. In free mode it is relative to _baseWorldPosition; while
        // following it is an additional relative offset on top of the follow target.
        Vector3 _manualOffset;
        Vector3 _velocity;            // smoothed input velocity, m/s
        Vector3 _velocityDerivative;  // SmoothDamp state for _velocity

        // ---- Follow target (point-select focus) ----
        Vector3 _followTarget;              // world anchor (e.g. a beacon)
        Vector3 _followCameraOffset;        // desired head offset from the anchor, world space
        float _followSmoothTime = DefaultFollowSmoothTime;
        Vector3 _followVelocity;            // damper state for the root position
        Vector3 _followAppliedVelocity;     // velocity actually applied last frame (accel cap)
        Vector3 _freeBaseBeforeFollow;      // free-mode base saved on entering follow

        /// <summary>True between a successful SetFollowWorldTarget and ClearFollowTarget.</summary>
        public bool IsFollowing { get; private set; }

#if UNITY_EDITOR
        bool _legacyPreviewSuppressed;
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

            if (input == null || headCamera == null || rigRoot == null)
            {
                Debug.LogWarning("[GhostLap] CameraLocomotion.Init: input/headCamera/rigRoot is null — locomotion disabled.", this);
                return;
            }

            // Already wrapped this rig: keep the existing root (and an active follow) alive,
            // just refresh the references.
            if (_locomotionRoot != null && _rigRoot == rigRoot)
            {
                _ready = true;
                ApplyOffset();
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
            _manualOffset = Vector3.zero;
            _velocity = Vector3.zero;
            _velocityDerivative = Vector3.zero;
            _ready = true;
            ApplyOffset();

#if UNITY_EDITOR
            SuppressLegacyPreviewController();
#endif
        }

        /// <summary>Per-mode movement envelope. Shrinking maxRadius clamps the current offset in place.</summary>
        public void SetProfile(float moveSpeed, float verticalSpeed, float maxRadius, bool allowVertical)
        {
            _moveSpeed = Mathf.Max(0f, moveSpeed);
            _verticalSpeed = Mathf.Max(0f, verticalSpeed);
            _maxRadius = Mathf.Max(0f, maxRadius);
            _allowVertical = allowVertical;

            if (!allowVertical)
            {
                _manualOffset.y = 0f;
                _velocity.y = 0f;
                _velocityDerivative.y = 0f;
            }

            _manualOffset = ClampOffset(_manualOffset);
            ApplyOffset();
        }

        /// <summary>Instantly return to the base viewpoint (used by Recenter). A follow target is
        /// NOT cancelled: only the additive manual offset is cleared, the focus keep re-centring.</summary>
        public void ResetOffset()
        {
            _manualOffset = Vector3.zero;
            _velocity = Vector3.zero;
            _velocityDerivative = Vector3.zero;
            ApplyOffset();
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
        }

        /// <summary>
        /// Stop following. keepCurrentPosition = true turns the current root position into the new
        /// free base (no pop); false returns to the free base saved when the follow started.
        /// Follow state and velocities are cleared either way.
        /// </summary>
        public void ClearFollowTarget(bool keepCurrentPosition = false)
        {
            if (!IsFollowing)
            {
                _followVelocity = Vector3.zero;
                _followAppliedVelocity = Vector3.zero;
                return;
            }

            IsFollowing = false;
            _followVelocity = Vector3.zero;
            _followAppliedVelocity = Vector3.zero;
            _velocity = Vector3.zero;
            _velocityDerivative = Vector3.zero;
            _manualOffset = Vector3.zero;

            _baseWorldPosition = keepCurrentPosition && _locomotionRoot != null
                ? _locomotionRoot.position
                : _freeBaseBeforeFollow;

            ApplyOffset();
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

#if UNITY_EDITOR
            SuppressLegacyPreviewController();
#endif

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

            Vector2 move = _input.MoveAxis;
            float strafe = Mathf.Clamp(move.x, -1f, 1f);
            float advance = Mathf.Clamp(move.y, -1f, 1f);

            float speed = _moveSpeed;
#if UNITY_EDITOR
            if (Input.GetKey(KeyCode.LeftShift)) speed *= EditorSprintMultiplier;
#endif

            Vector3 desired = (right * strafe + forward * advance) * speed;

            if (_allowVertical)
            {
                float elevate = Mathf.Clamp(_input.ElevateAxis, -1f, 1f);
                desired += Vector3.up * (elevate * _verticalSpeed);
            }

            _velocity = Vector3.SmoothDamp(_velocity, desired, ref _velocityDerivative, SmoothTime);

            float dt = Time.deltaTime;
            if (dt <= 0f) return;

            _manualOffset += _velocity * dt;
            _manualOffset = ClampOffset(_manualOffset);

            if (IsFollowing) UpdateFollow(dt);
            else ApplyOffset();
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

            _followAppliedVelocity = applied;
            _followVelocity = applied;   // keep the damper state in sync with what was applied
            _locomotionRoot.position = current + applied * dt;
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
                if (offset.y > MaxVerticalOffset)
                {
                    offset.y = MaxVerticalOffset;
                    if (_velocity.y > 0f) _velocity.y = 0f;
                }
                else if (offset.y < MinVerticalOffset)
                {
                    offset.y = MinVerticalOffset;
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

        void ApplyOffset()
        {
            if (_locomotionRoot == null) return;
            // The follow pose is driven from the live head delta in UpdateFollow; forcing the
            // free pose here would pop the player out of focus (e.g. via SetProfile/ResetOffset).
            if (IsFollowing) return;
            _locomotionRoot.position = _baseWorldPosition + _manualOffset;
        }

        static bool IsFinite(Vector3 v)
        {
            return !float.IsNaN(v.x) && !float.IsInfinity(v.x)
                && !float.IsNaN(v.y) && !float.IsInfinity(v.y)
                && !float.IsNaN(v.z) && !float.IsInfinity(v.z);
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
