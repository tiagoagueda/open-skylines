using OpenSquare.Commands;
using OpenSquare.Core;
using OpenSquare.Core.Setup;
using OpenSquare.Core.Roads;
using OpenSquare.Core.Roads.Bridges;
using OpenSquare.Core.Roads.Lanes;
using OpenSquare.Core.Terrain;
using OpenSquare.Core.Underground;
using OpenSquare.Presentation.Rendering;
using OpenSquare.Presentation.Roads;
using OpenSquare.Simulation.Roads;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.InputSystem;
using OpenSquare.Core.Localization;

namespace OpenSquare.Presentation.Tools
{
    /// <summary>
    /// Road building and bulldozing. Shows a preview that snaps exactly like the
    /// simulation will, and hands the result to the simulation as a command.
    ///
    /// Keys: 1 straight road, 2 curved road, 3 bulldoze, Esc or right click to
    /// cancel the current road (a second press leaves the tool). While drawing:
    /// G slope mode, B bridge type, [ and ] the height of new road
    /// ends above the ground (Shift for 5 m steps).
    ///
    /// The HUD shows the tool buttons and the hint (see Hint).
    /// </summary>
    public sealed partial class RoadTool : MonoBehaviour
    {
        public enum Mode
        {
            None,
            StraightRoad,
            CurvedRoad,
            Bulldoze,
            /// <summary>Click a road to rebuild it with the tool's cross-section (preset and supplements).</summary>
            Upgrade,
            /// <summary>Click a junction, or a point along a road, to change who goes first there.</summary>
            Junction,

            /// <summary>Places a roundabout on a junction, on a road or on open ground.</summary>
            Roundabout,

            /// <summary>Draws a rectangle of streets (issue #686, RoadTool.Grid.cs).</summary>
            Grid,

            /// <summary>Paints a speed limit over an area (issue #734, RoadTool.SpeedZone.cs).</summary>
            SpeedZone,
        }

        /// <summary>A junction (or a point along a road) the junction tool picked, for the junction panel.</summary>
        public struct JunctionPick
        {
            public bool Has;

            /// <summary>Where the player clicked: the node's position, or the point on the road.</summary>
            public float3 Point;

            /// <summary>The node, or Entity.Null when the point is along a road with no node yet.</summary>
            public Entity Node;
        }

        /// <summary>What the junction tool picked; the junction panel shows it.</summary>
        public static JunctionPick Picked { get; private set; }

        /// <summary>Raised when <see cref="Picked"/> changes.</summary>
        public static event System.Action PickChanged;

        public static void ClearPick()
        {
            Picked = default;
            PickChanged?.Invoke();
        }

        /// <summary>
        /// True while the upgrade tool's next click takes a built road's lanes into
        /// <see cref="Section"/> instead of rebuilding the road (the lane editor's
        /// pick button; Ctrl+click does the same). Cleared by the pick.
        /// </summary>
        public static bool PickingLanes { get; set; }

        /// <summary>Raised when a built road's lanes were taken into <see cref="Section"/>.</summary>
        public static event System.Action LanesPicked;

        const float PreviewY = 0.8f;

        static CrossSection s_Section;

        /// <summary>
        /// The cross-section new roads are built with: a preset, maybe changed with
        /// <see cref="CrossSectionEdits"/>. Defaults to the default preset for the
        /// game's traffic side. Set by the road panel and the <c>road</c> console command.
        /// </summary>
        public static CrossSection Section
        {
            get => s_Section ??= WithStarterLines(RoadNetworkEditor.DefaultCrossSection());
            set => s_Section = value?.Clone();
        }

        /// <summary>
        /// Whether a street picked from the roads menu comes with its starter
        /// water main and low-voltage cable (issue #638); off, the streets are
        /// bare. This machine's choice (the road menu's switch), not the city's.
        /// </summary>
        public static bool StarterLines { get; set; } = true;

        /// <summary>
        /// A preset as the road tool takes it: with its starter lines while
        /// <see cref="StarterLines"/> is on, leaving out a utility the scenario
        /// still locks and a line another level of government owns (issue #818:
        /// a road holding one could not be removed by the city).
        /// </summary>
        public static CrossSection WithStarterLines(CrossSection preset)
        {
            if (preset == null || !StarterLines)
            {
                return preset;
            }

            return RoadPresets.WithStarterLines(preset, MayLayLine);
        }

