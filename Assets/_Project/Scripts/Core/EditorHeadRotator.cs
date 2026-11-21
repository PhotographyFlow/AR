using UnityEngine;

namespace GhostLap
{
    /// <summary>PC-preview head controller: hold LeftAlt + move mouse to rotate (3DoF simulation). No-op on device.</summary>
    public class EditorHeadRotator : MonoBehaviour
    {
        float yaw, pitch;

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
