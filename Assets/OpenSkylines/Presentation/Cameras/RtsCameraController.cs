using System;
using OpenSkylines.Core;
using OpenSkylines.Core.Cameras;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Presentation.Tools;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.InputSystem;

namespace OpenSkylines.Presentation.Cameras
{
    /// <summary>How the camera follows a target.</summary>
    public enum FollowView
    {
        /// <summary>Circles the target freely; the default for buildings.</summary>
        Orbit,

        /// <summary>Stays behind the target and turns with it; the default for vehicles and people.</summary>
        Chase,

        /// <summary>Through the target's eyes (a citizen) or from the driver's seat.</summary>
        Eyes,
    }

    /// <summary>A saved camera view: what it looks at, from which side, how close and how tilted.</summary>
    [Serializable]
    public struct CameraView
    {
        public float3 Focus;
        public float Yaw;
        public float Distance;

        /// <summary>Degrees added to the automatic pitch for this distance.</summary>
        public float Tilt;
    }

    /// <summary>
    /// The city camera, mouse first: middle-drag grabs the ground and drags it,
    /// right-drag orbits (sideways turns, up and down tilts), the wheel zooms
    /// towards the cursor, the screen edges and WASD pan. It hugs the terrain,
    /// from a person's eye level in the street to the whole region, and never
    /// goes into a hill.
    ///
    /// It can follow any <see cref="ICameraTarget"/> (a vehicle, a citizen, a
    /// building) in three views: orbit, chase and through the target's eyes.
    /// Put it on the GameObject that holds the Camera.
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
        [SerializeField] float m_TiltDragSpeed = 0.15f;

        [Header("Zoom")]
        [Tooltip("Closest distance to the focus: street level.")]
        [SerializeField] float m_MinDistance = 4f;
        [Tooltip("Furthest distance on a small map; big maps allow enough to see all of them.")]
        [SerializeField] float m_MaxDistance = 4000f;
        [Tooltip("Distance multiplier per scroll notch.")]
        [SerializeField] float m_ZoomStep = 1.15f;

        [Header("Smoothing")]
        [Tooltip("Higher is snappier. 0 turns smoothing off.")]
        [SerializeField] float m_Sharpness = 12f;

        // Where the input wants the camera, and where it is (smoothed towards the wanted view).
        float3 m_TargetFocus;
        float m_TargetYaw;
        float m_TargetDistance;
        float m_TargetTilt;
        float3 m_Focus;
        float m_Yaw;
        float m_Distance;
        float m_Tilt;

        // How far the camera is lifted above its orbit to stay clear of the ground.
        float m_Lift;

        // Middle-drag: the ground point held under the pointer.
        bool m_Grabbing;
        float3 m_GrabPoint;

        // Following.
        ICameraTarget m_Target;
        FollowView m_View;
        float3 m_FollowOffset;
        float m_ChaseYawOffset;
        float m_LastTurnInput;
        float m_EyeHeading;
        float m_LookYaw;
        float m_LookPitch;
        bool m_PickMode;
        uint m_CitizenSeed = 1;

        Camera m_Camera;
        InputAction m_Move;
        InputAction m_Rotate;
        InputAction m_TiltKeys;
        InputAction m_ZoomKeys;
        InputAction m_Scroll;
        InputAction m_PointerDelta;
        InputAction m_PointerPosition;
        InputAction m_DragPan;
        InputAction m_DragRotate;
        InputAction m_Fast;

        /// <summary>Raised when the camera starts or stops following, picking, or changes view. The argument is the target, or null.</summary>
        public static event Action<ICameraTarget> FollowChanged;

        /// <summary>Raised when a followed target disappears (despawned, demolished), with its last name.</summary>
        public static event Action<string> TargetLost;

        public float3 Focus => m_Focus;
        public float Yaw => m_Yaw;
        public float Distance => m_Distance;
        public float Tilt => m_Tilt;
        public Camera Camera => m_Camera;

        /// <summary>The target being followed, or null.</summary>
        public ICameraTarget Target => m_Target;
        public bool IsFollowing => m_Target != null;
        public FollowView View => m_View;

        /// <summary>Waiting for a click on something to follow (the follow button, or F over nothing).</summary>
        public bool IsPicking => m_PickMode;

