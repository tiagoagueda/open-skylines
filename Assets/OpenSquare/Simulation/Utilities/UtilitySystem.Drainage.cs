using System;
using System.Collections.Generic;
using OpenSquare.Core.Localization;
using OpenSquare.Core.Networks;
using OpenSquare.Core.Notifications;
using OpenSquare.Core.Roads;
using OpenSquare.Core.Terrain;
using OpenSquare.Core.Utilities;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSquare.Simulation.Utilities
{
    /// <summary>
    /// The sewers, the storm drains and the groundwater, solved after power
    /// and water at every utility solve:
    ///
    /// <list type="bullet">
    /// <item>Wastewater is 80 % of the water each building got. It runs by
    /// gravity through sewers (drawn, or under roads) to treatment works or a
    /// regional interceptor; lift stations and their rising mains carry it
    /// over rises, and where a chain of sewers has gone too deep. Buildings with
    /// no sewer within reach, or whose sewage backs up, leak it into the
    /// ground.</item>
    /// <item>Rain runs off roofs and roads into storm drains, or into the
    /// sewer where there is no storm drain (a combined system, which then
    /// overflows at the works in heavy rain), or floods the street.</item>
    /// <item>Wells draw on the groundwater field, which wells lower, rain
    /// refills and leaking sewage pollutes.</item>
    /// </list>
    /// </summary>
    public partial class UtilitySystem
    {
        /// <summary>Rain a street with no drain under it sheds through its gutters and verges before it floods, tenths of a mm per hour.</summary>
        public const int StreetRunoffCapacityDeci = 50;

        /// <summary>Rain a building with no drain sheds into its garden or the street before water gets in, tenths of a mm per hour.</summary>
        public const int RoofRunoffCapacityDeci = 150;

        /// <summary>Share of backed-up sewage that soaks into the ground (the rest runs along the street), thousandths.</summary>
        const int BackedUpLeakPermille = 500;

        /// <summary>Floor area per household and per job, square metres, for roof areas.</summary>
        const int AreaPerHomeM2 = 90, AreaPerJobM2 = 30;

        /// <summary>A building's yard and paths seal this much more ground than its roof, thousandths.</summary>
        const int SealedPerRoofPermille = 1500;

        bool m_SewageAlarm, m_FloodAlarm, m_OverflowAlarm, m_WellAlarm, m_ClosedAlarm, m_IntakeAlarm;

        /// <summary>
        /// While set, a solve takes the drainage and intake alarms up without posting anything: the repeat of the last
        /// solve when a save from before issue #535 is resumed, whose alarms were not saved.
        /// </summary>
        bool m_QuietAlarms;

        /// <summary>The drainage and intake alarms as bits, saved with the schedule (issue #535, UtilitySystem.Schedule.cs).</summary>
        int DrainageAlarms
        {
            get => (m_SewageAlarm ? 1 : 0) | (m_FloodAlarm ? 2 : 0) | (m_OverflowAlarm ? 4 : 0) | (m_WellAlarm ? 8 : 0)
                   | (m_ClosedAlarm ? 16 : 0) | (m_IntakeAlarm ? 32 : 0);
            set
            {
                m_SewageAlarm = (value & 1) != 0;
                m_FloodAlarm = (value & 2) != 0;
                m_OverflowAlarm = (value & 4) != 0;
                m_WellAlarm = (value & 8) != 0;
                m_ClosedAlarm = (value & 16) != 0;
                m_IntakeAlarm = (value & 32) != 0;
            }
        }

        /// <summary>For tests: the drainage and intake alarms the last solve left, as bits (sewage 1, flood 2, overflow 4, wells 8, closed streets 16, intakes 32).</summary>
        public int AlarmBits => DrainageAlarms;

        /// <summary>What a retention basin with nowhere else to let its water go loses through its floor into the ground, millilitres per second.</summary>
        public const long BasinSeepMlPerS = 10_000;

        /// <summary>A basin letting out what it holds this solve: how much it would, and the inflows carrying it (-1 for none).</summary>
        struct BasinRelease
        {
            public long Flow;
            public bool ToWater;
            public int Storm, Sewer;
        }

        struct DrainEdge
        {
            public int NodeA, NodeB;
            public float3 PosA, PosB;
            public bool Service;

            /// <summary>Where this piece lies along the whole pipe from NodeA to NodeB (0 to 1); a curved street's sewer is cut into pieces.</summary>
            public float TA, TB;
        }

        sealed class DrainBuilder
        {
            public readonly DrainageGraph Graph;
            public readonly List<DrainEdge> Edges = new List<DrainEdge>();
            readonly Dictionary<(Entity, bool), int> m_Nodes = new Dictionary<(Entity, bool), int>();
            readonly EntityManager m_Em;
            readonly Entity[] m_Streets;
            readonly RoadSegment[] m_StreetData;
            readonly Dictionary<Entity, Entity> m_StreetJunctions = new Dictionary<Entity, Entity>();

            /// <summary>Builds a drain graph; <paramref name="streets"/> as for <see cref="Builder"/> (#877).</summary>
            public DrainBuilder(UtilityKind kind, EntityManager em, Entity[] streets = null, RoadSegment[] streetData = null)
            {
                Graph = new DrainageGraph(kind);
                m_Em = em;
                m_Streets = streets;
                m_StreetData = streetData;
            }

            public int NodeOf(Entity pointEntity, in UtilityPoint point)
            {
                if (point.RoadNode != Entity.Null && m_Em.Exists(point.RoadNode) && m_Em.HasComponent<RoadNode>(point.RoadNode))
                {
                    return RoadNodeOf(point.RoadNode);
                }

                // A joint standing on a street away from its junctions falls into the street's sewer or drain
                // at its nearer manhole, the junction (#877).
                if (m_Streets != null && point.Facility == Entity.Null)
                {
                    if (!m_StreetJunctions.TryGetValue(pointEntity, out Entity junction))
                    {
                        UtilityKind kind = Graph.Kind;
                        UtilityEditor.StreetUnder(m_Em, point.Position, m => UtilityEditor.ModuleJoins(m, kind, 0), out junction, m_Streets, m_StreetData);
                        m_StreetJunctions[pointEntity] = junction;
                    }

                    if (junction != Entity.Null)
                    {
                        return RoadNodeOf(junction);
                    }
                }

                if (!m_Nodes.TryGetValue((pointEntity, false), out int n))
                {
                    n = Graph.AddNode(Millimetres(point.Position), pointEntity.Index);
                    m_Nodes[(pointEntity, false)] = n;
                }

                return n;
            }

            public int RoadNodeOf(Entity roadNode)
            {
                if (!m_Nodes.TryGetValue((roadNode, true), out int n))
                {
                    n = Graph.AddNode(Millimetres(m_Em.GetComponentData<RoadNode>(roadNode).Position), roadNode.Index);
                    m_Nodes[(roadNode, true)] = n;
                }

                return n;
            }

            /// <summary>
            /// The manhole a building at <paramref name="position"/> drains into:
            /// the nearer end of the nearest sewer or drain within reach that
            /// takes house connections, or -1. House drains are short and fall
            /// into the deeper street sewer, so they always run.
            /// </summary>
            public int Attach(float3 position, float reach)
            {
                int best = -1;
                float bestDistance = reach, bestT = 0f;
                for (int i = 0; i < Edges.Count; i++)
                {
                    DrainEdge e = Edges[i];
                    if (!e.Service)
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

                float along = math.lerp(Edges[best].TA, Edges[best].TB, bestT);
                return along < 0.5f ? Edges[best].NodeA : Edges[best].NodeB;
            }

            public int Lower(int a, int b) => Graph.Nodes[b].GroundMm < Graph.Nodes[a].GroundMm ? b : a;
        }

        struct StreetRain
        {
            public Entity Segment;
            public int ExcessDeciMmPerHour;
            public bool Drained;
            public int GradePermille;
            public float3 Middle;

            /// <summary>Index into the drain graph's inflows, or -1 for a street with no drain.</summary>
            public int Inflow;
            public UtilityKind Kind;

            /// <summary>The road nodes at its ends and the ground there, and its carriageway's area, for water running between streets and into junctions.</summary>
            public Entity Start, End;
            public long StartGroundMm, EndGroundMm, AreaM2;

            /// <summary>Water off the roofs of flooded buildings along it, tenths of a mm per hour over its area.</summary>
            public int PouredDeciMmPerHour;

            /// <summary>The pipe under it its gullies drain into (in the graph of <see cref="Kind"/>), or -1.</summary>
            public int Pipe;

            /// <summary>What its gullies can still take of the water running onto it from other streets: the room left in its pipe, ml/s (0 while its own rain backs up).</summary>
            public long SpareMlPerS;
        }

        /// <summary>What the drainage solve found, written back with the rest.</summary>
        sealed class DrainageOutcome
        {
            public DrainService[] Sewage;
            public DrainService[] Storm;
            public readonly Dictionary<Entity, FacilityStatus> Facilities = new Dictionary<Entity, FacilityStatus>();
            public readonly Dictionary<Entity, long> PlantFlow = new Dictionary<Entity, long>();
            public readonly Dictionary<Entity, long> Stored = new Dictionary<Entity, long>();
            public readonly Dictionary<Entity, LineStatus> Lines = new Dictionary<Entity, LineStatus>();
            public readonly Dictionary<(Entity, UtilityKind, ushort), LineStatus> Modules = new Dictionary<(Entity, UtilityKind, ushort), LineStatus>();
            public readonly HashSet<Entity> FloodedSegments = new HashSet<Entity>();

            /// <summary>Storm outfalls that let into a pond behind a flood defence (#571), not a river.</summary>
            public readonly HashSet<Entity> OutfallsIntoPonds = new HashSet<Entity>();

            /// <summary>Water standing in junctions (road nodes), micrometres, written by <see cref="StepStreetWater"/>; wet ones only.</summary>
            public readonly Dictionary<Entity, long> JunctionDepths = new Dictionary<Entity, long>();

            /// <summary>Every street: the rain its drains could not take, whether it has drains, its grade, its middle.</summary>
            public readonly List<StreetRain> Streets = new List<StreetRain>();

            /// <summary>Per building: wastewater it leaks into the ground (ml/s), and whether rain gets in.</summary>
            public long[] Leak;
            public bool[] BuildingFlooded;

            /// <summary>Per building: the street in front of it (the nearest within reach of its front, an index into <see cref="Streets"/>), or -1.</summary>
            public int[] FrontStreet;
            public int ClosedSegments;
            public readonly List<GroundwaterFlux> Leaks = new List<GroundwaterFlux>();
            public readonly List<GroundwaterFlux> Sealed = new List<GroundwaterFlux>();
            public UtilityTotals SewageTotals, StormTotals;
            public long Treated, Overflow, Leaking, Runoff, StormBackedUp;
            public int BackedUp, NoOutlet, FloodedBuildings;
            public float3? FirstBackedUp, FirstFlooded;
        }

        /// <summary>
        /// Builds the sewer and storm drain graphs from the world, routes this
        /// moment's wastewater and rain, and works out what each building gets.
        /// </summary>
        DrainageOutcome SolveDrainage(EntityManager em, List<FacilityRef> facilities, NativeArray<Entity> pointEntities, NativeArray<UtilityPoint> points,
            Dictionary<Entity, int> pointIndex, NativeArray<Entity> lineEntities, NativeArray<UtilityLine> lines,
            NativeArray<Entity> segmentEntities, NativeArray<RoadSegment> segments, NativeArray<UtilityConsumer> consumers,
            long[] wastewater, WeatherSample weather, long elapsedMs, Func<Entity, bool> powered)
        {
            Entity[] streets = segmentEntities.ToArray();   // for joints standing on a street (#877)
            RoadSegment[] streetData = segments.ToArray();
            var sewer = new DrainBuilder(UtilityKind.Sewage, em, streets, streetData);
            var storm = new DrainBuilder(UtilityKind.Storm, em, streets, streetData);
            DrainBuilder Of(UtilityKind kind) => kind == UtilityKind.Sewage ? sewer : storm;
            var outcome = new DrainageOutcome
            {
                Sewage = new DrainService[consumers.Length],
                Storm = new DrainService[consumers.Length],
                Leak = new long[consumers.Length],
                BuildingFlooded = new bool[consumers.Length],
            };

            var linePipe = new List<(Entity line, UtilityKind kind, int pipe)>();
            var modulePipe = new List<((Entity, UtilityKind, ushort) key, UtilityKind kind, int pipe)>();

            // Drawn sewers and drains.
            for (int i = 0; i < lines.Length; i++)
            {
                LineType type = UtilityCatalog.Line(lines[i].Type.ToString());
                if (type == null || !UtilityCatalog.IsGravity(type.Kind)
                    || !pointIndex.TryGetValue(lines[i].A, out int ia) || !pointIndex.TryGetValue(lines[i].B, out int ib))
                {
                    continue;
                }

                DrainBuilder b = Of(type.Kind);
                int na = b.NodeOf(lines[i].A, points[ia]);
                int nb = b.NodeOf(lines[i].B, points[ib]);
                long length = (long)math.max(1f, lines[i].Length);
                int pipe = type.RisingMain
                    ? b.Graph.AddRisingMain(na, nb, type.Rating, type.Capacity, length, lineEntities[i].Index)
                    : b.Graph.AddPipe(na, nb, type.Rating, type.Capacity, length, lineEntities[i].Index);
                linePipe.Add((lineEntities[i], type.Kind, pipe));
                b.Edges.Add(new DrainEdge { NodeA = na, NodeB = nb, PosA = points[ia].Position, PosB = points[ib].Position, Service = type.ServiceConnections, TA = 0f, TB = 1f });
            }

            // Sewers and drains under roads; and where the rain on each road goes.
            int runoff = weather.RunoffDeciMmPerHour;
            var streetPieces = new List<(float3 a, float3 b, int street)>();
            for (int i = 0; i < segmentEntities.Length; i++)
            {
                RoadSegment seg = segments[i];
                if (!em.Exists(seg.Start) || !em.Exists(seg.End))
                {
                    continue;
                }

                bool hasSewer = false, hasStorm = false;
                int stormA = -1, stormB = -1, sewerA = -1, sewerB = -1, stormPipe = -1, sewerPipe = -1;
                DynamicBuffer<SegmentUndergroundModule> modules = em.GetBuffer<SegmentUndergroundModule>(segmentEntities[i], true);
                for (int m = 0; m < modules.Length; m++)
                {
                    UndergroundModule module = modules[m].Module;
                    if (!UtilityCatalog.IsGravity(module.Kind))
                    {
                        continue;
                    }

                    LineType type = UtilityCatalog.ForModule(module.Kind, module.Rating);
                    if (type == null)
                    {
                        continue;
                    }

                    DrainBuilder b = Of(module.Kind);
                    int na = b.RoadNodeOf(seg.Start);
                    int nb = b.RoadNodeOf(seg.End);
                    int pipe = b.Graph.AddPipe(na, nb, type.Rating, type.Capacity, (long)math.max(1f, seg.Length), segmentEntities[i].Index);
                    modulePipe.Add(((segmentEntities[i], module.Kind, 0), module.Kind, pipe));
                    foreach ((float3 a, float3 pb, float ta, float tb) in Pieces(seg.Curve, seg.Length))
                    {
                        b.Edges.Add(new DrainEdge
                        {
                            NodeA = na, NodeB = nb, PosA = a, PosB = pb, TA = ta, TB = tb,
                            Service = true,   // under a street, every size takes gullies and house drains
                        });
                    }

                    if (module.Kind == UtilityKind.Storm) { hasStorm = true; stormA = na; stormB = nb; stormPipe = pipe; }
                    else { hasSewer = true; sewerA = na; sewerB = nb; sewerPipe = pipe; }
                }

                long area = (long)(seg.Length * 2f * SegmentCrossSection.HalfWidth(em, segmentEntities[i]));
                float3 middle = seg.Curve.Position(0.5f);
                outcome.Sealed.Add(new GroundwaterFlux(middle.x, middle.z, area));
                long rain = DrainageSolver.Runoff(runoff, area);
                outcome.Runoff += rain;
                var street = new StreetRain
                {
                    Segment = segmentEntities[i],
                    Drained = hasStorm || hasSewer,
                    GradePermille = GradePermille(em, seg),
                    Middle = middle,
                    Inflow = -1,
                    Start = seg.Start,
                    End = seg.End,
                    StartGroundMm = (long)math.round(em.GetComponentData<RoadNode>(seg.Start).Position.y * 1000f),
                    EndGroundMm = (long)math.round(em.GetComponentData<RoadNode>(seg.End).Position.y * 1000f),
                    AreaM2 = math.max(1, area),
                    Kind = hasStorm ? UtilityKind.Storm : hasSewer ? UtilityKind.Sewage : UtilityKind.None,
                    Pipe = hasStorm ? stormPipe : sewerPipe,
                };
                foreach (var (a, pb, _, _) in Pieces(seg.Curve, seg.Length))
                {
                    streetPieces.Add((a, pb, outcome.Streets.Count));
                }

                if (rain > 0 && hasStorm)
                {
                    street.Kind = UtilityKind.Storm;
                    street.Inflow = storm.Graph.AddInflow(storm.Lower(stormA, stormB), rain, segmentEntities[i].Index);
                }
                else if (rain > 0 && hasSewer)
                {
                    street.Kind = UtilityKind.Sewage;
                    street.Inflow = sewer.Graph.AddInflow(sewer.Lower(sewerA, sewerB), rain, segmentEntities[i].Index);
                }
                else if (rain > 0 && runoff > StreetRunoffCapacityDeci)
                {
                    // No drain: the gutters take a little, the rest stands on the street.
                    street.ExcessDeciMmPerHour = runoff - StreetRunoffCapacityDeci;
                    outcome.StormBackedUp += rain;
                }

                outcome.Streets.Add(street);
            }

            // Facilities: works, connections, outfalls, basins, lift stations.
            var outlet = new Dictionary<Entity, (UtilityKind kind, int index)>();
            var pumpPipe = new Dictionary<Entity, (UtilityKind kind, int pipe)>();
            var basinRelease = new Dictionary<Entity, BasinRelease>();
            var pondInflow = new List<(int pond, int inflow)>();
            long seconds = math.max(1, SolveIntervalMs / 1000);
            foreach (FacilityRef f in facilities)
            {
                if (!UtilityCatalog.IsGravity(f.Type.Kind) || !Point(f.Data.PointA, pointIndex, out int pa))
                {
                    continue;
                }

                DrainBuilder b = Of(f.Type.Kind);
                int na = b.NodeOf(f.Data.PointA, points[pa]);
                bool on = f.Type.WhPerM3 <= 0 || powered(f.Entity);
                switch (f.Type.Role)
                {
                    case FacilityRole.OutsideConnection:
                        outlet[f.Entity] = (f.Type.Kind, b.Graph.AddOutlet(na, DrainOutletKind.Treatment,
                            f.Data.CapacityOverride > 0 ? f.Data.CapacityOverride : f.Type.Capacity, false, f.Entity.Index));
                        break;
                    case FacilityRole.Treatment:
                        outlet[f.Entity] = (f.Type.Kind, b.Graph.AddOutlet(na, DrainOutletKind.Treatment, on ? f.Type.Capacity : 0, true, f.Entity.Index));
                        break;
                    case FacilityRole.Outfall:
                        outlet[f.Entity] = (f.Type.Kind, b.Graph.AddOutlet(na, DrainOutletKind.Outfall, f.Type.Capacity, false, f.Entity.Index));
                        break;
                    case FacilityRole.Basin:
                    {
                        long stored = math.clamp(f.Data.StoredLitres, 0, f.Type.StorageLitres);
                        long room = math.min(f.Type.Capacity, (f.Type.StorageLitres - stored) * 1000 / seconds);
                        outlet[f.Entity] = (f.Type.Kind, b.Graph.AddOutlet(na, DrainOutletKind.Storage, room, false, f.Entity.Index));

                        // What it holds goes out through its throttle: straight into the water it stands by, else
                        // down the storm drains to an outfall (and, below, into a sewer for what they cannot take).
                        long letOut = math.min(f.Type.DrainMlPerS, stored * 1000 / seconds);
                        if (letOut > 0)
                        {
                            bool byWater = MapSession.HasMap
                                && UtilityEditor.HasWaterNearby(f.Data.Position, f.Type.Size * 0.5f + UtilityEditor.WaterReach, SiteRequirement.AnyWater);
                            basinRelease[f.Entity] = new BasinRelease
                            {
                                Flow = letOut,
                                ToWater = byWater,
                                Storm = byWater ? -1 : b.Graph.AddRelease(na, letOut, f.Entity.Index),
                                Sewer = -1,
                            };
                        }

                        break;
                    }
                    case FacilityRole.Pump when Point(f.Data.PointB, pointIndex, out int pb):
                        pumpPipe[f.Entity] = (f.Type.Kind, b.Graph.AddPump(na, b.NodeOf(f.Data.PointB, points[pb]), on ? f.Type.Capacity : 0, f.Entity.Index, f.Type.HeadAboveGroundMm));

                        // A storm pump beside a pond behind a flood defence (#571) pumps it out through its outlet, as much as it and the drains take.
                        if (on && f.Type.Kind == UtilityKind.Storm)
                        {
                            AddPondInflow(b, na, f, seconds, pondInflow);
                        }

                        break;
                }
            }

            // Drainage and storm channels (#571): the storm drains beside them let into them, up to what they carry.
            List<(WaterCanal canal, int outlet)> canalOutlets = AddCanalOutlets(storm);

            // Buildings: wastewater into the sewer, rain off the roof into a storm drain or the sewer.
            var sewageInflow = new int[consumers.Length];
            var stormInflow = new (UtilityKind kind, int index)[consumers.Length];
            var roof = new long[consumers.Length];
            for (int i = 0; i < consumers.Length; i++)
            {
                UtilityConsumer c = consumers[i];
                roof[i] = RoofAreaM2(c);
                outcome.Sealed.Add(new GroundwaterFlux(c.Position.x, c.Position.z, roof[i] * SealedPerRoofPermille / 1000));

                int sewerNode = sewer.Attach(c.ServicePoint, ServiceReach);
                sewageInflow[i] = sewerNode < 0 ? -1 : sewer.Graph.AddInflow(sewerNode, wastewater[i], i);

                long rain = DrainageSolver.Runoff(runoff, roof[i]);
                outcome.Runoff += rain;
                int stormNode = storm.Attach(c.ServicePoint, ServiceReach);
                stormInflow[i] = stormNode >= 0 ? (UtilityKind.Storm, storm.Graph.AddInflow(stormNode, rain, i))
                    : sewerNode >= 0 ? (UtilityKind.Sewage, sewer.Graph.AddInflow(sewerNode, rain, i))
                    : (UtilityKind.None, -1);
            }

            // Storm drains first: what they cannot take of a basin's release goes into a sewer within reach of it,
            // which takes it only into what its works have left.
            DrainageResult tr = DrainageSolver.Solve(storm.Graph);
            DrainPonds(storm, tr, pondInflow, seconds);
            FillPondsFromOutfalls(facilities, outlet, tr, seconds, outcome);
            foreach ((WaterCanal channel, int canalOutlet) in canalOutlets)
            {
                channel.StormM3s += tr.OutletFlow[canalOutlet] / 1_000_000d;
            }

            foreach (FacilityRef f in facilities)
            {
                if (!basinRelease.TryGetValue(f.Entity, out BasinRelease release) || release.ToWater)
                {
                    continue;
                }

                long left = release.Flow - tr.InflowServed[release.Storm];
                int node = left > 0 ? sewer.Attach(f.Data.Position, ServiceReach + f.Type.Size * 0.5f) : -1;
                if (node >= 0)
                {
                    release.Sewer = sewer.Graph.AddRelease(node, left, f.Entity.Index);
                    basinRelease[f.Entity] = release;
                }
            }

            DrainageResult sr = DrainageSolver.Solve(sewer.Graph);
            DrainageResult Result(UtilityKind kind) => kind == UtilityKind.Sewage ? sr : tr;

            // ---- buildings
            for (int i = 0; i < consumers.Length; i++)
            {
                UtilityConsumer c = consumers[i];
                long leak;
                if (sewageInflow[i] < 0)
                {
                    outcome.Sewage[i] = DrainService.NotConnected;
                    leak = wastewater[i];   // a cesspit
                }
                else
                {
                    outcome.Sewage[i] = sr.Inflow[sewageInflow[i]];
                    long stuck = wastewater[i] - sr.InflowServed[sewageInflow[i]];
                    leak = outcome.Sewage[i] == DrainService.NoOutlet ? wastewater[i] : stuck * BackedUpLeakPermille / 1000;
                    if (outcome.Sewage[i] == DrainService.BackedUp) { outcome.BackedUp++; outcome.FirstBackedUp ??= c.Position; }
                    if (outcome.Sewage[i] == DrainService.NoOutlet) { outcome.NoOutlet++; outcome.FirstBackedUp ??= c.Position; }
                }

                outcome.Leak[i] = leak;
                if (leak > 0)
                {
                    outcome.Leaks.Add(new GroundwaterFlux(c.Position.x, c.Position.z, leak));
                    outcome.Leaking += leak;
                }

                (UtilityKind kind, int index) = stormInflow[i];
                if (index < 0)
                {
                    outcome.Storm[i] = runoff > RoofRunoffCapacityDeci ? DrainService.BackedUp : DrainService.NotConnected;
                }
                else
                {
                    // NoOutlet when the drain leads nowhere, even on a dry day; BackedUp when it cannot take the rain.
                    outcome.Storm[i] = Result(kind).Inflow[index];
                }

                if (outcome.Storm[i] == DrainService.BackedUp && runoff > 0)
                {
                    outcome.BuildingFlooded[i] = true;
                    outcome.FloodedBuildings++;
                    outcome.FirstFlooded ??= c.Position;
                }
            }

            // ---- streets whose drains or combined sewers cannot take the rain: what they leave stands on the street
            for (int i = 0; i < outcome.Streets.Count; i++)
            {
                StreetRain street = outcome.Streets[i];
                if (street.Inflow < 0)
                {
                    continue;
                }

                DrainageResult r = Result(street.Kind);
                long flow = (street.Kind == UtilityKind.Sewage ? sewer : storm).Graph.Inflows[street.Inflow].Flow;
                long left = flow - r.InflowServed[street.Inflow];
                outcome.StormBackedUp += left;
                if (left > 0 && flow > 0)
                {
                    street.ExcessDeciMmPerHour = (int)(runoff * left / flow);
                    outcome.Streets[i] = street;
                }
            }

            // ---- the room left in each street's own drain, for water running onto it from its neighbours
            for (int i = 0; i < outcome.Streets.Count; i++)
            {
                StreetRain street = outcome.Streets[i];
                if (street.Pipe < 0 || street.ExcessDeciMmPerHour > 0)
                {
                    continue;
                }

                DrainageResult r = Result(street.Kind);
                if (r.PipeUsable[street.Pipe])
                {
                    street.SpareMlPerS = math.max(0, r.PipeCapacity[street.Pipe] - math.abs(r.PipeFlow[street.Pipe]));
                    outcome.Streets[i] = street;
                }
            }

            for (int i = 0; i < consumers.Length; i++)
            {
                (UtilityKind kind, int index) = stormInflow[i];
                if (index >= 0)
                {
                    DrainageResult r = Result(kind);
                    outcome.StormBackedUp += (kind == UtilityKind.Sewage ? sewer : storm).Graph.Inflows[index].Flow - r.InflowServed[index];
                }
            }

            // ---- the street in front of each building, for its roof water and the water that gets in from the street
            outcome.FrontStreet = FrontStreets(consumers, streetPieces);

            // ---- roof water of flooded buildings runs onto the nearest street within reach
            SpillRoofWater(outcome, consumers, stormInflow, roof, runoff,
                building => (stormInflow[building].kind == UtilityKind.Sewage ? sewer : storm).Graph.Inflows[stormInflow[building].index].Flow
                            - Result(stormInflow[building].kind).InflowServed[stormInflow[building].index]);

            // ---- facilities
            foreach (FacilityRef f in facilities)
            {
                if (!UtilityCatalog.IsGravity(f.Type.Kind))
                {
                    continue;
                }

                var st = new FacilityStatus { NeedsPower = f.Type.WhPerM3 > 0 };
                st.Powered = !st.NeedsPower || powered(f.Entity);
                if (outlet.TryGetValue(f.Entity, out (UtilityKind kind, int index) o))
                {
                    DrainageResult r = Result(o.kind);
                    DrainOutlet d = (o.kind == UtilityKind.Sewage ? sewer : storm).Graph.Outlets[o.index];
                    st.Output = r.OutletFlow[o.index];
                    st.Overflow = r.OutletOverflow[o.index];
                    st.Available = d.Capacity;
                    if (f.Type.Role == FacilityRole.Treatment || f.Type.Role == FacilityRole.OutsideConnection)
                    {
                        if (o.kind == UtilityKind.Sewage)
                        {
                            outcome.Treated += st.Output;
                            outcome.Overflow += st.Overflow;
                            outcome.SewageTotals.Capacity += f.Type.Role == FacilityRole.OutsideConnection ? d.Capacity : f.Type.Capacity;
                        }
                    }

                    if (f.Type.Role == FacilityRole.Basin)
                    {
                        if (basinRelease.TryGetValue(f.Entity, out BasinRelease release))
                        {
                            long viaDrains = release.Storm >= 0 ? tr.InflowServed[release.Storm] : 0;
                            long viaSewer = release.Sewer >= 0 ? sr.InflowServed[release.Sewer] : 0;
                            long released = release.ToWater ? release.Flow : viaDrains + viaSewer;
                            long seep = math.min(BasinSeepMlPerS, release.Flow - released);
                            st.Released = released + seep;
                            st.ReleasedTo = release.ToWater ? BasinOutlet.Water
                                : viaDrains > 0 && viaDrains >= viaSewer ? BasinOutlet.Drains
                                : viaSewer > 0 ? BasinOutlet.Sewer
                                : seep > 0 ? BasinOutlet.Ground
                                : BasinOutlet.None;
                        }

                        long stored = math.clamp(f.Data.StoredLitres, 0, f.Type.StorageLitres);
                        long secondsElapsed = elapsedMs / 1000;
                        stored += (st.Output - st.Released) * secondsElapsed / 1000;
                        outcome.Stored[f.Entity] = math.clamp(stored, 0, f.Type.StorageLitres);
                    }
                }
                else if (pumpPipe.TryGetValue(f.Entity, out (UtilityKind kind, int pipe) p))
                {
                    st.Output = math.abs(Result(p.kind).PipeFlow[p.pipe]);
                    st.Available = (p.kind == UtilityKind.Sewage ? sewer : storm).Graph.Pipes[p.pipe].Capacity;
                }

                if (st.Powered && f.Type.WhPerM3 > 0)
                {
                    long handled = st.Output;
                    st.PowerDraw = handled * f.Type.WhPerM3 * 3600 / 1_000_000;
                }

                if (f.Type.WhPerM3 > 0)
                {
                    outcome.PlantFlow[f.Entity] = math.abs(st.Output);
                }

                outcome.Facilities[f.Entity] = st;
            }

            // ---- pipes
            foreach ((Entity line, UtilityKind kind, int pipe) in linePipe)
            {
                outcome.Lines[line] = PipeStatus(Result(kind), pipe);
            }

            foreach (((Entity, UtilityKind, ushort) key, UtilityKind kind, int pipe) in modulePipe)
            {
                outcome.Modules[key] = PipeStatus(Result(kind), pipe);
            }

            outcome.SewageTotals.Demand = sr.TotalInflow;
            outcome.SewageTotals.Served = sr.TotalServed;
            outcome.SewageTotals.Consumers = consumers.Length;
            outcome.StormTotals.Demand = outcome.Runoff;
            outcome.StormTotals.Served = outcome.Runoff - outcome.StormBackedUp;
            outcome.StormTotals.Consumers = consumers.Length;
            for (int i = 0; i < consumers.Length; i++)
            {
                Count(ref outcome.SewageTotals, outcome.Sewage[i]);
                Count(ref outcome.StormTotals, outcome.Storm[i]);
            }

            return outcome;
        }

        /// <summary>A road's grade, thousandths (rise over length, either way).</summary>
        /// <summary>How far from a storm pump a pond behind a flood defence may lie for it to pump it (#571), metres beyond its own half size.</summary>
        public const float PondPumpReachM = 60f;

        /// <summary>
        /// A storm pump within <see cref="PondPumpReachM"/> of a pond behind a
        /// flood defence (issue #571) takes the pond's water in at its inlet:
        /// as much as the pond holds over the solve, at most the pump's rating.
        /// </summary>
        static void AddPondInflow(DrainBuilder storm, int inlet, FacilityRef f, long seconds, List<(int pond, int inflow)> into)
        {
            Core.Terrain.PlayWater water = MapSession.HasMap ? MapSession.Current.PlayWater : null;
            if (water == null || water.Ponds.Count == 0 || f.Type.Capacity <= 0)
            {
                return;
            }

            int pond = water.PondNear(f.Data.Position.x, f.Data.Position.z, f.Type.Size * 0.5f + PondPumpReachM);
            Core.Terrain.WaterBody body = pond > 0 ? water.Get(pond) : null;
            if (body == null)
            {
                return;
            }

            long held = (long)math.min(f.Type.Capacity, body.Volume * 1_000_000d / seconds);
            if (held > 0)
            {
                into.Add((pond, storm.Graph.AddInflow(inlet, held, f.Entity.Index)));
            }
        }

        /// <summary>Points along a drainage or storm channel a storm drain is looked for every this many metres, and how near it must pass (#571).</summary>
        public const float CanalDrainSpacingM = 40f, CanalDrainReachM = 30f;

        /// <summary>
        /// The drainage and storm channels as outlets of the storm drains
        /// (issue #571): every drain manhole within <see cref="CanalDrainReachM"/>
        /// of a channel's line lets into it, the channel's capacity
        /// (<see cref="Waterworks.StormCapacityM3s"/>) shared between them.
        /// Resets each channel's storm flow for this solve.
        /// </summary>
        static List<(WaterCanal canal, int outlet)> AddCanalOutlets(DrainBuilder storm)
        {
            var result = new List<(WaterCanal, int)>();
            Waterworks works = WaterworksSession.Current;
            if (works == null)
            {
                return result;
            }

            var nodes = new List<int>();
            foreach (WaterCanal c in works.Canals)
            {
                c.StormM3s = 0d;
                double capacity = Waterworks.StormCapacityM3s(c);
                if (capacity <= 0d || c.Xs.Length < 2)
                {
                    continue;
                }

                nodes.Clear();
                for (int k = 0; k + 1 < c.Xs.Length; k++)
                {
                    float2 a = new float2(c.Xs[k], c.Zs[k]), b = new float2(c.Xs[k + 1], c.Zs[k + 1]);
                    float length = math.distance(a, b);
                    for (float d = 0f; d <= length; d += CanalDrainSpacingM)
                    {
                        float2 p = length > 0f ? math.lerp(a, b, d / length) : a;
                        int node = storm.Attach(new float3(p.x, 0f, p.y), CanalDrainReachM);
                        if (node >= 0 && !nodes.Contains(node)) nodes.Add(node);
                    }
                }

                if (nodes.Count == 0)
                {
                    continue;
                }

                long each = (long)(capacity * 1_000_000d / nodes.Count);
                foreach (int node in nodes)
                {
                    result.Add((c, storm.Graph.AddOutlet(node, DrainOutletKind.Outfall, each)));
                }
            }

            return result;
        }

        /// <summary>How far from a storm outfall a pond's basin may lie for the outfall to let into it (#571), metres beyond its own half size.</summary>
        public const float OutfallPondReachM = 20f;

        /// <summary>
        /// A pond's catchment (issue #571): storm drains that end at an outfall
        /// in a pond's basin (the land below its sill, wet or not) let what they
        /// carried over the solve into the pond, not a river.
        /// </summary>
        static void FillPondsFromOutfalls(List<FacilityRef> facilities, Dictionary<Entity, (UtilityKind kind, int index)> outlet, DrainageResult storm,
            long seconds, DrainageOutcome outcome)
        {
            PlayWater water = MapSession.HasMap ? MapSession.Current.PlayWater : null;
            if (water == null || water.Ponds.Count == 0)
            {
                return;
            }

            foreach (FacilityRef f in facilities)
            {
                if (f.Type.Kind != UtilityKind.Storm || f.Type.Role != FacilityRole.Outfall || !outlet.TryGetValue(f.Entity, out (UtilityKind kind, int index) o))
                {
                    continue;
                }

                int pond = water.PondBasinNear(f.Data.Position.x, f.Data.Position.z, f.Type.Size * 0.5f + OutfallPondReachM);
                if (pond == 0)
                {
                    continue;
                }

                outcome.OutfallsIntoPonds.Add(f.Entity);
                long flow = storm.OutletFlow[o.index];
                if (flow > 0)
                {
                    water.FillPond(pond, flow * (double)seconds / 1_000_000d);
                }
            }
        }

        /// <summary>What the storm drains took of each pond's water over the solve leaves the pond (#571).</summary>
        static void DrainPonds(DrainBuilder storm, DrainageResult result, List<(int pond, int inflow)> pondInflow, long seconds)
        {
            Core.Terrain.PlayWater water = MapSession.HasMap ? MapSession.Current.PlayWater : null;
            if (water == null)
            {
                return;
            }

            foreach ((int pond, int inflow) in pondInflow)
            {
                long served = result.InflowServed[inflow];
                if (served > 0)
                {
                    water.DrainPond(pond, served * (double)seconds / 1_000_000d);
                }
            }
        }

        static int GradePermille(EntityManager em, in RoadSegment seg)
        {
            if (seg.Length <= 0f)
            {
                return 0;
            }

            float rise = math.abs(em.GetComponentData<RoadNode>(seg.End).Position.y - em.GetComponentData<RoadNode>(seg.Start).Position.y);
            return (int)math.round(rise * 1000f / seg.Length);
        }

        /// <summary>
        /// Raises or lowers the water on every street by what the drains could
        /// not take since the last solve (and the roof water poured on it), lets
        /// it run between streets meeting at a junction
        /// (<see cref="StreetFlooding.Flow"/>), works out the water standing in
        /// the junctions (<see cref="DrainageOutcome.JunctionDepths"/>), and
        /// lists the streets now wet enough to count as flooded
        /// (<see cref="StreetFlooding.DampMm"/>) or closed to cars.
        /// </summary>
        static Dictionary<Entity, long> StepStreetWater(DrainageOutcome d, long elapsedMs)
        {
            var depths = new Dictionary<Entity, long>();
            long seconds = elapsedMs / 1000;
            int count = d.Streets.Count;
            var water = new long[count];
            var cells = new StreetFlooding.Cell[count];
            var nodes = new Dictionary<Entity, int>();
            var nodeEntities = new List<Entity>();
            var nodeGround = new List<long>();
            int NodeOf(Entity node, long groundMm)
            {
                if (!nodes.TryGetValue(node, out int n))
                {
                    n = nodeEntities.Count;
                    nodes[node] = n;
                    nodeEntities.Add(node);
                    nodeGround.Add(groundMm);
                }

                return n;
            }

            for (int i = 0; i < count; i++)
            {
                StreetRain street = d.Streets[i];
                water[i] = StreetFlooding.Step(StreetWater.DepthUmOf(street.Segment), street.ExcessDeciMmPerHour, street.Drained, street.GradePermille, seconds,
                    street.PouredDeciMmPerHour);
                cells[i] = new StreetFlooding.Cell
                {
                    NodeA = NodeOf(street.Start, street.StartGroundMm),
                    NodeB = NodeOf(street.End, street.EndGroundMm),
                    GroundMm = (street.StartGroundMm + street.EndGroundMm) / 2,
                    AreaM2 = street.AreaM2,
                };
            }

            StreetFlooding.Flow(water, cells, nodeEntities.Count, seconds);

            // A street whose drain has room swallows what ran onto it (ml over m² is micrometres).
            for (int i = 0; i < count; i++)
            {
                StreetRain street = d.Streets[i];
                if (street.SpareMlPerS > 0 && water[i] > 0)
                {
                    water[i] = math.max(0, water[i] - street.SpareMlPerS * seconds / street.AreaM2);
                }
            }

            long[] junctions = StreetFlooding.JunctionDepthsUm(water, cells, nodeGround.ToArray());
            for (int n = 0; n < junctions.Length; n++)
            {
                if (junctions[n] > 0)
                {
                    d.JunctionDepths[nodeEntities[n]] = junctions[n];
                }
            }

            for (int i = 0; i < count; i++)
            {
                StreetRain street = d.Streets[i];
                long depth = water[i];
                if (depth <= 0)
                {
                    continue;
                }

                depths[street.Segment] = depth;
                int mm = (int)(depth / 1000);
                if (mm >= StreetFlooding.DampMm)
                {
                    d.FloodedSegments.Add(street.Segment);
                    d.FirstFlooded ??= street.Middle;
                }

                if (!StreetFlooding.Passable(Wader.Car, mm))
                {
                    d.ClosedSegments++;
                }
            }

            return depths;
        }

        /// <summary>
        /// Roof water of flooded buildings: what their drain could not take
        /// (<paramref name="leftOver"/>), or with no drain what their garden
        /// could not (above <see cref="RoofRunoffCapacityDeci"/>), runs onto
        /// the nearest street within <see cref="ServiceReach"/> of their front
        /// and is poured on it (<see cref="StreetRain.PouredDeciMmPerHour"/>).
        /// </summary>
        static void SpillRoofWater(DrainageOutcome d, NativeArray<UtilityConsumer> consumers, (UtilityKind kind, int index)[] stormInflow, long[] roof,
            int runoff, Func<int, long> leftOver)
        {
            if (runoff <= 0 || d.FloodedBuildings == 0 || d.Streets.Count == 0)
            {
                return;
            }

            var spill = new long[d.Streets.Count];
            for (int i = 0; i < consumers.Length; i++)
            {
                if (!d.BuildingFlooded[i])
                {
                    continue;
                }

                long flow = stormInflow[i].index < 0 ? DrainageSolver.Runoff(runoff - RoofRunoffCapacityDeci, roof[i]) : leftOver(i);
                if (flow <= 0)
                {
                    continue;
                }

                int best = d.FrontStreet[i];
                if (best >= 0)
                {
                    spill[best] += flow;
                }
            }

            for (int s = 0; s < spill.Length; s++)
            {
                if (spill[s] > 0)
                {
                    StreetRain street = d.Streets[s];
                    street.PouredDeciMmPerHour = StreetFlooding.SpillDeciMmPerHour(spill[s], street.AreaM2);
                    d.Streets[s] = street;
                }
            }
        }

        /// <summary>
        /// The street in front of each building: the one with the piece nearest
        /// its front within <see cref="ServiceReach"/> (the first such piece on a
        /// tie), as an index into the streets, or -1. Pieces are looked up in a
        /// grid of cells as wide as the reach, so it stays quick in a big town.
        /// </summary>
        static int[] FrontStreets(NativeArray<UtilityConsumer> consumers, List<(float3 a, float3 b, int street)> pieces)
        {
            var front = new int[consumers.Length];
            var grid = new Dictionary<long, List<int>>();
            static long Key(int x, int z) => ((long)x << 32) ^ (uint)z;
            static int Cell(float v) => (int)math.floor(v / ServiceReach);
            for (int p = 0; p < pieces.Count; p++)
            {
                (float3 a, float3 b, int _) = pieces[p];
                for (int x = Cell(math.min(a.x, b.x)); x <= Cell(math.max(a.x, b.x)); x++)
                {
                    for (int z = Cell(math.min(a.z, b.z)); z <= Cell(math.max(a.z, b.z)); z++)
                    {
                        if (!grid.TryGetValue(Key(x, z), out List<int> list))
                        {
                            grid[Key(x, z)] = list = new List<int>();
                        }

                        list.Add(p);
                    }
                }
            }

            for (int i = 0; i < consumers.Length; i++)
            {
                float3 at = consumers[i].ServicePoint;
                int cx = Cell(at.x), cz = Cell(at.z);
                int best = -1;
                float bestDistance = ServiceReach;
                for (int x = cx - 1; x <= cx + 1; x++)
                {
                    for (int z = cz - 1; z <= cz + 1; z++)
                    {
                        if (!grid.TryGetValue(Key(x, z), out List<int> list))
                        {
                            continue;
                        }

                        foreach (int p in list)
                        {
                            float distance = UtilityEditor.DistanceToSegmentXZ(at, pieces[p].a, pieces[p].b, out float _);
                            if (distance < bestDistance || (distance == bestDistance && best >= 0 && p < best))
                            {
                                bestDistance = distance;
                                best = p;
                            }
                        }
                    }
                }

                front[i] = best < 0 ? -1 : pieces[best].street;
            }

            return front;
        }

        /// <summary>
        /// What sewage, floods and power and water outages are doing around
        /// each building, street and works now, for the <see cref="SanitationField"/>.
        /// </summary>
        static SanitationSources SanitationNow(DrainageOutcome d, NativeArray<UtilityConsumer> consumers, bool[] onMains,
            Dictionary<Entity, long> streetDepths, List<FacilityRef> facilities, GroundwaterField groundwater, bool[] powerCut, int[] waterCut,
            bool[] heatCut, bool[] noBroadband, bool[] noTelevision)
        {
            var sources = new SanitationSources();
            for (int i = 0; i < consumers.Length; i++)
            {
                UtilityConsumer c = consumers[i];
                bool backedUp = d.Sewage[i] == DrainService.BackedUp || d.Sewage[i] == DrainService.NoOutlet;

                // Homes off the mains drink from their own wells: the groundwater under them against the drinking limit.
                int well = 0;
                if (!onMains[i])
                {
                    int cell = groundwater.CellOf(c.Position.x, c.Position.z);
                    if (cell >= 0)
                    {
                        well = (int)math.min(10_000, groundwater.PollutionPpb(cell) * 1000 / GroundwaterField.PollutionLimitPpb);
                    }
                }

                sources.AddBuilding(c.Position.x, c.Position.z, c.Units, backedUp, d.Leak[i], d.BuildingFlooded[i], well, powerCut[i], waterCut[i],
                    heatCut[i], noBroadband[i], noTelevision[i]);
            }

            foreach (StreetRain street in d.Streets)
            {
                if (streetDepths.TryGetValue(street.Segment, out long um) && um >= StreetFlooding.DampMm * 1000L)
                {
                    sources.AddStreet(street.Middle.x, street.Middle.z, (int)(um / 1000));
                }
            }

            foreach (FacilityRef f in facilities)
            {
                if (f.Type.Kind == UtilityKind.Sewage && d.Facilities.TryGetValue(f.Entity, out FacilityStatus st) && st.Overflow > 0)
                {
                    long all = math.max(1, st.Output + st.Overflow);
                    sources.AddOverflow(f.Data.Position.x, f.Data.Position.z, (int)(st.Overflow * 1000 / all), OverflowReachM);
                }
            }

            return sources;
        }

        /// <summary>How far the smell and the dirty water of a works spilling untreated sewage reach, metres.</summary>
        const float OverflowReachM = 400f;

        static void Count(ref UtilityTotals totals, DrainService s)
        {
            switch (s)
            {
                case DrainService.Ok: totals.Ok++; break;
                case DrainService.NotConnected: totals.NotConnected++; break;
                default: totals.Problems++; break;
            }
        }

        static LineStatus PipeStatus(DrainageResult r, int pipe)
        {
            long flow = math.abs(r.PipeFlow[pipe]);
            long capacity = r.PipeCapacity[pipe];
            return new LineStatus
            {
                Flow = flow,
                LoadPermille = capacity <= 0 ? 0 : (int)math.min(int.MaxValue, flow * 1000 / capacity),
                Live = flow > 0,
                NoFall = !r.PipeUsable[pipe],
            };
        }

        /// <summary>Roof area of a building, square metres: its floor area over its floors.</summary>
        static long RoofAreaM2(in UtilityConsumer c)
        {
            int perUnit = c.Category == ConsumerCategory.Residential ? AreaPerHomeM2 : AreaPerJobM2;
            return (long)math.max(0, c.Units) * perUnit / math.max(1, c.Floors);
        }

        /// <summary>
        /// Moves the groundwater on by the time since the last solve: rain,
        /// what the wells pumped, sewage soaking in. With the unlimited-resources
        /// cheat pumping never lowers the water table (wells still give no
        /// more than the ground and their rating allow).
        /// </summary>
        static void StepGroundwater(GroundwaterField field, long elapsedMs, WeatherSample weather, List<GroundwaterFlux> pumping, DrainageOutcome drainage)
        {
            if (OpenSquare.Core.Setup.GameSetup.Current.Has(OpenSquare.Core.Setup.Cheats.UnlimitedResources))
            {
                pumping = null;
            }

            field.Step(elapsedMs / 1000, weather.RainDeciMmPerHour, pumping, drainage.Leaks, drainage.Sealed);

            // A drought (issue #351): the recharge the aquifer missed lowers the table below its natural level.
            field.MissRecharge(elapsedMs / 1000, OpenSquare.Core.Disasters.DroughtSession.Current.MissedRechargeDeciMmPerHour);
        }

        void WriteDrainageStatus(DrainageOutcome d)
        {
            foreach (KeyValuePair<Entity, LineStatus> kv in d.Lines)
            {
                UtilityStatus.Lines[kv.Key] = kv.Value;
            }

            foreach (KeyValuePair<(Entity, UtilityKind, ushort), LineStatus> kv in d.Modules)
            {
                UtilityStatus.Modules[kv.Key] = kv.Value;
            }

            UtilityStatus.Sewage = d.SewageTotals;
            UtilityStatus.Storm = d.StormTotals;
            UtilityStatus.SewageBackedUp = d.BackedUp;
            UtilityStatus.SewageNoOutlet = d.NoOutlet;
            UtilityStatus.SewageTreated = d.Treated;
            UtilityStatus.SewageOverflow = d.Overflow;
            UtilityStatus.SewageLeaking = d.Leaking;
            UtilityStatus.StormRunoff = d.Runoff;
            UtilityStatus.StormBackedUp = d.StormBackedUp;
            UtilityStatus.FloodedBuildings = d.FloodedBuildings;
            UtilityStatus.FloodedSegments.Clear();
            UtilityStatus.FloodedSegments.UnionWith(d.FloodedSegments);
            UtilityStatus.ClosedSegments = d.ClosedSegments;
        }

        /// <summary>
        /// What goes into rivers, lakes and the sea now (issue #114): what
        /// treatment works spill untreated, a small share of what they let out
        /// treated, and of storm water from outfalls and basins.
        /// </summary>
        static List<WaterSpill> WaterSpills(DrainageOutcome d, List<FacilityRef> facilities)
        {
            var spills = new List<WaterSpill>();
            foreach (FacilityRef f in facilities)
            {
                if (!d.Facilities.TryGetValue(f.Entity, out FacilityStatus st))
                {
                    continue;
                }

                long raw = 0;
                if (f.Type.Kind == UtilityKind.Sewage && f.Type.Role == FacilityRole.Treatment)
                {
                    raw = st.Overflow + st.Output * SurfaceWaterPollution.TreatedEffluentPermille / 1000;
                }
                else if (f.Type.Kind == UtilityKind.Storm && f.Type.Role == FacilityRole.Outfall)
                {
                    raw = st.Output * SurfaceWaterPollution.StormWaterPermille / 1000;
                }
                else if (f.Type.Kind == UtilityKind.Storm && f.Type.Role == FacilityRole.Basin && st.ReleasedTo == BasinOutlet.Water)
                {
                    raw = st.Released * SurfaceWaterPollution.StormWaterPermille / 1000;
                }

                if (raw > 0)
                {
                    // Diluted by the river it goes into (issue #393), where there is a river line.
                    spills.Add(new WaterSpill(f.Data.Position.x, f.Data.Position.z, raw, DilutionAt(f.Data.Position.x, f.Data.Position.z)));
                }
            }

            return spills;
        }

        void NotifyIntakes(long now, int polluted, float3? at)
        {
            bool alarm = polluted > 0;
            if (!m_QuietAlarms && alarm && !m_IntakeAlarm)
            {
                NotificationFeed.Post(now, NotificationArea.Utilities, Importance.Warning, Translations.T("Water intakes polluted"),
                    Translations.T("Sewage upstream: {0} intakes give less water, and treating it costs more.", polluted), at);
            }
            else if (!m_QuietAlarms && !alarm && m_IntakeAlarm)
            {
                NotificationFeed.Post(now, NotificationArea.Utilities, Importance.Info, Translations.T("Water intakes clean again"));
            }

            m_IntakeAlarm = alarm;
        }

        void NotifyDrainage(long now, DrainageOutcome d, int wellsClosed, int wellsDry, float3? wellAt)
        {
            bool sewage = d.BackedUp + d.NoOutlet > 0;
            if (!m_QuietAlarms && sewage && !m_SewageAlarm)
            {
                NotificationFeed.Post(now, NotificationArea.Utilities, Importance.Warning, Translations.T("Sewage backing up"),
                    Translations.T("{0} buildings cannot get rid of their sewage.", d.BackedUp + d.NoOutlet), d.FirstBackedUp);
            }
            else if (!m_QuietAlarms && !sewage && m_SewageAlarm)
            {
                NotificationFeed.Post(now, NotificationArea.Utilities, Importance.Info, Translations.T("Sewers are flowing again"));
            }

            bool flood = d.FloodedSegments.Count + d.FloodedBuildings > 0;
            if (!m_QuietAlarms && flood && !m_FloodAlarm)
            {
                NotificationFeed.Post(now, NotificationArea.Utilities, Importance.Warning, Translations.T("Streets flooding"),
                    Translations.T("The drains cannot take the rain: {0} streets and {1} buildings flooded.", d.FloodedSegments.Count, d.FloodedBuildings), d.FirstFlooded);
            }

            bool closed = d.ClosedSegments > 0;
            if (!m_QuietAlarms && closed && !m_ClosedAlarm)
            {
                NotificationFeed.Post(now, NotificationArea.Utilities, Importance.Warning, Translations.T("Streets closed by floods"),
                    Translations.T("{0} streets are too deep in water for cars; traffic goes round them.", d.ClosedSegments), d.FirstFlooded);
            }
            else if (!m_QuietAlarms && !closed && m_ClosedAlarm)
            {
                NotificationFeed.Post(now, NotificationArea.Utilities, Importance.Info, Translations.T("Flooded streets open again"));
            }

            m_ClosedAlarm = closed;

            bool overflow = d.Overflow > 0;
            if (!m_QuietAlarms && overflow && !m_OverflowAlarm)
            {
                NotificationFeed.Post(now, NotificationArea.Utilities, Importance.Warning, Translations.T("Untreated sewage released"),
                    Translations.T("The treatment works cannot treat everything that reaches them."));
            }

            bool wells = wellsClosed + wellsDry > 0;
            if (!m_QuietAlarms && wells && !m_WellAlarm)
            {
                NotificationFeed.Post(now, NotificationArea.Utilities, Importance.Warning, Translations.T("Wells out of use"),
                    Translations.T("{0} wells closed by polluted groundwater, {1} dry.", wellsClosed, wellsDry), wellAt);
            }

            m_SewageAlarm = sewage;
            m_FloodAlarm = flood;
            m_OverflowAlarm = overflow;
            m_WellAlarm = wells;
        }
    }
}
