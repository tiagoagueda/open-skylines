using System;

namespace OpenSkylines.Presentation.Cameras
{
    /// <summary>
    /// The player's camera settings, put in force by the settings
    /// (<c>UserSettings.Apply</c>) and read by <c>RtsCameraController</c>. They
    /// belong to the person at this machine and are not part of a save.
    /// Unity-free, so the rules are tested in .NET.
    /// </summary>
    public static class CameraPreferences
    {
        public const float MinSpeed = 0.25f;
        public const float MaxSpeed = 3f;

        static float s_PanSpeed = 1f, s_TurnSpeed = 1f, s_ZoomSpeed = 1f;

        /// <summary>Multiplies panning with the keys and the screen edges (a middle-drag keeps the ground under the pointer).</summary>
        public static float PanSpeed
        {
            get => s_PanSpeed;
            set => s_PanSpeed = ClampSpeed(value);
        }

        /// <summary>Multiplies turning and tilting, with the mouse and the keys.</summary>
        public static float TurnSpeed
        {
            get => s_TurnSpeed;
            set => s_TurnSpeed = ClampSpeed(value);
        }

        /// <summary>Multiplies how far each wheel notch (or a zoom key) zooms.</summary>
        public static float ZoomSpeed
        {
            get => s_ZoomSpeed;
            set => s_ZoomSpeed = ClampSpeed(value);
        }

        /// <summary>Whether the pointer at the screen's edge pans.</summary>
        public static bool EdgeScroll { get; set; } = true;

        /// <summary>Swaps the way a sideways right-drag turns.</summary>
        public static bool InvertTurn { get; set; }

        /// <summary>Swaps the way an up or down right-drag tilts.</summary>
        public static bool InvertTilt { get; set; }

        /// <summary>Swaps the way the wheel zooms.</summary>
        public static bool InvertZoom { get; set; }

        /// <summary>A speed within the allowed range; 1 for a value that is no number.</summary>
        public static float ClampSpeed(float speed) =>
            float.IsNaN(speed) || float.IsInfinity(speed) ? 1f : Math.Min(MaxSpeed, Math.Max(MinSpeed, speed));

        /// <summary>Degrees of yaw for a right-drag of <paramref name="pixels"/> sideways, at <paramref name="degreesPerPixel"/> normally.</summary>
        public static float DragYaw(float pixels, float degreesPerPixel) =>
            pixels * degreesPerPixel * TurnSpeed * (InvertTurn ? -1f : 1f);

        /// <summary>Degrees of tilt for a right-drag of <paramref name="pixels"/> up the screen.</summary>
        public static float DragTilt(float pixels, float degreesPerPixel) =>
            -pixels * degreesPerPixel * TurnSpeed * (InvertTilt ? -1f : 1f);

        /// <summary>The wheel's direction as the camera takes it: 1 zooms in, -1 out, 0 neither.</summary>
        public static float WheelDirection(float scroll)
        {
            float direction = scroll > 0f ? 1f : scroll < 0f ? -1f : 0f;
            return InvertZoom ? -direction : direction;
        }

        /// <summary>
        /// Whether the screen edges pan now. A scripted screenshot never
        /// edge-scrolls, whatever the setting: with the pointer outside the
        /// window the camera used to drift off its view (issue #589).
        /// </summary>
        public static bool EdgeScrollAllowed(float borderPixels, bool focused, bool photoMode, bool picking,
            bool scriptedShot, bool inEditor, bool allowedInEditor)
        {
            if (!EdgeScroll || borderPixels <= 0f || !focused || photoMode || picking || scriptedShot)
            {
                return false;
            }

            return !inEditor || allowedInEditor;
        }

        public static void Reset()
        {
            s_PanSpeed = s_TurnSpeed = s_ZoomSpeed = 1f;
            EdgeScroll = true;
            InvertTurn = InvertTilt = InvertZoom = false;
        }
    }
}
