using System.Collections.Generic;
using OpenSquare.Commands;
using OpenSquare.Core;
using OpenSquare.Core.Localization;
using OpenSquare.Core.Setup;
using OpenSquare.Core.Terrain;
using OpenSquare.Core.Transport;
using OpenSquare.Presentation.Rendering;
using OpenSquare.Presentation.Tools;
using OpenSquare.Presentation.Utilities;
using OpenSquare.Simulation.Transport;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.InputSystem;

namespace OpenSquare.Presentation.Transport
{
    /// <summary>
    /// Placing car parks, bus depots and stops (click to place; they turn to
    /// face the nearest road until R turns them by hand; [ and ] choose the
    /// basement levels of an underground car park), drawing bus lines (click
    /// a depot, then the stops in order, Enter to open the line, [ and ] for
    /// the number of buses; the kind of line, metro, commuter, intercity or
    /// high-speed among others, is chosen in the menu, see <see cref="LineKind"/>), and removal. Every change goes through a
    /// command; the preview uses the same snapping and checks as the build.
    /// </summary>
    public sealed class TransportTool : MonoBehaviour
    {
        public enum Mode
        {
            None,
            Place,
            Line,
            Remove,
        }

        public Mode CurrentMode { get; private set; }

        /// <summary>Facility type id while placing.</summary>
        public string TypeId { get; private set; }

        /// <summary>Basement levels for the next underground car park.</summary>
        public int Levels { get; private set; } = 2;

        /// <summary>How the next underground car park or station is kept dry below the water table (issue #572); M changes it, the panel can set it.</summary>
        public Core.Underground.GroundMitigation Mitigation { get; set; } = Core.Underground.GroundMitigation.Auto;

        /// <summary>Buses for the next line.</summary>
        public int Buses { get; private set; } = 3;

        /// <summary>The kind of the next line, or null for automatic (the depot's usual kind, or what its track takes). Kept between lines.</summary>
        public Core.Transit.TransitMode? LineKind { get; private set; }

        public string LastMessage { get; private set; }

        bool m_HasHover;
        float3 m_Hover;
        float m_Yaw;
        bool m_ManualYaw;
        bool m_Valid;
        string m_Reason;

        // An underground station under the cursor (issue #203): where its box and stair heads would go, and its price.
        Simulation.Underground.UndergroundStationEditor.Plan m_Station;
        bool m_HasStation;
        long m_StationCents;
        Vector2 m_RightPress;
        ISimCommand m_Pending;
        float3? m_Depot;

        /// <summary>What the depot under the cursor runs, or which depots can run the chosen kind (#433); and the chosen depot's.</summary>
        string m_DepotNote, m_ChosenDepotNote;

        /// <summary>
        /// The line tool's word on a depot before it is clicked (#433): the kinds
        /// it runs; with a kind chosen that it cannot run, why not
        /// (<paramref name="cannot"/>, untranslated) and which depots can. Translated.
        /// </summary>
        static string DepotNote(TransportFacilityType depot, Core.Transit.TransitMode? kind, out string cannot)
        {
            cannot = null;
            if (kind.HasValue && (depot == null || !Core.Transit.LineKinds.RunsFrom(kind.Value, depot)))
            {
                cannot = depot == null ? null : Core.Transit.LineKinds.DepotReason(kind.Value, depot);
                var names = new List<string>();
                foreach (TransportFacilityType t in Core.Transit.DepotYards.DepotsFor(kind.Value, TransportCatalog.Types)) names.Add(NameUnits.Shown(t.Name));
                return names.Count == 0
                    ? Translations.T("No depot runs this kind of line yet.")
                    : Translations.T("Depots for this kind of line: {0}.", string.Join(", ", names));
            }

            if (depot == null) return null;
            var kinds = new List<string>();
            foreach (Core.Transit.TransitMode m in Core.Transit.DepotYards.KindsOf(depot)) kinds.Add(Translations.T(Core.Transit.LineKinds.Name(m)));
            return kinds.Count == 0 ? null : Translations.T("This depot runs: {0}.", string.Join(", ", kinds));
        }
        readonly List<float3> m_Stops = new List<float3>();