        /// <summary>
        /// Set by photo mode: no edge scrolling, and the camera may tilt up to look at
        /// the sky from the street.
        /// </summary>
        public bool PhotoMode { get; set; }

        /// <summary>
        /// Set while a cinematic path plays (<see cref="CinematicCamera"/>): the
        /// mouse and keys leave the camera alone, and <see cref="Pose"/> moves it.
        /// </summary>
        public bool Scripted { get; set; }

        /// <summary>The view the camera is heading to, for bookmarks.</summary>
        public CameraView CurrentView => new CameraView
        {
            Focus = m_TargetFocus, Yaw = m_TargetYaw, Distance = m_TargetDistance, Tilt = m_TargetTilt,
        };

        /// <summary>Moves the camera to look at a point, keeping yaw and distance. Stops following.</summary>
        public void JumpTo(float3 focus)
        {
            StopFollowing();
            m_TargetFocus = Clamp(new float3(focus.x, m_TargetFocus.y, focus.z));
            CutIfReducedMotion();
        }

        /// <summary>With reduced motion the camera cuts to where it was sent instead of flying there.</summary>
        void CutIfReducedMotion()
        {
            if (!MotionComfort.Reduced)
            {
                return;
            }

            m_TargetFocus.y = MapSession.GroundHeight(m_TargetFocus.x, m_TargetFocus.z);
            m_Focus = m_TargetFocus;
            m_Yaw = m_TargetYaw;
            m_Distance = m_TargetDistance;
            m_Tilt = m_TargetTilt;
            m_Lift = 0f;
        }

        /// <summary>Flies smoothly to a saved view (cuts to it with reduced motion). Stops following.</summary>
        public void GoTo(CameraView view)
        {
            StopFollowing();
            m_TargetFocus = Clamp(view.Focus);
            m_TargetYaw = view.Yaw;
            m_TargetDistance = math.clamp(view.Distance, m_MinDistance, MaxDistance);
            m_TargetTilt = ClampTilt(view.Tilt);
            CutIfReducedMotion();
        }

        /// <summary>
        /// Puts the camera exactly on a view, tilt included, with no smoothing: a
        /// cinematic path calls it every frame. Stops following.
        /// </summary>
        public void Pose(CameraView view)
        {
            StopFollowing();
            m_TargetFocus = m_Focus = Clamp(view.Focus);
            m_TargetYaw = m_Yaw = view.Yaw;
            m_TargetDistance = m_Distance = math.clamp(view.Distance, m_MinDistance, MaxDistance);
            m_TargetTilt = m_Tilt = ClampTilt(view.Tilt);
        }

        /// <summary>Jumps straight to a view, with no smoothing. For scripted views and screenshots.</summary>
        public void SetView(float3 focus, float yaw, float distance)
        {
            StopFollowing();
            m_TargetFocus = m_Focus = Clamp(new float3(focus.x, 0f, focus.z));
            m_Focus.y = m_TargetFocus.y = MapSession.GroundHeight(m_Focus.x, m_Focus.z);
            m_TargetYaw = m_Yaw = yaw;
            m_TargetDistance = m_Distance = math.clamp(distance, m_MinDistance, MaxDistance);
            m_TargetTilt = m_Tilt = 0f;
            m_Lift = 0f;
            ApplyTransform(0f);
        }

        /// <summary>Starts following a target, in its kind's default view unless one is given.</summary>
        public void Follow(ICameraTarget target, FollowView? view = null)
        {
            if (target == null || !target.IsValid)
            {
                StopFollowing();
                return;
            }

            m_Target = target;
            m_PickMode = false;
            m_View = view ?? DefaultView(target);
            m_TargetTilt = 0f;
            m_ChaseYawOffset = 0f;
            m_LookYaw = 0f;
            m_LookPitch = 0f;
            m_EyeHeading = RtsCameraMath.Heading(target.Forward, m_Yaw);

            // Glide from where the camera looks now; the offset shrinks to zero, so a moving
            // target never trails behind the centre of the screen.
            m_FollowOffset = m_Focus - TargetCentre(target);
            m_TargetFocus = TargetCentre(target);
            m_TargetDistance = math.clamp(RtsCameraMath.FramingDistance(target.Height, target.Kind == CameraTargetKind.Building), m_MinDistance, MaxDistance);

            if (MotionComfort.Reduced)
            {
                // No glide: cut to the target, behind it in the chase view.
                m_FollowOffset = float3.zero;
                m_Focus = m_TargetFocus;
                if (m_View == FollowView.Chase) m_Yaw = m_TargetYaw = m_EyeHeading;
                m_Distance = m_TargetDistance;
                m_Tilt = m_TargetTilt;
                m_Lift = 0f;
            }

            FollowChanged?.Invoke(m_Target);
        }

