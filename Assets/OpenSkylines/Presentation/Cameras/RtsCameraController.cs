using OpenSkylines.Core;
using OpenSkylines.Core.Terrain;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.InputSystem;

namespace OpenSkylines.Presentation.Cameras
{
    /// <summary>
    /// City-builder camera: pan (WASD, arrows, middle-drag, screen edges), rotate
    /// (Q/E, right-drag), zoom (scroll wheel, +/-). Shift pans faster.
    /// Put it on the GameObject that holds the Camera.
    ///
    /// Bindings live in code for now; they move to an .inputactions asset with
    /// rebinding when the settings menu exists.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class RtsCameraController : MonoBehaviour
    {
        [Header("Start")]
        [SerializeField] Vector3 m_StartFocus = Vector3.zero;
        [SerializeField] float m_StartYaw = 0f;
        [SerializeField] float m_StartDistance = 600f;

        [Header("Pan")]
        [Tooltip("Pan speed as a fraction of the camera distance per second.")]
        [SerializeField] float m_PanSpeed = 1.2f;
        [SerializeField] float m_FastPanMultiplier = 3f;
        [Tooltip("Width of the edge-scroll border in pixels. 0 turns edge scrolling off.")]
        [SerializeField] float m_EdgeScrollBorder = 8f;
        [SerializeField] bool m_EdgeScrollInEditor = false;

        [Header("Rotate")]
        [SerializeField] float m_RotateKeySpeed = 90f;
        [SerializeField] float m_RotateDragSpeed = 0.25f;

        [Header("Zoom")]
        [SerializeField] float m_MinDistance = 25f;
        [SerializeField] float m_MaxDistance = 4000f;
        [Tooltip("Distance multiplier per scroll notch.")]
        [SerializeField] float m_ZoomStep = 1.15f;
        [SerializeField] float m_MinPitch = 25f;
        [SerializeField] float m_MaxPitch = 70f;

        [Header("Smoothing")]
        [Tooltip("Higher is snappier. 0 turns smoothing off.")]
        [SerializeField] float m_Sharpness = 12f;

        float3 m_TargetFocus;
        float m_TargetYaw;
        float m_TargetDistance;

        float3 m_Focus;
        float m_Yaw;
        float m_Distance;

        InputAction m_Move;
        InputAction m_Rotate;
        InputAction m_ZoomKeys;
        InputAction m_Scroll;
        InputAction m_PointerDelta;
        InputAction m_PointerPosition;
        InputAction m_DragPan;
        InputAction m_DragRotate;
        InputAction m_Fast;

        public float3 Focus => m_Focus;
        public float Yaw => m_Yaw;
        public float Distance => m_Distance;

        /// <summary>Moves the camera to look at a point, keeping yaw and distance.</summary>
        public void JumpTo(float3 focus)
        {
            m_TargetFocus = Clamp(new float3(focus.x, 0f, focus.z));
        }

        /// <summary>Jumps straight to a view, with no smoothing. For scripted views and screenshots.</summary>
        public void SetView(float3 focus, float yaw, float distance)
        {
            m_TargetFocus = m_Focus = Clamp(new float3(focus.x, 0f, focus.z));
            m_TargetYaw = m_Yaw = yaw;
            m_TargetDistance = m_Distance = math.clamp(distance, m_MinDistance, MaxDistance);
            ApplyTransform();
        }

        /// <summary>Keeps a focus point on the map: the open map's rectangle, or the default square.</summary>
        static float3 Clamp(float3 focus)
        {
            if (!MapSession.HasMap)
            {
                return RtsCameraMath.ClampToMap(focus, SimConstants.MapHalfSize);
            }

            float2 xz = MapSession.Current.Definition.Clamp(focus.xz);
            return new float3(xz.x, focus.y, xz.y);
        }

        /// <summary>How far out the camera may zoom: enough to see the whole open map.</summary>
        float MaxDistance
        {
            get
            {
                if (!MapSession.HasMap)
                {
                    return m_MaxDistance;
                }

                MapDefinition d = MapSession.Current.Definition;
                return math.clamp(math.max(d.Width, d.Length) * 0.75f, m_MaxDistance, 150_000f);
            }
        }

        void Awake()
        {
            m_TargetFocus = m_Focus = Clamp(m_StartFocus);
            m_TargetYaw = m_Yaw = m_StartYaw;
            m_TargetDistance = m_Distance = math.clamp(m_StartDistance, m_MinDistance, m_MaxDistance);
            CreateActions();
            ApplyTransform();
        }

        void OnEnable() => SetActionsEnabled(true);
        void OnDisable() => SetActionsEnabled(false);

        void OnDestroy()
        {
            m_Move?.Dispose();
            m_Rotate?.Dispose();
            m_ZoomKeys?.Dispose();
            m_Scroll?.Dispose();
            m_PointerDelta?.Dispose();
            m_PointerPosition?.Dispose();
            m_DragPan?.Dispose();
            m_DragRotate?.Dispose();
            m_Fast?.Dispose();
        }

        void CreateActions()
        {
            m_Move = new InputAction("Move", InputActionType.Value);
            m_Move.AddCompositeBinding("2DVector")
                .With("Up", "<Keyboard>/w").With("Down", "<Keyboard>/s")
                .With("Left", "<Keyboard>/a").With("Right", "<Keyboard>/d");
            m_Move.AddCompositeBinding("2DVector")
                .With("Up", "<Keyboard>/upArrow").With("Down", "<Keyboard>/downArrow")
                .With("Left", "<Keyboard>/leftArrow").With("Right", "<Keyboard>/rightArrow");

            m_Rotate = new InputAction("Rotate", InputActionType.Value);
            m_Rotate.AddCompositeBinding("1DAxis")
                .With("Negative", "<Keyboard>/q").With("Positive", "<Keyboard>/e");

            m_ZoomKeys = new InputAction("ZoomKeys", InputActionType.Value);
            m_ZoomKeys.AddCompositeBinding("1DAxis")
                .With("Negative", "<Keyboard>/minus").With("Positive", "<Keyboard>/equals")
                .With("Negative", "<Keyboard>/numpadMinus").With("Positive", "<Keyboard>/numpadPlus");

            m_Scroll = new InputAction("Scroll", InputActionType.Value, "<Mouse>/scroll");
            m_PointerDelta = new InputAction("PointerDelta", InputActionType.Value, "<Pointer>/delta");
            m_PointerPosition = new InputAction("PointerPosition", InputActionType.Value, "<Pointer>/position");
            m_DragPan = new InputAction("DragPan", InputActionType.Button, "<Mouse>/middleButton");
            m_DragRotate = new InputAction("DragRotate", InputActionType.Button, "<Mouse>/rightButton");

            m_Fast = new InputAction("Fast", InputActionType.Button, "<Keyboard>/leftShift");
            m_Fast.AddBinding("<Keyboard>/rightShift");
        }

        void SetActionsEnabled(bool enabled)
        {
            if (m_Move == null)
            {
                return;
            }

            foreach (InputAction action in new[] { m_Move, m_Rotate, m_ZoomKeys, m_Scroll, m_PointerDelta, m_PointerPosition, m_DragPan, m_DragRotate, m_Fast })
            {
                if (enabled) action.Enable();
                else action.Disable();
            }
        }

        void Update()
        {
            float dt = Time.unscaledDeltaTime;

            // Zoom first so pan speed uses the new distance.
            float scroll = m_Scroll.ReadValue<Vector2>().y;
            // Keys do nothing while the player types in a text field.
            bool keys = !Tools.ToolCoordinator.TextInputActive;
            float zoomSteps = math.sign(scroll) + (keys ? m_ZoomKeys.ReadValue<float>() : 0f) * dt * 8f;
            if (zoomSteps != 0f)
            {
                m_TargetDistance = RtsCameraMath.Zoom(m_TargetDistance, zoomSteps, m_ZoomStep, m_MinDistance, MaxDistance);
            }

            float2 delta = m_PointerDelta.ReadValue<Vector2>();

            // Rotation: keys, or right-drag horizontally.
            float rotate = (keys ? m_Rotate.ReadValue<float>() : 0f) * m_RotateKeySpeed * dt;
            if (m_DragRotate.IsPressed())
            {
                rotate += delta.x * m_RotateDragSpeed;
            }
            m_TargetYaw = Mathf.Repeat(m_TargetYaw + rotate, 360f);

            // Pan: keys and screen edges move at a speed proportional to distance.
            float2 pan = keys ? (float2)m_Move.ReadValue<Vector2>() : float2.zero;
            if (CanEdgeScroll())
            {
                pan += RtsCameraMath.EdgeScroll(m_PointerPosition.ReadValue<Vector2>(), new float2(Screen.width, Screen.height), m_EdgeScrollBorder);
            }
            if (math.lengthsq(pan) > 1f)
            {
                pan = math.normalize(pan);
            }

            float speed = m_PanSpeed * m_TargetDistance * (m_Fast.IsPressed() ? m_FastPanMultiplier : 1f);
            float3 move = RtsCameraMath.PanToWorld(pan, m_TargetYaw) * speed * dt;

            // Middle-drag: the ground follows the pointer, roughly scaled to the view.
            if (m_DragPan.IsPressed() && Screen.height > 0)
            {
                float metresPerPixel = 2f * m_TargetDistance / Screen.height;
                move += RtsCameraMath.PanToWorld(-delta, m_TargetYaw) * metresPerPixel;
            }

            m_TargetFocus = Clamp(m_TargetFocus + move);

            // Smooth towards the targets, framerate-independent.
            float k = m_Sharpness > 0f ? 1f - math.exp(-m_Sharpness * dt) : 1f;
            m_Focus = math.lerp(m_Focus, m_TargetFocus, k);
            m_Distance = math.lerp(m_Distance, m_TargetDistance, k);
            m_Yaw = Mathf.LerpAngle(m_Yaw, m_TargetYaw, k);

            ApplyTransform();
        }

        bool CanEdgeScroll()
        {
            if (m_EdgeScrollBorder <= 0f || !Application.isFocused)
            {
                return false;
            }

            return !Application.isEditor || m_EdgeScrollInEditor;
        }

        void ApplyTransform()
        {
            // The focus point sits on the ground.
            m_Focus.y = MapSession.GroundHeight(m_Focus.x, m_Focus.z);

            // Pitch follows zoom over the first 4 km; further out the view stays steep.
            float pitch = RtsCameraMath.PitchForDistance(m_Distance, m_MinDistance, m_MaxDistance, m_MinPitch, m_MaxPitch);
            float3 position = RtsCameraMath.CameraPosition(m_Focus, m_Yaw, pitch, m_Distance);

            // Never inside a hill.
            float ground = MapSession.GroundHeight(position.x, position.z);
            position.y = math.max(position.y, ground + 3f);
            transform.SetPositionAndRotation(position, RtsCameraMath.CameraRotation(m_Yaw, pitch));

            // Clip planes scale with zoom so depth precision holds from street level to the whole map.
            Camera camera = GetComponent<Camera>();
            if (camera != null)
            {
                camera.nearClipPlane = math.clamp(m_Distance * 0.003f, 0.3f, 50f);
                camera.farClipPlane = math.max(12_000f, m_Distance * 6f);
            }
        }

        void OnValidate()
        {
            m_MinDistance = Mathf.Max(1f, m_MinDistance);
            m_MaxDistance = Mathf.Max(m_MinDistance, m_MaxDistance);
            m_ZoomStep = Mathf.Max(1.01f, m_ZoomStep);
        }
    }
}