        // The walking catchments of the stops of the line being drawn (issue #724).
        /// <summary>How often the homes and the open lines' stops are read again, seconds; new homes marked at most.</summary>
        const float CatchmentSeconds = 5f;
        const int MarkedHomes = 1500;
        readonly Core.Transit.StopCatchment m_Catchment = new Core.Transit.StopCatchment();
        readonly List<(float x, float z)> m_CatchStops = new List<(float x, float z)>();
        readonly List<(float x, float z)> m_CatchNext = new List<(float x, float z)>();
        readonly List<Core.Transit.StopCatchment.Served> m_Served = new List<Core.Transit.StopCatchment.Served>();
        List<Core.Services.ServiceSite> m_Sites;
        float m_SitesTime, m_CatchReach;
        World m_SitesWorld;

        // The walks along the streets (issue #829), made again when the traffic network is.
        /// <summary>Street pieces of the catchments drawn at most.</summary>
        const int DrawnStreets = 2000;
        Core.Transit.StopWalks m_Walks;
        Core.Traffic.TrafficNetwork m_WalksNetwork;

        Mesh m_Mesh;
        readonly UtilityMeshBuilder m_Builder = new UtilityMeshBuilder(4);
        Material m_Ok, m_No, m_Mark, m_Reach;

        public bool IsActive => CurrentMode != Mode.None;

        void Awake()
        {
            m_Mesh = new Mesh { name = "Transport tool preview" };
            m_Mesh.MarkDynamic();
            m_Ok = CityMaterials.Unlit(new Color(0.35f, 0.65f, 1f));
            m_No = CityMaterials.Unlit(new Color(1f, 0.35f, 0.3f));
            m_Mark = CityMaterials.Unlit(new Color(1f, 0.85f, 0.2f));
            m_Reach = CityMaterials.Unlit(new Color(0.6f, 0.8f, 1f));
        }

        /// <summary>
        /// The kind of the line being drawn, as far as its walk to a stop goes:
        /// the one chosen, else the depot's usual one (a tram where a train
        /// depot's line starts at a street stop).
        /// </summary>
        Core.Transit.TransitMode DrawnKind(EntityManager em, float3 firstStop)
        {
            if (LineKind.HasValue) return LineKind.Value;
            Entity depot = TransportEditor.FindFacility(em, m_Depot.Value, 4f, t => t.IsDepot);
            TransportFacilityType type = depot == Entity.Null ? null : TransportCatalog.Type(em.GetComponentData<TransportFacility>(depot).Type.ToString());
            if (type?.Kind == TransportFacilityKind.RailDepot &&
                TransportEditor.FindFacility(em, firstStop, 4f, t => t.Kind == TransportFacilityKind.RailStation) == Entity.Null)
            {
                return Core.Transit.TransitMode.Tram;
            }

            IReadOnlyList<Core.Transit.TransitMode> kinds = Core.Transit.LineKinds.AutomaticFor(type);
            return kinds.Count > 0 ? kinds[0] : Core.Transit.TransitMode.Bus;
        }