        static bool MayLayLine(RoadSupplement line)
        {
            (Core.Networks.UtilityKind kind, ushort rating) = RoadSupplements.Module(line);
            Core.Utilities.LineType type = Core.Utilities.UtilityCatalog.ForModule(kind, rating);
            if (type != null && Core.Utilities.Transmission.StateOwns(Core.Utilities.UtilityRules.Current, type))
            {
                return false;
            }

            World world = World.DefaultGameObjectInjectionWorld;
            return world == null || !world.IsCreated || Simulation.Utilities.UtilityEditor.Unlocked(world.EntityManager, kind);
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
            RoadVerticalMode.ConstantSlopeElevated => RoadVerticalMode.ConstantSlopeTunnel,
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
            style == BridgeStyle.VerticalLift ? BridgeStyle.Auto : style + 1;

        /// <summary>
        /// How high above the ground new road ends stand where they do not join a
        /// road, in metres (constant slopes only); below the ground (negative)
        /// when tunnelling, down to <see cref="RoadShape.MaxDepth"/>, so a road
        /// can start or end underground, e.g. low on the shore of a river it
        /// tunnels under. Set by [ and ] while drawing, the roads menu and the
        /// <c>road height</c> console command.
        /// </summary>
        public static float Elevation
        {
            get => Vertical.Tunnels() ? s_Elevation : math.max(0f, s_Elevation);
            set => s_Elevation = math.clamp(math.round(value), Vertical.Tunnels() ? -RoadShape.MaxDepth : 0f, RoadShape.MaxElevation);
        }

        /// <summary>Where new road ends stand, in words: so far above or below the ground.</summary>
        public static string ElevationText() => Elevation < 0f
            ? Translations.T("New road ends {0} below the ground.", DisplayUnits.Length(-Elevation))
            : Translations.T("New road ends {0} above the ground.", DisplayUnits.Length(Elevation));

        static float s_Elevation;

        /// <summary>What new roads are built with besides their curve, slope and cross-section.</summary>
        public static RoadShape Shape => new RoadShape(Bridge, Elevation, Elevation) { Walls = Walls };

        /// <summary>
        /// New roads hold their cuttings and embankments with retaining walls
        /// instead of slopes (issue #571): they take only their own width, at the
        /// walls' price. Set by the roads menu's height row and the
        /// <c>road walls</c> console command.
        /// </summary>
        public static bool Walls { get; set; }
        /// How tunnels of new roads are dug, or null for the method the ground
        /// suggests. Set by the roads menu, the M key while drawing a tunnelled
        /// road and the <c>road dig</c> console command.
        /// </summary>
        public static DigMethod? Dig { get; set; }

        /// <summary>The next dig choice: suggested, cut and cover, boring machine, drill and blast, immersed tube.</summary>
        public static DigMethod? NextDig(DigMethod? dig) => dig switch
        {
            null => DigMethod.CutAndCover,
            DigMethod.CutAndCover => DigMethod.TunnelBoring,
            DigMethod.TunnelBoring => DigMethod.DrillAndBlast,
            DigMethod.DrillAndBlast => DigMethod.ImmersedTube,
            _ => null,
        };

        /// <summary>
        /// How the bores of new roads' tunnels are laid out. Set by Shift+M while
        /// drawing a tunnelled road and the <c>road bores</c> console command.
        /// </summary>
        public static TunnelLayout Layout { get; set; }

        /// <summary>
        /// The utility lines a tunnelled road carries besides its own (power,
        /// fibre, water, gas, heating). Set by the roads menu and the
        /// <c>road services</c> console command; used in tunnel mode only.
        /// </summary>
        public static TunnelServices Services { get; set; }

        /// <summary>The cross-section new roads are built with: <see cref="Section"/>, with the tunnel's services in tunnel mode.</summary>
        public static CrossSection BuildSection => Vertical.Tunnels() ? TunnelServicePresets.Apply(Section, Services) : Section;

        /// <summary>The next bore layout: as the rules suggest, one bore, twin bores.</summary>
        public static TunnelLayout NextLayout(TunnelLayout layout) => layout switch
        {
            TunnelLayout.Auto => TunnelLayout.SingleBore,
            TunnelLayout.SingleBore => TunnelLayout.TwinBore,
            _ => TunnelLayout.Auto,
        };

        /// <summary>The layout's name, translated.</summary>
        public static string LayoutName(TunnelLayout layout) => layout switch
        {
            TunnelLayout.SingleBore => Translations.T("One bore"),
            TunnelLayout.TwinBore => Translations.T("Twin bores"),
            _ => Translations.T("Bores as the rules suggest"),
        };

        /// <summary>The dig choice's name, translated.</summary>
        public static string DigName(DigMethod? dig) =>
            dig == null ? Translations.T("Dig method suggested by the ground") : Translations.T(DigPlanner.Name(dig.Value));

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            s_Section = null;
            StarterLines = true;
            Vertical = RoadVerticalMode.FollowTerrain;
            RoundaboutSize = RoundaboutSize.SingleLane;
            VerticalChanged = null;
            Bridge = BridgeStyle.Auto;
            Walls = false;
            s_Elevation = 0f;
            Dig = null;
            Picked = default;
            PickChanged = null;
            PickingLanes = false;
            LanesPicked = null;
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
        DigMethod? m_PlannedDig;
        TunnelLayout m_PlannedLayout;
        TunnelServices m_PlannedServices;
        bool m_HasPreviewCurve;
        Entity m_HoverSegment;
        Entity m_HoverNode;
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
            if (m_DeckMesh != null) Destroy(m_DeckMesh);
            if (m_GridBadMesh != null) Destroy(m_GridBadMesh);
        }

        // ---------- A second deck in the preview (issue #569) ----------

