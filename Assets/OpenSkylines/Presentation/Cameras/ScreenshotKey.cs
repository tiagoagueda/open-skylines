using OpenSkylines.Presentation.Tools;
using UnityEngine;
using UnityEngine.InputSystem;

namespace OpenSkylines.Presentation.Cameras
{
    /// <summary>The screenshot key in a city: F12, or Shift+F12 to keep the interface in the picture.</summary>
    public sealed class ScreenshotKey : MonoBehaviour
    {
        void Update()
        {
            Keyboard keyboard = ToolCoordinator.TextInputActive ? null : Keyboard.current;
            if (keyboard != null && keyboard.f12Key.wasPressedThisFrame)
            {
                Screenshots.Take(withInterface: keyboard.shiftKey.isPressed);
            }
        }
    }
}