        /// <summary>
        /// Counts who lives within a walk of the stops chosen and the one under
        /// the cursor (issue #724). Counted again only when the stops change or
        /// the homes are old.
        /// </summary>
        void UpdateCatchment()
        {
            World world = World.DefaultGameObjectInjectionWorld;
            m_CatchNext.Clear();
            if (CurrentMode == Mode.Line && m_Depot.HasValue)
            {
                foreach (float3 s in m_Stops) m_CatchNext.Add((s.x, s.z));
                if (m_HasHover && m_Valid && !m_Stops.Contains(m_Hover)) m_CatchNext.Add((m_Hover.x, m_Hover.z));
            }

            if (m_CatchNext.Count == 0 || world == null || !world.IsCreated)
            {
                m_CatchStops.Clear();
                return;
            }

            EntityManager em = world.EntityManager;
            bool streetsChanged = FollowStreets(world);
            bool old = streetsChanged || m_Sites == null || m_SitesWorld != world || Time.unscaledTime >= m_SitesTime + CatchmentSeconds;
            float3 first = m_Stops.Count > 0 ? m_Stops[0] : m_Hover;
            float reach = Core.Transit.TransitModes.WalkReachMetres(DrawnKind(em, first));
            bool same = !old && reach == m_CatchReach && m_CatchNext.Count == m_CatchStops.Count;
            for (int i = 0; same && i < m_CatchNext.Count; i++) same = m_CatchNext[i] == m_CatchStops[i];
            if (same) return;

            if (old)
            {
                m_Sites = Simulation.Services.ServiceMonthSystem.Sites(em);
                m_SitesTime = Time.unscaledTime;
                m_SitesWorld = world;
                m_Served.Clear();
                foreach ((Entity e, BusLine line) in TransportEditor.Lines(em))
                {
                    float walk = Core.Transit.TransitModes.WalkReachMetres(line.Mode);
                    foreach (BusLineStop s in em.GetBuffer<BusLineStop>(e, true))
                    {
                        if (!em.Exists(s.Stop) || !em.HasComponent<TransportFacility>(s.Stop)) continue;
                        float3 at = em.GetComponentData<TransportFacility>(s.Stop).Position;
                        m_Served.Add(new Core.Transit.StopCatchment.Served(at.x, at.z, walk));
                    }
                }
            }

            m_CatchStops.Clear();
            m_CatchStops.AddRange(m_CatchNext);
            m_CatchReach = reach;
            m_Catchment.Count(m_CatchStops, reach, m_Served, m_Sites, m_Walks);
        }

        /// <summary>
        /// Takes up the walking graph of the current traffic network, built
        /// again only when the network is (as the accessibility layers do);
        /// none without one, and the catchments fall back to straight lines.
        /// True when it changed.
        /// </summary>
        bool FollowStreets(World world)
        {
            Simulation.Traffic.TrafficSystem traffic = world.GetExistingSystemManaged<Simulation.Traffic.TrafficSystem>();
            Core.Traffic.TrafficNetwork network = traffic != null && !traffic.DemoActive ? traffic.Sim?.Network : null;
            if (network == m_WalksNetwork) return false;
            m_WalksNetwork = network;
            Core.Accessibility.TravelGraph graph = Simulation.Accessibility.AccessGraphBuilder.Build(network, Core.Accessibility.AccessMode.Walk);
            m_Walks = graph == null ? null : new Core.Transit.StopWalks(graph);
            return true;
        }

        /// <summary>
        /// The streets walked from the stops (issue #829), else a ring round a
        /// stop's straight-line catchment, and a dot on each home no open line
        /// reaches yet (as the service tool shows reach).
        /// </summary>
        void CatchmentPreview()
        {
            if (m_CatchStops.Count == 0) return;
            for (int i = 0; i < m_CatchStops.Count; i++)
            {
                if (!m_Catchment.AlongStreets(i)) m_Builder.AddRing(3, new float2(m_CatchStops[i].x, m_CatchStops[i].z), m_CatchReach, 1f);
            }

            for (int i = 0; i < m_Catchment.Streets.Count && i < DrawnStreets; i++)
            {
                (float x0, float z0, float x1, float z1) = m_Catchment.Streets[i];
                m_Builder.AddRibbon(3, new float3(x0, 0f, z0), new float3(x1, 0f, z1), 1.5f, 0.6f);
            }

            for (int i = 0; i < m_Catchment.Newly.Count && i < MarkedHomes; i++)
            {
                Core.Services.ServiceSite s = m_Catchment.Newly[i];
                m_Builder.AddDisc(2, new float3(s.X, 0f, s.Z), 3.5f, 0.8f);
            }
        }