        static Bezier3 s_DeckLine;
        static float s_DeckHalfWidth;
        static bool s_DeckValid;
        static int s_DeckFrame = -1;
        Mesh m_DeckMesh;
        readonly RoadMeshBuilder m_DeckBuilder = new RoadMeshBuilder();

        /// <summary>
        /// Draws a second deck in the road tool's preview this frame, at its
        /// own heights (the line <see cref="RoadNetworkEditor.PlanDeck"/> gives,
        /// the one <see cref="AddStructureDeckCommand"/> builds): the
        /// structure's colour when it can be built, red when not. The "Second
        /// deck" tools call it every frame they point at a structure.
        /// </summary>
        public static void ShowDeck(in Bezier3 line, float halfWidth, bool valid)
        {
            s_DeckLine = line;
            s_DeckHalfWidth = halfWidth;
            s_DeckValid = valid;
            s_DeckFrame = Time.frameCount;
        }

        void DrawDeck()
        {
            if (s_DeckFrame != Time.frameCount) return;
            if (m_DeckMesh == null)
            {
                m_DeckMesh = new Mesh { name = "Road Tool Deck Preview" };
                m_DeckMesh.MarkDynamic();
            }

            float3[] profile = RoadGrading.CurveProfile(s_DeckLine);
            var onStructure = new bool[profile.Length];
            for (int k = 0; k < onStructure.Length; k++) onStructure[k] = true;
            m_DeckBuilder.Clear();
            m_DeckBuilder.AddProfileStrip(profile, onStructure, System.Array.Empty<int>(), s_DeckHalfWidth, 0.3f, piers: false);
            m_DeckBuilder.ToMesh(m_DeckMesh);
            var deckParams = new RenderParams(s_DeckValid ? m_StructureMaterial : m_InvalidMaterial)
            {
                shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off,
            };
            Graphics.RenderMesh(deckParams, m_DeckMesh, RoadMeshBuilder.MarkingSubMesh, Matrix4x4.identity);
        }

        public void SetMode(Mode mode)
        {
            m_Mode = mode;
            m_PointCount = 0;
            if (mode != Mode.Upgrade)
            {
                PickingLanes = false;
            }

            if (mode != Mode.Junction && Picked.Has)
            {
                ClearPick();
            }

            if (mode != Mode.None)
            {
                ToolCoordinator.Activate(this);
            }
        }

        static RoadTool s_Instance;

        /// <summary>True while the road tool is drawing roads, so B changes the bridge type and nothing else uses it.</summary>
        public static bool DrawingRoad =>
            s_Instance != null && s_Instance.isActiveAndEnabled &&
            (s_Instance.m_Mode == Mode.StraightRoad || s_Instance.m_Mode == Mode.CurvedRoad);

        void OnEnable()
        {
            s_Instance = this;
            ToolCoordinator.Activated += OnOtherToolActivated;
        }

        void OnDisable()
        {
            if (s_Instance == this)
            {
                s_Instance = null;
            }

            ToolCoordinator.Activated -= OnOtherToolActivated;
        }

