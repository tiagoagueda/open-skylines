using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Accessibility;
using OpenSkylines.Core.Routing;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Services;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Traffic;
using OpenSkylines.Core.Transit;
using OpenSkylines.Core.Zoning;
using OpenSkylines.Simulation.Services;
using OpenSkylines.Simulation.Traffic;
using OpenSkylines.Simulation.Transport;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Accessibility
{
    /// <summary>
    /// The traffic network as <see cref="TravelGraph"/>s for accessibility
    /// (issue #117) and service coverage by travel time (#280): a node at
    /// every intersection and every <see cref="MaxEdgeMetres"/> along the
    /// streets (so every place is near one), edges along the lanes the mode
    /// may use (<see cref="TrafficNetwork.Allows(LaneKind, TravelMode)"/>),
    /// the fastest where several run between the same two nodes. Times are
    /// free-flow at the mode's speed (the speed limit for cars, capped for
    /// bikes, walking pace on foot) plus a few seconds at each junction for
    /// the crossings, signals and give-ways. People walk both ways along a
    /// pavement; bikes and cars keep to the lanes' directions. Turn bans are
    /// not modelled: a little optimistic for cars.
    /// </summary>
    public static class AccessGraphBuilder
    {
        /// <summary>Longest stretch of street without a node, metres.</summary>
        public const float MaxEdgeMetres = 120f;

        /// <summary>Cycling speed, m/s (as mode choice's).</summary>
        public const float BikeSpeed = 4.2f;

        /// <summary>Seconds lost at each junction, by mode: waiting to cross, signals, giving way.</summary>
        public const float WalkJunctionSeconds = 10f;
        public const float BikeJunctionSeconds = 6f;
        public const float CarJunctionSeconds = 10f;

        /// <summary>Speed when a lane has none set, m/s (30 km/h).</summary>
        const float DefaultCarSpeed = 8.3f;

        static TravelMode TravelOf(AccessMode mode) => mode switch
        {
            AccessMode.Walk => TravelMode.Walk,
            AccessMode.Bike => TravelMode.Bike,
            _ => TravelMode.Car,
        };

        /// <summary>The network for walking, cycling or driving (transit: <see cref="TransitAccess.Build"/> over the walking one); null without a network.</summary>
        public static TravelGraph Build(TrafficNetwork network, AccessMode mode) => Build(network, mode, null);

        /// <summary>
        /// As <see cref="Build(TrafficNetwork, AccessMode)"/>; for cycling (issue #177) the
        /// riding times climb and descend with the lanes' heights (<see cref="BikeTimes"/>),
        /// motorway lanes are left out (<see cref="TrafficNetwork.Allows(Lane, TravelMode)"/>),
        /// the lane kept between two junctions is the one that feels quickest (cycle lanes
        /// over busy carriageways, <see cref="BikeRules.MixedTrafficFactor"/>), and that
        /// factor goes into <paramref name="bikeComfort"/> for each edge (when given).
        /// </summary>
        public static TravelGraph Build(TrafficNetwork network, AccessMode mode, BikeComfort bikeComfort)
        {
            if (network == null || network.Intersections.Count == 0)
            {
                return null;
            }

            TravelMode travel = TravelOf(mode);
            bool bothWays = mode == AccessMode.Walk;
            bool bike = mode == AccessMode.Bike;
            var g = new TravelGraph();
            foreach (Intersection x in network.Intersections)
            {
                g.AddNode(x.Position.x, x.Position.z, true, x.Position.y);
            }

            // The fastest lane between each pair of intersections, in the order the pairs first appear.
            var best = new Dictionary<(int, int), (int lane, float seconds)>();
            var order = new List<(int, int)>();
            int count = network.Intersections.Count;
            foreach (Lane lane in network.Lanes)
            {
                bool allowed = bike ? TrafficNetwork.Allows(lane, travel) : TrafficNetwork.Allows(lane.Kind, travel);
                if (!allowed || lane.PocketOf >= 0
                    || (uint)lane.From >= (uint)count || (uint)lane.To >= (uint)count || lane.From == lane.To)
                {
                    continue;
                }

                // Bikes: the felt time (hills in it), so a cycle lane wins over the carriageway beside it.
                float seconds = bike ? BikeLaneSeconds(lane) * BikeFeel(lane) : lane.Length / SpeedOn(lane, mode);
                (int, int) key = bothWays ? (math.min(lane.From, lane.To), math.max(lane.From, lane.To)) : (lane.From, lane.To);
                if (!best.TryGetValue(key, out (int lane, float seconds) had))
                {
                    order.Add(key);
                    best[key] = (lane.Id, seconds);
                }
                else if (seconds < had.seconds)
                {
                    best[key] = (lane.Id, seconds);
                }
            }

            float junction = mode == AccessMode.Walk ? WalkJunctionSeconds : mode == AccessMode.Bike ? BikeJunctionSeconds : CarJunctionSeconds;
            foreach ((int, int) key in order)
            {
                (int laneId, float seconds) = best[key];
                Lane lane = network.Lanes[laneId];
                int pieces = math.max(1, (int)math.ceil(lane.Length / MaxEdgeMetres));
                float each = seconds / pieces;
                float feel = bike ? BikeFeel(lane) : 1f;
                int previous = lane.From;
                for (int k = 1; k <= pieces; k++)
                {
                    int next;
                    if (k == pieces)
                    {
                        next = lane.To;
                    }
                    else
                    {
                        float3 p = lane.Path.PointAt(lane.Length * k / pieces);
                        next = g.AddNode(p.x, p.z, true, p.y);
                    }

                    if (bothWays)
                    {
                        // Half the junction at each end of the street, whichever way it is walked.
                        float ends = (k == 1 ? junction * 0.5f : 0f) + (k == pieces ? junction * 0.5f : 0f);
                        g.AddBothWays(previous, next, each + ends);
                    }
                    else if (bike)
                    {
                        // Each stretch at its own slope: up is slow, down a little quick.
                        float ride = BikePieceSeconds(lane, k, pieces);
                        g.AddEdge(previous, next, k == pieces ? ride + junction : ride);
                        bikeComfort?.Set(previous, next, feel);
                    }
                    else
                    {
                        g.AddEdge(previous, next, k == pieces ? each + junction : each);
                    }

                    previous = next;
                }
            }

            return g;
        }

        /// <summary>Seconds to ride the <paramref name="k"/>-th of <paramref name="pieces"/> equal stretches of a lane, at its slope (issue #177).</summary>
        static float BikePieceSeconds(Lane lane, int k, int pieces)
        {
            float d0 = lane.Length * (k - 1) / pieces, d1 = lane.Length * k / pieces;
            float rise = lane.Path.PointAt(d1).y - lane.Path.PointAt(d0).y;
            return BikeTimes.RideSeconds(d1 - d0, rise, lane.SpeedLimit);
        }

        /// <summary>Seconds to ride a whole lane, stretch by stretch as the graph has it.</summary>
        static float BikeLaneSeconds(Lane lane)
        {
            int pieces = math.max(1, (int)math.ceil(lane.Length / MaxEdgeMetres));
            float s = 0f;
            for (int k = 1; k <= pieces; k++)
            {
                s += BikePieceSeconds(lane, k, pieces);
            }

            return s;
        }

        /// <summary>How much longer a lane feels to a cyclist than it takes: 1 on a cycle lane, more among faster cars.</summary>
        static float BikeFeel(Lane lane) =>
            BikeRules.MixedTrafficFactor(lane.Kind == LaneKind.Bike, lane.SpeedLimit > 0.1f ? lane.SpeedLimit : DefaultCarSpeed);

        static float SpeedOn(Lane lane, AccessMode mode)
        {
            float limit = lane.SpeedLimit > 0.1f ? lane.SpeedLimit : DefaultCarSpeed;
            return mode switch
            {
                // Walkways are limited above walking pace, except a street lift's, whose pace stands for its wait and ride.
                AccessMode.Walk => math.min(TravelSearch.WalkSpeed, lane.SpeedLimit > 0.001f ? lane.SpeedLimit : TravelSearch.WalkSpeed),
                AccessMode.Bike => math.min(BikeSpeed, limit),
                _ => limit,
            };
        }

        /// <summary>
        /// The lines as accessibility sees them: every line that is not
        /// suspended, at its busiest headway (the peak of its timetable, as its
        /// fleet allows), so the layer shows what the network offers rather
        /// than the hour of the night. Null without lines.
        /// </summary>
        public static TransitGraph Lines(BusService buses)
        {
            if (buses == null || buses.Lines.Count == 0)
            {
                return null;
            }

            var g = new TransitGraph();
            foreach (BusService.Line line in buses.Lines)
            {
                // Freight trains take nobody (#207).
                if (line.Suspended || line.Freight || line.Def == null || line.Round.Count < 2)
                {
                    continue;
                }

                int peak = line.Def.Timetable != null ? line.Def.Timetable.PeakHeadwaySeconds : 0;
                int headway = line.Plan.HeadwayWith(line.Runs.Count, peak);
                if (headway <= 0)
                {
                    continue;
                }

                foreach (BusService.Point p in line.Round)
                {
                    g.AddStop(p.Key, p.Position.x, p.Position.y, p.DeckHeight ?? float.NaN);
                }

                g.AddLine(TransitGraph.Line.Of(line.Def, line.LegSeconds, line.LegMetres, headway));
            }

            return g.Lines.Count == 0 ? null : g;
        }

        /// <summary>A hash of what <see cref="TransitAccess.Build"/> reads from the lines, to rebuild only when it changes.</summary>
        public static ulong Fingerprint(TransitGraph lines)
        {
            if (lines == null)
            {
                return 0UL;
            }

            ulong h = 14695981039346656037UL;
            void mix(ulong v)
            {
                h ^= v;
                h *= 1099511628211UL;
            }

            foreach (TransitGraph.Stop s in lines.Stops)
            {
                mix((ulong)s.Key);
                mix((uint)math.asint(s.X));
                mix((uint)math.asint(s.Z));
            }

            foreach (TransitGraph.Line l in lines.Lines)
            {
                mix((ulong)l.Id);
                mix((ulong)l.HeadwaySeconds);
                foreach (long k in l.Round) mix((ulong)k);
                foreach (float s in l.LegSeconds) mix((uint)math.asint(s));
                for (int i = 0; i < l.Round.Count; i++) mix((ulong)l.SegmentEnd(i));
            }

            return h;
        }
    }

    /// <summary>
    /// Keeps the accessibility layers up to date (issue #117; docs/design/LAYERS.md,
    /// "Accessibility"): every <see cref="StepTicks"/> movement ticks, one
    /// bounded step of the <see cref="AccessibilityModel"/> sweep, on the
    /// networks (walking, cycling and driving from the traffic network; public
    /// transport from the lines over the walking one) and places (finished
    /// buildings with their jobs and shops, open service buildings with their
    /// staff and what they offer) as they are now. The graphs are rebuilt when
    /// the traffic network or the lines change, the places when the building
    /// or service registries' versions do (both saved). The layers are saved
    /// number layers; the sweep's place comes from the tick, so a loaded game
    /// carries on exactly where it was.
    /// </summary>
    [UpdateInGroup(typeof(SimulationTickGroup))]
    [UpdateAfter(typeof(TransportSystem))]
    public sealed partial class AccessibilitySystem : SystemBase
    {
        /// <summary>Movement ticks between steps of the sweep (half a second at 1x).</summary>
        public const ulong StepTicks = 15;

        /// <summary>Lets tests and tools stop the sweep.</summary>
        public static bool Enabled = true;

        readonly AccessibilityModel m_Model = new AccessibilityModel();
        TrafficNetwork m_Network;
        TravelGraph m_Walk;
        ulong m_LinesPrint = ulong.MaxValue;
        long m_PlacesKey = long.MinValue;
        ulong m_LastTick = ulong.MaxValue;

        /// <summary>The model, with the current graphs and places: for travel-time questions (#280) and tools.</summary>
        public AccessibilityModel Model => m_Model;

        /// <summary>Nodes settled by the last step (its cost).</summary>
        public int LastWork { get; private set; }

        public static AccessibilitySystem Of(World world) => world?.GetExistingSystemManaged<AccessibilitySystem>();

        protected override void OnCreate()
        {
            RequireForUpdate<SimClock>();
        }

        protected override void OnUpdate()
        {
            SimClock clock = SystemAPI.GetSingleton<SimClock>();
            if (!Enabled || !MapSession.HasMap || clock.Tick == m_LastTick || clock.Tick % StepTicks != 0)
            {
                return;
            }

            m_LastTick = clock.Tick;
            CompleteDependency();
            Refresh();
            LastWork = m_Model.Step(MapSession.Current.NumberLayers, (long)(clock.Tick / StepTicks));
        }

        /// <summary>Brings the graphs and places up to date with the world.</summary>
        public void Refresh()
        {
            TrafficSystem traffic = World.GetExistingSystemManaged<TrafficSystem>();
            TrafficNetwork network = traffic != null && !traffic.DemoActive ? traffic.Sim?.Network : null;
            bool networkChanged = network != m_Network;
            if (networkChanged)
            {
                m_Network = network;
                m_Walk = AccessGraphBuilder.Build(network, AccessMode.Walk);
                m_Model.SetGraph(AccessMode.Walk, m_Walk);
                m_Model.SetGraph(AccessMode.Bike, AccessGraphBuilder.Build(network, AccessMode.Bike));
                m_Model.SetGraph(AccessMode.Car, AccessGraphBuilder.Build(network, AccessMode.Car));
            }

            TransitGraph lines = AccessGraphBuilder.Lines(TransportSystem.Of(World)?.Buses);
            ulong print = AccessGraphBuilder.Fingerprint(lines);
            if (networkChanged || print != m_LinesPrint)
            {
                m_LinesPrint = print;
                m_Model.SetGraph(AccessMode.Transit, lines == null ? null : TransitAccess.Build(m_Walk, lines));
            }

            long key = PlacesKey();
            if (key != m_PlacesKey)
            {
                m_PlacesKey = key;
                m_Model.SetOpportunities(Places(EntityManager));
            }
        }

        long PlacesKey()
        {
            uint buildings = 0;
            using (EntityQuery q = EntityManager.CreateEntityQuery(ComponentType.ReadOnly<BuildingRegistry>()))
            {
                if (q.TryGetSingleton(out BuildingRegistry registry))
                {
                    buildings = registry.Version;
                }
            }

            return ((long)buildings << 32) ^ ServiceBuildings.Version(EntityManager);
        }

        /// <summary>
        /// The places people travel to: finished buildings by persistent id (their
        /// jobs; shops where they have shop floors), then open service buildings
        /// by id (their staff as jobs; school, health or leisure by what they do).
        /// </summary>
        public static List<Opportunity> Places(EntityManager em)
        {
            var places = new List<Opportunity>();
            var finished = new EntityQueryDesc
            {
                All = new[] { ComponentType.ReadOnly<Building>(), ComponentType.ReadOnly<PersistentId>() },
                None = new[] { ComponentType.ReadOnly<UnderConstruction>(), ComponentType.ReadOnly<UnderDemolition>() },
            };
            using (EntityQuery query = em.CreateEntityQuery(finished))
            using (NativeArray<Building> buildings = query.ToComponentDataArray<Building>(Allocator.Temp))
            using (NativeArray<PersistentId> ids = query.ToComponentDataArray<PersistentId>(Allocator.Temp))
            {
                var order = new List<int>(buildings.Length);
                for (int i = 0; i < buildings.Length; i++) order.Add(i);
                order.Sort((a, b) => ids[a].Value.CompareTo(ids[b].Value));
                foreach (int i in order)
                {
                    Building b = buildings[i];
                    NeedKinds needs = NeedKinds.None;
                    if (b.Jobs > 0) needs |= NeedKinds.Work;
                    if (b.ShopsArea > 0f) needs |= NeedKinds.Shops;
                    if (needs == NeedKinds.None) continue;
                    float2 c = b.Footprint.Centre;
                    places.Add(new Opportunity { X = c.x, Z = c.y, Jobs = b.Jobs, Needs = needs });
                }
            }

            foreach (ServicePoint p in ServiceBuildings.Points(em))
            {
                ServiceType type = p.Open ? ServiceRegistry.Current.Find(p.TypeKey) : null;
                if (type == null) continue;
                NeedKinds needs = NeedKinds.None;
                if (type.Staff > 0) needs |= NeedKinds.Work;
                if (type.Has(ServiceEffects.School) || type.Has(ServiceEffects.University)) needs |= NeedKinds.School;
                if (type.Has(ServiceEffects.Healthcare)) needs |= NeedKinds.Health;
                if (type.Has(ServiceEffects.Leisure) || type.Has(ServiceEffects.Worship)) needs |= NeedKinds.Leisure;
                places.Add(new Opportunity { X = p.X, Z = p.Z, Jobs = math.max(0, type.Staff), Needs = needs });
            }

            return places;
        }
    }
}