        void OnDestroy() => Destroy(m_Mesh);
        void OnEnable() => ToolCoordinator.Activated += OnOtherTool;
        void OnDisable() => ToolCoordinator.Activated -= OnOtherTool;

        void OnOtherTool(object tool)
        {
            if (tool != (object)this)
            {
                Leave();
            }
        }

        // ------------------------------------------------------------------ selection (HUD)

        public void SelectPlace(string typeId)
        {
            if (TransportCatalog.Type(typeId) == null)
            {
                return;
            }

            Enter(Mode.Place);
            TypeId = typeId;
        }

        /// <summary>
        /// The place tool set as a facility on the map stands, from the pick key
        /// (#828): its type, heading and basement levels. A stop still faces its
        /// road wherever it is put.
        /// </summary>
        public void Pick(string typeId, float yaw, int levels)
        {
            SelectPlace(typeId);
            if (CurrentMode != Mode.Place) return;
            m_Yaw = yaw;
            m_ManualYaw = true;
            if (levels > 0) Levels = math.clamp(levels, 1, TransportCatalog.MaxUndergroundLevels);
        }

        public void SelectLine() => Enter(Mode.Line);

        /// <summary>The line tool, for lines of a kind (null: automatic).</summary>
        public void SelectLine(Core.Transit.TransitMode? kind)
        {
            LineKind = kind;
            if (!Is(Mode.Line))
            {
                Enter(Mode.Line);
            }
        }

        public void SelectRemove() => Enter(Mode.Remove);

        public bool Is(Mode mode, string typeId = null) => CurrentMode == mode && (typeId == null || TypeId == typeId);

        public void Leave()
        {
            CurrentMode = Mode.None;
            TypeId = null;
            m_Depot = null;
            m_Stops.Clear();
        }

        void Enter(Mode mode)
        {
            CurrentMode = mode;
            TypeId = null;
            m_Depot = null;
            m_Stops.Clear();
            m_ManualYaw = false;
            LastMessage = null;
            ToolCoordinator.Activate(this);
        }

        // ------------------------------------------------------------------ input

