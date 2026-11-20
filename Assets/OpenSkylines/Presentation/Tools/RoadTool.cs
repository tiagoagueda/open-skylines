using OpenSkylines.Commands;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Roads.Lanes;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Presentation.Rendering;
using OpenSkylines.Presentation.Roads;
using OpenSkylines.Simulation.Roads;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.InputSystem;
using OpenSkylines.Core.Localization;

namespace OpenSkylines.Presentation.Tools
{
    /// <summary>
    /// Road building and bulldozing. Shows a preview that snaps exactly like the
    /// simulation will, and hands the result to the simulation as a command.
    ///
    /// Keys: 1 straight road, 2 curved road, 3 bulldoze, Esc or right click to
    /// cancel the current road (a second press leaves the tool).
    ///
    /// The IMGUI toolbar is a stand-in until the UI Toolkit game UI exists.
    /// </summary>
    public sealed class RoadTool : MonoBehaviour
    {
        public enum Mode
        {
            None,
            StraightRoad,
            CurvedRoad,
            Bulldoze,
        }

        const float PreviewY = 0.8f;

        static CrossSection s_Section;

        /// <summary>
        /// The cross-section new roads are built with: a preset, maybe changed with
        /// <see cref="CrossSectionEdits"/>. Defaults to the default preset for the
        /// game's traffic side. Set by the road panel and the <c>road</c> console command.
        /// </summary>
        public static CrossSection Section
        {
            get => s_Section ??= RoadNetworkEditor.DefaultCrossSection();
            set => s_Section = value?.Clone();
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => s_Section = null;

        Mode m_Mode = Mode.None;

        // Points placed so far for the road being drawn.
        int m_PointCount;
        float3 m_Start;
        float3 m_Control;

        // Hover state, refreshed every frame.
        bool m_HasHover;
        float3 m_Hover;
        bool m_HoverSnapped;
        bool m_PreviewValid;
        Bezier3 m_PreviewCurve;
        bool m_HasPreviewCurve;
        Entity m_HoverSegment;
        Entity m_LastBulldozed;

        Mesh m_PreviewMesh;
        readonly RoadMeshBuilder m_Builder = new RoadMeshBuilder();
        Material m_ValidMaterial;
        Material m_InvalidMaterial;
        Material m_SnapMaterial;
        Material m_BulldozeMaterial;
        Rect m_ToolbarRect;
        Vector2 m_RightPressPosition;

        public Mode CurrentMode => m_Mode;

        void Awake()
        {
            m_PreviewMesh = new Mesh { name = "Road Tool Preview" };
            m_PreviewMesh.MarkDynamic();
            m_ValidMaterial = CityMaterials.Unlit(new Color(0.35f, 0.65f, 1f));
            m_InvalidMaterial = CityMaterials.Unlit(new Color(1f, 0.35f, 0.3f));
            m_SnapMaterial = CityMaterials.Unlit(new Color(1f, 0.85f, 0.2f));
            m_BulldozeMaterial = CityMaterials.Unlit(new Color(0.95f, 0.2f, 0.15f));
        }

        void OnDestroy()
        {
            Destroy(m_PreviewMesh);
        }

        public void SetMode(Mode mode)
        {
            m_Mode = mode;
            m_PointCount = 0;
            if (mode != Mode.None)
            {
                ToolCoordinator.Activate(this);
            }
        }

        void OnEnable() => ToolCoordinator.Activated += OnOtherToolActivated;
        void OnDisable() => ToolCoordinator.Activated -= OnOtherToolActivated;

        void OnOtherToolActivated(object tool)
        {
            if (tool != (object)this)
            {
                m_Mode = Mode.None;
                m_PointCount = 0;
            }
        }

        void Update()
        {
            Keyboard keyboard = ToolCoordinator.TextInputActive ? null : Keyboard.current;
            Mouse mouse = Mouse.current;
            if (keyboard == null || mouse == null)
            {
                return;
            }

            bool plain = ToolCoordinator.PlainKeys(keyboard);
            if (plain && keyboard.digit1Key.wasPressedThisFrame) SetMode(Mode.StraightRoad);
            if (plain && keyboard.digit2Key.wasPressedThisFrame) SetMode(Mode.CurvedRoad);
            if (plain && keyboard.digit3Key.wasPressedThisFrame) SetMode(Mode.Bulldoze);

            // Right click cancels only when it was a click, not a camera-rotate drag.
            if (mouse.rightButton.wasPressedThisFrame)
            {
                m_RightPressPosition = mouse.position.ReadValue();
            }

            bool rightClick = mouse.rightButton.wasReleasedThisFrame &&
                              (mouse.position.ReadValue() - m_RightPressPosition).sqrMagnitude < 25f;
            if (keyboard.escapeKey.wasPressedThisFrame || rightClick)
            {
                if (m_PointCount > 0) m_PointCount = 0;
                else SetMode(Mode.None);
            }

            World world = World.DefaultGameObjectInjectionWorld;
            m_HasHover = false;
            m_HasPreviewCurve = false;
            m_HoverSegment = Entity.Null;
            if (m_Mode == Mode.None || world == null || !world.IsCreated)
            {
                return;
            }

            Vector2 pointer = mouse.position.ReadValue();
            bool overUi = ToolCoordinator.IsOverPanel(pointer);
            if (overUi || !TryGroundPoint(pointer, out float3 ground))
            {
                return;
            }

            EntityManager em = world.EntityManager;
            m_HasHover = true;

            if (m_Mode == Mode.Bulldoze)
            {
                m_Hover = ground;
                m_HoverSegment = RoadNetworkEditor.FindSegment(em, ground, RoadSpec.HalfWidth, out _);
                if (!mouse.leftButton.isPressed)
                {
                    m_LastBulldozed = Entity.Null;
                }
                else if (m_HoverSegment != Entity.Null && m_HoverSegment != m_LastBulldozed)
                {
                    // Holding the button bulldozes every road the cursor passes over, once each.
                    CommandQueue.Enqueue(new BulldozeRoadCommand(ground));
                    m_LastBulldozed = m_HoverSegment;
                }

                return;
            }

            m_Hover = RoadNetworkEditor.SnapPoint(em, ground, out m_HoverSnapped);
            UpdatePreviewCurve();

            if (mouse.leftButton.wasPressedThisFrame)
            {
                Click();
            }
        }

        void UpdatePreviewCurve()
        {
            if (m_PointCount == 0)
            {
                return;
            }

            if (m_Mode == Mode.StraightRoad || m_PointCount == 2)
            {
                m_PreviewCurve = m_Mode == Mode.StraightRoad
                    ? Bezier3.Line(m_Start, m_Hover)
                    : Bezier3.FromQuadratic(m_Start, m_Control, m_Hover);
            }
            else
            {
                // Curved road, bend point not placed yet: preview straight to the cursor.
                m_PreviewCurve = Bezier3.Line(m_Start, m_Hover);
            }

            m_HasPreviewCurve = true;
            m_PreviewValid = RoadNetworkEditor.IsBuildable(m_PreviewCurve);
        }

        void Click()
        {
            switch (m_PointCount)
            {
                case 0:
                    m_Start = m_Hover;
                    m_PointCount = 1;
                    break;

                case 1 when m_Mode == Mode.CurvedRoad:
                    if (Bezier3.DistanceSqXZ(m_Start, m_Hover) > 1f)
                    {
                        m_Control = m_Hover;
                        m_PointCount = 2;
                    }

                    break;

                default:
                    if (!m_PreviewValid)
                    {
                        return;
                    }

                    CommandQueue.Enqueue(new BuildRoadCommand(m_PreviewCurve, Section));
                    // Keep drawing from where this road ended.
                    m_Start = m_Hover;
                    m_PointCount = 1;
                    break;
            }
        }

        void LateUpdate()
        {
            if (!m_HasHover)
            {
                return;
            }

            World world = World.DefaultGameObjectInjectionWorld;
            m_Builder.Clear();
            Material material;

            if (m_Mode == Mode.Bulldoze)
            {
                if (m_HoverSegment == Entity.Null || world == null || !world.EntityManager.Exists(m_HoverSegment))
                {
                    return;
                }

                RoadSegment s = world.EntityManager.GetComponentData<RoadSegment>(m_HoverSegment);
                m_Builder.AddFlatStrip(s.Curve, s.Length, PreviewY, SegmentCrossSection.HalfWidth(world.EntityManager, m_HoverSegment));
                material = m_BulldozeMaterial;
            }
            else if (m_HasPreviewCurve)
            {
                m_Builder.AddFlatStrip(m_PreviewCurve, m_PreviewCurve.Length(), PreviewY, Section.HalfWidth);
                material = m_PreviewValid ? m_ValidMaterial : m_InvalidMaterial;
            }
            else
            {
                material = m_HoverSnapped ? m_SnapMaterial : m_ValidMaterial;
            }

            if (m_Mode != Mode.Bulldoze)
            {
                m_Builder.AddDisc(m_Hover, m_HoverSnapped ? 3f : 2f, PreviewY + 0.02f);
                if (m_PointCount == 2)
                {
                    m_Builder.AddDisc(m_Control, 1.2f, PreviewY + 0.02f);
                }
            }

            m_Builder.ToMesh(m_PreviewMesh);
            var renderParams = new RenderParams(material) { shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off };
            Graphics.RenderMesh(renderParams, m_PreviewMesh, RoadMeshBuilder.AsphaltSubMesh, Matrix4x4.identity);
        }

        static bool TryGroundPoint(Vector2 screen, out float3 point)
        {
            point = default;
            Camera camera = Camera.main;
            if (camera == null)
            {
                return false;
            }

            Ray ray = camera.ScreenPointToRay(screen);
            if (MapSession.HasMap)
            {
                if (!MapSession.Current.Raycast(ray.origin, ray.direction, camera.farClipPlane, out float3 hit))
                {
                    return false;
                }

                point = new float3(hit.x, 0f, hit.z);
                return true;
            }

            if (math.abs(ray.direction.y) < 1e-4f)
            {
                return false;
            }

            float distance = -ray.origin.y / ray.direction.y;
            if (distance <= 0f)
            {
                return false;
            }

            Vector3 flat = ray.origin + ray.direction * distance;
            point = new float3(flat.x, 0f, flat.z);
            return true;
        }

        void OnGUI()
        {
            if (ToolCoordinator.GameUiShowsToolbar)
            {
                return;
            }

            const float width = 380f;
            const float height = 64f;
            m_ToolbarRect = new Rect(10f, Screen.height - height - 10f, width, height);
            ToolCoordinator.SetPanel(this, m_ToolbarRect);
            GUILayout.BeginArea(m_ToolbarRect, GUI.skin.box);
            GUILayout.BeginHorizontal();
            ToolButton("1 Road", Mode.StraightRoad);
            ToolButton("2 Curved road", Mode.CurvedRoad);
            ToolButton("3 Bulldoze", Mode.Bulldoze);
            GUILayout.EndHorizontal();
            GUILayout.Label(Hint());
            GUILayout.EndArea();
        }

        void ToolButton(string label, Mode mode)
        {
            bool on = GUILayout.Toggle(m_Mode == mode, label, GUI.skin.button);
            if (on && m_Mode != mode) SetMode(mode);
            else if (!on && m_Mode == mode) SetMode(Mode.None);
        }

        /// <summary>One line telling the player what to do next with the current mode, translated.</summary>
        public string Hint()
        {
            switch (m_Mode)
            {
                case Mode.StraightRoad:
                    return m_PointCount == 0 ? Translations.T("Click where the road starts.") : Translations.T("Click where it ends. Esc to stop.");
                case Mode.CurvedRoad:
                    return m_PointCount == 0 ? Translations.T("Click where the road starts.")
                        : m_PointCount == 1 ? Translations.T("Click the bend point.") : Translations.T("Click where it ends. Esc to stop.");
                case Mode.Bulldoze:
                    return Translations.T("Click or drag over roads to remove them.");
                default:
                    return Translations.T("Pick a tool. F3 debug overlay.");
            }
        }
    }
}