        /// <summary>Changes how the current target is followed.</summary>
        public void SetFollowView(FollowView view)
        {
            if (m_Target == null || view == m_View)
            {
                return;
            }

            if (m_View == FollowView.Eyes)
            {
                // Out of the eyes: start the orbit from where the eyes were looking.
                m_Yaw = m_TargetYaw = m_EyeHeading + m_LookYaw;
                m_Distance = m_TargetDistance = math.max(m_TargetDistance, RtsCameraMath.FramingDistance(m_Target.Height, false));
            }

            m_View = view;
            m_ChaseYawOffset = 0f;
            m_LookYaw = 0f;
            m_LookPitch = 0f;
            m_EyeHeading = RtsCameraMath.Heading(m_Target.Forward, m_Yaw);
            FollowChanged?.Invoke(m_Target);
        }

        /// <summary>Next view: orbit, chase, eyes (buildings have no eyes).</summary>
        public void CycleFollowView()
        {
            if (m_Target == null)
            {
                return;
            }

            FollowView next = m_View switch
            {
                FollowView.Orbit => FollowView.Chase,
                FollowView.Chase => m_Target.Kind == CameraTargetKind.Building ? FollowView.Orbit : FollowView.Eyes,
                _ => FollowView.Orbit,
            };
            SetFollowView(next);
        }

        public void StopFollowing()
        {
            bool picking = m_PickMode;
            m_PickMode = false;
            if (m_Target == null)
            {
                if (picking)
                {
                    FollowChanged?.Invoke(null);
                }

                return;
            }

            if (m_View == FollowView.Eyes)
            {
                m_Yaw = m_TargetYaw = m_EyeHeading + m_LookYaw;
            }

            m_Target = null;
            m_TargetFocus = m_Focus;
            m_TargetTilt = 0f;
            FollowChanged?.Invoke(null);
        }

        /// <summary>Turns the "click something to follow" mode on or off.</summary>
        public void SetPicking(bool picking)
        {
            if (picking == m_PickMode)
            {
                return;
            }

            m_PickMode = picking;
            if (picking)
            {
                ToolCoordinator.Activate(this);
            }

            FollowChanged?.Invoke(m_Target);
        }

        /// <summary>
        /// Citizen cam: looks through the eyes of the citizen being followed, or of
        /// another citizen near the view. Returns false when the city has no citizens yet.
        /// </summary>
        public bool CitizenCam()
        {
            if (m_Target != null && m_Target.Kind == CameraTargetKind.Citizen && m_View != FollowView.Eyes)
            {
                SetFollowView(FollowView.Eyes);
                return true;
            }

            ICameraTarget current = m_Target;
            for (int attempt = 0; attempt < 4; attempt++)
            {
                ICameraTarget next = CameraTargets.Any(CameraTargetKind.Citizen, m_Focus, m_CitizenSeed++);
                if (next == null)
                {
                    return false;
                }

                if (!ReferenceEquals(next, current))
                {
                    Follow(next, FollowView.Eyes);
                    return true;
                }
            }

            return current != null;
        }

        /// <summary>Follows whatever is under a screen position. Returns false when nothing is there.</summary>
        public bool FollowAt(Vector2 screen)
        {
            if (m_Camera == null)
            {
                return false;
            }

            Ray ray = m_Camera.ScreenPointToRay(screen);
            if (!CameraTargets.TryPick(ray.origin, ray.direction, m_Camera.farClipPlane, out ICameraTarget target))
            {
                return false;
            }

            Follow(target);
            return true;
        }

        static FollowView DefaultView(ICameraTarget target) =>
            target.Kind == CameraTargetKind.Building || target.Kind == CameraTargetKind.Other ? FollowView.Orbit : FollowView.Chase;

