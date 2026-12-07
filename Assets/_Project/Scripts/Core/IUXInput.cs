using UnityEngine;

namespace GhostLap
{
    /// <summary>Device-agnostic interaction input. Implementations: EditorInput (PC preview), RokidInput (Station 1/2, phone and OpenXR controller).</summary>
    public interface IUXInput
    {
        /// <summary>True on the frame the trigger/select was pressed (key down, OpenXR select, or a one-frame touch tap).</summary>
        bool SelectPressed { get; }
        /// <summary>True while a select press is physically held (for press-and-hold HUD buttons).</summary>
        bool SelectHeld { get; }
        /// <summary>True on the frame back (B) was pressed.</summary>
        bool BackPressed { get; }
        /// <summary>True on the frame the touchpad/click confirm was pressed.</summary>
        bool ConfirmPressed { get; }
        /// <summary>Swipe delta this frame in "UI pixels" (touchpad or mouse drag).</summary>
        Vector2 DragDelta { get; }
        /// <summary>Vertical swipe this frame, normalized so +1 ≈ one full screen height upward.
        /// Kept for compatibility; the Overview sand-table pull has been retired in Sprint 9.</summary>
        float PullDelta { get; }
        /// <summary>Locomotion stick: x = strafe left(-1)/right(+1), y = back(-1)/forward(+1). Both axes in [-1,1].
        /// The D-pad up/down and the touchpad vertical swipe also feed y; left/right feed TurnAxis.</summary>
        Vector2 MoveAxis { get; }
        /// <summary>Vertical locomotion in [-1,1]: +1 up, -1 down. Returns 0 when the hardware has no mapping.</summary>
        float ElevateAxis { get; }
        /// <summary>Horizontal turn input in [-1,1]. +1 = turn right / clockwise yaw, -1 = left.
        /// D-pad left/right, touchpad horizontal swipe and the right stick all feed this.</summary>
        float TurnAxis { get; }
        /// <summary>World-space interactive ray. Controller/phone 3DoF first, then a smooth head-gaze
        /// fallback; EditorInput returns the mouse screen ray. RaySelector must use this, not GetRay().</summary>
        Ray PointerRay { get; }
        /// <summary>True while a real controller/phone 3DoF pose is driving PointerRay (not the fallback).
        /// RaySelector shows the laser beam only in this mode.</summary>
        bool HasControllerPointer { get; }
        /// <summary>Legacy alias for PointerRay; kept for compatibility.</summary>
        Ray GetRay();
        /// <summary>Raised when the user asks to recenter (double-click back etc.).</summary>
        bool RecenterPressed { get; }
        /// <summary>Give the input layer the tracked head and the CameraLocomotion wrapper, so a
        /// controller pose can be composed with the in-place locomotion yaw and anchored to the hand.</summary>
        void SetLocomotionReference(Transform headCamera, Transform locomotionRoot);
        /// <summary>Recenter: zero the controller yaw against the current head forward.</summary>
        void ResetPointerZero();
    }
}