        void Update()
        {
            CollectResult();
            Keyboard keyboard = ToolCoordinator.TextInputActive ? null : Keyboard.current;
            Mouse mouse = Mouse.current;
            if (keyboard == null || mouse == null || CurrentMode == Mode.None)
            {
                m_HasHover = false;
                return;
            }

            if (keyboard.rKey.wasPressedThisFrame)
            {
                m_Yaw += math.radians(15f);
                m_ManualYaw = true;
            }

            if (keyboard.mKey.wasPressedThisFrame && CurrentMode == Mode.Place)
            {
                // The next way of keeping an underground dig dry (issue #572).
                Mitigation = Mitigation >= Core.Underground.GroundMitigations.Last ? Core.Underground.GroundMitigation.Auto : Mitigation + 1;
            }

            int step = keyboard.rightBracketKey.wasPressedThisFrame ? 1 : keyboard.leftBracketKey.wasPressedThisFrame ? -1 : 0;
            if (step != 0)
            {
                if (CurrentMode == Mode.Line) Buses = math.clamp(Buses + step, 1, 99);
                else Levels = math.clamp(Levels + step, 1, TransportCatalog.MaxUndergroundLevels);
            }

            if (mouse.rightButton.wasPressedThisFrame) m_RightPress = mouse.position.ReadValue();
            bool rightClick = mouse.rightButton.wasReleasedThisFrame && (mouse.position.ReadValue() - m_RightPress).sqrMagnitude < 25f;
            if (keyboard.escapeKey.wasPressedThisFrame || rightClick)
            {
                // In a line, step back one stop (or the depot); otherwise stop the tool.
                if (CurrentMode == Mode.Line && m_Stops.Count > 0) m_Stops.RemoveAt(m_Stops.Count - 1);
                else if (CurrentMode == Mode.Line && m_Depot.HasValue) m_Depot = null;
                else Leave();
                return;
            }

            World world = World.DefaultGameObjectInjectionWorld;
            if (CurrentMode == Mode.Line && (keyboard.enterKey.wasPressedThisFrame || keyboard.numpadEnterKey.wasPressedThisFrame) && m_Depot.HasValue && m_Stops.Count >= 2)
            {
                Send(new AddBusLineCommand(m_Depot.Value, m_Stops, Buses, kind: LineKind));
                m_Depot = null;
                m_Stops.Clear();
            }

            m_HasHover = false;
            Vector2 pointer = mouse.position.ReadValue();
            if (world == null || !world.IsCreated || ToolCoordinator.IsOverPanel(pointer) || !TryGround(pointer, out float3 ground))
            {
                return;
            }

            EntityManager em = world.EntityManager;
            m_HasHover = true;
            m_Hover = ground;
            m_Reason = null;
            bool editor = GameSession.IsScenarioEditor;
            switch (CurrentMode)
            {
                case Mode.Place:
                {
                    TransportFacilityType type = TransportCatalog.Type(TypeId);
                    if (type.Kind == TransportFacilityKind.BusStop)
                    {
                        ground = StopCursor(em, pointer, ground, out _); // the deck under the pointer, if any (#824)
                        m_Valid = TransportEditor.SnapStop(em, type, ground, out m_Hover, out m_Yaw);
                        m_Reason = m_Valid ? TransportEditor.Check(em, type, m_Hover, m_Yaw, editor) : Translations.Mark("A stop stands beside a road.");
                    }
                    else if (type.IsUndergroundStation)
                    {
                        // On the tunnel under the cursor; the box, its stair heads and price come with the check.
                        m_Reason = !editor && !TransportEditor.Unlocked(em, type) ? Translations.Mark("Not unlocked yet in this scenario.")
                            : !editor && TransportEditor.OwnerReason(TransportRules.Current.OwnerOf(type)) is string stationOwner ? stationOwner
                            : Simulation.Underground.UndergroundStationEditor.Check(em, type, ground, out m_Station);
                        m_HasStation = m_Reason == null || Simulation.Underground.UndergroundStationEditor.Snap(em, type, ground, out m_Station);
                        m_StationCents = m_Reason == null ? m_Station.BuildCents + m_Station.RelocateCents : 0;
                        if (m_Reason == null && !editor)
                        {
                            // With how its box is kept dry below the water table, as Place charges it (issue #572).
                            var box = Simulation.Underground.UndergroundStationEditor.Volumes(-1, m_Station);
                            if (box.Count > 0)
                            {
                                m_StationCents = Simulation.Underground.UndergroundMitigation.WithPremium(m_StationCents, Mitigation,
                                    m_Station.Position.x, m_Station.Position.z, box[0].Bottom);
                            }
                        }
                        if (m_HasStation)
                        {
                            m_Hover = m_Station.Position;
                            m_Yaw = m_Station.Yaw;
                        }
                    }
                    else
                    {
                        if (!m_ManualYaw)
                        {
                            m_Yaw = TransportEditor.FaceNearestRoad(em, ground, math.max(type.Width, type.Depth) * 0.5f + TransportEditor.EntranceReach, m_Yaw);
                        }

                        m_Reason = TransportEditor.Check(em, type, ground, m_Yaw, editor, type.IsUnderground ? Levels : 0);
                    }

                    m_Valid = m_Reason == null;
                    if (mouse.leftButton.wasPressedThisFrame && m_Valid)
                    {
                        bool dug = type.IsUnderground || type.IsUndergroundStation;
                        Send(new PlaceTransportFacilityCommand(TypeId, ground, m_Yaw, type.IsUnderground ? Levels : 0, dug ? Mitigation : Core.Underground.GroundMitigation.Auto));
                    }

                    break;
                }

                case Mode.Line:
                {
                    bool depot = !m_Depot.HasValue;
                    float3 deck = StopCursor(em, pointer, ground, out bool onDeck);
                    Entity found = !depot && onDeck ? TransportEditor.FindFacility(em, deck, 15f, t => t.IsStop) : Entity.Null;
                    if (found == Entity.Null) found = TransportEditor.FindFacility(em, ground, 15f, t => depot ? t.IsDepot : t.IsStop);
                    m_Valid = found != Entity.Null;
                    m_Reason = m_Valid ? null : depot ? Translations.Mark("Click a depot.") : Translations.Mark("Click a stop or station.");
                    if (m_Valid)
                    {
                        m_Hover = em.GetComponentData<TransportFacility>(found).Position;
                        if (depot)
                        {
                            // Say before the click which kinds the depot runs, or why it cannot run this one and which can (#433).
                            TransportFacilityType depotType = TransportCatalog.Type(em.GetComponentData<TransportFacility>(found).Type.ToString());
                            m_DepotNote = DepotNote(depotType, LineKind, out string cannot);
                            if (cannot != null)
                            {
                                m_Valid = false;
                                m_Reason = cannot;
                            }
                        }
                    }
                    else if (depot)
                    {
                        m_DepotNote = LineKind.HasValue ? DepotNote(null, LineKind, out _) : null;
                    }

                    if (mouse.leftButton.wasPressedThisFrame && m_Valid)
                    {
                        if (depot)
                        {
                            m_Depot = m_Hover;
                            m_ChosenDepotNote = m_DepotNote;
                        }
                        else m_Stops.Add(m_Hover);
                    }

                    break;
                }

                case Mode.Remove:
                {
                    m_Valid = TransportEditor.FindFacility(em, ground, 4f) != Entity.Null;
                    if (mouse.leftButton.wasPressedThisFrame && m_Valid)
                    {
                        Send(new RemoveTransportFacilityCommand(ground));
                    }

                    break;
                }
            }
        }

