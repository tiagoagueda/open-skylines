using Unity.Mathematics;

namespace OpenSkylines.Presentation.Cameras
{
    /// <summary>
    /// Pure camera maths, kept apart from input and Transforms so it can be unit tested.
    /// The rig is a focus point on the ground, a yaw around it, and a distance;
    /// pitch follows distance so close views look across the city and far views look down.
    /// </summary>
    public static class RtsCameraMath
    {
        /// <summary>
        /// Converts a pan input (x = right, y = forward, in screen terms) to a ground-plane
        /// movement in world space for a camera with the given yaw in degrees.
        /// </summary>
        public static float3 PanToWorld(float2 input, float yawDegrees)
        {
            float yaw = math.radians(yawDegrees);
            math.sincos(yaw, out float sin, out float cos);
            float3 forward = new float3(sin, 0f, cos);
            float3 right = new float3(cos, 0f, -sin);
            return right * input.x + forward * input.y;
        }

        /// <summary>Keeps the focus point inside the square map of the given half size.</summary>
        public static float3 ClampToMap(float3 focus, float halfSize)
        {
            return new float3(
                math.clamp(focus.x, -halfSize, halfSize),
                focus.y,
                math.clamp(focus.z, -halfSize, halfSize));
        }

        /// <summary>
        /// Applies one scroll step to the distance. Zoom is multiplicative so each
        /// notch feels the same whether the camera is at 30 m or 3 km.
        /// </summary>
        public static float Zoom(float distance, float scrollSteps, float stepFactor, float minDistance, float maxDistance)
        {
            float next = distance * math.pow(stepFactor, -scrollSteps);
            return math.clamp(next, minDistance, maxDistance);
        }

        /// <summary>Pitch in degrees for a distance: low pitch when close, steep when far.</summary>
        public static float PitchForDistance(float distance, float minDistance, float maxDistance, float minPitch, float maxPitch)
        {
            float t = math.saturate(math.unlerp(math.log(minDistance), math.log(maxDistance), math.log(math.max(distance, 1e-3f))));
            return math.lerp(minPitch, maxPitch, t);
        }

        /// <summary>World position of the camera for a focus point, yaw, pitch and distance.</summary>
        public static float3 CameraPosition(float3 focus, float yawDegrees, float pitchDegrees, float distance)
        {
            quaternion rotation = CameraRotation(yawDegrees, pitchDegrees);
            float3 back = math.mul(rotation, new float3(0f, 0f, -1f));
            return focus + back * distance;
        }

        /// <summary>Rotation of a camera looking at the focus point.</summary>
        public static quaternion CameraRotation(float yawDegrees, float pitchDegrees)
        {
            // ZXY is Unity's Transform order: pitch about the local X axis, then yaw about world Y.
            return quaternion.Euler(math.radians(pitchDegrees), math.radians(yawDegrees), 0f, math.RotationOrder.ZXY);
        }

        /// <summary>
        /// Edge-scroll input for a pointer position. Returns -1..1 per axis, ramping up
        /// inside a border of the given width in pixels; zero when the pointer is off screen.
        /// </summary>
        public static float2 EdgeScroll(float2 pointer, float2 screenSize, float borderPixels)
        {
            if (borderPixels <= 0f
                || pointer.x < 0f || pointer.y < 0f
                || pointer.x > screenSize.x || pointer.y > screenSize.y)
            {
                return float2.zero;
            }

            float2 result = float2.zero;
            if (pointer.x < borderPixels) result.x = -(1f - pointer.x / borderPixels);
            else if (pointer.x > screenSize.x - borderPixels) result.x = 1f - (screenSize.x - pointer.x) / borderPixels;
            if (pointer.y < borderPixels) result.y = -(1f - pointer.y / borderPixels);
            else if (pointer.y > screenSize.y - borderPixels) result.y = 1f - (screenSize.y - pointer.y) / borderPixels;
            return result;
        }
    }
}
