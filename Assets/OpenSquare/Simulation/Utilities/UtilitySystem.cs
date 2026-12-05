using System;
using System.Collections.Generic;
using OpenSquare.Core;
using OpenSquare.Core.Calendar;
using OpenSquare.Core.Localization;
using OpenSquare.Core.Networks;
using OpenSquare.Core.Notifications;
using OpenSquare.Core.People;
using OpenSquare.Core.Roads;
using OpenSquare.Core.Sky;
using OpenSquare.Core.Terrain;
using OpenSquare.Core.Transport;
using OpenSquare.Core.Utilities;
using OpenSquare.Simulation.Roads;
using OpenSquare.Simulation.Underground;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSquare.Simulation.Utilities
{
    /// <summary>
    /// Runs the electricity and water networks. Every few calendar minutes,
    /// and right after any change to the networks, roads or consumers, it
    /// builds a graph of each utility from the world (drawn lines, facilities,
    /// road modules, consumers), works out demand for the time and weather,
    /// solves power first (water plants and pumps need it), then water, and
    /// writes what every consumer gets into its <see cref="UtilityService"/>.
    ///
    /// Runs on the main thread after player commands, at a fixed point in the
    /// tick; everything it computes is integer and ordered by entity, so it is
    /// deterministic.
    /// </summary>
    [UpdateInGroup(typeof(SimulationTickGroup))]
    [UpdateAfter(typeof(SimTickBeginGroup))]
    public partial class UtilitySystem : SystemBase
    {
        /// <summary>Calendar time between solves when nothing changes.</summary>
        public const long SolveIntervalMs = 10 * GameCalendar.MsPerMinute;

        /// <summary>Calendar time each block keeps its turn in a rolling blackout.</summary>
        public const long RotaMs = 2 * GameCalendar.MsPerHour;

        /// <summary>How far a building may be from a line or main to connect to it, metres.</summary>
        public const float ServiceReach = 80f;

        /// <summary>How far a plant or pump may be from a power line to draw from it, metres beyond its footprint.</summary>
        public const float PlantPowerReach = 120f;

        /// <summary>Medium voltage and below can feed a plant directly.</summary>
        const ushort PlantMaxRating = 150;

        /// <summary>The low-voltage rating buildings connect to.</summary>
        const ushort ServiceRating = 4;

        /// <summary>Rating of a medium-voltage cable (15 kV), which 150 kW chargers need.</summary>
        const ushort MediumVoltageRating = 150;

        /// <summary>How far past the road's middle a charger looks for a cable, metres (beyond half the road's length).</summary>
        const float ChargerReach = 20f;

        uint m_Version = uint.MaxValue;
        uint m_RoadVersion = uint.MaxValue;
        uint m_TractionVersion = uint.MaxValue;
        long m_NextSolveMs = long.MinValue;
        long m_LastSolveMs = long.MinValue;
        bool m_PowerOutage;
        bool m_WaterOutage;

        /// <summary>Water (or sewage) each plant or pump handled at the last solve, mL/s; sets its power draw at the next.</summary>
        readonly Dictionary<Entity, long> m_PlantFlow = new Dictionary<Entity, long>();

        EntityQuery m_Points, m_Lines, m_Facilities, m_Consumers, m_Segments, m_Tunnels, m_Clock, m_Weather;

        protected override void OnCreate()
        {
            m_Clock = GetEntityQuery(typeof(SimClock));
            m_Weather = GetEntityQuery(typeof(WeatherNow));
            m_Points = GetEntityQuery(typeof(UtilityPoint));
            m_Lines = GetEntityQuery(typeof(UtilityLine));
            m_Facilities = GetEntityQuery(typeof(UtilityFacility));
            m_Consumers = GetEntityQuery(typeof(UtilityConsumer), typeof(UtilityService));
            m_Segments = GetEntityQuery(typeof(RoadSegment), typeof(SegmentUndergroundModule));
            m_Tunnels = GetEntityQuery(ComponentType.ReadOnly<RoadSegment>(), ComponentType.ReadOnly<RoadTunnel>());
            RequireForUpdate(m_Clock);
        }

        protected override void OnUpdate()
        {
            SimClock clock = m_Clock.GetSingleton<SimClock>();

            // Households read sewage and flood hazards through the people markets, which forget them on every new game.
            if (CityMarkets.Hazards != SanitationSession.Hazards)
            {
                CityMarkets.Hazards = SanitationSession.Hazards;
            }

            Entity networks = UtilityEditor.GetOrCreateNetworks(EntityManager);
            uint version = EntityManager.GetComponentData<UtilityNetworks>(networks).Version;
            uint roadVersion = RoadNetworkEditor.GetVersion(EntityManager);

            // Consumers changed when who they are changed (UtilitySystem.Schedule.cs): the same on a
            // machine that loaded the game, where the ECS order versions start afresh.
            NoteConsumers();

            // A loaded game goes on with the saved schedule: its last solve's results first (UtilitySystem.Schedule.cs).
            if (m_Resume != null)
            {
                ResumeSchedule(clock, networks);
            }

            bool changed = version != m_Version || roadVersion != m_RoadVersion || m_ConsumerSignature != m_SolvedSignature || TractionPower.Version != m_TractionVersion;
            if (!changed && clock.CalendarMs < m_NextSolveMs)
            {
                return;
            }

            CompleteDependency();
            m_Version = version;
            m_RoadVersion = roadVersion;
            m_SolvedSignature = m_ConsumerSignature;
            m_TractionVersion = TractionPower.Version;
            Solve(clock, networks);
            m_NextSolveMs = (GameCalendar.FloorDiv(clock.CalendarMs, SolveIntervalMs) + 1) * SolveIntervalMs;
        }

        /// <summary>For tests: the weather every solve sees instead of the sky's, or null.</summary>
        public WeatherSample? TestWeather { get; set; }

        /// <summary>For tests and the console: solve now, whatever the clock says.</summary>
        public void SolveNow()
        {
            SimClock clock = m_Clock.GetSingleton<SimClock>();
            Solve(clock, UtilityEditor.GetOrCreateNetworks(EntityManager));
        }

        // ------------------------------------------------------------------ graph building

        /// <summary>
        /// A line, road module or service link a building can connect to, or
        /// one straight piece of a curved one: <see cref="TA"/> and
        /// <see cref="TB"/> say where the piece lies along the whole run from
        /// NodeA to NodeB (0 to 1), <see cref="Length"/> is the whole run's.
        /// </summary>
        struct Edge
        {
            public int NodeA, NodeB;
            public float3 PosA, PosB;
            public ushort Rating;
            public bool Service;

            /// <summary>
            /// The piece runs closed in, out of reach from the surface: in a
            /// tunnel bore (or, later, a utility gallery). Its line still
            /// carries its network end to end and joins it at the ends, but
            /// no building, plant or service connection taps it on the way.
            /// </summary>
            public bool Enclosed;

            /// <summary>Gas: a piece of the 20 bar pipeline, its ends on the transmission nodes (issue #254, <see cref="GasPressure"/>).</summary>
            public bool HighPressure;
            public float TA, TB, Length;

            /// <summary>Whether a building's service connection can be made to this piece.</summary>
            public readonly bool Taps => Service && !Enclosed;
        }

        /// <summary>Longest straight piece a road's curve is cut into for buildings to connect to, metres.</summary>
        const float PieceM = 20f;

        /// <summary>A road's centre line as straight pieces (a, b, where along it each starts and ends), so buildings on a bend find it.</summary>
        static IEnumerable<(float3 a, float3 b, float ta, float tb)> Pieces(Bezier3 curve, float length)
        {
            int n = math.clamp((int)math.ceil(length / PieceM), 1, 32);
            float3 prev = curve.Position(0f);
            for (int k = 1; k <= n; k++)
            {
                float t = k / (float)n;
                float3 next = curve.Position(t);
                yield return (prev, next, (k - 1) / (float)n, t);
                prev = next;
            }
        }

        /// <summary>
        /// For each of a road's <see cref="Pieces"/>, whether it runs in a tunnel
        /// (judged at its middle, by the ground over it); null for a road that
        /// never tunnels or with no map loaded.
        /// </summary>
        static List<bool> EnclosedPieces(EntityManager em, Entity segment, in RoadSegment seg)
        {
            if (!seg.Vertical.Tunnels() || !MapSession.HasMap)
            {
                return null;
            }

            Core.Roads.Lanes.RoadClass roadClass = em.HasComponent<RoadCrossSectionInfo>(segment)
                ? em.GetComponentData<RoadCrossSectionInfo>(segment).Class
                : Core.Roads.Lanes.RoadClass.Local;
            var enclosed = new List<bool>();
            bool any = false;
            foreach (var (_, _, ta, tb) in Pieces(seg.Curve, seg.Length))
            {
                float t = (ta + tb) * 0.5f;
                float3 p = seg.Curve.Position(t);
                bool inside = seg.InTunnelAt(t, MapSession.GroundHeight(p.x, p.z), roadClass);
                enclosed.Add(inside);
                any |= inside;
            }

            return any ? enclosed : null;
        }

        sealed class Builder
        {
            public readonly UtilityGraph Graph;
            public readonly List<Edge> Edges = new List<Edge>();
            readonly Dictionary<(Entity, ushort, bool), int> m_Nodes = new Dictionary<(Entity, ushort, bool), int>();
            readonly EntityManager m_Em;
            readonly Entity[] m_Streets;
            readonly RoadSegment[] m_StreetData;

            /// <summary>
            /// Builds a network's graph. <paramref name="streets"/> are the roads with lines under them, in
            /// persistent-id order, for line ends standing on one away from its junctions (#877).
            /// </summary>
            public Builder(UtilityKind kind, EntityManager em, Entity[] streets = null, RoadSegment[] streetData = null)
            {
                Graph = new UtilityGraph(kind);
                m_Em = em;
                m_Streets = streets;
                m_StreetData = streetData;
            }

            /// <summary>
            /// The graph node of a point: points at a road junction share the junction's node for their voltage.
            /// Gas points have a node for each pressure (issue #254); without a tier, a gas point is taken at the mains' pressure.
            /// </summary>
            public int NodeOf(Entity pointEntity, in UtilityPoint point) =>
                NodeOf(pointEntity, point, Graph.Kind == UtilityKind.Gas ? GasPressure.NodeKey(GasPressureTier.Distribution) : point.Rating);

            /// <summary>The graph node of a point at a gas pressure tier.</summary>
            public int NodeOf(Entity pointEntity, in UtilityPoint point, GasPressureTier tier) => NodeOf(pointEntity, point, GasPressure.NodeKey(tier));

            int NodeOf(Entity pointEntity, in UtilityPoint point, ushort key)
            {
                if (point.RoadNode != Entity.Null && m_Em.Exists(point.RoadNode) && m_Em.HasComponent<RoadNode>(point.RoadNode))
                {
                    return RoadNodeOf(point.RoadNode, key);
                }

                // A joint standing on a street away from its junctions joins the street's lines of its kind
                // at the street's nearer junction, as if it stood there (#877).
                Entity junction = StreetJunction(pointEntity, point, key);
                if (junction != Entity.Null)
                {
                    return RoadNodeOf(junction, key);
                }

                if (!m_Nodes.TryGetValue((pointEntity, key, false), out int n))
                {
                    n = Graph.AddNode(Millimetres(point.Position), pointEntity.Index);
                    m_Nodes[(pointEntity, key, false)] = n;
                }

                return n;
            }

            /// <summary>The node of a road junction: power keyed by its voltage, gas by its pressure's <see cref="GasPressure.NodeKey"/>, the rest shared.</summary>
            public int RoadNodeOf(Entity roadNode, ushort rating)
            {
                ushort key = Graph.Kind == UtilityKind.Power || Graph.Kind == UtilityKind.Gas ? rating : (ushort)0;
                if (!m_Nodes.TryGetValue((roadNode, key, true), out int n))
                {
                    float3 p = m_Em.GetComponentData<RoadNode>(roadNode).Position;
                    n = Graph.AddNode(Millimetres(p), roadNode.Index);
                    m_Nodes[(roadNode, key, true)] = n;
                }

                return n;
            }

            readonly Dictionary<(Entity, ushort), Entity> m_StreetJunctions = new Dictionary<(Entity, ushort), Entity>();

            /// <summary>
            /// The junction a plain joint (no facility's) standing on a street joins its lines through
            /// (<see cref="UtilityEditor.StreetUnder"/>, #877), or Entity.Null.
            /// </summary>
            Entity StreetJunction(Entity pointEntity, in UtilityPoint point, ushort key)
            {
                if (m_Streets == null || point.Facility != Entity.Null)
                {
                    return Entity.Null;
                }

                if (!m_StreetJunctions.TryGetValue((pointEntity, key), out Entity junction))
                {
                    UtilityKind kind = Graph.Kind;
                    UtilityEditor.StreetUnder(m_Em, point.Position, m => UtilityEditor.ModuleJoins(m, kind, key), out junction, m_Streets, m_StreetData);
                    m_StreetJunctions[(pointEntity, key)] = junction;
                }

                return junction;
            }

            /// <summary>Connects a point to the nearest suitable edge within reach: a new node there, linked to the edge's nearer end.</summary>
            public int Attach(float3 position, float reach, Func<Edge, bool> suitable)
            {
                int best = -1;
                float bestDistance = reach;
                float bestT = 0f;
                for (int i = 0; i < Edges.Count; i++)
                {
                    Edge e = Edges[i];
                    if (!suitable(e))
                    {
                        continue;
                    }

                    float d = UtilityEditor.DistanceToSegmentXZ(position, e.PosA, e.PosB, out float t);
                    if (d < bestDistance)
                    {
                        bestDistance = d;
                        best = i;
                        bestT = t;
                    }
                }

                if (best < 0)
                {
                    return -1;
                }

                // The service connection leaves the line at its nearest point and runs, inside the line,
                // to the nearer end node: as long as the way along the line plus the way across to the building.
                Edge edge = Edges[best];
                float along = math.lerp(edge.TA, edge.TB, bestT);
                int end = along < 0.5f ? edge.NodeA : edge.NodeB;
                float alongM = (along < 0.5f ? along : 1f - along) * math.max(0f, edge.Length);
                int node = Graph.AddNode(Millimetres(position));
                Graph.AddLine(end, node, UtilityGraph.Unlimited, (long)math.max(1f, alongM + bestDistance));
                return node;
            }
        }

        static long Millimetres(float3 p)
        {
            float ground = MapSession.HasMap ? MapSession.GroundHeight(p.x, p.z) : p.y;
            return (long)math.round(ground * 1000f);
        }

        struct FacilityRef
        {
            public Entity Entity;
            public UtilityFacility Data;
            public FacilityType Type;
        }

        /// <summary>
        /// Puts a query's entities (and their data, kept alongside) in persistent-id order; any without an
        /// id come first, by entity (issue #538). The ECS lists them in chunk order, which a load
        /// changes, as it changes entity indices, so anything built in that order differed after a load.
        /// </summary>
        static void InIdOrder<T>(EntityManager em, NativeArray<Entity> entities, NativeArray<T> data) where T : struct
        {
            int[] order = IdOrder(em, entities);
            if (order == null)
            {
                return;
            }

            var e0 = new Entity[order.Length];
            var d0 = new T[order.Length];
            for (int i = 0; i < order.Length; i++)
            {
                e0[i] = entities[order[i]];
                d0[i] = data[order[i]];
            }

            for (int i = 0; i < order.Length; i++)
            {
                entities[i] = e0[i];
                data[i] = d0[i];
            }
        }

        /// <summary>Puts entities in persistent-id order (<see cref="InIdOrder{T}"/>).</summary>
        static void InIdOrder(EntityManager em, NativeArray<Entity> entities)
        {
            int[] order = IdOrder(em, entities);
            if (order == null)
            {
                return;
            }

            var e0 = new Entity[order.Length];
            for (int i = 0; i < order.Length; i++) e0[i] = entities[order[i]];
            for (int i = 0; i < order.Length; i++) entities[i] = e0[i];
        }

        /// <summary>Where each entity comes from in persistent-id order, or null when they already are in it.</summary>
        static int[] IdOrder(EntityManager em, NativeArray<Entity> entities)
        {
            int n = entities.Length;
            var keys = new (ulong id, int index, int version, int at)[n];
            bool sorted = true;
            for (int i = 0; i < n; i++)
            {
                Entity e = entities[i];
                keys[i] = (OpenSquare.Core.Saving.PersistentIds.Of(em, e), e.Index, e.Version, i);
                if (i > 0 && CompareIdKeys(keys[i - 1], keys[i]) > 0) sorted = false;
            }

            if (sorted)
            {
                return null;
            }

            Array.Sort(keys, CompareIdKeys);
            var order = new int[n];
            for (int i = 0; i < n; i++) order[i] = keys[i].at;
            return order;
        }

        static int CompareIdKeys((ulong id, int index, int version, int at) a, (ulong id, int index, int version, int at) b) =>
            a.id != b.id ? a.id.CompareTo(b.id) : a.index != b.index ? a.index.CompareTo(b.index) : a.version.CompareTo(b.version);

        void Solve(SimClock clock, Entity networksEntity)
        {
            EntityManager em = EntityManager;
            UtilityRules rules = UtilityRules.Current;
            long now = clock.CalendarMs;
            // Results only (a loaded game's first tick, UtilitySystem.Schedule.cs): the last solve again, at its time,
            // with its weather, moving nothing on (no time passes, nothing is cleared).
            long elapsedMs = m_ResultsOnly ? 0 : m_LastSolveMs == long.MinValue ? SolveIntervalMs : math.clamp(now - m_LastSolveMs, 0, SolveIntervalMs * 6);
            if (!m_ResultsOnly)
            {
                m_LastSolveMs = now;

                // What the reservoirs drown (issue #399): land cleared and people resettled before filling, then what the
                // rising water reaches. Before the solve reads the networks, since it removes roads and facilities.
                DamClearing.Step(em, now);
            }

            WeatherSample weather;
            int solar;
            if (m_ResultsOnly && m_HasLastWeather)
            {
                weather = m_LastWeather;
                solar = m_LastSolar;
            }
            else
            {
                Weather(clock, out weather, out solar);
            }

            m_LastWeather = weather;
            m_LastSolar = solar;
            m_HasLastWeather = true;
            int river = RiverFlowSession.EdgePermille(now);   // the season, less in a drought (issue #351)
            Dictionary<Entity, long> solarPlants = SolarPlants.Available(em, now, weather.CloudPermille);

            using NativeArray<Entity> pointEntities = m_Points.ToEntityArray(Allocator.Temp);
            using NativeArray<UtilityPoint> points = m_Points.ToComponentDataArray<UtilityPoint>(Allocator.Temp);
            using NativeArray<Entity> lineEntities = m_Lines.ToEntityArray(Allocator.Temp);
            using NativeArray<UtilityLine> lines = m_Lines.ToComponentDataArray<UtilityLine>(Allocator.Temp);
            using NativeArray<Entity> facilityEntities = m_Facilities.ToEntityArray(Allocator.Temp);
            using NativeArray<UtilityFacility> facilityData = m_Facilities.ToComponentDataArray<UtilityFacility>(Allocator.Temp);
            using NativeArray<Entity> consumerEntities = m_Consumers.ToEntityArray(Allocator.Temp);
            using NativeArray<UtilityConsumer> consumers = m_Consumers.ToComponentDataArray<UtilityConsumer>(Allocator.Temp);
            // The graphs are built in persistent-id order, not the ECS's chunk order, which a load changes (issue #538):
            // the solvers' routing and the rolling blackout's rota (by consumer index) then come out the same after a load.
            InIdOrder(em, pointEntities, points);
            InIdOrder(em, lineEntities, lines);
            InIdOrder(em, facilityEntities, facilityData);
            InIdOrder(em, consumerEntities, consumers);
            WeatherSample[] felt = FeltWeather(em, weather, consumers);
            // Rooftop solar (issue #36): homes with panels heat on a heat pump, burn no gas, and draw less by day.
            RooftopSolarOps.Snapshot rooftop = RooftopSolarOps.Now(em, consumerEntities, now, weather.CloudPermille);
            using NativeArray<Entity> segmentEntities = m_Segments.ToEntityArray(Allocator.Temp);
            using NativeArray<RoadSegment> segments = m_Segments.ToComponentDataArray<RoadSegment>(Allocator.Temp);
            InIdOrder(em, segmentEntities, segments);

            var facilities = new List<FacilityRef>();
            for (int i = 0; i < facilityEntities.Length; i++)
            {
                FacilityType type = UtilityCatalog.Facility(facilityData[i].Type.ToString());
                if (type != null)
                {
                    facilities.Add(new FacilityRef { Entity = facilityEntities[i], Data = facilityData[i], Type = type });
                }
            }

            // Rivers (issue #393): the weather moves them on; river producers read the flow at their own site.
            AdvanceRivers(em, now, elapsedMs, weather);
            Dictionary<Entity, int> riverAt = RiverPermilles(facilities);
            // Hydropower at dams (issue #396): plants linked to the dam that feeds them.
            PrepareHydro(facilities, riverAt);

            var pointIndex = new Dictionary<Entity, int>();
            for (int i = 0; i < pointEntities.Length; i++)
            {
                pointIndex[pointEntities[i]] = i;
            }

            // The roads with lines under them, for line ends standing on one away from its junctions (#877).
            Entity[] streets = segmentEntities.ToArray();
            RoadSegment[] streetData = segments.ToArray();
            var power = new Builder(UtilityKind.Power, em, streets, streetData);
            var water = new Builder(UtilityKind.Water, em, streets, streetData);
            // Gas, district heating, fibre and telephone lines: each its own network, routed like electricity.
            var flows = new Dictionary<UtilityKind, Builder>
            {
                [UtilityKind.Gas] = new Builder(UtilityKind.Gas, em, streets, streetData),
                [UtilityKind.Heating] = new Builder(UtilityKind.Heating, em, streets, streetData),
                [UtilityKind.Fibre] = new Builder(UtilityKind.Fibre, em, streets, streetData),
                [UtilityKind.Copper] = new Builder(UtilityKind.Copper, em, streets, streetData),
                [UtilityKind.Coax] = new Builder(UtilityKind.Coax, em, streets, streetData),
            };
            Builder BuilderOf(UtilityKind k) => k == UtilityKind.Power ? power : k == UtilityKind.Water ? water : flows[k];
            var lineLink = new Dictionary<Entity, (UtilityKind kind, int link)>();
            var moduleLink = new List<((Entity, UtilityKind, ushort) key, UtilityKind kind, int link)>();

            // Drawn lines.
            for (int i = 0; i < lines.Length; i++)
            {
                UtilityLine line = lines[i];
                LineType type = UtilityCatalog.Line(line.Type.ToString());
                if (type == null || UtilityCatalog.IsGravity(type.Kind) || !pointIndex.TryGetValue(line.A, out int ia) || !pointIndex.TryGetValue(line.B, out int ib)
                    || OpenSquare.Simulation.Disasters.DisasterDamage.IsCut(lineEntities[i])   // brought down or broken by a disaster (#360)
                    || (OpenSquare.Simulation.Disasters.StormSession.Lines.Count > 0
                        && OpenSquare.Simulation.Disasters.StormSession.IsLineDown(OpenSquare.Core.Saving.PersistentIds.Of(em, lineEntities[i]))))   // blown down by a storm, until a crew mends it (#348)
                {
                    continue;
                }

                Builder b = BuilderOf(type.Kind);
                // Gas: the pipeline's ends are its points' transmission nodes, a main's their distribution nodes (issue #254).
                bool gasHigh = type.Kind == UtilityKind.Gas && GasPressure.TierOf(type) == GasPressureTier.Transmission;
                int na = type.Kind == UtilityKind.Gas ? b.NodeOf(line.A, points[ia], GasPressure.TierOf(type)) : b.NodeOf(line.A, points[ia]);
                int nb = type.Kind == UtilityKind.Gas ? b.NodeOf(line.B, points[ib], GasPressure.TierOf(type)) : b.NodeOf(line.B, points[ib]);
                int link = b.Graph.AddLine(na, nb, type.Capacity, (long)math.max(1f, line.Length), type.LossMmPerKmAtCapacity, lineEntities[i].Index);
                lineLink[lineEntities[i]] = (type.Kind, link);
                b.Edges.Add(new Edge
                {
                    NodeA = na, NodeB = nb, PosA = points[ia].Position, PosB = points[ib].Position, Rating = type.Rating, Service = type.ServiceConnections,
                    HighPressure = gasHigh, TA = 0f, TB = 1f, Length = line.Length,
                });
            }

            // Underground modules under roads.
            for (int i = 0; i < segmentEntities.Length; i++)
            {
                RoadSegment seg = segments[i];
                if (!em.Exists(seg.Start) || !em.Exists(seg.End))
                {
                    continue;
                }

                DynamicBuffer<SegmentUndergroundModule> modules = em.GetBuffer<SegmentUndergroundModule>(segmentEntities[i], true);
                // Lines through a tunnel carry every network (power, water, gas, heat, telecom) between its
                // portals, but nothing on the surface above taps them: only the open approaches serve buildings.
                List<bool> enclosed = modules.Length > 0 ? EnclosedPieces(em, segmentEntities[i], seg) : null;
                for (int m = 0; m < modules.Length; m++)
                {
                    UndergroundModule module = modules[m].Module;
                    if (module.Kind != UtilityKind.Power && module.Kind != UtilityKind.Water && !UtilityCatalog.IsFlow(module.Kind))
                    {
                        continue;
                    }

                    LineType type = UtilityCatalog.ForModule(module.Kind, module.Rating);
                    if (type == null)
                    {
                        continue;
                    }

                    Builder b = BuilderOf(module.Kind);
                    // Gas mains under roads join a junction's nodes at their own pressure (issue #254).
                    bool gasHigh = module.Kind == UtilityKind.Gas && GasPressure.TierOf(type) == GasPressureTier.Transmission;
                    ushort nodeKey = module.Kind == UtilityKind.Gas ? GasPressure.NodeKey(GasPressure.TierOf(type)) : module.Rating;
                    int na = b.RoadNodeOf(seg.Start, nodeKey);
                    int nb = b.RoadNodeOf(seg.End, nodeKey);
                    int link = b.Graph.AddLine(na, nb, type.Capacity, (long)math.max(1f, seg.Length), type.LossMmPerKmAtCapacity, segmentEntities[i].Index);
                    moduleLink.Add(((segmentEntities[i], module.Kind, module.Kind == UtilityKind.Power ? module.Rating : (ushort)0), module.Kind, link));
                    // Along the street's curve: a building fronting the street connects wherever it stands on it.
                    int piece = 0;
                    foreach ((float3 a, float3 pb, float ta, float tb) in Pieces(seg.Curve, seg.Length))
                    {
                        b.Edges.Add(new Edge
                        {
                            NodeA = na, NodeB = nb, PosA = a, PosB = pb,
                            Rating = module.Kind == UtilityKind.Power ? module.Rating : type.Rating,
                            Service = type.ServiceConnections,
                            Enclosed = enclosed != null && enclosed[piece],
                            HighPressure = gasHigh,
                            TA = ta, TB = tb, Length = seg.Length,
                        });
                        piece++;
                    }
                }
            }

            // Wind turbines (issue #43): each one's share of its rating this hour, from the wind at its hub and the wakes upwind.
            Dictionary<Entity, int> windPermille = WindOutputs(facilities);

            // Power facilities: connections, plants, transformers.
            var powerSource = new Dictionary<Entity, int>();
            var transformerLink = new Dictionary<Entity, int>();
            foreach (FacilityRef f in facilities)
            {
                if (f.Type.Kind != UtilityKind.Power || !Point(f.Data.PointA, pointIndex, out int pa))
                {
                    continue;
                }

                int na = power.NodeOf(f.Data.PointA, points[pa]);
                switch (f.Type.Role)
                {
                    case FacilityRole.OutsideConnection:
                        powerSource[f.Entity] = power.Graph.AddSource(na, f.Data.CapacityOverride > 0 ? f.Data.CapacityOverride : f.Type.Capacity, 0, f.Entity.Index);
                        // In the merit order at the bulk price (issue #247): plants cheaper than buying in run first.
                        power.Graph.SetMerit(powerSource[f.Entity], PowerPlants.ImportMeritCentsPerMwh(RoadCostRules.Current));
                        break;
                    case FacilityRole.Producer:
                        int permille = f.Type.Output switch
                        {
                            OutputProfile.Solar => solar,
                            OutputProfile.RiverFlow => riverAt.TryGetValue(f.Entity, out int rp) ? rp : math.min(1000, river),
                            OutputProfile.Wind => windPermille.TryGetValue(f.Entity, out int wp) ? wp : 0,
                            _ => 1000,
                        };
                        long cap = f.Type.Capacity * permille / 1000;
                        // A drawn solar plant (issue #42): its panels in the sun and cloud of the moment.
                        if (solarPlants.TryGetValue(f.Entity, out long solarWatts)) cap = solarWatts;
                        // A dispatched plant (issue #247): as far as its ramp, fuel or reservoir allow, at its place in the merit order.
                        if (PowerPlants.IsDispatched(f.Type)) cap = DispatchedCapacity(em, f, elapsedMs, river);
                        powerSource[f.Entity] = power.Graph.AddSource(na, cap, 0, f.Entity.Index);
                        power.Graph.SetMerit(powerSource[f.Entity], PowerPlants.MeritCentsPerMwh(f.Type, RoadCostRules.Current, OilPiped(f)));
                        // Large hydro at a dam (issue #396): its water is worth more as the reservoir falls below its target.
                        if (HydroSession.TryMerit(f.Data.Position.x, f.Data.Position.z, out long waterValue)) power.Graph.SetMerit(powerSource[f.Entity], waterValue);
                        // A battery or pumped-storage plant (issue #248): gives back as far as its charge allows, charges from cheap surplus.
                        if (PowerStorage.IsStorage(f.Type)) SetUpStorage(em, f, power.Graph, powerSource[f.Entity], elapsedMs);
                        break;
                    case FacilityRole.Transformer when Point(f.Data.PointB, pointIndex, out int pb):
                        int nb = power.NodeOf(f.Data.PointB, points[pb]);
                        transformerLink[f.Entity] = power.Graph.AddTransformer(na, nb, f.Type.Capacity, f.Entity.Index);
                        break;
                }
            }

            // Gas, district heating and fibre: their sources (city gates, plants, exchanges) and the buildings within reach.
            // Exchanges and headends that run on electricity join once the power is solved: without it they supply nothing.
            var flowSource = new Dictionary<Entity, (UtilityKind kind, int source)>();
            var poweredSources = new List<(FacilityRef f, int pa)>();
            foreach (FacilityRef f in facilities)
            {
                if (!UtilityCatalog.IsFlow(f.Type.Kind) || !Point(f.Data.PointA, pointIndex, out int pa) ||
                    (f.Type.Role != FacilityRole.OutsideConnection && f.Type.Role != FacilityRole.Producer))
                {
                    continue;
                }

                // Waste heat exchangers (issue #250) and powered sites join once the power is solved.
                if (f.Type.PowerWatts > 0 || f.Type.HeatRecovery)
                {
                    poweredSources.Add((f, pa));
                    continue;
                }

                Builder b = flows[f.Type.Kind];
                long cap = f.Data.CapacityOverride > 0 ? f.Data.CapacityOverride : f.Type.Capacity;
                // A gas well (issue #256): as far as the gas left in its reach allows.
                if (GasWells.IsWell(f.Type)) cap = GasWellCapacity(em, f);
                // An LNG regasification terminal (issue #428): only with an LNG jetty in reach.
                if (Regasification.IsTerminal(f.Type)) cap = RegasCapacity(f);
                flowSource[f.Entity] = (f.Type.Kind, b.Graph.AddSource(FlowSourceNode(b, f, points[pa], cap), cap, 0, f.Entity.Index));
                // Heating plants burn fuel: waste heat (merit 0) is drawn on first, they make up the rest (issue #250).
                if (f.Type.Kind == UtilityKind.Heating) b.Graph.SetMerit(flowSource[f.Entity].source, WasteHeat.HeatMeritCentsPerMwh(f.Type));
                // The town's own gas is drawn on before what comes through the city gate.
                if (GasWells.IsWell(f.Type)) b.Graph.SetMerit(flowSource[f.Entity].source, GasWells.MeritCentsPerMwh);
                if (Regasification.IsTerminal(f.Type)) b.Graph.SetMerit(flowSource[f.Entity].source, Regasification.MeritCentsPerMwh);
            }

            // Pressure regulating stations between the gas pipeline and the mains (issue #254).
            AddGasRegulators(facilities, pointIndex, points, flows[UtilityKind.Gas]);

            // What heats each building: district heating where its pipes reach, else gas, else electricity.
            var heatedBy = new HeatSource[consumers.Length];
            var gasConsumer = new int[consumers.Length];
            var heatConsumer = new int[consumers.Length];
            var fibreConsumer = new int[consumers.Length];
            var copperConsumer = new int[consumers.Length];
            var copperNode = new int[consumers.Length];
            var coaxConsumer = new int[consumers.Length];
            for (int i = 0; i < consumers.Length; i++)
            {
                UtilityConsumer c = consumers[i];
                // Homes with rooftop solar heat on a heat pump and take neither gas nor district heat (issue #36).
                bool allSolar = rooftop.AllHomes(i, c);
                int heatUnits = rooftop.OtherUnits(i, c);
                int heatNode = allSolar ? -1 : flows[UtilityKind.Heating].Attach(c.ServicePoint, ServiceReach, e => e.Taps);
                int gasNode = allSolar ? -1 : AttachGasUser(flows[UtilityKind.Gas], c);
                int fibreNode = flows[UtilityKind.Fibre].Attach(c.ServicePoint, ServiceReach, e => e.Taps);
                heatedBy[i] = heatNode >= 0 ? HeatSource.District : gasNode >= 0 ? HeatSource.Gas : HeatSource.Electric;
                heatConsumer[i] = heatNode < 0 ? -1 : flows[UtilityKind.Heating].Graph.AddConsumer(heatNode,
                    math.max(1, DemandModel.HeatWatts(c.Category, heatUnits, felt[i])), c.Priority, tag: consumerEntities[i].Index);
                gasConsumer[i] = gasNode < 0 ? -1 : flows[UtilityKind.Gas].Graph.AddConsumer(gasNode,
                    math.max(1, GasPressure.BuildingWatts(c.Category, c.Units, heatUnits, felt[i], heatedBy[i] == HeatSource.Gas, now)), c.Priority, tag: consumerEntities[i].Index);
                fibreConsumer[i] = fibreNode < 0 ? -1 : flows[UtilityKind.Fibre].Graph.AddConsumer(fibreNode,
                    math.max(1, DemandModel.FibrePremises(c.Category, c.Units)), c.Priority, tag: consumerEntities[i].Index);
                // A telephone pair per premises, like fibre.
                copperNode[i] = flows[UtilityKind.Copper].Attach(c.ServicePoint, ServiceReach, e => e.Taps);
                copperConsumer[i] = copperNode[i] < 0 ? -1 : flows[UtilityKind.Copper].Graph.AddConsumer(copperNode[i],
                    math.max(1, DemandModel.FibrePremises(c.Category, c.Units)), c.Priority, tag: consumerEntities[i].Index);
                // And a cable television tap per premises.
                int coaxNode = flows[UtilityKind.Coax].Attach(c.ServicePoint, ServiceReach, e => e.Taps);
                coaxConsumer[i] = coaxNode < 0 ? -1 : flows[UtilityKind.Coax].Graph.AddConsumer(coaxNode,
                    math.max(1, DemandModel.FibrePremises(c.Category, c.Units)), c.Priority, tag: consumerEntities[i].Index);
            }

            // Power consumers: buildings on low voltage, water plants and pumps on medium or low.
            // A building heated by gas or district heating no longer heats on electricity.
            var powerConsumer = new int[consumers.Length];
            for (int i = 0; i < consumers.Length; i++)
            {
                UtilityConsumer c = consumers[i];
                int node = power.Attach(c.ServicePoint, ServiceReach, e => e.Rating == ServiceRating && !e.Enclosed);
                // Homes with rooftop solar (issue #36) draw their heat pump, less what their panels make now; any surplus goes back into the grid.
                long draw = RooftopSolar.GridWatts(c.Category, c.Units, rooftop.Homes[i], rooftop.PanelsPerHome[i], rooftop.OutputPermille[i],
                    now, felt[i], heatedBy[i] == HeatSource.Electric, out long export);
                powerConsumer[i] = node < 0 ? -1 : power.Graph.AddConsumer(node, draw, c.Priority, tag: consumerEntities[i].Index);
                if (node >= 0 && export > 0)
                {
                    power.Graph.AddSource(node, export);
                    rooftop.Totals.ExportWatts += export;
                }
            }

            // Intakes on rivers, lakes and the sea: the sewage in the water there, from the last step (issue #114).
            var intakePpm = new Dictionary<Entity, float>();
            foreach (FacilityRef f in facilities)
            {
                if (SurfaceWaterPollution.IsSurfaceIntake(f.Type))
                {
                    intakePpm[f.Entity] = WaterPollutionSession.AtIntake(f.Data.Position, f.Type.Size);
                }
            }

            var plantConsumer = new Dictionary<Entity, int>();
            var plantDraw = new Dictionary<Entity, long>();
            foreach (FacilityRef f in facilities)
            {
                if (f.Type.WhPerM3 <= 0 && f.Type.PowerWatts <= 0)
                {
                    continue;
                }

                // Water plants draw by the water they handle; telecom sites a steady load; dirty water takes more treating.
                long flow = m_PlantFlow.TryGetValue(f.Entity, out long last) ? last : f.Type.Capacity / 2;
                long watts = f.Type.WhPerM3 > 0 ? flow * f.Type.WhPerM3 * 3600 / 1_000_000 : f.Type.PowerWatts;
                if (intakePpm.TryGetValue(f.Entity, out float dirt))
                {
                    watts = watts * (1000 + SurfaceWaterPollution.ExtraTreatmentPermille(dirt)) / 1000;
                }

                plantDraw[f.Entity] = watts;
                int node = power.Attach(f.Data.Position, f.Type.Size * 0.5f + PlantPowerReach, e => e.Rating <= PlantMaxRating && !e.Enclosed);
                plantConsumer[f.Entity] = node < 0 ? -1 : power.Graph.AddConsumer(node, math.max(1, watts), priority: 5, tag: f.Entity.Index);
            }

            // Charging bays at the kerb: one consumer per road, on the road's own
            // low-voltage cable (medium voltage for 150 kW chargers), shed first.
            // While cars are simulated, the chargers draw what the plugged-in cars
            // draw now (ChargingGrid); otherwise their average over a day.
            var chargers = new List<(Entity segment, int consumer, int bays, long watts, List<long> laneKeys)>();
            for (int i = 0; i < segmentEntities.Length; i++)
            {
                Entity segment = segmentEntities[i];
                RoadSegment seg = segments[i];
                if (!em.HasComponent<RoadCrossSectionInfo>(segment) || !em.HasBuffer<SegmentLane>(segment) || !em.Exists(seg.Start) || !em.Exists(seg.End))
                {
                    continue;
                }

                KerbParking kerb = em.GetComponentData<RoadCrossSectionInfo>(segment).Kerb;
                if (kerb.EvCharging == 0)
                {
                    continue;
                }

                int strips = 0;
                var laneKeys = new List<long>();
                ulong segmentKey = LaneNetworkSystem.SegmentKey(em, segment);
                DynamicBuffer<SegmentLane> lanes = em.GetBuffer<SegmentLane>(segment, true);
                for (int l = 0; l < lanes.Length; l++)
                {
                    if (lanes[l].Lane.Type == Core.Roads.Lanes.LaneType.Parking)
                    {
                        strips++;
                        laneKeys.Add((long)Core.Roads.Lanes.LaneNetworkBuilder.LaneKey(segmentKey, l));
                    }
                }

                int bays = strips * kerb.Split(seg.Length)[(int)BayUse.EvCharging];
                if (bays == 0)
                {
                    continue;
                }

                ushort rating = Chargers.NeedsMediumVoltage(kerb.Charger) ? MediumVoltageRating : ServiceRating;
                float3 middle = seg.Curve.Position(0.5f);
                int node = power.Attach(middle, seg.Length * 0.5f + ChargerReach, e => e.Rating == rating);
                long watts = bays * Chargers.AverageWatts(kerb.Charger);
                if (ChargingGrid.Live)
                {
                    watts = 0;
                    foreach (long key in laneKeys)
                    {
                        watts += ChargingGrid.WattsOn(key);
                    }
                }

                chargers.Add((segment, node < 0 ? -1 : power.Graph.AddConsumer(node, math.max(1, watts), priority: 0, tag: segment.Index), bays, watts, laneKeys));
            }

            // Traction substations of tram and trolleybus depots, on medium or low voltage.
            List<(Entity depot, float3 at, long watts)> traction = TractionPower.Loads(em);
            var tractionConsumer = new int[traction.Count];
            for (int i = 0; i < traction.Count; i++)
            {
                int node = power.Attach(traction[i].at, TractionPower.Reach, e => e.Rating <= PlantMaxRating);
                tractionConsumer[i] = node < 0 ? -1 : power.Graph.AddConsumer(node, traction[i].watts, TractionPower.Priority, tag: traction[i].depot.Index);
            }

            // Car sharing stations' chargers (#424): the shared electric cars charging in their bays, on the street's low voltage.
            foreach ((float3 at, long watts, int tag) in OpenSquare.Simulation.Transport.OnDemandSystem.ChargingLoads(World))
            {
                int shareNode = power.Attach(at, ChargerReach, e => e.Rating == ServiceRating);
                if (shareNode >= 0) power.Graph.AddConsumer(shareNode, math.max(1, watts), priority: 0, tag: tag);
            }

            // Road tunnels: lighting, fans, pumps and safety systems, fed at either end or by the lines they carry.
            var tunnels = new List<(Entity segment, int consumer)>();
            using (NativeArray<Entity> tunnelEntities = m_Tunnels.ToEntityArray(Allocator.Temp))
            {
                InIdOrder(em, tunnelEntities);
                foreach (Entity segment in tunnelEntities)
                {
                    RoadTunnel how = em.GetComponentData<RoadTunnel>(segment);
                    RoadSegment seg = em.GetComponentData<RoadSegment>(segment);
                    // A tunnel still being built draws nothing of its own yet (TunnelConstructionSystem).
                    if (how.LoadKw <= 0f || how.UnderConstruction)
                    {
                        continue;
                    }

                    int node = power.Attach(seg.Curve.A, TunnelPower.Reach, e => e.Rating <= PlantMaxRating);
                    if (node < 0)
                    {
                        node = power.Attach(seg.Curve.D, TunnelPower.Reach, e => e.Rating <= PlantMaxRating);
                    }

                    long watts = math.max(1L, (long)math.round(how.LoadKw * 1000.0));
                    tunnels.Add((segment, node < 0 ? -1 : power.Graph.AddConsumer(node, watts, TunnelPower.Priority, tag: segment.Index)));
                }
            }

            PowerResult pr = PowerSolver.Solve(power.Graph, (int)GameCalendar.FloorDiv(now, RotaMs));

            // Gas plants burn their gas from the gas network (issue #247).
            Dictionary<Entity, int> plantGas = AddPlantGas(facilities, powerSource, pr, flows[UtilityKind.Gas]);

            // Waste heat exchangers (issue #250): what the plants and industry around them give off now.
            Dictionary<Entity, long> wasteHeat = WasteHeatAvailable(facilities, powerSource, pr, power.Graph, consumers, consumerEntities, powerConsumer);

            // Exchanges and headends supply only while they have power; in a cut their lines go dead.
            foreach ((FacilityRef f, int pa) in poweredSources)
            {
                Builder b = flows[f.Type.Kind];
                long cap = f.Type.HeatRecovery ? (wasteHeat.TryGetValue(f.Entity, out long heat) ? heat : 0)
                    : !Powered(f.Entity) ? 0 : f.Data.CapacityOverride > 0 ? f.Data.CapacityOverride : f.Type.Capacity;
                flowSource[f.Entity] = (f.Type.Kind, b.Graph.AddSource(FlowSourceNode(b, f, points[pa], cap), cap, 0, f.Entity.Index));
            }

            var flowResult = new Dictionary<UtilityKind, PowerResult>();
            // District heating first, with its pipes' losses; then gas, with what the boilers burn (issue #251).
            SolveHeatAndGas(facilities, flowSource, flows[UtilityKind.Heating], flows[UtilityKind.Gas], (int)GameCalendar.FloorDiv(now, RotaMs),
                weather.TemperatureDeci, flowResult);
            foreach (KeyValuePair<UtilityKind, Builder> kv in flows)
            {
                if (kv.Key == UtilityKind.Heating || kv.Key == UtilityKind.Gas) continue;
                flowResult[kv.Key] = PowerSolver.Solve(kv.Value.Graph, (int)GameCalendar.FloorDiv(now, RotaMs));
            }

            PowerService FlowService(UtilityKind kind, int consumer) => consumer < 0 ? PowerService.NotConnected : flowResult[kind].Consumer[consumer];

            // Telecommunications: the best of fibre, the telephone line (slower the farther from its exchange) and the masts in range.
            int year = GameCalendar.YearOf(now);
            long[] copperMetres = Telecom.LineMetres(flows[UtilityKind.Copper].Graph);
            var premises = new TelecomPremises[consumers.Length];
            for (int i = 0; i < consumers.Length; i++)
            {
                UtilityConsumer c = consumers[i];
                premises[i] = new TelecomPremises
                {
                    X = c.Position.x, Z = c.Position.z, Lines = math.max(1, DemandModel.FibrePremises(c.Category, c.Units)),
                    Fibre = FlowService(UtilityKind.Fibre, fibreConsumer[i]) == PowerService.On,
                    Copper = FlowService(UtilityKind.Copper, copperConsumer[i]) == PowerService.On,
                    CopperMetres = copperNode[i] < 0 ? long.MaxValue : copperMetres[copperNode[i]],
                    Coax = FlowService(UtilityKind.Coax, coaxConsumer[i]) == PowerService.On,
                    StreetPeople = Telecom.StreetPeople(c.Category, c.Units),
                };
            }

            // Masts and transmitters on the air: those with power.
            var masts = new List<TelecomMast>();
            foreach (FacilityRef f in facilities)
            {
                if (f.Type.Role == FacilityRole.Transmitter && (f.Type.PowerWatts <= 0 || Powered(f.Entity)))
                {
                    masts.Add(new TelecomMast { X = f.Data.Position.x, Z = f.Data.Position.z, Television = f.Type.Television, SmallCell = f.Type.SmallCell });
                }
            }

            var cellUsers = new Dictionary<(int mast, TelecomTechnology tech), long>();
            List<TelecomTraveller> travellers = TelecomTravellers.Gather(World); // people in traffic and on transit load the cells too (#578)
            TelecomAccess[] telecom = Telecom.Solve(year, premises, masts, null, cellUsers, travellers);
            var phoneCoverage = new TelecomCoverage(year, masts, cellUsers, null, travellers); // the street coverage map mode (#578)
            TractionPower.ClearPowered();
            for (int i = 0; i < traction.Count; i++)
            {
                TractionPower.SetPowered(traction[i].depot, tractionConsumer[i] >= 0 && pr.Consumer[tractionConsumer[i]] == PowerService.On);
            }

            var tunnelStates = new List<(Entity segment, bool on)>(tunnels.Count);
            foreach ((Entity segment, int consumer) in tunnels)
            {
                tunnelStates.Add((segment, consumer >= 0 && pr.Consumer[consumer] == PowerService.On));
            }

            TunnelPower.SetAll(tunnelStates);

            bool Powered(Entity facility) => plantConsumer.TryGetValue(facility, out int ci) && ci >= 0 && pr.Consumer[ci] == PowerService.On;

            // Water facilities.
            GroundwaterField groundwater = GroundwaterSession.Field;
            IGroundwaterGeology geology = GroundwaterSession.Geology;
            var wellState = new Dictionary<Entity, WellState>();
            int intakesPolluted = 0;
            float3? intakeAt = null;
            var waterSource = new Dictionary<Entity, int>();
            var reservoirIndex = new Dictionary<Entity, int>();
            var pumpLink = new Dictionary<Entity, int>();
            var available = new Dictionary<Entity, long>();
            foreach (FacilityRef f in facilities)
            {
                if (f.Type.Kind != UtilityKind.Water || !Point(f.Data.PointA, pointIndex, out int pa))
                {
                    continue;
                }

                int na = water.NodeOf(f.Data.PointA, points[pa]);
                long ground = Millimetres(f.Data.Position);
                switch (f.Type.Role)
                {
                    case FacilityRole.OutsideConnection:
                    {
                        long cap = f.Data.CapacityOverride > 0 ? f.Data.CapacityOverride : f.Type.Capacity;
                        available[f.Entity] = cap;
                        waterSource[f.Entity] = water.Graph.AddSource(na, cap, ground + f.Type.HeadAboveGroundMm, f.Entity.Index);
                        break;
                    }
                    case FacilityRole.Producer:
                    {
                        // Abstraction licences shrink in the dry season; lakes far less than rivers.
                        // On a river line, a share of the flow at the site (issue #393): a stream gives less than a river.
                        long cap = f.Type.Capacity * (riverAt.TryGetValue(f.Entity, out int rp)
                            ? rp : UtilityCatalog.SeasonalPermille(f.Type.Output, river)) / 1000;

                        // At a dam's reservoir (issue #397): what stands above the intake's lowest offtake, by gravity from the reservoir's level.
                        long head = ground + f.Type.HeadAboveGroundMm;
                        if (ReservoirWaterSession.Supply(f.Type, f.Data.Position, f.Type.Capacity, SolveIntervalMs / 1000d, out long fromDam, out long damHead))
                        {
                            cap = fromDam;
                            if (damHead != long.MinValue) head = math.max(head, damHead);
                        }

                        if (f.Type.WellDepthM > 0)
                        {
                            // Wells pump what the groundwater under them gives now.
                            cap = groundwater.WellCapacity(geology, f.Data.Position.x, f.Data.Position.z, f.Type.WellDepthM, f.Type.Boreholes, cap, out WellState ws);
                            wellState[f.Entity] = ws;
                        }

                        // Sewage in the river, lake or sea it draws from: less water it can make drinkable, none past the limit.
                        if (intakePpm.TryGetValue(f.Entity, out float dirty))
                        {
                            int clean = SurfaceWaterPollution.IntakeOutputPermille(dirty);
                            cap = cap * clean / 1000;
                            if (clean < 1000)
                            {
                                intakesPolluted++;
                                intakeAt ??= f.Data.Position;
                            }
                        }

                        // Volcanic ash lying round a surface intake (issue #580): turbid, acid water, screens clogged; wells draw from below.
                        if (f.Type.WellDepthM <= 0)
                        {
                            int ashClean = Disasters.VolcanoSession.IntakeOutputPermilleAt(f.Data.Position.x, f.Data.Position.z);
                            if (ashClean < 1000)
                            {
                                cap = cap * ashClean / 1000;
                                intakesPolluted++;
                                intakeAt ??= f.Data.Position;
                            }
                        }

                        if (f.Type.WhPerM3 > 0 && !Powered(f.Entity))
                        {
                            cap = 0;
                        }

                        available[f.Entity] = cap;
                        waterSource[f.Entity] = water.Graph.AddSource(na, cap, head, f.Entity.Index, f.Type.RawWater);
                        break;
                    }
                    case FacilityRole.WaterTreatment when Point(f.Data.PointB, pointIndex, out int pb):
                    {
                        // Raw water in at A, treated water out at B, pumped up to the works' head.
                        int nb = water.NodeOf(f.Data.PointB, points[pb]);
                        long cap = Powered(f.Entity) ? f.Type.Capacity : 0;
                        available[f.Entity] = cap;
                        pumpLink[f.Entity] = water.Graph.AddTreatment(na, nb, cap, f.Type.HeadAboveGroundMm, f.Entity.Index);
                        break;
                    }
                    case FacilityRole.Reservoir:
                    {
                        long seconds = math.max(1, SolveIntervalMs / 1000);
                        long stored = math.clamp(f.Data.StoredLitres, 0, f.Type.StorageLitres);
                        long draw = math.min(f.Type.Capacity, stored * 1000 / seconds);
                        long fill = math.min(f.Type.Capacity, (f.Type.StorageLitres - stored) * 1000 / seconds);
                        available[f.Entity] = draw;
                        reservoirIndex[f.Entity] = water.Graph.AddReservoir(na, ground + f.Type.HeadAboveGroundMm, draw, fill, stored > 0, f.Entity.Index);
                        break;
                    }
                    case FacilityRole.Pump when Point(f.Data.PointB, pointIndex, out int pb):
                    {
                        int nb = water.NodeOf(f.Data.PointB, points[pb]);
                        long cap = Powered(f.Entity) ? f.Type.Capacity : 0;
                        available[f.Entity] = cap;
                        pumpLink[f.Entity] = water.Graph.AddPump(na, nb, cap, f.Type.HeadAboveGroundMm, f.Entity.Index);
                        break;
                    }
                }
            }

            var waterConsumer = new int[consumers.Length];
            // Drought restrictions (issue #397): no garden watering, lower pressure at night.
            long rationed = ReservoirWaterSession.DemandPermille;
            for (int i = 0; i < consumers.Length; i++)
            {
                UtilityConsumer c = consumers[i];
                int node = water.Attach(c.ServicePoint, ServiceReach, e => e.Taps);
                waterConsumer[i] = node < 0 ? -1 : water.Graph.AddConsumer(node,
                    DemandModel.Demand(UtilityKind.Water, c.Category, c.Units, now, felt[i]) * rationed / 1000, c.Priority,
                    rules.MinPressureKpa(c.Floors), rules.MaxPressureKpa, consumerEntities[i].Index);
            }

            WaterResult wr = WaterSolver.Solve(water.Graph);

            // Sewers and storm drains take what the buildings let out; wells draw down the groundwater.
            var wastewater = new long[consumers.Length];
            for (int i = 0; i < consumers.Length; i++)
            {
                wastewater[i] = waterConsumer[i] < 0 ? 0 : DrainageSolver.Wastewater(wr.ConsumerFlow[waterConsumer[i]]);
            }

            DrainageOutcome drainage = SolveDrainage(em, facilities, pointEntities, points, pointIndex, lineEntities, lines,
                segmentEntities, segments, consumers, wastewater, weather, elapsedMs, Powered);

            // What intakes took from the rivers and works and outfalls put in, for the rivers' next step (issue #393).
            // What the hydro plants gave and pumped becomes their dams' draws (issue #396), before the pumps' take from the rivers.
            KeepHydro(facilities, powerSource, pr, now, elapsedMs);
            SetRiverExchanges(facilities, waterSource, wr.SourceOutput, drainage);
            // What reservoir intakes gave becomes their draw on the dams' water account (issue #397).
            SetReservoirDraws(facilities, waterSource, wr.SourceOutput);

            var pumping = new List<GroundwaterFlux>();
            int wellsLow = 0, wellsPolluted = 0, wellsClosed = 0, wellsDry = 0;
            float3? wellAt = null;
            foreach (FacilityRef f in facilities)
            {
                if (!wellState.TryGetValue(f.Entity, out WellState ws))
                {
                    continue;
                }

                if (waterSource.TryGetValue(f.Entity, out int si) && wr.SourceOutput[si] > 0)
                {
                    pumping.Add(new GroundwaterFlux(f.Data.Position.x, f.Data.Position.z, wr.SourceOutput[si]));
                }

                switch (ws)
                {
                    case WellState.LowWater: wellsLow++; break;
                    case WellState.Polluted: wellsPolluted++; break;
                    case WellState.Closed: wellsClosed++; wellAt ??= f.Data.Position; break;
                    case WellState.Dry: wellsDry++; wellAt ??= f.Data.Position; break;
                }
            }

            // Basements and underground works below the water table are pumped (and lower it), or flood
            // when their pumps lose power; the ground over soft layers sinks where the table is lowered (#234).
            var unpoweredBuildings = new HashSet<Entity>();
            for (int i = 0; i < consumers.Length; i++)
            {
                if (powerConsumer[i] < 0 || pr.Consumer[powerConsumer[i]] != PowerService.On)
                {
                    unpoweredBuildings.Add(consumerEntities[i]);
                }
            }

            // The works below the water table keep what they saw at their last pumping (the sites' building time
            // left, as of then), so a repeat of the last solve (results only) leaves them as the saved game had them.
            if (!m_ResultsOnly) GroundwaterWorksSession.Pump(em, now, elapsedMs, unpoweredBuildings, pumping);
            // Irrigation's canal seepage and return flow raise the table (issue #583): negative pumping.
            if (!m_ResultsOnly) OpenSquare.Simulation.Zoning.IrrigationSession.AddSeepage(pumping);
            StepGroundwater(groundwater, elapsedMs, weather, pumping, drainage);
            if (!m_ResultsOnly) GroundwaterWorksSession.Settle(now, elapsedMs);

            // Water left standing on the streets, and what sewage and floods do to the places around them.
            Dictionary<Entity, long> streetDepths = StepStreetWater(drainage, elapsedMs);
            var onMains = new bool[consumers.Length];
            for (int i = 0; i < consumers.Length; i++)
            {
                onMains[i] = waterConsumer[i] >= 0;
            }

            // Outages: no electricity (a trip, a rota cut, or no grid within reach); no water, or too little pressure.
            // A building off the water mains draws its own well instead: that shows as dirty wells, not as a cut.
            var powerCut = new bool[consumers.Length];
            var waterCut = new int[consumers.Length];
            for (int i = 0; i < consumers.Length; i++)
            {
                powerCut[i] = powerConsumer[i] < 0 || pr.Consumer[powerConsumer[i]] != PowerService.On;
                if (waterConsumer[i] >= 0)
                {
                    WaterService ws = wr.Consumer[waterConsumer[i]];
                    waterCut[i] = ws == WaterService.Ok || ws == WaterService.HighPressure ? 0
                        : ws == WaterService.LowPressure || ws == WaterService.Short ? 1 : 2;
                }
            }

            // Heating cut while it is cold, and premises with slow or no internet, or no television.
            bool cold = DemandModel.HeatingOn(weather);
            var heatCut = new bool[consumers.Length];
            var noBroadband = new bool[consumers.Length];
            var noTelevision = new bool[consumers.Length];
            for (int i = 0; i < consumers.Length; i++)
            {
                heatCut[i] = cold && ((heatedBy[i] == HeatSource.Gas && FlowService(UtilityKind.Gas, gasConsumer[i]) != PowerService.On) ||
                                      (heatedBy[i] == HeatSource.District && FlowService(UtilityKind.Heating, heatConsumer[i]) != PowerService.On));
                noBroadband[i] = Telecom.NoBroadband(telecom[i], year);
                noTelevision[i] = Telecom.NoTelevision(telecom[i], year);
            }

            // Sewage into rivers, lakes and the sea, carried downstream (issue #114); dirty water spoils the shore.
            List<WaterSpill> waterSpills = WaterSpills(drainage, facilities);
            // Oil spilled at tanker jetties (#428), spread over this step.
            Core.Transport.TankerSpills.AppendTo(waterSpills, elapsedMs / 1000);
            WaterPollutionSession.Step(elapsedMs / 1000, waterSpills);
            SanitationSources sanitation = SanitationNow(drainage, consumers, onMains, streetDepths, facilities, groundwater, powerCut, waterCut, heatCut,
                noBroadband, noTelevision);
            WaterPollutionSession.AddShores(sanitation);
            SanitationSession.Field.Step(sanitation, elapsedMs / 1000);
            StreetWater.Set(streetDepths, drainage.JunctionDepths);
            SetStreetFlood(em, drainage, streetDepths);   // the flood depth raster and the streets, both ways (issue #123)

            // What the water did to buildings and streets, charged to who owns them (issue #241).
            StepFloodDamage(em, now, consumerEntities, consumers, drainage, streetDepths);

            // ---- write back: consumers
            int tripped = 0, shed = 0, dry = 0, low = 0, high = 0, shortWater = 0;
            var powerTotals = new UtilityTotals
            {
                Demand = pr.TotalDemand, Served = pr.TotalServed, Capacity = pr.TotalCapacity, Consumers = consumers.Length,
                Losses = Transmission.LossWatts(power.Graph, pr),   // by voltage (issue #249)
            };
            var waterTotals = new UtilityTotals { Demand = wr.TotalDemand, Served = wr.TotalServed, Capacity = wr.TotalCapacity, Consumers = consumers.Length };
            float3? firstDark = null, firstDry = null;
            UtilityTotals gasTotals = FlowTotals(flowResult[UtilityKind.Gas], consumers.Length),
                heatTotals = FlowTotals(flowResult[UtilityKind.Heating], consumers.Length),
                fibreTotals = FlowTotals(flowResult[UtilityKind.Fibre], consumers.Length),
                copperTotals = FlowTotals(flowResult[UtilityKind.Copper], consumers.Length),
                coaxTotals = FlowTotals(flowResult[UtilityKind.Coax], consumers.Length);
            var telecomTotals = new TelecomTotals { Year = year, ExpectedKbps = Telecom.ExpectedKbps(year), Buildings = consumers.Length };
            int heatCuts = 0;
            for (int i = 0; i < consumers.Length; i++)
            {
                UtilityService old = em.GetComponentData<UtilityService>(consumerEntities[i]);
                var s = new UtilityService
                {
                    Power = powerConsumer[i] < 0 ? PowerService.NotConnected : pr.Consumer[powerConsumer[i]],
                    Water = waterConsumer[i] < 0 ? WaterService.NotConnected : wr.Consumer[waterConsumer[i]],
                    WaterPressureKpa = waterConsumer[i] < 0 ? 0 : wr.ConsumerPressureKpa[waterConsumer[i]],
                };
                s.Sewage = drainage.Sewage[i];
                s.Storm = drainage.Storm[i];
                s.HeatedBy = heatedBy[i];
                s.Gas = FlowService(UtilityKind.Gas, gasConsumer[i]);
                s.Heat = FlowService(UtilityKind.Heating, heatConsumer[i]);
                s.Fibre = FlowService(UtilityKind.Fibre, fibreConsumer[i]);
                s.Copper = FlowService(UtilityKind.Copper, copperConsumer[i]);
                s.Coax = FlowService(UtilityKind.Coax, coaxConsumer[i]);
                s.Data = telecom[i].Data;
                s.DataKbps = telecom[i].DataKbps;
                s.Television = telecom[i].Television;
                s.BroadbandShort = noBroadband[i];
                telecomTotals.Add(telecom[i], noBroadband[i], noTelevision[i]);
                Tally(ref copperTotals, s.Copper);
                Tally(ref coaxTotals, s.Coax);
                Tally(ref gasTotals, s.Gas);
                Tally(ref heatTotals, s.Heat);
                Tally(ref fibreTotals, s.Fibre);
                if (heatCut[i]) heatCuts++;
                s.PowerOutageSinceMs = s.HasPower ? 0 : old.PowerOutageSinceMs != 0 ? old.PowerOutageSinceMs : now;
                s.WaterOutageSinceMs = s.HasWater ? 0 : old.WaterOutageSinceMs != 0 ? old.WaterOutageSinceMs : now;
                bool sewageProblem = s.Sewage == DrainService.BackedUp || s.Sewage == DrainService.NoOutlet;
                s.SewageOutageSinceMs = !sewageProblem ? 0 : old.SewageOutageSinceMs != 0 ? old.SewageOutageSinceMs : now;
                // What it used, for its bills: what it asked for while served, the water it got, and that water again where a sewer takes it.
                s.Meter = new UtilityMeter
                {
                    PowerW = s.Power == PowerService.On ? power.Graph.Consumers[powerConsumer[i]].Demand : 0,
                    PowerStandingBp = s.Power == PowerService.NotConnected ? 0 : 10_000,
                    WaterMlps = waterConsumer[i] < 0 ? 0 : wr.ConsumerFlow[waterConsumer[i]],
                    GasW = s.Gas == PowerService.On ? flows[UtilityKind.Gas].Graph.Consumers[gasConsumer[i]].Demand : 0,
                    HeatW = s.Heat == PowerService.On ? flows[UtilityKind.Heating].Graph.Consumers[heatConsumer[i]].Demand : 0,
                };
                s.Meter.SewerMlps = s.HasSewage ? s.Meter.WaterMlps : 0;
                em.SetComponentData(consumerEntities[i], s);

                switch (s.Power)
                {
                    case PowerService.On: powerTotals.Ok++; break;
                    case PowerService.NotConnected: powerTotals.NotConnected++; break;
                    case PowerService.Tripped: tripped++; powerTotals.Problems++; firstDark ??= consumers[i].Position; break;
                    case PowerService.Shed: shed++; powerTotals.Problems++; firstDark ??= consumers[i].Position; break;
                }

                switch (s.Water)
                {
                    case WaterService.Ok: waterTotals.Ok++; break;
                    case WaterService.NotConnected: waterTotals.NotConnected++; break;
                    case WaterService.Dry: dry++; waterTotals.Problems++; firstDry ??= consumers[i].Position; break;
                    case WaterService.Untreated: dry++; waterTotals.Problems++; firstDry ??= consumers[i].Position; break;
                    case WaterService.LowPressure: low++; waterTotals.Problems++; break;
                    case WaterService.HighPressure: high++; waterTotals.Problems++; break;
                    case WaterService.Short: shortWater++; waterTotals.Problems++; firstDry ??= consumers[i].Position; break;
                }
            }

            // ---- write back: facilities (reservoir levels, plant flows)
            UtilityStatus.Facilities.Clear();
            foreach (FacilityRef f in facilities)
            {
                var st = new FacilityStatus { NeedsPower = f.Type.WhPerM3 > 0 || f.Type.PowerWatts > 0 };
                st.Powered = !st.NeedsPower || Powered(f.Entity);
                st.PowerDraw = st.Powered && plantDraw.TryGetValue(f.Entity, out long draw) ? draw : 0;
                available.TryGetValue(f.Entity, out st.Available);
                if (flowSource.TryGetValue(f.Entity, out (UtilityKind kind, int source) fs))
                {
                    st.Output = flowResult[fs.kind].SourceOutput[fs.source];
                    st.Available = flows[fs.kind].Graph.Sources[fs.source].Capacity;
                }
                else if (powerSource.TryGetValue(f.Entity, out int ps))
                {
                    st.Output = pr.SourceOutput[ps];
                    st.Available = power.Graph.Sources[ps].Capacity;
                }
                else if (transformerLink.TryGetValue(f.Entity, out int tl))
                {
                    st.Output = math.abs(pr.LinkFlow[tl]);
                    st.Available = f.Type.Capacity;
                    st.Tripped = pr.LinkTripped[tl];
                }
                else if (waterSource.TryGetValue(f.Entity, out int ws))
                {
                    st.Output = wr.SourceOutput[ws];
                }
                else if (pumpLink.TryGetValue(f.Entity, out int pl))
                {
                    st.Output = wr.LinkFlow[pl];
                }
                else if (reservoirIndex.TryGetValue(f.Entity, out int ri))
                {
                    st.Output = wr.ReservoirFlow[ri];
                    UtilityFacility data = f.Data;
                    data.StoredLitres = math.clamp(data.StoredLitres - st.Output * (elapsedMs / 1000) / 1000, 0, f.Type.StorageLitres);
                    em.SetComponentData(f.Entity, data);
                }

                if (wellState.TryGetValue(f.Entity, out WellState well))
                {
                    st.IsWell = true;
                    st.Well = well;
                }

                if (drainage.Facilities.TryGetValue(f.Entity, out FacilityStatus drain))
                {
                    st = drain;
                }

                if (drainage.Stored.TryGetValue(f.Entity, out long stored))
                {
                    UtilityFacility data = f.Data;
                    data.StoredLitres = stored;
                    em.SetComponentData(f.Entity, data);
                }

                if (f.Type.WhPerM3 > 0)
                {
                    m_PlantFlow[f.Entity] = drainage.PlantFlow.TryGetValue(f.Entity, out long handled) ? handled : math.abs(st.Output);
                }

                UtilityStatus.Facilities[f.Entity] = st;
            }

            SummariseWindFarms(facilities, pointEntities, lines, pointIndex);

            // ---- write back: lines and modules
            UtilityStatus.Lines.Clear();
            foreach (KeyValuePair<Entity, (UtilityKind kind, int link)> kv in lineLink)
            {
                UtilityStatus.Lines[kv.Key] = LinkStatus(BuilderOf(kv.Value.kind).Graph, kv.Value.link,
                    flowResult.TryGetValue(kv.Value.kind, out PowerResult fr) ? fr : pr, wr);
            }

            UtilityStatus.Modules.Clear();
            foreach (((Entity, UtilityKind, ushort) key, UtilityKind kind, int link) in moduleLink)
            {
                UtilityStatus.Modules[key] = LinkStatus(BuilderOf(kind).Graph, link, flowResult.TryGetValue(kind, out PowerResult fr) ? fr : pr, wr);
            }

            WriteDrainageStatus(drainage);
            UtilityStatus.WellsLow = wellsLow;
            UtilityStatus.WellsPolluted = wellsPolluted;
            UtilityStatus.WellsClosed = wellsClosed;
            UtilityStatus.WellsDry = wellsDry;
            UtilityStatus.Power = powerTotals;
            UtilityStatus.Gas = gasTotals;
            UtilityStatus.Heat = heatTotals;
            UtilityStatus.Fibre = fibreTotals;
            UtilityStatus.Copper = copperTotals;
            UtilityStatus.Coax = coaxTotals;
            UtilityStatus.Telecom = telecomTotals;
            UtilityStatus.PhoneCoverage = phoneCoverage;
            UtilityStatus.HeatCut = heatCuts;
            var chargerTotals = new ChargerTotals();
            UtilityStatus.ChargerPower.Clear();
            var unpowered = new List<long>();
            foreach ((Entity segment, int consumer, int bays, long watts, List<long> laneKeys) in chargers)
            {
                bool on = consumer >= 0 && pr.Consumer[consumer] == PowerService.On;
                if (!on)
                {
                    unpowered.AddRange(laneKeys);
                }

                chargerTotals.Bays += bays;
                chargerTotals.Powered += on ? bays : 0;
                chargerTotals.NotConnected += consumer < 0 ? bays : 0;
                chargerTotals.Watts += on ? watts : 0;
                UtilityStatus.ChargerPower[segment] = on;
            }

            UtilityStatus.Chargers = chargerTotals;
            ChargingGrid.SetPower(unpowered);
            UtilityStatus.Water = waterTotals;
            UtilityStatus.Tripped = tripped;
            UtilityStatus.Shed = shed;
            UtilityStatus.Dry = dry;
            UtilityStatus.LowPressure = low;
            UtilityStatus.HighPressure = high;
            UtilityStatus.Short = shortWater;
            UtilityStatus.Weather = weather;
            UtilityStatus.SolarPermille = solar;
            UtilityStatus.Rooftop = rooftop.Totals;
            UtilityStatus.RiverPermille = river;
            UtilityStatus.SolvedAtMs = now;
            UtilityStatus.Revision++;
            // The graphs for the cards' checklists (#609), and what a district hangs on alone (#738).
            KeepGraphsAndWarn(now, facilities, consumers, power, pr, powerConsumer, transformerLink, water, waterConsumer, pumpLink,
                flows, flowResult, lineLink, moduleLink,
                new Dictionary<UtilityKind, int[]>
                {
                    [UtilityKind.Gas] = gasConsumer,
                    [UtilityKind.Heating] = heatConsumer,
                    [UtilityKind.Fibre] = fibreConsumer,
                    [UtilityKind.Copper] = copperConsumer,
                    [UtilityKind.Coax] = coaxConsumer,
                });

            Notify(now, tripped, shed, dry + shortWater, firstDark, firstDry);
            ReportOutages(tripped + shed, dry + shortWater, consumers.Length);
            NotifyDrainage(now, drainage, wellsClosed, wellsDry, wellAt);
            NotifyIntakes(now, intakesPolluted, intakeAt);

            // What each dispatched plant gave and whether its gas came, for the next solve (issue #247); last, as it may add components.
            KeepPlantStates(em, facilities, powerSource, pr, plantGas, flowResult[UtilityKind.Gas]);
            // What each storage plant gave and took moves its charge (issue #248).
            KeepStorageStates(em, facilities, powerSource, pr, elapsedMs);
            // What each gas well gave comes out of the deposits in its reach (issue #256).
            KeepGasWells(em, facilities, flowSource, flowResult[UtilityKind.Gas], elapsedMs);
            // The LNG sent out comes in by tanker, and piped fuel oil takes its share of the pipeline's day (issue #428).
            KeepTankerFuel(facilities, powerSource, pr, flowSource, flowResult[UtilityKind.Gas], elapsedMs, now);
        }

        /// <summary>
        /// The weather each building feels: <paramref name="weather"/> warmer by
        /// the heat island where it stands (issue #116), scaled by the sky's
        /// wind and cloud now, in whole tenths of a degree. More cooling in a
        /// hot spell, less heating in winter. Just the weather when the sky
        /// does not run (tests with <see cref="TestWeather"/>, the stand-in climate).
        /// </summary>
        WeatherSample[] FeltWeather(EntityManager em, in WeatherSample weather, NativeArray<UtilityConsumer> consumers)
        {
            var felt = new WeatherSample[consumers.Length];
            OpenSquare.Core.Terrain.Layers.NumberLayer island = null;
            float factor = 0f;
            if (!TestWeather.HasValue && m_Weather.TryGetSingleton(out WeatherNow w))
            {
                island = OpenSquare.Simulation.Zoning.HeatIslandSession.Layer(em);
                factor = OpenSquare.Core.Terrain.Layers.HeatIsland.WeatherFactor(w.State);
            }

            for (int i = 0; i < consumers.Length; i++)
            {
                int deci = island == null ? 0 : (int)math.round(OpenSquare.Core.Terrain.Layers.HeatIsland.DegreesAt(island, consumers[i].Position.x, consumers[i].Position.z, factor) * 10f);
                felt[i] = deci == 0 ? weather
                    : new WeatherSample(weather.TemperatureDeci + deci, weather.CloudPermille, weather.RainDeciMmPerHour, weather.RunoffDeciMmPerHour);
            }

            return felt;
        }

        /// <summary>
        /// The weather the networks see: the sky's WeatherNow when the weather
        /// runs, turned into whole numbers once, else the stand-in climate.
        /// Solar output is the sunlight on a panel against 1000 W/m².
        /// </summary>
        void Weather(in SimClock clock, out WeatherSample weather, out int solarPermille)
        {
            if (TestWeather.HasValue)
            {
                weather = TestWeather.Value;
                solarPermille = 0;
                return;
            }

            if (m_Weather.TryGetSingleton(out WeatherNow w))
            {
                float rain = w.State.PrecipitationKind == PrecipitationKind.Snow ? 0f : w.State.PrecipitationRate;
                weather = new WeatherSample((int)math.round(w.State.Temperature * 10f), (int)math.round(math.saturate(w.State.CloudCover) * 1000f),
                    (int)math.round(math.max(0f, rain) * 10f), (int)math.round(math.max(0f, WeatherEffects.RunoffPerSquareMetre(w.State)) * 10f));
                double elevation = SkySession.SkyAt(clock.CalendarMs).Sun.ElevationDegrees;
                solarPermille = (int)math.clamp(math.round(WeatherEffects.SolarIrradiance(elevation, w.State.CloudCover)), 0f, 1000f);
                return;
            }

            weather = StandInClimate.Sample(clock.WorldSeed, clock.CalendarMs);
            solarPermille = StandInClimate.SolarFactorPermille(clock.WorldSeed, clock.CalendarMs);
        }

        /// <summary>
        /// The heat each waste heat exchanger can give the district heating
        /// network now, watts (issue #250, <see cref="WasteHeat"/>): the
        /// thermal plants around it by what they generate at this solve, and
        /// the industry around it by the electricity it draws, if it has any.
        /// Exchangers and sources go in persistent-id order, so the sharing is
        /// the same on every machine and after a load, whatever order the
        /// queries give (issue #538).
        /// </summary>
        static Dictionary<Entity, long> WasteHeatAvailable(List<FacilityRef> facilities, Dictionary<Entity, int> powerSource, PowerResult pr, UtilityGraph powerGraph,
            NativeArray<UtilityConsumer> consumers, NativeArray<Entity> consumerEntities, int[] powerConsumer)
        {
            var result = new Dictionary<Entity, long>();
            var exchangerRefs = new List<FacilityRef>();
            foreach (FacilityRef f in facilities)
            {
                if (f.Type.HeatRecovery) exchangerRefs.Add(f);
            }

            if (exchangerRefs.Count == 0)
            {
                return result;
            }

            // The facilities and consumers are already in persistent-id order (InIdOrder, issue #538), which a load keeps;
            // entity indices are not, so the exchangers and the sources keep that order: the plants, then industry.
            var sources = new List<WasteHeatSource>();
            foreach (FacilityRef f in facilities)
            {
                if (f.Type.WasteHeatPermille > 0 && powerSource.TryGetValue(f.Entity, out int ps))
                {
                    long heat = WasteHeat.FromPlant(f.Type, pr.SourceOutput[ps]);
                    if (heat > 0) sources.Add(new WasteHeatSource(f.Data.Position.x, f.Data.Position.z, f.Type.Size * 0.5f, heat));
                }
            }

            for (int i = 0; i < consumers.Length; i++)
            {
                int pc = powerConsumer[i];
                if (consumers[i].Category != ConsumerCategory.Industrial || pc < 0 || pr.Consumer[pc] != PowerService.On)
                {
                    continue;
                }

                long heat = WasteHeat.FromIndustry(powerGraph.Consumers[pc].Demand);
                // Industry comes after the plants (a big plant's heat is taken first), by persistent id among itself.
                if (heat > 0) sources.Add(new WasteHeatSource(consumers[i].Position.x, consumers[i].Position.z, 0f, heat));
            }

            var exchangers = new List<WasteHeatExchanger>(exchangerRefs.Count);
            foreach (FacilityRef f in exchangerRefs)
            {
                exchangers.Add(new WasteHeatExchanger(f.Data.Position.x, f.Data.Position.z, f.Type.Size * 0.5f,
                    f.Data.CapacityOverride > 0 ? f.Data.CapacityOverride : f.Type.Capacity));
            }

            long[] available = WasteHeat.Available(exchangers, sources);
            for (int i = 0; i < exchangerRefs.Count; i++)
            {
                result[exchangerRefs[i].Entity] = available[i];
            }

            return result;
        }

        /// <summary>
        /// Each wind turbine's output this hour, thousandths of its rating
        /// (issue #43, <see cref="WindFarms"/>): the hour's wind (saved with
        /// the weather; the stand-in wind without a sky), each site's relief on
        /// the map, and the wakes of the turbines upwind. The wakes add up as
        /// whole numbers, so the order of the facilities does not matter.
        /// </summary>
        Dictionary<Entity, int> WindOutputs(List<FacilityRef> facilities)
        {
            var result = new Dictionary<Entity, int>();
            UtilityStatus.WindTurbines.Clear();
            var turbines = new List<FacilityRef>();
            foreach (FacilityRef f in facilities)
            {
                if (WindFarms.IsTurbine(f.Type))
                {
                    turbines.Add(f);
                }
            }

            if (turbines.Count == 0)
            {
                return result;
            }

            WeatherState w = !TestWeather.HasValue && m_Weather.TryGetSingleton(out WeatherNow sky) ? sky.State : WindFarms.StandInWind;
            Func<float, float, float> ground = null;
            if (MapSession.HasMap)
            {
                ground = (x, z) => MapSession.GroundHeight(x, z);
            }

            var types = new List<FacilityType>(turbines.Count);
            var sites = new List<WindTurbineSite>(turbines.Count);
            var reliefs = new List<float>(turbines.Count);
            foreach (FacilityRef f in turbines)
            {
                float3 p = f.Data.Position;
                types.Add(f.Type);
                sites.Add(new WindTurbineSite(p.x, p.z, f.Type.RotorDiameterM, WindFarms.IsOffshore(f.Type)));
                reliefs.Add(WindFarms.IsOffshore(f.Type) ? 0f : WindFarms.Relief(ground, p.x, p.z));
            }

            WindTurbineReading[] readings = WindFarms.Readings(w, types, sites, reliefs);
            UtilityStatus.Wind = w;
            for (int i = 0; i < turbines.Count; i++)
            {
                result[turbines[i].Entity] = readings[i].OutputPermille;
                // For the wind farm panel (issue #246); the farm is filled in by SummariseWindFarms.
                UtilityStatus.WindTurbines[turbines[i].Entity] = new WindTurbineStatus { Reading = readings[i], ReliefMetres = reliefs[i] };
            }

            return result;
        }

        /// <summary>
        /// The wind farms after a solve (<see cref="UtilityStatus.WindFarms"/>):
        /// for each farm substation, the turbines its array cables reach and
        /// what they give now. A turbine cabled to two substations counts for
        /// the first only.
        /// </summary>
        static void SummariseWindFarms(List<FacilityRef> facilities, NativeArray<Entity> pointEntities, NativeArray<UtilityLine> lines, Dictionary<Entity, int> pointIndex)
        {
            UtilityStatus.WindFarms.Clear();
            var substations = new List<(FacilityRef f, int point)>();
            foreach (FacilityRef f in facilities)
            {
                if (WindFarms.IsSubstation(f.Type) && Point(f.Data.PointB, pointIndex, out int pb))
                {
                    substations.Add((f, pb));
                }
            }

            if (substations.Count == 0)
            {
                return;
            }

            var cables = new List<(int a, int b)>();
            for (int i = 0; i < lines.Length; i++)
            {
                if (lines[i].Type.ToString() == WindFarms.ArrayCableId && Point(lines[i].A, pointIndex, out int a) && Point(lines[i].B, pointIndex, out int b))
                {
                    cables.Add((a, b));
                }
            }

            int[] roots = WindFarms.Arrays(pointEntities.Length, cables);
            var farmOf = new Dictionary<int, Entity>();
            foreach ((FacilityRef f, int point) in substations)
            {
                farmOf.TryAdd(roots[point], f.Entity);
                UtilityStatus.WindFarms[f.Entity] = new WindFarmSummary();
            }

            foreach (FacilityRef f in facilities)
            {
                if (!WindFarms.IsTurbine(f.Type) || !Point(f.Data.PointA, pointIndex, out int pa) || !farmOf.TryGetValue(roots[pa], out Entity farm))
                {
                    continue;
                }

                if (UtilityStatus.WindTurbines.TryGetValue(f.Entity, out WindTurbineStatus ts))
                {
                    ts.Farm = farm;
                    UtilityStatus.WindTurbines[f.Entity] = ts;
                }

                WindFarmSummary s = UtilityStatus.WindFarms[farm];
                s.Turbines++;
                s.RatedWatts += f.Type.Capacity;
                if (UtilityStatus.Facilities.TryGetValue(f.Entity, out FacilityStatus st))
                {
                    s.OutputWatts += st.Output;
                    s.AvailableWatts += st.Available;
                }

                UtilityStatus.WindFarms[farm] = s;
            }
        }

        static bool Point(Entity e, Dictionary<Entity, int> index, out int i)
        {
            i = -1;
            return e != Entity.Null && index.TryGetValue(e, out i);
        }

        /// <summary>Totals of a gas, heat or fibre network: what it carries, what its sources have.</summary>
        static UtilityTotals FlowTotals(PowerResult r, int consumers) =>
            new UtilityTotals { Demand = r.TotalDemand, Served = r.TotalServed, Capacity = r.TotalCapacity, Consumers = consumers };

        static void Tally(ref UtilityTotals totals, PowerService s)
        {
            switch (s)
            {
                case PowerService.On: totals.Ok++; break;
                case PowerService.NotConnected: totals.NotConnected++; break;
                default: totals.Problems++; break;
            }
        }

        static LineStatus LinkStatus(UtilityGraph graph, int link, PowerResult pr, WaterResult wr)
        {
            UtilityGraphLink l = graph.Links[link];
            // pr is this network's own flow result (power, gas, heat, fibre...); only water has its own.
            long flow = graph.Kind == UtilityKind.Water ? wr.LinkFlow[link] : pr.LinkFlow[link];
            var s = new LineStatus
            {
                Flow = math.abs(flow),
                LoadPermille = l.Capacity <= 0 ? 0 : (int)math.min(int.MaxValue, math.abs(flow) * 1000 / l.Capacity),
                Tripped = graph.Kind != UtilityKind.Water && pr.LinkTripped[link],
            };

            if (graph.Kind == UtilityKind.Water)
            {
                long ha = wr.NodeHeadMm[l.A], hb = wr.NodeHeadMm[l.B];
                if (ha != long.MinValue && hb != long.MinValue)
                {
                    long ground = (graph.Nodes[l.A].ElevationMm + graph.Nodes[l.B].ElevationMm) / 2;
                    s.PressureKpa = WaterSolver.KpaFromHeadMm((ha + hb) / 2 - ground);
                    s.Live = true;
                }
            }
            else
            {
                s.Live = !s.Tripped && s.Flow > 0;
            }

            return s;
        }

        /// <summary>
        /// Tells politics how many buildings are without power and water after
        /// this solve (issue #316): an outage that drags on becomes a scandal for
        /// the mayor (<see cref="OpenSquare.Core.Politics.PoliticsWorld.ReportOutage"/>).
        /// Not in the scenario editor.
        /// </summary>
        static void ReportOutages(int dark, int dry, int buildings)
        {
            OpenSquare.Core.Politics.PoliticsWorld politics = OpenSquare.Core.Politics.PoliticsSession.Current;
            if (politics == null || GameSession.IsScenarioEditor)
            {
                return;
            }

            politics.ReportOutage(OpenSquare.Core.Politics.OutageKind.Power, dark, buildings);
            politics.ReportOutage(OpenSquare.Core.Politics.OutageKind.Water, dry, buildings);
        }

        void Notify(long now, int tripped, int shed, int dry, float3? dark, float3? dryAt)
        {
            bool powerOut = tripped + shed > 0;
            if (powerOut && !m_PowerOutage)
            {
                string why = tripped > 0
                    ? Translations.T("Overloaded lines tripped: {0} buildings are dark.", tripped)
                    : Translations.T("Not enough electricity: rolling blackouts in {0} buildings.", shed);
                NotificationFeed.Post(now, NotificationArea.Utilities, Importance.Warning, Translations.T("Blackout"), why, dark);
            }
            else if (!powerOut && m_PowerOutage)
            {
                NotificationFeed.Post(now, NotificationArea.Utilities, Importance.Info, Translations.T("Power is back everywhere"));
            }

            bool waterOut = dry > 0;
            if (waterOut && !m_WaterOutage)
            {
                // One alert for them all, its number in the title; the timeline groups it with later ones (#679).
                NotificationFeed.Post(now, NotificationArea.Utilities, Importance.Warning, Translations.N(dry, "{0} building without water", "{0} buildings without water"),
                    Translations.T("Taps running dry: they get too little water or none."), dryAt);
            }
            else if (!waterOut && m_WaterOutage)
            {
                NotificationFeed.Post(now, NotificationArea.Utilities, Importance.Info, Translations.T("Water is back everywhere"));
            }

            m_PowerOutage = powerOut;
            m_WaterOutage = waterOut;
        }
    }
}