        void Send(ISimCommand command)
        {
            SentCommands.Send(command); // in a session the copy that applies carries the result (issue #544)
            m_Pending = command;
        }

        void CollectResult()
        {
            switch (SentCommands.Result(m_Pending))
            {
                case PlaceTransportFacilityCommand place when place.Placed != Entity.Null || place.Reason != null:
                    LastMessage = (place.Reason != null ? Translations.T(place.Reason) : null) ?? (place.CostCents > 0 ? DisplayUnits.Money(place.CostCents / 100.0) : null);
                    m_Pending = null;
                    break;
                case AddBusLineCommand line when line.Line != Entity.Null || line.Reason != null:
                    LastMessage = line.Reason != null ? Translations.T(line.Reason) : Translations.T("Line {0} is open.", line.Number);
                    m_Pending = null;
                    break;
            }
        }

        /// <summary>
        /// Where the pointer is for a stop (issue #824): the road on a deck it
        /// points at (a bridge, a viaduct, a landmark's deck), else the ground at
        /// its true height, so the road under the cursor by height is picked.
        /// </summary>
        static float3 StopCursor(EntityManager em, Vector2 screen, float3 ground, out bool onDeck)
        {
            onDeck = false;
            Camera camera = Camera.main;
            if (camera == null) return ground;
            Ray ray = camera.ScreenPointToRay(screen);
            float3 point = ground;
            if (MapSession.HasMap) point.y = MapSession.GroundHeight(ground.x, ground.z);
            float within = math.distance((float3)ray.origin, point) + 1f;
            if (TransportEditor.DeckUnderRay(em, ray.origin, ray.direction, within, out float3 deck))
            {
                onDeck = true;
                return deck;
            }

            return point;
        }

        static bool TryGround(Vector2 screen, out float3 point)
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
            if (distance < 0f)
            {
                return false;
            }

            Vector3 p = ray.origin + ray.direction * distance;
            point = new float3(p.x, 0f, p.z);
            return true;
        }

        // ------------------------------------------------------------------ preview

