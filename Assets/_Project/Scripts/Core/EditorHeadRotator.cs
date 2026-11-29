using UnityEngine;

namespace GhostLap
{
    /// <summary>PC-preview head controller: hold LeftAlt + move mouse to rotate (3DoF simulation). No-op on device.</summary>
    public class EditorHeadRotator : MonoBehaviour
    {
        [Tooltip("游戏开始时的朝向（度）——决定开场沙盘摆在哪个方位，仅编辑器预览用")]
        public float startYaw = 0f;
        [Tooltip("游戏开始时的俯仰（度），仅编辑器预览用——正值低头，开场俯视构图")]
        public float startPitch = 25f;

        float yaw, pitch;
        bool _lookSet;

        /// <summary>True once a mode has aimed the head (before that, Start's fields apply).</summary>
        public bool HasPreviewPose => _lookSet;
        public float PreviewPitch => pitch;

#if UNITY_EDITOR
        void Start()
        {
            if (_lookSet) return;   // a mode already aimed the head this frame
            yaw = startYaw;
            pitch = startPitch;
            transform.localRotation = Quaternion.Euler(pitch, yaw, 0f);
        }
#endif

        /// <summary>Preview-only: aim the virtual head at the content (called by the mode that
        /// just placed it, e.g. the top-down opening). Not used on device — tracking owns the pose.</summary>
        public void SetPreviewLook(float pitchDeg, float yawDeg = float.NaN)
        {
#if UNITY_EDITOR
            _lookSet = true;
            pitch = Mathf.Clamp(pitchDeg, -80f, 80f);
            if (!float.IsNaN(yawDeg)) yaw = yawDeg;
            transform.localRotation = Quaternion.Euler(pitch, yaw, 0f);
#endif
        }

#if UNITY_EDITOR
        void Update()
        {
            if (Input.GetKey(KeyCode.LeftAlt))
            {
                yaw += Input.GetAxis("Mouse X") * 2.4f;
                pitch = Mathf.Clamp(pitch - Input.GetAxis("Mouse Y") * 2.4f, -80f, 80f);
            }
            transform.localRotation = Quaternion.Euler(pitch, yaw, 0f);
        }
#endif
    }
}
