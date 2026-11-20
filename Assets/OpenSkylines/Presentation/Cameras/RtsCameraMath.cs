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

        // Default pitch at a few distances, from street level to the region: a person's
        // view across the street, a rooftop view of a block, a city overview, a map.
        static readonly float2[] s_PitchKnots =
        {
            new float2(4f, 6f),
            new float2(60f, 28f),
            new float2(1500f, 55f),
            new float2(30_000f, 75f),
            new float2(200_000f, 85f),
        };

        /// <summary>
        /// The default pitch in degrees for a distance, interpolated in log distance between
        /// fixed views (6° at 4 m, 28° at 60 m, 55° at 1.5 km, 75° at 30 km, 85° at 200 km).
        /// </summary>
        public static float AutoPitch(float distance)
        {
            float d = math.max(distance, s_PitchKnots[0].x);
            for (int i = 1; i < s_PitchKnots.Length; i++)
            {
                if (d <= s_PitchKnots[i].x)
                {
                    float t = math.unlerp(math.log(s_PitchKnots[i - 1].x), math.log(s_PitchKnots[i].x), math.log(d));
                    // Smoothstep inside each span so the pitch has no corners as the camera zooms.
                    return math.lerp(s_PitchKnots[i - 1].y, s_PitchKnots[i].y, math.smoothstep(0f, 1f, t));
                }
            }

            return s_PitchKnots[s_PitchKnots.Length - 1].y;
        }

        /// <summary>
        /// Zooms about a point on the ground: returns the new focus so that <paramref name="anchor"/>
        /// stays under the same pixel while the distance goes from <paramref name="distance"/> to
        /// <paramref name="newDistance"/> (exact for a fixed camera angle).
        /// </summary>
        public static float3 ZoomFocusTowards(float3 focus, float3 anchor, float distance, float newDistance)
        {
            if (distance <= 0f)
            {
                return focus;
            }

            return anchor + (focus - anchor) * (newDistance / distance);
        }

        /// <summary>Where a ray meets the horizontal plane at <paramref name="height"/>; false when it points away or along it.</summary>
        public static bool RayPlane(float3 origin, float3 direction, float height, out float3 hit)
        {
            hit = default;
            if (math.abs(direction.y) < 1e-5f)
            {
                return false;
            }

            float t = (height - origin.y) / direction.y;
            if (t <= 0f)
            {
                return false;
            }

            hit = origin + direction * t;
            return true;
        }

        /// <summary>Framerate-independent smoothing factor for one frame: 0 keeps the value, 1 jumps to the target.</summary>
        public static float Damp(float sharpness, float deltaTime) =>
            sharpness > 0f ? 1f - math.exp(-sharpness * deltaTime) : 1f;

        /// <summary>Compass heading in degrees (0 = +Z, 90 = +X) of a ground direction; <paramref name="fallback"/> when it has none.</summary>
        public static float Heading(float3 forward, float fallback)
        {
            if (math.lengthsq(forward.xz) < 1e-8f)
            {
                return fallback;
            }

            return math.degrees(math.atan2(forward.x, forward.z));
        }

        /// <summary>Signed difference b - a between two angles in degrees, in (-180, 180].</summary>
        public static float DeltaAngle(float a, float b)
        {
            float d = (b - a) % 360f;
            if (d > 180f) d -= 360f;
            if (d <= -180f) d += 360f;
            return d;
        }

        /// <summary>
        /// How high above the ground the camera must stay at a distance from its focus:
        /// eye level at street level, more when far out so hills never cut the view.
        /// </summary>
        public static float GroundClearance(float distance) => math.clamp(distance * 0.04f, 1.6f, 400f);

        /// <summary>
        /// Distance that frames a target of a height: close enough that it fills a good part of
        /// the view, never closer than a car length.
        /// </summary>
        public static float FramingDistance(float height, bool building) =>
            building ? math.max(40f, height * 2.5f) : math.max(9f, height * 4f);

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
