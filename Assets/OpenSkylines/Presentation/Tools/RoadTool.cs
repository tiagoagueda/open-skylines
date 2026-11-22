using OpenSkylines.Commands;
using OpenSkylines.Core;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Roads.Lanes;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Underground;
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
            /// <summary>Click a road to rebuild it with the tool's cross-section (preset and supplements).</summary>
            Upgrade,
            /// <summary>Click a junction, or a point along a road, to change who goes first there.</summary>
            Junction,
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
            RoadVerticalMode.ConstantSlopeElevated => RoadVerticalMode.ConstantSlopeTunnel,
            _ => RoadVerticalMode.FollowTerrain,
        };

        /// <summary>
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
            Vertical = RoadVerticalMode.FollowTerrain;
            VerticalChanged = null;
            Dig = null;
            Picked = default;
            PickChanged = null;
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
        DigMethod? m_PlannedDig;
        bool m_HasPreviewCurve;
        Entity m_HoverSegment;
        Entity m_HoverNode;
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
            if (mode != Mode.Junction && Picked.Has)
            {
                ClearPick();
            }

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
            if (plain && keyboard.uKey.wasPressedThisFrame) SetMode(m_Mode == Mode.Upgrade ? Mode.None : Mode.Upgrade);
            if (plain && keyboard.jKey.wasPressedThisFrame) SetMode(m_Mode == Mode.Junction ? Mode.None : Mode.Junction);
            if (plain && keyboard.gKey.wasPressedThisFrame && (m_Mode == Mode.StraightRoad || m_Mode == Mode.CurvedRoad))
            {
                SetVertical(NextVertical(Vertical));
            }

            if (keyboard.mKey.wasPressedThisFrame && Vertical.Tunnels() && (m_Mode == Mode.StraightRoad || m_Mode == Mode.CurvedRoad))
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
                else if (m_HoverSegment != Entity.Null && m_HoverSegment != m_LastBulldozed)
                {
                    // Holding the button bulldozes every road the cursor passes over, once each.
                    CommandQueue.Enqueue(new BulldozeRoadCommand(ground));
                    m_LastBulldozed = m_HoverSegment;
                }

                return;
            }

            if (m_Mode == Mode.Upgrade)
            {
                m_Hover = ground;
                m_HoverSegment = RoadNetworkEditor.FindSegment(em, ground, RoadSpec.HalfWidth, out _);
                if (mouse.leftButton.wasPressedThisFrame && m_HoverSegment != Entity.Null)
                {
                    CommandQueue.Enqueue(new SetCrossSectionCommand(ground, Section));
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
            bool same = m_Plan != null && m_PlannedMode == Vertical && m_PlannedVersion == version && m_PlannedDig == Dig &&
                        math.abs(m_PlannedHalfWidth - Section.HalfWidth) < 0.01f &&
                        math.distancesq(m_PlannedCurve.A, m_PreviewCurve.A) < 0.01f && math.distancesq(m_PlannedCurve.B, m_PreviewCurve.B) < 0.25f &&
                        math.distancesq(m_PlannedCurve.C, m_PreviewCurve.C) < 0.25f && math.distancesq(m_PlannedCurve.D, m_PreviewCurve.D) < 0.25f;
            if (!same)
            {
                m_Plan = RoadNetworkEditor.Plan(em, m_PreviewCurve, Section, Vertical, GameSession.TerraformContext, Dig, Layout);
                m_PlannedDig = Dig;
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

                    CommandQueue.Enqueue(new BuildRoadCommand(m_PreviewCurve, Section, Vertical, Dig, Layout));
                    // Keep drawing from where this road ended.
                    m_Start = m_Hover;
                    m_PointCount = 1;
                    break;
            }
        }

        void LateUpdate()
        {
            if (!m_HasHover && !(m_Mode == Mode.Junction && Picked.Has))
            {
                return;
            }

            World world = World.DefaultGameObjectInjectionWorld;
            m_Builder.Clear();
            Material material;
            bool structures = false;

            if (m_Mode == Mode.Bulldoze || m_Mode == Mode.Upgrade)
            {
                if (m_HoverSegment == Entity.Null || world == null || !world.EntityManager.Exists(m_HoverSegment))
                {
                    return;
                }

                // Upgrading shows the new width over the old road.
                RoadSegment s = world.EntityManager.GetComponentData<RoadSegment>(m_HoverSegment);
                float half = m_Mode == Mode.Upgrade ? Section.HalfWidth : SegmentCrossSection.HalfWidth(world.EntityManager, m_HoverSegment);
                m_Builder.AddFlatStrip(s.Curve, s.Length, PreviewY, half);
                material = m_Mode == Mode.Upgrade ? m_ValidMaterial : m_BulldozeMaterial;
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

            if (m_Mode != Mode.Bulldoze && m_Mode != Mode.Upgrade && m_Mode != Mode.Junction)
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
                case Mode.Upgrade:
                    return Translations.T("Click a road to rebuild it as the road chosen in the roads menu, with its supplements.");
                case Mode.Junction:
                    return Picked.Has
                        ? Translations.T("Choose lights, signs and crossings in the junction panel. Esc to pick another.")
                        : Translations.T("Click a junction to change who goes first, or a road to put a toll or a crossing on it.");
                default:
                    return Translations.T("Pick a tool. F3 debug overlay.");
            }
        }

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

            if (plan.Tunnel.Length > 0.0)
            {
                line += " " + Translations.T("Tunnel {0} through {1}, {2}, {3} days (M to change).",
                    DisplayUnits.Length((float)plan.Tunnel.Length), Translations.T(GroundModel.Name(plan.Tunnel.Ground)).ToLowerInvariant(),
                    plan.Tunnel.Method.HasValue ? Translations.T(DigPlanner.Name(plan.Tunnel.Method.Value)).ToLowerInvariant() : "?",
                    plan.Tunnel.Days);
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

                if (plan.Tunnel.RelocateCost > 0.0)
                {
                    line += " " + Translations.T("Moves utility lines in the way for {0}.", DisplayUnits.Money(plan.Tunnel.RelocateCost));
                }
            }

            if (plan.GradeSeparations > 0)
            {
                line += " " + Translations.T("Passes over or under {0} roads.", plan.GradeSeparations);
            }

            if (plan.TotalCost > 0.0)
            {
                line += " " + Translations.T("Costs {0}.", DisplayUnits.Money(plan.TotalCost));
            }

            if (plan.UpkeepPerYearCents > 0)
            {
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
                DisplayUnits.Permille((int)math.round(plan.Grade * 1000f)), DisplayUnits.Permille((int)math.round(plan.MaxGrade * 1000f))),
            RoadPlan.Problem.Water => Translations.T("Cannot run through water here."),
            RoadPlan.Problem.CrossingHeight => Translations.T("Crosses a road at a height where it can neither join nor clear it."),
            RoadPlan.Problem.OutsideMap => Translations.T("Leaves the map."),
            RoadPlan.Problem.BadCrossSection => Translations.T("The road's cross-section is not valid."),
            RoadPlan.Problem.Tunnel => Translations.T(plan.Tunnel.Problem)
                + (float.IsNaN(plan.Tunnel.Deeper) || plan.Tunnel.Deeper <= 0f ? "" : " " + Translations.T("It would clear it {0} deeper.", DisplayUnits.Length(plan.Tunnel.Deeper))),
            _ => Translations.T("Too short."),
        };
    }
}
