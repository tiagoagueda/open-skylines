using OpenSkylines.Commands;
using OpenSkylines.Core;
using OpenSkylines.Core.Setup;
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

            /// <summary>Places a roundabout on a junction, on a road or on open ground.</summary>
            Roundabout,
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

        /// <summary>
        /// How new roads meet the ground: follow the terrain, or a constant slope
        /// from end to end with the ground cut and filled, or with viaducts where
        /// the road runs high. Set by the toolbar, the G key and the <c>road slope</c> console command.
        /// </summary>
        public static RoadVerticalMode Vertical { get; set; }

        /// <summary>The size of roundabout the roundabout tool places. Set by the roads menu and the <c>road roundabout</c> console command.</summary>
        public static RoundaboutSize RoundaboutSize { get; set; } = RoundaboutSize.SingleLane;

        /// <summary>Raised when <see cref="Vertical"/> changes through <see cref="SetVertical"/>.</summary>
        public static event System.Action VerticalChanged;

        public static void SetVertical(RoadVerticalMode mode)
        {
            Vertical = mode;
            VerticalChanged?.Invoke();
        }

        /// <summary>The next vertical mode, for the G key.</summary>
        public static RoadVerticalMode NextVertical(RoadVerticalMode mode) => mode switch
        {
            RoadVerticalMode.FollowTerrain => RoadVerticalMode.ConstantSlopeGraded,
            RoadVerticalMode.ConstantSlopeGraded => RoadVerticalMode.ConstantSlopeElevated,
            _ => RoadVerticalMode.FollowTerrain,
        };

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            s_Section = null;
            Vertical = RoadVerticalMode.FollowTerrain;
            RoundaboutSize = RoundaboutSize.SingleLane;
            VerticalChanged = null;
        }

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
        RoadPlan m_Plan;
        Bezier3 m_PlannedCurve;
        RoadVerticalMode m_PlannedMode;
        uint m_PlannedVersion;
        float m_PlannedHalfWidth;
        bool m_HasPreviewCurve;
        Entity m_HoverSegment;
        Entity m_LastBulldozed;
        RoundaboutPlan m_RoundaboutPlan;
        float3 m_RoundaboutPlannedAt;
        uint m_RoundaboutPlannedVersion;

        Mesh m_PreviewMesh;
        readonly RoadMeshBuilder m_Builder = new RoadMeshBuilder();
        Material m_ValidMaterial;
        Material m_InvalidMaterial;
        Material m_SnapMaterial;
        Material m_BulldozeMaterial;
        Material m_StructureMaterial;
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
            m_StructureMaterial = CityMaterials.Unlit(new Color(0.7f, 0.5f, 1f));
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
            if (plain && keyboard.oKey.wasPressedThisFrame) SetMode(m_Mode == Mode.Roundabout ? Mode.None : Mode.Roundabout);
            if (plain && keyboard.gKey.wasPressedThisFrame && (m_Mode == Mode.StraightRoad || m_Mode == Mode.CurvedRoad))
            {
                SetVertical(NextVertical(Vertical));
            }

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
                m_Plan = null;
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

            if (m_Mode == Mode.Roundabout)
            {
                UpdateRoundabout(em, ground);
                if (mouse.leftButton.wasPressedThisFrame && m_RoundaboutPlan != null && m_RoundaboutPlan.Valid)
                {
                    CommandQueue.Enqueue(new BuildRoundaboutCommand(ground, RoundaboutSize));
                }

                return;
            }

            m_RoundaboutPlan = null;
            m_Hover = RoadNetworkEditor.SnapPoint(em, ground, out m_HoverSnapped);
            UpdatePreviewCurve(em);

            if (mouse.leftButton.wasPressedThisFrame)
            {
                Click();
            }
        }

        void UpdateRoundabout(EntityManager em, float3 ground)
        {
            m_Hover = ground;
            uint version = RoadNetworkEditor.GetVersion(em);
            if (m_RoundaboutPlan == null || m_RoundaboutPlan.Size != RoundaboutSize || m_RoundaboutPlannedVersion != version ||
                math.distancesq(m_RoundaboutPlannedAt, ground) > 0.25f)
            {
                m_RoundaboutPlan = RoadNetworkEditor.PlanRoundabout(em, ground, RoundaboutSize);
                m_RoundaboutPlannedAt = ground;
                m_RoundaboutPlannedVersion = version;
            }

            m_HoverSnapped = m_RoundaboutPlan.Junction != Entity.Null || m_RoundaboutPlan.Road != Entity.Null;
        }

        void UpdatePreviewCurve(EntityManager em)
        {
            if (m_PointCount == 0)
            {
                m_Plan = null;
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

            // Planning grades a corridor, so only plan again when something changed.
            uint version = RoadNetworkEditor.GetVersion(em);
            bool same = m_Plan != null && m_PlannedMode == Vertical && m_PlannedVersion == version &&
                        math.abs(m_PlannedHalfWidth - Section.HalfWidth) < 0.01f &&
                        math.distancesq(m_PlannedCurve.A, m_PreviewCurve.A) < 0.01f && math.distancesq(m_PlannedCurve.B, m_PreviewCurve.B) < 0.25f &&
                        math.distancesq(m_PlannedCurve.C, m_PreviewCurve.C) < 0.25f && math.distancesq(m_PlannedCurve.D, m_PreviewCurve.D) < 0.25f;
            if (!same)
            {
                m_Plan = RoadNetworkEditor.Plan(em, m_PreviewCurve, Section, Vertical, GameSession.TerraformContext);
                m_PlannedCurve = m_PreviewCurve;
                m_PlannedMode = Vertical;
                m_PlannedVersion = version;
                m_PlannedHalfWidth = Section.HalfWidth;
            }

            m_PreviewValid = m_Plan.Valid;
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

                    CommandQueue.Enqueue(new BuildRoadCommand(m_PreviewCurve, Section, Vertical));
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
            bool structures = false;

            if (m_Mode == Mode.Roundabout)
            {
                if (m_RoundaboutPlan == null)
                {
                    return;
                }

                // The ring as it would be built: carriageway and footway, centred where it would land.
                RoundaboutSpec spec = m_RoundaboutPlan.Spec;
                float3 c = m_RoundaboutPlan.Centre;
                float width = spec.OuterRadius - spec.IslandRadius;
                for (int q = 0; q < 4; q++)
                {
                    Bezier3 arc = RoundaboutDesign.Arc(c, spec.CentreRadius, q * math.PI * 0.5f, (q + 1) * math.PI * 0.5f);
                    m_Builder.AddFlatStrip(arc, arc.Length(), PreviewY, width * 0.5f);
                }

                m_Builder.AddDisc(c, m_HoverSnapped ? 3f : 2f, PreviewY + 0.02f);
                material = !m_RoundaboutPlan.Valid ? m_InvalidMaterial : m_HoverSnapped ? m_SnapMaterial : m_ValidMaterial;
            }
            else if (m_Mode == Mode.Bulldoze)
            {
                if (m_HoverSegment == Entity.Null || world == null || !world.EntityManager.Exists(m_HoverSegment))
                {
                    return;
                }

                RoadSegment s = world.EntityManager.GetComponentData<RoadSegment>(m_HoverSegment);
                m_Builder.AddFlatStrip(s.Curve, s.Length, PreviewY, SegmentCrossSection.HalfWidth(world.EntityManager, m_HoverSegment));
                material = m_BulldozeMaterial;
            }
            else if (m_HasPreviewCurve && m_Plan != null && m_Plan.Profile.Count > 1 && Vertical != RoadVerticalMode.FollowTerrain)
            {
                // Constant slope: the road at its planned heights, viaducts and piers in their own colour.
                m_Builder.AddProfileStrip(m_Plan.Profile, m_Plan.OnStructure, m_Plan.PieceStarts, Section.HalfWidth, PreviewY);
                material = m_PreviewValid ? m_ValidMaterial : m_InvalidMaterial;
                structures = true;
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

            if (m_Mode != Mode.Bulldoze && m_Mode != Mode.Roundabout)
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
            if (structures)
            {
                var deckParams = new RenderParams(m_PreviewValid ? m_StructureMaterial : m_InvalidMaterial)
                {
                    shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off,
                };
                Graphics.RenderMesh(deckParams, m_PreviewMesh, RoadMeshBuilder.MarkingSubMesh, Matrix4x4.identity);
            }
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

            const float width = 480f;
            const float height = 64f;
            m_ToolbarRect = new Rect(10f, Screen.height - height - 10f, width, height);
            ToolCoordinator.SetPanel(this, m_ToolbarRect);
            GUILayout.BeginArea(m_ToolbarRect, GUI.skin.box);
            GUILayout.BeginHorizontal();
            ToolButton("1 Road", Mode.StraightRoad);
            ToolButton("2 Curved road", Mode.CurvedRoad);
            ToolButton("3 Bulldoze", Mode.Bulldoze);
            ToolButton("O Roundabout", Mode.Roundabout);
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
                    return (m_PointCount == 0 ? Translations.T("Click where the road starts.") : Translations.T("Click where it ends. Esc to stop."))
                        + "\n" + PlanLine();
                case Mode.CurvedRoad:
                    return (m_PointCount == 0 ? Translations.T("Click where the road starts.")
                        : m_PointCount == 1 ? Translations.T("Click the bend point.") : Translations.T("Click where it ends. Esc to stop."))
                        + "\n" + PlanLine();
                case Mode.Bulldoze:
                    return Translations.T("Click or drag over roads to remove them.");
                case Mode.Roundabout:
                    return RoundaboutLine();
                default:
                    return Translations.T("Pick a tool. F3 debug overlay.");
            }
        }

        /// <summary>What the roundabout under the cursor would be, or why it cannot be built there.</summary>
        string RoundaboutLine()
        {
            RoundaboutSize size = RoundaboutSize;
            RoundaboutSpec spec = RoundaboutDesign.Spec(size);
            string what = Translations.T("{0}, {1} across.", Translations.T(RoundaboutDesign.Name(size)), DisplayUnits.Length(spec.InscribedDiameter));
            RoundaboutPlan plan = m_RoundaboutPlan;
            if (plan == null)
            {
                return Translations.T("Click a junction, a road or open ground.") + "\n" + what;
            }

            if (!plan.Valid)
            {
                return what + " " + RoundaboutProblem(plan.Issue);
            }

            string where = plan.Junction != Entity.Null
                ? Translations.T("Click to turn this junction into a roundabout.")
                : plan.Road != Entity.Null
                    ? Translations.T("Click to put a roundabout on this road.")
                    : Translations.T("Click to place a roundabout; draw roads to it later.");
            return where + "\n" + what + " " + Translations.T("{0} roads join it.", plan.ArmAngles.Count);
        }

        static string RoundaboutProblem(RoundaboutPlan.Problem problem) => problem switch
        {
            RoundaboutPlan.Problem.OutsideMap => Translations.T("Leaves the map."),
            RoundaboutPlan.Problem.Water => Translations.T("Cannot be built in water."),
            RoundaboutPlan.Problem.OnStructure => Translations.T("A viaduct passes here."),
            RoundaboutPlan.Problem.RoadTooClose => Translations.T("A road passes too close to the ring."),
            RoundaboutPlan.Problem.ArmsTooClose => Translations.T("Two roads would join the ring too close together. Try a bigger size."),
            RoundaboutPlan.Problem.JunctionTooClose => Translations.T("A junction is too close to the ring."),
            _ => string.Empty,
        };

        /// <summary>The vertical mode's name, translated.</summary>
        public static string VerticalName(RoadVerticalMode mode) => mode switch
        {
            RoadVerticalMode.ConstantSlopeGraded => Translations.T("Constant slope, adapt the terrain"),
            RoadVerticalMode.ConstantSlopeElevated => Translations.T("Constant slope, elevated where high"),
            _ => Translations.T("Follow the terrain"),
        };

        /// <summary>
        /// What the road being drawn would be: its slope mode (G changes it), its
        /// grade against the limit, earthworks, viaduct and price, or why it cannot be built.
        /// </summary>
        string PlanLine()
        {
            string mode = Translations.T("{0} (G to change).", VerticalName(Vertical));
            RoadPlan plan = m_Plan;
            if (plan == null || m_PointCount == 0 || !m_HasPreviewCurve)
            {
                return mode;
            }

            if (!plan.Valid)
            {
                return mode + " " + Problem(plan);
            }

            string line = mode + " " + Translations.T("Grade {0} (limit {1}).",
                DisplayUnits.Permille((int)math.round(plan.Grade * 1000f)), DisplayUnits.Permille((int)math.round(plan.MaxGrade * 1000f)));
            if (plan.Earthworks.Volume > 1.0)
            {
                line += " " + Translations.T("Earthworks {0}.", DisplayUnits.Volume(plan.Earthworks.Volume));
            }

            if (plan.Structures.Length > 0.0)
            {
                line += " " + Translations.T("Viaduct {0}.", DisplayUnits.Length(plan.Structures.Length));
            }

            if (plan.GradeSeparations > 0)
            {
                line += " " + Translations.T("Passes over or under {0} roads.", plan.GradeSeparations);
            }

            if (plan.TotalCost > 0.0)
            {
                line += " " + Translations.T("Costs {0}.", DisplayUnits.Money(plan.TotalCost));
            }

            return line;
        }

        static string Problem(RoadPlan plan) => plan.Issue switch
        {
            RoadPlan.Problem.TooSteep => Translations.T("Too steep: {0}, the limit for this road is {1}.",
                DisplayUnits.Permille((int)math.round(plan.Grade * 1000f)), DisplayUnits.Permille((int)math.round(plan.MaxGrade * 1000f))),
            RoadPlan.Problem.Water => Translations.T("Cannot run through water here."),
            RoadPlan.Problem.CrossingHeight => Translations.T("Crosses a road at a height where it can neither join nor clear it."),
            RoadPlan.Problem.OutsideMap => Translations.T("Leaves the map."),
            RoadPlan.Problem.BadCrossSection => Translations.T("The road's cross-section is not valid."),
            _ => Translations.T("Too short."),
        };
    }
}
