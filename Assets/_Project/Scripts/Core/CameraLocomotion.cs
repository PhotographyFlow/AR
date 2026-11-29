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
        const float MinForwardLengthSqr = 1e-8f;   // (1e-4)^2, per the degenerate-look contract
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

        Vector3 _offset;
        Vector3 _velocity;            // smoothed world velocity, m/s
        Vector3 _velocityDerivative;  // SmoothDamp state for _velocity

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

            // Already wrapped this rig: keep the existing root, just refresh the references.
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
            _offset = Vector3.zero;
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
                _offset.y = 0f;
                _velocity.y = 0f;
                _velocityDerivative.y = 0f;
            }

            _offset = ClampOffset(_offset);
            ApplyOffset();
        }

        /// <summary>Instantly return to the base viewpoint (used by Recenter).</summary>
        public void ResetOffset()
        {
            _offset = Vector3.zero;
            _velocity = Vector3.zero;
            _velocityDerivative = Vector3.zero;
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

            _offset += _velocity * Time.deltaTime;
            _offset = ClampOffset(_offset);
            ApplyOffset();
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
            _locomotionRoot.position = _baseWorldPosition + _offset;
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