        static float3 TargetCentre(ICameraTarget target) => target.Position + new float3(0f, target.Height * 0.5f, 0f);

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

        /// <summary>How far out the camera may zoom: enough to see the whole open map, up to 200 km across.</summary>
        float MaxDistance
        {
            get
            {
                if (!MapSession.HasMap)
                {
                    return m_MaxDistance;
                }

                MapDefinition d = MapSession.Current.Definition;
                return math.clamp(math.max(d.Width, d.Length) * 0.75f, m_MaxDistance, 300_000f);
            }
        }

        float ClampTilt(float tilt)
        {
            // Tilt is relative to the automatic pitch; the final pitch stays between looking
            // a little up (photo mode only) and straight down.
            float auto = RtsCameraMath.AutoPitch(m_TargetDistance);
            float minPitch = PhotoMode ? -20f : 1f;
            return math.clamp(tilt, minPitch - auto, 89f - auto);
        }

        void Awake()
        {
            m_Camera = GetComponent<Camera>();
            m_TargetFocus = m_Focus = Clamp(m_StartFocus);
            m_TargetYaw = m_Yaw = m_StartYaw;
            m_TargetDistance = m_Distance = math.clamp(m_StartDistance, m_MinDistance, m_MaxDistance);
            CreateActions();
            ApplyTransform(0f);
        }

        void OnEnable()
        {
            SetActionsEnabled(true);
            ToolCoordinator.Activated += OnToolActivated;
        }

        void OnDisable()
        {
            SetActionsEnabled(false);
            ToolCoordinator.Activated -= OnToolActivated;
        }

        void OnToolActivated(object tool)
        {
            if (!ReferenceEquals(tool, this) && m_PickMode)
            {
                m_PickMode = false;
                FollowChanged?.Invoke(m_Target);
            }
        }

        void OnDestroy()
        {
            foreach (InputAction action in Actions())
            {
                action?.Dispose();
            }
        }

        InputAction[] Actions() => new[] { m_Move, m_Rotate, m_TiltKeys, m_ZoomKeys, m_Scroll, m_PointerDelta, m_PointerPosition, m_DragPan, m_DragRotate, m_Fast };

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

            m_TiltKeys = new InputAction("Tilt", InputActionType.Value);
            m_TiltKeys.AddCompositeBinding("1DAxis")
                .With("Negative", "<Keyboard>/pageUp").With("Positive", "<Keyboard>/pageDown");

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

