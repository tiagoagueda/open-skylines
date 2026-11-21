using System;
using System.Collections.Generic;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Networks;
using OpenSkylines.Core.Notifications;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Utilities;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Utilities
{
    /// <summary>
    /// The sewers, the storm drains and the groundwater, solved after power
    /// and water at every utility solve:
    ///
    /// <list type="bullet">
    /// <item>Wastewater is 80 % of the water each building got. It runs by
    /// gravity through sewers (drawn, or under roads) to treatment works or a
    /// regional interceptor; lift stations carry it over rises. Buildings with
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

        bool m_SewageAlarm, m_FloodAlarm, m_OverflowAlarm, m_WellAlarm;

        struct DrainEdge
        {
            public int NodeA, NodeB;
            public float3 PosA, PosB;
            public bool Service;
        }

        sealed class DrainBuilder
        {
            public readonly DrainageGraph Graph;
            public readonly List<DrainEdge> Edges = new List<DrainEdge>();
            readonly Dictionary<(Entity, bool), int> m_Nodes = new Dictionary<(Entity, bool), int>();
            readonly EntityManager m_Em;

            public DrainBuilder(UtilityKind kind, EntityManager em)
            {
                Graph = new DrainageGraph(kind);
                m_Em = em;
            }

            public int NodeOf(Entity pointEntity, in UtilityPoint point)
            {
                if (point.RoadNode != Entity.Null && m_Em.Exists(point.RoadNode) && m_Em.HasComponent<RoadNode>(point.RoadNode))
                {
                    return RoadNodeOf(point.RoadNode);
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

                return best < 0 ? -1 : bestT < 0.5f ? Edges[best].NodeA : Edges[best].NodeB;
            }

            public int Lower(int a, int b) => Graph.Nodes[b].GroundMm < Graph.Nodes[a].GroundMm ? b : a;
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
            var sewer = new DrainBuilder(UtilityKind.Sewage, em);
            var storm = new DrainBuilder(UtilityKind.Storm, em);
            DrainBuilder Of(UtilityKind kind) => kind == UtilityKind.Sewage ? sewer : storm;
            var outcome = new DrainageOutcome
            {
                Sewage = new DrainService[consumers.Length],
                Storm = new DrainService[consumers.Length],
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
                int pipe = b.Graph.AddPipe(na, nb, type.Rating, type.Capacity, (long)math.max(1f, lines[i].Length), lineEntities[i].Index);
                linePipe.Add((lineEntities[i], type.Kind, pipe));
                b.Edges.Add(new DrainEdge { NodeA = na, NodeB = nb, PosA = points[ia].Position, PosB = points[ib].Position, Service = type.ServiceConnections });
            }

            // Sewers and drains under roads; and where the rain on each road goes.
            int runoff = weather.RunoffDeciMmPerHour;
            var segmentRain = new List<(Entity segment, UtilityKind kind, int inflow)>();
            for (int i = 0; i < segmentEntities.Length; i++)
            {
                RoadSegment seg = segments[i];
                if (!em.Exists(seg.Start) || !em.Exists(seg.End))
                {
                    continue;
                }

                bool hasSewer = false, hasStorm = false;
                int stormA = -1, stormB = -1, sewerA = -1, sewerB = -1;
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
                    b.Edges.Add(new DrainEdge
                    {
                        NodeA = na, NodeB = nb,
                        PosA = em.GetComponentData<RoadNode>(seg.Start).Position,
                        PosB = em.GetComponentData<RoadNode>(seg.End).Position,
                        Service = true,   // under a street, every size takes gullies and house drains
                    });

                    if (module.Kind == UtilityKind.Storm) { hasStorm = true; stormA = na; stormB = nb; }
                    else { hasSewer = true; sewerA = na; sewerB = nb; }
                }

                long area = (long)(seg.Length * 2f * SegmentCrossSection.HalfWidth(em, segmentEntities[i]));
                float3 middle = seg.Curve.Position(0.5f);
                outcome.Sealed.Add(new GroundwaterFlux(middle.x, middle.z, area));
                long rain = DrainageSolver.Runoff(runoff, area);
                outcome.Runoff += rain;
                if (rain <= 0)
                {
                    continue;
                }

                if (hasStorm)
                {
                    segmentRain.Add((segmentEntities[i], UtilityKind.Storm, storm.Graph.AddInflow(storm.Lower(stormA, stormB), rain, segmentEntities[i].Index)));
                }
                else if (hasSewer)
                {
                    segmentRain.Add((segmentEntities[i], UtilityKind.Sewage, sewer.Graph.AddInflow(sewer.Lower(sewerA, sewerB), rain, segmentEntities[i].Index)));
                }
                else if (runoff > StreetRunoffCapacityDeci)
                {
                    outcome.FloodedSegments.Add(segmentEntities[i]);
                    outcome.StormBackedUp += rain;
                    outcome.FirstFlooded ??= middle;
                }
            }

            // Facilities: works, connections, outfalls, basins, lift stations.
            var outlet = new Dictionary<Entity, (UtilityKind kind, int index)>();
            var pumpPipe = new Dictionary<Entity, (UtilityKind kind, int pipe)>();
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
                        break;
                    }
                    case FacilityRole.Pump when Point(f.Data.PointB, pointIndex, out int pb):
                        pumpPipe[f.Entity] = (f.Type.Kind, b.Graph.AddPump(na, b.NodeOf(f.Data.PointB, points[pb]), on ? f.Type.Capacity : 0, f.Entity.Index));
                        break;
                }
            }

            // Buildings: wastewater into the sewer, rain off the roof into a storm drain or the sewer.
            var sewageInflow = new int[consumers.Length];
            var stormInflow = new (UtilityKind kind, int index)[consumers.Length];
            var roof = new long[consumers.Length];
            for (int i = 0; i < consumers.Length; i++)
            {
                UtilityConsumer c = consumers[i];
                roof[i] = RoofAreaM2(c);
                outcome.Sealed.Add(new GroundwaterFlux(c.Position.x, c.Position.z, roof[i] * SealedPerRoofPermille / 1000));

                int sewerNode = sewer.Attach(c.Position, ServiceReach);
                sewageInflow[i] = sewerNode < 0 ? -1 : sewer.Graph.AddInflow(sewerNode, wastewater[i], i);

                long rain = DrainageSolver.Runoff(runoff, roof[i]);
                outcome.Runoff += rain;
                int stormNode = storm.Attach(c.Position, ServiceReach);
                stormInflow[i] = stormNode >= 0 ? (UtilityKind.Storm, storm.Graph.AddInflow(stormNode, rain, i))
                    : sewerNode >= 0 ? (UtilityKind.Sewage, sewer.Graph.AddInflow(sewerNode, rain, i))
                    : (UtilityKind.None, -1);
            }

            DrainageResult sr = DrainageSolver.Solve(sewer.Graph);
            DrainageResult tr = DrainageSolver.Solve(storm.Graph);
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
                    outcome.FloodedBuildings++;
                    outcome.FirstFlooded ??= c.Position;
                }
            }

            // ---- streets whose drains or combined sewers cannot take the rain
            foreach ((Entity segment, UtilityKind kind, int inflow) in segmentRain)
            {
                DrainageResult r = Result(kind);
                if (r.Inflow[inflow] != DrainService.Ok && runoff > StreetRunoffCapacityDeci)
                {
                    outcome.FloodedSegments.Add(segment);
                    outcome.FirstFlooded ??= em.GetComponentData<RoadSegment>(segment).Curve.Position(0.5f);
                }

                outcome.StormBackedUp += (kind == UtilityKind.Sewage ? sewer : storm).Graph.Inflows[inflow].Flow - r.InflowServed[inflow];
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
                        long stored = math.clamp(f.Data.StoredLitres, 0, f.Type.StorageLitres);
                        long secondsElapsed = elapsedMs / 1000;
                        stored += (st.Output - f.Type.DrainMlPerS) * secondsElapsed / 1000;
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
        /// what the wells pumped, sewage soaking in.
        /// </summary>
        static void StepGroundwater(GroundwaterField field, long elapsedMs, WeatherSample weather, List<GroundwaterFlux> pumping, DrainageOutcome drainage)
        {
            field.Step(elapsedMs / 1000, weather.RainDeciMmPerHour, pumping, drainage.Leaks, drainage.Sealed);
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
        }

        void NotifyDrainage(long now, DrainageOutcome d, int wellsClosed, int wellsDry, float3? wellAt)
        {
            bool sewage = d.BackedUp + d.NoOutlet > 0;
            if (sewage && !m_SewageAlarm)
            {
                NotificationFeed.Post(now, NotificationArea.Utilities, Importance.Warning, Translations.T("Sewage backing up"),
                    Translations.T("{0} buildings cannot get rid of their sewage.", d.BackedUp + d.NoOutlet), d.FirstBackedUp);
            }
            else if (!sewage && m_SewageAlarm)
            {
                NotificationFeed.Post(now, NotificationArea.Utilities, Importance.Info, Translations.T("Sewers are flowing again"));
            }

            bool flood = d.FloodedSegments.Count + d.FloodedBuildings > 0;
            if (flood && !m_FloodAlarm)
            {
                NotificationFeed.Post(now, NotificationArea.Utilities, Importance.Warning, Translations.T("Streets flooding"),
                    Translations.T("The drains cannot take the rain: {0} streets and {1} buildings flooded.", d.FloodedSegments.Count, d.FloodedBuildings), d.FirstFlooded);
            }

            bool overflow = d.Overflow > 0;
            if (overflow && !m_OverflowAlarm)
            {
                NotificationFeed.Post(now, NotificationArea.Utilities, Importance.Warning, Translations.T("Untreated sewage released"),
                    Translations.T("The treatment works cannot treat everything that reaches them."));
            }

            bool wells = wellsClosed + wellsDry > 0;
            if (wells && !m_WellAlarm)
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