        void LateUpdate()
        {
            if (CurrentMode == Mode.None)
            {
                return;
            }

            m_Builder.Clear();
            int bucket = m_Valid ? 0 : 1;
            if (CurrentMode == Mode.Line)
            {
                float3? previous = m_Depot;
                if (m_Depot.HasValue)
                {
                    m_Builder.AddDisc(2, m_Depot.Value, 10f, 1f);
                }

                foreach (float3 stop in m_Stops)
                {
                    if (previous.HasValue)
                    {
                        m_Builder.AddRibbon(2, previous.Value, stop, 1.2f, 1f);
                    }

                    m_Builder.AddDisc(2, stop, 4f, 1f);
                    previous = stop;
                }

                if (m_Stops.Count >= 2)
                {
                    m_Builder.AddRibbon(2, m_Stops[m_Stops.Count - 1], m_Stops[0], 0.6f, 1f);
                }

                if (m_HasHover)
                {
                    m_Builder.AddDisc(bucket, m_Hover, 5f, 1.2f);
                }

                UpdateCatchment();
                CatchmentPreview();
            }
            else if (m_HasHover && CurrentMode == Mode.Place)
            {
                TransportFacilityType type = TransportCatalog.Type(TypeId);
                if (type.IsUndergroundStation)
                {
                    // The box flat on the ground over the tunnel, and a block for each stair head.
                    if (m_HasStation)
                    {
                        m_Builder.AddBox(bucket, m_Station.Position, m_Station.Yaw, new float3(m_Station.BoxLength, 0.3f, m_Station.BoxWidth));
                        if (m_Station.Entrances != null)
                        {
                            foreach (Core.Underground.StationEntranceSpot spot in m_Station.Entrances)
                            {
                                var at = new float3(spot.X, MapSession.HasMap ? MapSession.GroundHeight(spot.X, spot.Z) : m_Hover.y, spot.Z);
                                m_Builder.AddBox(bucket, at, spot.Yaw, new float3(type.Width, 3f, type.Depth));
                            }
                        }
                    }
                    else
                    {
                        m_Builder.AddDisc(bucket, m_Hover, 6f, 1f);
                    }
                }
                else
                {
                    float height = type.Kind == TransportFacilityKind.BusStop ? 3f : type.IsUnderground ? 0.5f : 2f;
                    m_Builder.AddBox(bucket, m_Hover, m_Yaw, new float3(math.max(type.Width, 1f), height, math.max(type.Depth, 1f)));

                    // The entrance: an arrow of discs towards the road.
                    float2 forward = new float2(math.sin(m_Yaw), math.cos(m_Yaw));
                    float2 gate = m_Hover.xz + forward * (type.Depth * 0.5f + 2f);
                    m_Builder.AddDisc(2, new float3(gate.x, m_Hover.y, gate.y), 1.5f, 1f);
                }
            }
            else if (m_HasHover)
            {
                m_Builder.AddDisc(bucket, m_Hover, 6f, 1f);
            }

            m_Builder.ToMesh(m_Mesh);
            Material[] materials = { m_Ok, m_No, m_Mark, m_Reach };
            for (int i = 0; i < materials.Length; i++)
            {
                if (m_Mesh.GetSubMesh(i).indexCount > 0)
                {
                    var rp = new RenderParams(materials[i]) { shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off };
                    Graphics.RenderMesh(rp, m_Mesh, i, Matrix4x4.identity);
                }
            }
        }

