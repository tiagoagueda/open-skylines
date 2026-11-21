using OpenSkylines.Commands;
using OpenSkylines.Core;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Roads.Bridges;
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
    /// cancel the current road (a second press leaves the tool). While drawing:
    /// G slope mode, B bridge type, Page Up / Page Down the height of new road
    /// ends above the ground (Shift for 5 m steps).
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

        /// <summary>
        /// How new roads meet the ground: follow the terrain, or a constant slope
        /// from end to end with the ground cut and filled, or with viaducts where
        /// the road runs high. Set by the toolbar, the G key and the <c>road slope</c> console command.
        /// </summary>
        public static RoadVerticalMode Vertical { get; set; }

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

        /// <summary>
        /// The bridge type new elevated roads are built with; Auto picks the
        /// cheapest that does each span. Set by the roads menu, the B key and the
        /// <c>road bridge</c> console command.
        /// </summary>
        public static BridgeStyle Bridge { get; set; }

        /// <summary>The next bridge type, for the B key.</summary>
        public static BridgeStyle NextBridge(BridgeStyle style) =>
            style == BridgeStyle.Suspension ? BridgeStyle.Auto : style + 1;

        /// <summary>
        /// How high above the ground new road ends stand where they do not join a
        /// road, in metres (constant slopes only). Set by Page Up / Page Down, the
        /// roads menu and the <c>road height</c> console command.
        /// </summary>
        public static float Elevation
        {
            get => s_Elevation;
            set => s_Elevation = math.clamp(math.round(value), 0f, RoadShape.MaxElevation);
        }

        static float s_Elevation;

        /// <summary>What new roads are built with besides their curve, slope and cross-section.</summary>
        public static RoadShape Shape => new RoadShape(Bridge, Elevation, Elevation);

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            s_Section = null;
            Vertical = RoadVerticalMode.FollowTerrain;
            VerticalChanged = null;
            Bridge = BridgeStyle.Auto;
            s_Elevation = 0f;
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
        RoadShape m_PlannedShape;
        uint m_PlannedVersion;
        float m_PlannedHalfWidth;
        bool m_HasPreviewCurve;
        Entity m_HoverSegment;
        Entity m_LastBulldozed;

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
            bool drawing = m_Mode == Mode.StraightRoad || m_Mode == Mode.CurvedRoad;
            if (plain && keyboard.gKey.wasPressedThisFrame && drawing)
            {
                SetVertical(NextVertical(Vertical));
            }

            if (plain && keyboard.bKey.wasPressedThisFrame && drawing)
            {
                Bridge = NextBridge(Bridge);
            }

            if (drawing && (keyboard.pageUpKey.wasPressedThisFrame || keyboard.pageDownKey.wasPressedThisFrame))
            {
                float step = keyboard.shiftKey.isPressed ? 5f : 1f;
                Elevation += keyboard.pageUpKey.wasPressedThisFrame ? step : -step;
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

            m_Hover = RoadNetworkEditor.SnapPoint(em, ground, out m_HoverSnapped);
            UpdatePreviewCurve(em);

            if (mouse.leftButton.wasPressedThisFrame)
            {
                Click();
            }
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
            RoadShape shape = Shape;
            bool same = m_Plan != null && m_PlannedMode == Vertical && m_PlannedVersion == version &&
                        m_PlannedShape.Bridge == shape.Bridge && m_PlannedShape.StartElevation == shape.StartElevation &&
                        math.abs(m_PlannedHalfWidth - Section.HalfWidth) < 0.01f &&
                        math.distancesq(m_PlannedCurve.A, m_PreviewCurve.A) < 0.01f && math.distancesq(m_PlannedCurve.B, m_PreviewCurve.B) < 0.25f &&
                        math.distancesq(m_PlannedCurve.C, m_PreviewCurve.C) < 0.25f && math.distancesq(m_PlannedCurve.D, m_PreviewCurve.D) < 0.25f;
            if (!same)
            {
                m_Plan = RoadNetworkEditor.Plan(em, m_PreviewCurve, Section, Vertical, GameSession.TerraformContext, shape);
                m_PlannedShape = shape;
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

                    CommandQueue.Enqueue(new BuildRoadCommand(m_PreviewCurve, Section, Vertical, Shape));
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
            else if (m_HasPreviewCurve && m_Plan != null && m_Plan.Profile.Count > 1 && Vertical != RoadVerticalMode.FollowTerrain)
            {
                // Constant slope: the road at its planned heights, bridges with their piers, pylons and cables in their own colour.
                bool bridges = m_Plan.Bridges.Count > 0;
                m_Builder.AddProfileStrip(m_Plan.Profile, m_Plan.OnStructure, m_Plan.PieceStarts, Section.HalfWidth, PreviewY, piers: !bridges);
                for (int piece = 0; piece < m_Plan.Bridges.Count && piece < m_Plan.PieceStarts.Count; piece++)
                {
                    int from = m_Plan.PieceStarts[piece];
                    int to = piece + 1 < m_Plan.PieceStarts.Count ? m_Plan.PieceStarts[piece + 1] : m_Plan.Profile.Count;
                    var points = new float3[to - from];
                    m_Plan.Profile.CopyTo(from, points, 0, points.Length);
                    var spans = new System.Collections.Generic.List<BridgeSpan>();
                    foreach (BridgeStructure structure in m_Plan.Bridges[piece].Structures) spans.AddRange(structure.Spans);
                    m_Builder.AddBridges(new BridgePath(points), spans, Section.HalfWidth, RoadMeshBuilder.MarkingSubMesh, RoadMeshBuilder.MarkingSubMesh);
                }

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
                    return (m_PointCount == 0 ? Translations.T("Click where the road starts.") : Translations.T("Click where it ends. Esc to stop."))
                        + "\n" + PlanLine();
                case Mode.CurvedRoad:
                    return (m_PointCount == 0 ? Translations.T("Click where the road starts.")
                        : m_PointCount == 1 ? Translations.T("Click the bend point.") : Translations.T("Click where it ends. Esc to stop."))
                        + "\n" + PlanLine();
                case Mode.Bulldoze:
                    return Translations.T("Click or drag over roads to remove them.");
                default:
                    return Translations.T("Pick a tool. F3 debug overlay.");
            }
        }

        /// <summary>The bridge choice's name, translated.</summary>
        public static string BridgeName(BridgeStyle style) => style switch
        {
            BridgeStyle.Viaduct => Translations.T("Viaduct bridges"),
            BridgeStyle.Girder => Translations.T("Girder bridges"),
            BridgeStyle.Arch => Translations.T("Arch bridges"),
            BridgeStyle.CableStayed => Translations.T("Cable-stayed bridges"),
            BridgeStyle.Suspension => Translations.T("Suspension bridges"),
            _ => Translations.T("Bridge type chosen by span"),
        };

        /// <summary>A bridge type's name, translated.</summary>
        public static string BridgeTypeName(BridgeType type) => type switch
        {
            BridgeType.Girder => Translations.T("Girder"),
            BridgeType.Arch => Translations.T("Arch"),
            BridgeType.CableStayed => Translations.T("Cable-stayed"),
            BridgeType.Suspension => Translations.T("Suspension"),
            _ => Translations.T("Viaduct"),
        };

        static string BridgeProblem(BridgeIssue issue) => issue.Kind switch
        {
            BridgeIssueKind.LowClearance => Translations.T("Too low over {0}: raise the road {1}.", ObstacleName(issue.Over), DisplayUnits.Length(issue.Short)),
            BridgeIssueKind.StyleCannotSpan => Translations.T("A {0} bridge cannot span this gap: {1} too long (B to change).",
                BridgeTypeName(issue.Type).ToLowerInvariant(), DisplayUnits.Length(issue.Short)),
            _ => Translations.T("No bridge spans this gap: {0} too long.", DisplayUnits.Length(issue.Short)),
        };

        static string ObstacleName(ObstacleKind kind) => kind switch
        {
            ObstacleKind.Channel => Translations.T("the shipping channel"),
            ObstacleKind.Water => Translations.T("the water"),
            ObstacleKind.Road => Translations.T("a road"),
            ObstacleKind.Rail => Translations.T("a railway"),
            ObstacleKind.Building => Translations.T("a building"),
            _ => Translations.T("a structure"),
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
            if (Vertical != RoadVerticalMode.FollowTerrain)
            {
                mode += " " + Translations.T("New ends {0} above the ground (Page Up / Page Down).", DisplayUnits.Length(Elevation));
            }

            if (Vertical == RoadVerticalMode.ConstantSlopeElevated)
            {
                mode += " " + Translations.T("{0} (B to change).", BridgeName(Bridge));
            }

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
                BridgeSpan main = plan.MainSpan;
                line += main.Length > 0f
                    ? " " + Translations.T("Bridge {0}, longest span {1} ({2}).", DisplayUnits.Length((float)plan.Structures.Length),
                        DisplayUnits.Length(main.Length), BridgeTypeName(main.Type).ToLowerInvariant())
                    : " " + Translations.T("Viaduct {0}.", DisplayUnits.Length((float)plan.Structures.Length));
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
            RoadPlan.Problem.Bridge => BridgeProblem(plan.BridgeIssue),
            RoadPlan.Problem.Pier => Translations.T("A bridge's pier stands in the way."),
            RoadPlan.Problem.OutsideMap => Translations.T("Leaves the map."),
            RoadPlan.Problem.BadCrossSection => Translations.T("The road's cross-section is not valid."),
            _ => Translations.T("Too short."),
        };
    }
}