        void OnOtherToolActivated(object tool)
        {
            if (tool != (object)this)
            {
                m_Mode = Mode.None;
                m_PointCount = 0;
                if (Picked.Has)
                {
                    ClearPick();
                }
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
            bool drawing = m_Mode == Mode.StraightRoad || m_Mode == Mode.CurvedRoad;
            if (plain && keyboard.uKey.wasPressedThisFrame) SetMode(m_Mode == Mode.Upgrade ? Mode.None : Mode.Upgrade);
            if (plain && keyboard.jKey.wasPressedThisFrame) SetMode(m_Mode == Mode.Junction ? Mode.None : Mode.Junction);
            if (plain && keyboard.gKey.wasPressedThisFrame && drawing)
            {
                SetVertical(NextVertical(Vertical));
            }

            if (plain && keyboard.bKey.wasPressedThisFrame && drawing)
            {
                Bridge = NextBridge(Bridge);
            }

            if (drawing && (keyboard.rightBracketKey.wasPressedThisFrame || keyboard.leftBracketKey.wasPressedThisFrame))
            {
                float step = keyboard.shiftKey.isPressed ? 5f : 1f;
                Elevation += keyboard.rightBracketKey.wasPressedThisFrame ? step : -step;
            }

            if (keyboard.mKey.wasPressedThisFrame && Vertical.Tunnels() && drawing)
            {
                if (plain)
                {
                    Dig = NextDig(Dig);
                }
                else if (keyboard.shiftKey.isPressed && !keyboard.ctrlKey.isPressed && !keyboard.altKey.isPressed)
                {
                    Layout = NextLayout(Layout);
                }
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
                else if (m_Mode == Mode.Junction && Picked.Has) ClearPick();
                else SetMode(Mode.None);
            }

            World world = World.DefaultGameObjectInjectionWorld;
            m_HasHover = false;
            m_HasPreviewCurve = false;
            m_HoverSegment = Entity.Null;
            m_HoverNode = Entity.Null;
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
                else if (BulldozeBlock(em) is string blocked)
                {
                    // A click on a road it may not remove says why by the pointer, as a refused command does (#591).
                    if (mouse.leftButton.wasPressedThisFrame) SentCommands.Tell(blocked);
                }
                else if (m_HoverSegment != Entity.Null && m_HoverSegment != m_LastBulldozed)
                {
                    // Holding the button bulldozes every road the cursor passes over, once each.
                    CommandQueue.Enqueue(new BulldozeRoadCommand(ground) { AsState = ActsAsState });
                    m_LastBulldozed = m_HoverSegment;
                }

                return;
            }

            if (m_Mode == Mode.Grid)
            {
                m_Plan = null;
                UpdateGrid(em, ground, mouse, keyboard);
                return;
            }

            if (m_Mode == Mode.SpeedZone)
            {
                m_Plan = null;
                UpdateSpeedZone(em, ground, mouse, keyboard);
                return;
            }

            if (m_Mode == Mode.Roundabout)
            {
                UpdateRoundabout(em, ground);
                if (mouse.leftButton.wasPressedThisFrame && m_RoundaboutPlan != null && m_RoundaboutPlan.Valid &&
                    RoundaboutStateRefusal(m_RoundaboutPlan) == null)
                {
                    CommandQueue.Enqueue(new BuildRoundaboutCommand(ground, RoundaboutSize) { AsState = ActsAsState });
                }

                return;
            }

            if (m_Mode == Mode.Upgrade)
            {
                m_Hover = ground;
                m_HoverSegment = RoadNetworkEditor.FindSegment(em, ground, RoadSpec.HalfWidth, out _);
                if (mouse.leftButton.wasPressedThisFrame && m_HoverSegment != Entity.Null)
                {
                    if (PickingLanes || keyboard.ctrlKey.isPressed)
                    {
                        // Ctrl+click (or the lane editor's pick button): take the road's lanes to edit, change nothing.
                        Section = SegmentCrossSection.Read(em, m_HoverSegment);
                        PickingLanes = false;
                        LanesPicked?.Invoke();
                    }
                    else
                    {
                        CommandQueue.Enqueue(new SetCrossSectionCommand(ground, Section) { AsState = ActsAsState });
                    }
                }

                return;
            }

            if (m_Mode == Mode.Junction)
            {
                m_Hover = ground;
                m_HoverNode = RoadNetworkEditor.FindNode(em, ground, SetJunctionCommand.Radius);
                if (m_HoverNode == Entity.Null)
                {
                    m_HoverSegment = RoadNetworkEditor.FindSegment(em, ground, RoadSpec.HalfWidth, out float t);
                    if (m_HoverSegment != Entity.Null)
                    {
                        m_Hover = em.GetComponentData<RoadSegment>(m_HoverSegment).Curve.Position(t);
                    }
                }
                else
                {
                    m_Hover = em.GetComponentData<RoadNode>(m_HoverNode).Position;
                }

                if (mouse.leftButton.wasPressedThisFrame)
                {
                    Picked = m_HoverNode != Entity.Null || m_HoverSegment != Entity.Null
                        ? new JunctionPick { Has = true, Point = m_Hover, Node = m_HoverNode }
                        : default;
                    PickChanged?.Invoke();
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

        /// <summary>The player acts as the state (<c>state.grid</c>, god mode): the commands check it again for the issuer (issue #818).</summary>
        static bool ActsAsState => Core.Politics.GovernanceSession.LocalMay(Core.Politics.Permissions.StateGrid);

        /// <summary>Why the road under the cursor may not be bulldozed for the state's line under it, or null (issue #818).</summary>
        string BulldozeRefusal(EntityManager em) =>
            ActsAsState || GameSession.IsScenarioEditor || m_HoverSegment == Entity.Null || !em.Exists(m_HoverSegment)
                ? null
                : Simulation.Utilities.UtilityEditor.RoadRemovalRefusal(SegmentCrossSection.Read(em, m_HoverSegment));

        /// <summary>
        /// Why the bulldozer may not remove the road under the cursor, translated, or null: a landmark's own deck
        /// (#591), which goes only with the landmark, or the state's line under it.
        /// </summary>
        string BulldozeBlock(EntityManager em)
        {
            if (m_HoverSegment == Entity.Null || !em.Exists(m_HoverSegment)) return null;
            if (RoadNetworkEditor.IsLandmarkDeck(em, m_HoverSegment))
            {
                return Translations.T("Part of {0}: remove the landmark to remove its road.", RoadNetworkEditor.LandmarkNameOf(em, m_HoverSegment));
            }

            return BulldozeRefusal(em) is string states ? Translations.T(states) : null;
        }

        static string RoundaboutStateRefusal(RoundaboutPlan plan) =>
            ActsAsState || GameSession.IsScenarioEditor ? null : plan.StateLineRefusal;

        /// <summary>Said while rebuilding a road whose buried lines of another level stay as they are (issue #818), or empty.</summary>
        string KeptLinesNote()
        {
            World w = World.DefaultGameObjectInjectionWorld;
            if (ActsAsState || GameSession.IsScenarioEditor || !m_HasHover || w == null || !w.IsCreated || m_HoverSegment == Entity.Null ||
                !w.EntityManager.Exists(m_HoverSegment))
            {
                return string.Empty;
            }

            CrossSection old = SegmentCrossSection.Read(w.EntityManager, m_HoverSegment);
            return Simulation.Utilities.UtilityEditor.KeepStateModules(old, Section) == Section
                ? string.Empty
                : "\n" + Translations.T("Lines under this road that are not the municipality's stay as they are.");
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
            RoadShape shape = Shape;
            bool same = m_Plan != null && m_PlannedMode == Vertical && m_PlannedVersion == version && m_PlannedDig == Dig && m_PlannedLayout == Layout && m_PlannedServices == Services &&
                        m_PlannedShape.Bridge == shape.Bridge && m_PlannedShape.StartElevation == shape.StartElevation && m_PlannedShape.Walls == shape.Walls &&
                        math.abs(m_PlannedHalfWidth - Section.HalfWidth) < 0.01f &&
                        math.distancesq(m_PlannedCurve.A, m_PreviewCurve.A) < 0.01f && math.distancesq(m_PlannedCurve.B, m_PreviewCurve.B) < 0.25f &&
                        math.distancesq(m_PlannedCurve.C, m_PreviewCurve.C) < 0.25f && math.distancesq(m_PlannedCurve.D, m_PreviewCurve.D) < 0.25f;
            if (!same)
            {
                m_Plan = RoadNetworkEditor.Plan(em, m_PreviewCurve, BuildSection, Vertical, GameSession.TerraformContext, Dig, Layout, shape);
                m_PlannedShape = shape;
                m_PlannedDig = Dig;
                m_PlannedLayout = Layout;
                m_PlannedServices = Services;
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

                    if (AsksTheState(BuildSection))
                    {
                        // The state's road or railway, drawn by the mayor: nothing is built; the button by the hint
                        // asks the state for what was drawn (issues #325 and #608), which builds it if it grants it.
                        OfferToTheState(m_PreviewCurve, BuildSection, (long)math.round(m_Plan != null ? m_Plan.TotalCost * 100.0 : 0.0));
                    }
                    else
                    {
                        CommandQueue.Enqueue(new BuildRoadCommand(m_PreviewCurve, BuildSection, Vertical, Dig, Layout, Shape));
                    }

                    // Keep drawing from where this road ended.
                    m_Start = m_Hover;
                    m_PointCount = 1;
                    break;
            }
        }

        /// <summary>Leaves the road just drawn to be asked of the state (<see cref="StateAsks"/>): as drawn now, whatever is changed afterwards.</summary>
        void OfferToTheState(Core.Roads.Bezier3 curve, CrossSection section, long estimateCents)
        {
            var command = new LobbyForWorksCommand(curve, section, Vertical, Shape, estimateCents);
            string target = section.Id;
            float3 middle = curve.Position(0.5f);
            StateAsks.Offer(this, Core.Politics.LobbyKind.Works, target, middle.xz,
                share => new LobbyForWorksCommand(command.Curve, command.Section, command.Vertical, command.Shape, command.EstimateCents, share),
                () => this != null && (m_Mode == Mode.StraightRoad || m_Mode == Mode.CurvedRoad) && BuildSection?.Id == target);
        }

        void LateUpdate()
        {
            DrawDeck();
            DrawCapacity(); // roads near capacity while the tool is open (#729, RoadTool.Capacity.cs)
            if (!m_HasHover && !(m_Mode == Mode.Junction && Picked.Has))
            {
                return;
            }

            if (m_Mode == Mode.Grid)
            {
                DrawGrid();
                return;
            }

            if (m_Mode == Mode.SpeedZone)
            {
                DrawSpeedZone();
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
                material = !m_RoundaboutPlan.Valid || RoundaboutStateRefusal(m_RoundaboutPlan) != null ? m_InvalidMaterial
                    : m_HoverSnapped ? m_SnapMaterial : m_ValidMaterial;
            }
            else if (m_Mode == Mode.Bulldoze || m_Mode == Mode.Upgrade)
            {
                if (m_HoverSegment == Entity.Null || world == null || !world.EntityManager.Exists(m_HoverSegment))
                {
                    return;
                }

                // Upgrading shows the new width over the old road.
                RoadSegment s = world.EntityManager.GetComponentData<RoadSegment>(m_HoverSegment);
                float half = m_Mode == Mode.Upgrade ? Section.HalfWidth : SegmentCrossSection.HalfWidth(world.EntityManager, m_HoverSegment);
                m_Builder.AddFlatStrip(s.Curve, s.Length, PreviewY, half);
                material = m_Mode == Mode.Upgrade ? m_ValidMaterial
                    : BulldozeRefusal(world.EntityManager) != null ? m_InvalidMaterial : m_BulldozeMaterial;
            }
            else if (m_Mode == Mode.Junction)
            {
                // A ring round the junction under the cursor (or the point along the road), and one round the picked one.
                if (m_HoverNode != Entity.Null || m_HoverSegment != Entity.Null)
                {
                    m_Builder.AddRing(m_Hover, 8f, 1f, PreviewY + 0.02f);
                }

                if (Picked.Has)
                {
                    m_Builder.AddRing(Picked.Point, 10f, 1.5f, PreviewY + 0.03f);
                }

                material = m_SnapMaterial;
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

            if (m_Mode != Mode.Bulldoze && m_Mode != Mode.Upgrade && m_Mode != Mode.Junction && m_Mode != Mode.Roundabout)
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

        /// <summary>One line telling the player what to do next with the current mode, translated.</summary>
        public string Hint()
        {
            string hint = StateAsks.HintLine(this) is string asked ? ModeHint() + "\n" + asked : ModeHint();
            return CapacityLine() is string full ? hint + "\n" + full : hint;
        }

        string ModeHint()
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
                {
                    World w = World.DefaultGameObjectInjectionWorld;
                    if (m_HasHover && w != null && w.IsCreated && BulldozeBlock(w.EntityManager) is string blocked)
                    {
                        return blocked;
                    }

                    return Translations.T("Click or drag over roads to remove them.");
                }
                case Mode.Roundabout:
                    return RoundaboutLine();
                case Mode.Grid:
                    return GridHint();
                case Mode.SpeedZone:
                    return SpeedZoneHint();
                case Mode.Upgrade:
                    return PickingLanes
                        ? Translations.T("Click a road to take its lanes into the lane editor. Esc to stop.")
                        : Translations.T("Click a road to rebuild it as the road chosen in the roads menu, with its supplements. Ctrl+click takes a road's lanes to edit.")
                          + KeptLinesNote();
                case Mode.Junction:
                    return Picked.Has
                        ? Translations.T("Choose lights, signs and crossings in the junction panel. Esc to pick another.")
                        : Translations.T("Click a junction to change who goes first, or a road to put a toll or a crossing on it.");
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

            if (RoundaboutStateRefusal(plan) is string states)
            {
                return what + " " + Translations.T(states);
            }

            string where = plan.Junction != Entity.Null
                ? Translations.T("Click to turn this junction into a roundabout.")
                : plan.Road != Entity.Null
                    ? Translations.T("Click to put a roundabout on this road.")
                    : Translations.T("Click to place a roundabout; draw roads to it later.");
            string line = where + "\n" + what + " " + Translations.T("{0} roads join it.", plan.ArmAngles.Count);
            if (GameSession.TerraformContext != TerraformContext.ScenarioEditor)
            {
                line += " " + Translations.T("Costs {0}.", DisplayUnits.Money(plan.Construction.Total / 100.0));
                line += " " + Translations.T("Upkeep {0} a year.", DisplayUnits.Money(plan.UpkeepPerYearCents / 100.0));
            }

            if (plan.StateRoad)
            {
                line += " " + (Core.Politics.GovernanceSession.LocalMay(Core.Politics.Permissions.StateRoads)
                    ? Translations.T("A state road: the state pays.")
                    : Translations.T("A state road: only the state builds it."));
            }

            return line;
        }

        static string RoundaboutProblem(RoundaboutPlan.Problem problem) => problem switch
        {
            RoundaboutPlan.Problem.OutsideMap => Translations.T("Leaves the map."),
            RoundaboutPlan.Problem.Water => Translations.T("Cannot be built in water."),
            RoundaboutPlan.Problem.OnStructure => Translations.T("A bridge or tunnel passes here."),
            RoundaboutPlan.Problem.RoadTooClose => Translations.T("A road passes too close to the ring."),
            RoundaboutPlan.Problem.ArmsTooClose => Translations.T("Two roads would join the ring too close together. Try a bigger size."),
            RoundaboutPlan.Problem.TramTrack => Translations.T("Tram track cannot run through a roundabout yet."),
            RoundaboutPlan.Problem.JunctionTooClose => Translations.T("A junction is too close to the ring."),
            _ => string.Empty,
        };

        /// <summary>The bridge choice's name, translated.</summary>
        public static string BridgeName(BridgeStyle style) => style switch
        {
            BridgeStyle.Viaduct => Translations.T("Viaduct bridges"),
            BridgeStyle.Girder => Translations.T("Girder bridges"),
            BridgeStyle.Arch => Translations.T("Arch bridges"),
            BridgeStyle.CableStayed => Translations.T("Cable-stayed bridges"),
            BridgeStyle.Suspension => Translations.T("Suspension bridges"),
            BridgeStyle.Bascule => Translations.T("Bascule bridges (open for boats)"),
            BridgeStyle.Swing => Translations.T("Swing bridges (open for boats)"),
            BridgeStyle.VerticalLift => Translations.T("Vertical lift bridges (open for boats)"),
            _ => Translations.T("Bridge type chosen by span"),
        };

        /// <summary>A bridge type's name, translated.</summary>
        public static string BridgeTypeName(BridgeType type) => type switch
        {
            BridgeType.Girder => Translations.T("Girder"),
            BridgeType.Arch => Translations.T("Arch"),
            BridgeType.CableStayed => Translations.T("Cable-stayed"),
            BridgeType.Suspension => Translations.T("Suspension"),
            BridgeType.Bascule => Translations.T("Bascule"),
            BridgeType.Swing => Translations.T("Swing"),
            BridgeType.VerticalLift => Translations.T("Vertical lift"),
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
            RoadVerticalMode.ConstantSlopeTunnel => Translations.T("Constant slope, elevated where high, tunnel where deep"),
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
                mode += " " + ElevationText() + " " + Translations.T("([ and ] to change; below the ground in tunnel mode).");
            }

            if (Vertical.Elevates())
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

            if (plan.BuildDays > 0 && !GameSetup.Current.Has(Cheats.InstantConstruction))
            {
                // Built over those days and closed meanwhile (RoadWorksSystem).
                line += " " + Translations.T("Built in {0} days, closed until then.", plan.BuildDays);
            }

            if (plan.Tunnel.Length > 0.0)
            {
                line += " " + Translations.T("Tunnel {0} through {1}, {2}, {3} days (M to change).",
                    DisplayUnits.Length((float)plan.Tunnel.Length), Translations.T(GroundModel.Name(plan.Tunnel.Ground)).ToLowerInvariant(),
                    plan.Tunnel.Method.HasValue ? Translations.T(DigPlanner.Name(plan.Tunnel.Method.Value)).ToLowerInvariant() : "?",
                    ConstructionSpeeds.Days(plan.Tunnel.Days, GameSetup.Current.ConstructionSpeed));
                // Built over those days and closed meanwhile (TunnelConstructionSystem); cut and cover closes the roads over it too.
                line += " " + (plan.Tunnel.Method == DigMethod.CutAndCover
                    ? Translations.T("Closed until built, and the roads over it while it is dug.")
                    : Translations.T("Closed until built."));
                if (plan.Tunnel.Wet > 1.0)
                {
                    line += " " + Translations.T("{0} below the water table.", DisplayUnits.Length((float)plan.Tunnel.Wet));
                }

                if (plan.Tunnel.UnderWater > 1.0)
                {
                    line += " " + Translations.T("{0} under water.", DisplayUnits.Length((float)plan.Tunnel.UnderWater));
                }

                TunnelSection bores = plan.Tunnel.Section;
                line += " " + (bores.Bores >= 2
                    ? Translations.T("Twin bores {0} across (Shift+M to change).", DisplayUnits.Length(bores.OuterWidth))
                    : Translations.T("One bore {0} across (Shift+M to change).", DisplayUnits.Length(bores.OuterWidth)));
                string safety = SafetyLine(plan.Tunnel);
                if (safety.Length > 0)
                {
                    line += " " + safety;
                }

                if (plan.Tunnel.SpeedLimitKmh > 0)
                {
                    line += " " + Translations.T("Speed limit inside {0}.", DisplayUnits.Speed(plan.Tunnel.SpeedLimitKmh));
                }

                if (plan.Tunnel.LoadKw > 0.0)
                {
                    line += " " + Translations.T("Draws {0} kW from the power network: connect it within {1} of an end.",
                        plan.Tunnel.LoadKw.ToString("0", System.Globalization.CultureInfo.InvariantCulture), DisplayUnits.Length(Simulation.Underground.TunnelPower.Reach));
                }

                line += " " + TunnelServicePresets.Name(Services) + ".";

                if (plan.Tunnel.RelocateCost > 0.0)
                {
                    line += " " + Translations.T("Moves utility lines in the way for {0}.", DisplayUnits.Money(plan.Tunnel.RelocateCost));
                }
            }

            if (plan.Ramp)
            {
                line += " " + Translations.T("A ramp off a road in the air: elevated where high.");
            }

            if (plan.GradeSeparations > 0)
            {
                line += " " + Translations.T("Passes over or under {0} roads.", plan.GradeSeparations);
            }

            if (!float.IsInfinity(plan.AdvisedSpeedKmh))
            {
                line += " " + Translations.T("Tight curve ({0} radius): traffic slows to {1}.",
                    DisplayUnits.Length(plan.Radius), DisplayUnits.Speed(math.round(plan.AdvisedSpeedKmh)));
            }

            if (plan.TotalCost > 0.0)
            {
                line += " " + Translations.T("Costs {0}.", DisplayUnits.Money(plan.TotalCost));
            }

            if (plan.UpkeepPerYearCents > 0)
            {
                line += " " + Translations.T("Upkeep {0} a year.", DisplayUnits.Money(plan.UpkeepPerYearCents / 100.0));
            }

            if (plan.StateRoad && RoadCosts.IsRail(Section))
            {
                // The state's railways need state.rail (issue #329).
                line += " " + (Core.Politics.GovernanceSession.LocalMay(Core.Politics.Permissions.StateRail)
                    ? Translations.T("A state railway: the state pays.")
                    : Translations.T("A state railway: only the state builds it."));
            }
            else if (plan.StateRoad)
            {
                line += " " + (Core.Politics.GovernanceSession.LocalMay(Core.Politics.Permissions.StateRoads)
                    ? Translations.T("A state road: the state pays.")
                    : Translations.T("A state road: only the state builds it."));
            }

            if (plan.StateRoad && AsksTheState(BuildSection))
            {
                line += " " + Translations.T("Click to draw it, then ask the state for it.");
            }

            return line;
        }

        /// <summary>
        /// True when drawing <paramref name="section"/> asks the state for it
        /// (issue #325): the state's road or railway, which the local player
        /// may not build but whose office lobbies the state.
        /// </summary>
        public static bool AsksTheState(CrossSection section) =>
            section != null && RoadCosts.IsState(section) && GameSession.TerraformContext != TerraformContext.ScenarioEditor
            && !Core.Politics.GovernanceSession.LocalMay(RoadCosts.StatePermission(section))
            && Core.Politics.GovernanceSession.LocalMay(Core.Politics.Permissions.PoliticsLobby)
            && Core.Politics.PoliticsSession.Current != null;

        /// <summary>The safety works a planned tunnel gets, in a few words.</summary>
        static string SafetyLine(in Simulation.Underground.UndergroundTunnels.Result t)
        {
            var parts = new System.Collections.Generic.List<string>();
            if (t.JetFanPairs > 0) parts.Add(Translations.T("{0} jet fan pairs", t.JetFanPairs));
            if (t.VentilationShafts > 0) parts.Add(Translations.T("{0} ventilation shafts", t.VentilationShafts));
            if (t.CrossPassages > 0) parts.Add(Translations.T("{0} cross-passages", t.CrossPassages));
            if (t.ExitShafts > 0) parts.Add(Translations.T("{0} emergency exits", t.ExitShafts));
            if (t.EscapeGallery > 1.0) parts.Add(Translations.T("an escape gallery"));
            if (t.LayBys > 0) parts.Add(Translations.T("{0} lay-bys", t.LayBys));
            return parts.Count == 0 ? "" : Translations.T("Safety: {0}.", string.Join(", ", parts));
        }

        static string Problem(RoadPlan plan) => plan.Issue switch
        {
            RoadPlan.Problem.TooSteep => Translations.T("Too steep: {0}, the limit for this road is {1}.",
                DisplayUnits.Permille((int)math.round(plan.Grade * 1000f)), DisplayUnits.Permille((int)math.round(plan.MaxGrade * 1000f)))
                + (plan.LeastLength > 0f ? " " + Translations.T("It needs to be at least {0} long.", DisplayUnits.Length(plan.LeastLength)) : ""),
            RoadPlan.Problem.Water => Translations.T("Cannot run through water here."),
            RoadPlan.Problem.CrossingHeight => plan.ClearanceShort > 0f
                ? Translations.T("Passes too close under a bridge: {0} short of clearance. Lower the road, or raise it to join.", DisplayUnits.Height(plan.ClearanceShort))
                : Translations.T("Crosses a road at a height where it can neither join nor clear it."),
            RoadPlan.Problem.LevelCrossing => Translations.T("High-speed lines, metros and third-rail lines cannot cross a street on the level: take one over or under the other."),
            RoadPlan.Problem.SystemsApart => Translations.T("{0} track cannot join {1} track: no train runs on both. Keep the two systems apart, or take one over or under the other.",
                Translations.T(Core.Rail.RailPresets.NameParts(plan.ApartKinds.drawn, 1, Core.Rail.Electrification.None).kind),
                Translations.T(Core.Rail.RailPresets.NameParts(plan.ApartKinds.other, 1, Core.Rail.Electrification.None).kind)),
            RoadPlan.Problem.TooTightCurve => plan.Railway
                ? Translations.T("Too tight a curve for this railway: {0} radius, the least is {1}.",
                    DisplayUnits.Length(plan.Radius), DisplayUnits.Length(plan.LeastRadius))
                : Translations.T("Too tight a curve for this road: {0} radius, the least for its design speed is {1}.",
                    DisplayUnits.Length(plan.Radius), DisplayUnits.Length(plan.LeastRadius)),
            RoadPlan.Problem.Bridge => BridgeProblem(plan.BridgeIssue),
            RoadPlan.Problem.Pier => Translations.T("A bridge's pier stands in the way."),
            RoadPlan.Problem.HeightLimit => plan.HeightLimitSource == Core.Terrain.Layers.HeightLimitSource.ProtectedView
                ? Translations.T("The raised road would block a protected view: {0} too tall.", DisplayUnits.Height(plan.HeightLimitShort))
                : Translations.T("The raised road would rise above the height limit: {0} too tall.", DisplayUnits.Height(plan.HeightLimitShort)),
            RoadPlan.Problem.OutsideMap => Translations.T("Leaves the map."),
            RoadPlan.Problem.BadCrossSection => Translations.T("The road's cross-section is not valid."),
            RoadPlan.Problem.Tunnel => Translations.T(plan.Tunnel.Problem)
                + (float.IsNaN(plan.Tunnel.Deeper) || plan.Tunnel.Deeper <= 0f ? "" : " " + Translations.T("It would clear it {0} deeper.", DisplayUnits.Length(plan.Tunnel.Deeper))),
            _ => Translations.T("Too short."),
        };
    }
}