        /// <summary>One line for the HUD: what to do now, what it costs, and why the cursor spot is refused.</summary>
        public string Hint()
        {
            string what;
            switch (CurrentMode)
            {
                case Mode.Place:
                {
                    TransportFacilityType type = TransportCatalog.Type(TypeId);
                    what = type.Kind == TransportFacilityKind.BusStop
                        ? Translations.T("Click beside a road to place a stop.")
                        : type.IsUndergroundStation
                            ? Translations.T("Click over a railway tunnel to dig a station round it; its entrances go by the streets on the side you point at.")
                            : Translations.T("Click to place; it faces the nearest road. R turns it.");
                    what += " " + NameUnits.Shown(type.Name);
                    if (type.IsUnderground || type.IsUndergroundStation)
                    {
                        what += " " + Translations.T("Below the water table: {0} (M changes it).", Translations.T(Core.Underground.GroundMitigations.Name(Mitigation)));
                    }

                    if (type.IsUndergroundStation && m_HasHover && m_HasStation)
                    {
                        float depth = m_Station.RailDepth;
                        what += " " + Translations.T("Rails {0} below ground.", DisplayUnits.Length(depth));
                        if (m_Reason == null)
                        {
                            what += " " + Translations.N(m_Station.Entrances.Count, "{0} entrance.", "{0} entrances.", m_Station.Entrances.Count);
                            what += " " + DisplayUnits.Money(m_StationCents / 100.0);
                        }

                        break;
                    }

                    if (type.IsUnderground)
                    {
                        what += " " + Translations.N(Levels, "{0} basement level, {1} spaces, {2} deep ([ and ] change it).",
                            "{0} basement levels, {1} spaces, {2} deep ([ and ] change it).", Levels, type.Spaces(Levels), DisplayUnits.Height(type.DepthBelowGround(Levels)));
                    }

                    if (m_HasHover)
                    {
                        World costWorld = World.DefaultGameObjectInjectionWorld;
                        long cents = type.IsUnderground && costWorld != null && costWorld.IsCreated
                            ? TransportEditor.CostCents(costWorld.EntityManager, type, m_Hover, m_Yaw, Levels, Mitigation) // with the premium (issue #572)
                            : TransportEditor.CostCents(type, m_Hover, type.IsUnderground ? Levels : 0);
                        what += " " + DisplayUnits.Money(cents / 100.0);
                    }

                    break;
                }

                case Mode.Line:
                    what = !m_Depot.HasValue
                        ? Translations.T("Click the depot the line runs from.")
                        : Translations.N(m_Stops.Count, "Click the stops in order ({0} so far); Enter opens the line. Right click takes a stop back.",
                            "Click the stops in order ({0} so far); Enter opens the line. Right click takes a stop back.", m_Stops.Count);
                    what += " " + Translations.N(Buses, "{0} bus ([ and ] change it).", "{0} buses ([ and ] change it).", Buses);
                    what += " " + (LineKind.HasValue ? Translations.T(Core.Transit.LineKinds.Name(LineKind.Value)) : Translations.T("Kind of line: automatic, from the depot and the track."));
                    if (LineKind.HasValue && Core.Transit.LineNeeds.Hint(LineKind.Value) is string lineNeeds) what += "\n" + lineNeeds; // issue #829
                    string note = m_Depot.HasValue ? m_ChosenDepotNote : m_DepotNote;
                    if (!string.IsNullOrEmpty(note)) what += "\n" + note;
                    if (m_Depot.HasValue && m_CatchStops.Count > 0)
                    {
                        what += "\n" + Translations.T("Households within a {0} walk of these stops: {1}; not near any line yet: {2}.",
                            DisplayUnits.Length(m_CatchReach), DisplayUnits.Count(m_Catchment.Households), DisplayUnits.Count(m_Catchment.NewHouseholds)); // issue #724
                    }

                    break;
                case Mode.Remove:
                    what = Translations.T("Click a car park, depot or stop to remove it.");
                    break;
                default:
                    return null;
            }

            // The checklist before placing (issue #609); the card ticks it.
            if (CurrentMode == Mode.Place && TransportNeeds.Hint(TransportCatalog.Type(TypeId)) is string needs) what += "\n" + needs;

            string extra = m_HasHover && !m_Valid && m_Reason != null ? Translations.T(m_Reason) : LastMessage;
            return string.IsNullOrEmpty(extra) ? what : what + "\n" + extra;
        }
    }
}