            foreach (InputAction action in Actions())
            {
                if (enabled) action.Enable();
                else action.Disable();
            }
        }

        void Update()
        {
            float dt = Time.unscaledDeltaTime;
            Vector2 pointer = m_PointerPosition.ReadValue<Vector2>();
            bool pointerFree = !ToolCoordinator.IsOverPanel(pointer);

            // Keys do nothing while the player types in a text field.
            bool keys = !ToolCoordinator.TextInputActive;
            Keyboard keyboard = keys && !Scripted ? Keyboard.current : null;
            if (keyboard != null)
            {
                HandleShortcuts(keyboard, pointer, pointerFree);
            }

            if (!Scripted && m_PickMode && pointerFree && Mouse.current != null)
            {
                if (Mouse.current.leftButton.wasPressedThisFrame)
                {
                    FollowAt(pointer);
                }
                else if (Mouse.current.rightButton.wasPressedThisFrame)
                {
                    SetPicking(false);
                }
            }

            if (m_Target != null && !m_Target.IsValid)
            {
                string name = m_Target.Name;
                StopFollowing();
                TargetLost?.Invoke(name);
            }

            float2 delta = m_PointerDelta.ReadValue<Vector2>();
            if (!Scripted)
            {
                Zoom(keys, pointer, pointerFree, dt);
                Turn(keys, delta, dt);
                Pan(keys, pointer, delta, dt);
            }

            // Smooth towards the targets, framerate-independent.
            float k = RtsCameraMath.Damp(m_Sharpness, dt);
            m_Distance = math.lerp(m_Distance, m_TargetDistance, k);
            m_Yaw = Mathf.LerpAngle(m_Yaw, m_TargetYaw, k);
            m_Tilt = math.lerp(m_Tilt, m_TargetTilt, k);

            if (m_Target != null)
            {
                FollowTarget(dt);
            }
            else
            {
                m_Focus.xz = math.lerp(m_Focus.xz, m_TargetFocus.xz, k);

                // The focus rides on the ground, a little softer than the rest so bumps don't jolt the view.
                float ground = MapSession.GroundHeight(m_Focus.x, m_Focus.z);
                m_Focus.y = math.lerp(m_Focus.y, ground, RtsCameraMath.Damp(8f, dt));
                m_TargetFocus.y = ground;
            }

            ApplyTransform(dt);
        }

        void HandleShortcuts(Keyboard keyboard, Vector2 pointer, bool pointerFree)
        {
            // Ctrl and Alt combinations belong to bookmarks and the console.
            if (keyboard.ctrlKey.isPressed || keyboard.altKey.isPressed)
            {
                return;
            }

            if (keyboard.fKey.wasPressedThisFrame)
            {
                // Follow what is under the cursor; over nothing, wait for a click (or stop following).
                if (!(pointerFree && FollowAt(pointer)))
                {
                    if (m_Target != null) StopFollowing();
                    else SetPicking(!m_PickMode);
                }
            }

            if (keyboard.vKey.wasPressedThisFrame)
            {
                CycleFollowView();
            }

            if (keyboard.cKey.wasPressedThisFrame)
            {
                CitizenCam();
            }

            if (keyboard.homeKey.wasPressedThisFrame)
            {
                m_TargetTilt = 0f;
                m_LookPitch = 0f;
                m_LookYaw = 0f;
            }

            if (keyboard.escapeKey.wasPressedThisFrame && (m_Target != null || m_PickMode))
            {
                StopFollowing();
            }
        }

        void Zoom(bool keys, Vector2 pointer, bool pointerFree, float dt)
        {
            float wheel = CameraPreferences.WheelDirection(pointerFree ? m_Scroll.ReadValue<Vector2>().y : 0f);
            float steps = (wheel + (keys ? m_ZoomKeys.ReadValue<float>() : 0f) * dt * 8f) * CameraPreferences.ZoomSpeed;
            if (steps == 0f)
            {
                return;
            }

            if (m_Target != null && m_View == FollowView.Eyes)
            {
                // Zooming out of a person's eyes steps back behind them.
                if (steps < 0f)
                {
                    SetFollowView(FollowView.Chase);
                }

                return;
            }

            float before = m_TargetDistance;
            float after = RtsCameraMath.Zoom(before, steps, m_ZoomStep, m_MinDistance, MaxDistance);
            if (m_Target != null)
            {
                // Zooming all the way into a person or a vehicle looks through their eyes.
                bool canEye = m_Target.Kind == CameraTargetKind.Citizen || m_Target.Kind == CameraTargetKind.Vehicle;
                if (wheel > 0f && canEye && before <= m_MinDistance * 1.01f)
                {
                    SetFollowView(FollowView.Eyes);
                    return;
                }

                m_TargetDistance = after;
                return;
            }

            // Zoom towards the point under the cursor (keys zoom on the centre).
            if (wheel != 0f && TryGround(pointer, out float3 anchor))
            {
                float3 next = RtsCameraMath.ZoomFocusTowards(m_TargetFocus, anchor, before, after);
                m_TargetFocus = Clamp(new float3(next.x, m_TargetFocus.y, next.z));
            }

            m_TargetDistance = after;
            m_TargetTilt = ClampTilt(m_TargetTilt);
        }

        void Turn(bool keys, float2 delta, float dt)
        {
            float yaw = (keys ? m_Rotate.ReadValue<float>() : 0f) * m_RotateKeySpeed * CameraPreferences.TurnSpeed * dt;
            float tilt = (keys ? m_TiltKeys.ReadValue<float>() : 0f) * 45f * CameraPreferences.TurnSpeed * dt;
            if (m_DragRotate.IsPressed() && !m_PickMode)
            {
                yaw += CameraPreferences.DragYaw(delta.x, m_RotateDragSpeed);
                tilt += CameraPreferences.DragTilt(delta.y, m_TiltDragSpeed);
            }

            if (yaw == 0f && tilt == 0f)
            {
                return;
            }

            m_LastTurnInput = Time.unscaledTime;
            if (m_Target != null && m_View == FollowView.Eyes)
            {
                // Looking around: right-drag turns the head, within what a neck allows.
                m_LookYaw = math.clamp(m_LookYaw + yaw, -150f, 150f);
                m_LookPitch = math.clamp(m_LookPitch + tilt, -60f, 75f);
                return;
            }

            if (m_Target != null && m_View == FollowView.Chase)
            {
                m_ChaseYawOffset = Mathf.Repeat(m_ChaseYawOffset + yaw + 180f, 360f) - 180f;
            }
            else
            {
                m_TargetYaw = Mathf.Repeat(m_TargetYaw + yaw, 360f);
            }

            m_TargetTilt = ClampTilt(m_TargetTilt + tilt);
        }

        void Pan(bool keys, Vector2 pointer, float2 delta, float dt)
        {
            // Keys and screen edges move at a speed proportional to the distance.
            float2 pan = keys ? (float2)m_Move.ReadValue<Vector2>() : float2.zero;
            if (CanEdgeScroll())
            {
                pan += RtsCameraMath.EdgeScroll(pointer, new float2(Screen.width, Screen.height), m_EdgeScrollBorder);
            }

            if (math.lengthsq(pan) > 1f)
            {
                pan = math.normalize(pan);
            }

            if (m_DragPan.WasPressedThisFrame())
            {
                m_Grabbing = !ToolCoordinator.IsOverPanel(pointer) && TryGround(pointer, out m_GrabPoint);
            }
            else if (!m_DragPan.IsPressed())
            {
                m_Grabbing = false;
            }

            bool moved = math.lengthsq(pan) > 0f || (m_Grabbing && math.lengthsq(delta) > 0f);
            if (!moved)
            {
                return;
            }

            // Panning takes the camera back from whatever it follows.
            if (m_Target != null)
            {
                StopFollowing();
            }

            float speed = m_PanSpeed * CameraPreferences.PanSpeed * m_TargetDistance * (m_Fast.IsPressed() ? m_FastPanMultiplier : 1f);
            float3 move = RtsCameraMath.PanToWorld(pan, m_TargetYaw) * speed * dt;
            if (math.lengthsq(move) > 0f)
            {
                m_TargetFocus = Clamp(m_TargetFocus + move);
            }

            if (m_Grabbing && m_Camera != null)
            {
                // The grabbed ground point stays under the pointer: shift the view by how far
                // the pointer's ray now lands from it, on the grabbed point's level.
                Ray ray = m_Camera.ScreenPointToRay(pointer);
                if (RtsCameraMath.RayPlane(ray.origin, ray.direction, m_GrabPoint.y, out float3 hit))
                {
                    float3 shift = m_GrabPoint - hit;
                    shift.y = 0f;

                    // Near the horizon a pixel is kilometres; keep a frame's drag sensible.
                    float limit = m_Distance * 0.5f + 50f;
                    if (math.length(shift) > limit)
                    {
                        shift = math.normalize(shift) * limit;
                    }

                    float3 before = m_TargetFocus;
                    m_TargetFocus = Clamp(m_TargetFocus + shift);
                    m_Focus.xz += (m_TargetFocus - before).xz;
                }
            }
        }

        void FollowTarget(float dt)
        {
            float3 centre = TargetCentre(m_Target);
            m_FollowOffset *= 1f - RtsCameraMath.Damp(4f, dt);
            m_Focus = centre + m_FollowOffset;
            m_TargetFocus = centre;

            float heading = RtsCameraMath.Heading(m_Target.Forward, m_EyeHeading);
            switch (m_View)
            {
                case FollowView.Chase:
                    // Behind the target; a look around with the mouse drifts back after a moment.
                    if (Time.unscaledTime - m_LastTurnInput > 1.5f && !m_DragRotate.IsPressed())
                    {
                        m_ChaseYawOffset *= 1f - RtsCameraMath.Damp(1.5f, dt);
                    }

                    m_EyeHeading = Mathf.LerpAngle(m_EyeHeading, heading, RtsCameraMath.Damp(MotionComfort.ChaseTurnSharpness, dt));
                    m_TargetYaw = Mathf.Repeat(m_EyeHeading + m_ChaseYawOffset, 360f);
                    break;

                case FollowView.Eyes:
                    if (Time.unscaledTime - m_LastTurnInput > 3f && !m_DragRotate.IsPressed())
                    {
                        float back = 1f - RtsCameraMath.Damp(1f, dt);
                        m_LookYaw *= back;
                        m_LookPitch *= back;
                    }

                    m_EyeHeading = Mathf.LerpAngle(m_EyeHeading, heading, RtsCameraMath.Damp(5f, dt));
                    break;
            }
        }

        /// <summary>The ground under a screen position: the terrain, or the focus level when the ray misses it.</summary>
        bool TryGround(Vector2 screen, out float3 point)
        {
            point = default;
            if (m_Camera == null)
            {
                return false;
            }

            Ray ray = m_Camera.ScreenPointToRay(screen);
            if (MapSession.HasMap && MapSession.Current.Raycast(ray.origin, ray.direction, m_Camera.farClipPlane, out point))
            {
                return true;
            }

            return RtsCameraMath.RayPlane(ray.origin, ray.direction, m_Focus.y, out point)
                && math.distance(point, (float3)ray.origin) < m_Camera.farClipPlane;
        }

        // The player's setting, and never during a scripted screenshot (issue #589).
        bool CanEdgeScroll() => CameraPreferences.EdgeScrollAllowed(m_EdgeScrollBorder, Application.isFocused, PhotoMode, m_PickMode,
            Debugging.DevCommandLine.ScriptedView, Application.isEditor, m_EdgeScrollInEditor);

        void ApplyTransform(float dt)
        {
            if (m_Target != null && m_View == FollowView.Eyes)
            {
                float3 eye = m_Target.Position + new float3(0f, m_Target.EyeHeight, 0f);
                quaternion look = RtsCameraMath.CameraRotation(m_EyeHeading + m_LookYaw, m_LookPitch);
                transform.SetPositionAndRotation(eye, look);
                SetClipPlanes(0.05f, 12_000f);
                return;
            }

            float pitch = math.clamp(RtsCameraMath.AutoPitch(m_Distance) + m_Tilt, PhotoMode ? -20f : 1f, 89f);
            float3 position = RtsCameraMath.CameraPosition(m_Focus, m_Yaw, pitch, m_Distance);

            // Never inside a hill: lift the camera enough that it, and the line of sight to the
            // focus, clear the ground. Raising the camera by L raises a point a fraction s of the
            // way from the focus by L * s, so each sample asks for its gap divided by s.
            float clearance = RtsCameraMath.GroundClearance(m_Distance);
            float need = MapSession.GroundHeight(position.x, position.z) + clearance - position.y;
            for (int i = 1; i < 4; i++)
            {
                float s = i / 4f;
                float3 p = math.lerp(m_Focus, position, s);
                float gap = MapSession.GroundHeight(p.x, p.z) + clearance * 0.5f - p.y;
                need = math.max(need, gap / s);
            }

            need = math.max(0f, need);

            // Rise at once, settle back down gently.
            m_Lift = need >= m_Lift ? need : math.lerp(m_Lift, need, RtsCameraMath.Damp(3f, dt));
            position.y += m_Lift;

            quaternion rotation = m_Lift > 0.01f
                ? quaternion.LookRotationSafe(m_Focus - position, new float3(0f, 1f, 0f))
                : RtsCameraMath.CameraRotation(m_Yaw, pitch);
            transform.SetPositionAndRotation(position, rotation);

            // Clip planes scale with zoom so depth precision holds from street level to the whole region.
            SetClipPlanes(math.clamp(m_Distance * 0.004f, 0.1f, 50f), math.max(12_000f, m_Distance * 6f));
        }

        void SetClipPlanes(float near, float far)
        {
            if (m_Camera != null)
            {
                m_Camera.nearClipPlane = near;
                m_Camera.farClipPlane = far;
            }
        }

        void OnValidate()
        {
            m_MinDistance = Mathf.Max(1f, m_MinDistance);
            m_MaxDistance = Mathf.Max(m_MinDistance, m_MaxDistance);
            m_ZoomStep = Mathf.Max(1.01f, m_ZoomStep);
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            FollowChanged = null;
            TargetLost = null;
        }
    }
}
