using UnityEngine;

namespace GhostLap
{
    /// <summary>PC-preview head controller: hold LeftAlt + move mouse to rotate (3DoF simulation). No-op on device.</summary>
    public class EditorHeadRotator : MonoBehaviour
    {
        [Tooltip("游戏开始时的朝向（度）——决定开场沙盘摆在哪个方位，仅编辑器预览用")]
        public float startYaw = 0f;
        [Tooltip("游戏开始时的俯仰（度），仅编辑器预览用——开场是俯视构图，默认向下看")]
        public float startPitch = -30f;

        float yaw, pitch;

        void Start()
        {
            yaw = startYaw;
            pitch = startPitch;
            transform.localRotation = Quaternion.Euler(pitch, yaw, 0f);
        }

        void Update()
        {
#if UNITY_EDITOR
            if (Input.GetKey(KeyCode.LeftAlt))
            {
                yaw += Input.GetAxis("Mouse X") * 2.4f;
                pitch = Mathf.Clamp(pitch - Input.GetAxis("Mouse Y") * 2.4f, -80f, 80f);
            }
            transform.localRotation = Quaternion.Euler(pitch, yaw, 0f);
#endif
        }
    }
}
