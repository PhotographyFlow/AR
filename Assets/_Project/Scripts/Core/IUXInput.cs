using UnityEngine;

namespace GhostLap
{
    /// <summary>Device-agnostic interaction input. Implementations: EditorInput (PC preview), RokidInput (Station 2 controller).</summary>
    public interface IUXInput
    {
        /// <summary>True on the frame the trigger/select was pressed.</summary>
        bool SelectPressed { get; }
        /// <summary>True on the frame back (B) was pressed.</summary>
        bool BackPressed { get; }
        /// <summary>True on the frame the touchpad/click confirm was pressed.</summary>
        bool ConfirmPressed { get; }
        /// <summary>Swipe delta this frame in "UI pixels" (touchpad or mouse drag).</summary>
        Vector2 DragDelta { get; }
        /// <summary>Vertical swipe this frame, normalized so +1 ≈ one full screen height upward.
        /// Used to pull the diorama closer / push it away on 3DoF hardware.</summary>
        float PullDelta { get; }
        /// <summary>Locomotion stick: x = strafe left(-1)/right(+1), y = back(-1)/forward(+1). Both axes in [-1,1].
        /// Swipes are NOT movement (they stay on DragDelta/PullDelta).</summary>
        Vector2 MoveAxis { get; }
        /// <summary>Vertical locomotion in [-1,1]: +1 up, -1 down. Returns 0 when the hardware has no mapping.</summary>
        float ElevateAxis { get; }
        /// <summary>Horizontal turn input in [-1,1]. +1 = turn right / clockwise yaw, -1 = left.</summary>
        float TurnAxis { get; }
        /// <summary>Primary selection ray (controller ray; head-forward fallback).</summary>
        Ray GetRay();
        /// <summary>Raised when the user asks to recenter (double-click back etc.).</summary>
        bool RecenterPressed { get; }
    }
}
