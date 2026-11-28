using OpenSkylines.Core;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Notifications;
using OpenSkylines.Core.Roads.Lanes;
using OpenSkylines.Core.Sky;
using OpenSkylines.Core.Traffic;
using OpenSkylines.Simulation.Roads;
using OpenSkylines.Simulation.Utilities;
using Unity.Entities;

namespace OpenSkylines.Simulation.Traffic
{
    /// <summary>
    /// Runs the traffic engine once per movement-clock tick, after player commands
    /// and the lane network rebuild, before the clocks advance. Holds the one
    /// <see cref="TrafficSim"/> of the world: built from the player's roads (the
    /// roads' <see cref="LaneNetwork"/> through <see cref="TrafficNetworkAdapter"/>)
    /// and rebuilt, keeping every agent, whenever they change; or a demo grid
    /// while one runs. Presentation reads it. Also holds what traffic offers the economy:
    /// <see cref="Freight"/>, <see cref="TravelTimes"/> and <see cref="ExternalConnections"/>,
    /// which it plugs into <see cref="EconomySession.Services"/>. Saved by
    /// <see cref="TrafficSaveSection"/>, which puts the traffic back on a
    /// loaded game's roads as it read the save.
    /// </summary>
    [UpdateInGroup(typeof(SimulationTickGroup))]
    [UpdateAfter(typeof(LaneNetworkSystem))]
    public sealed partial class TrafficSystem : SystemBase
    {
        LaneNetwork m_Lanes;
        TrafficPriorityRules m_Rules;
        uint m_LiftVersion = uint.MaxValue;

        /// <summary>The street lifts the running network was built with (their walkways are part of it).</summary>
        System.Collections.Generic.List<OpenSkylines.Core.Transit.StreetLiftSpan> m_LiftSpans;

        /// <summary>
        /// Whether this world's street lifts differ from those the running network was built with.
        /// <see cref="Transport.StreetLiftEditor.Version"/> is shared by every world in the process (a
        /// game being loaded beside the running one touches it), so it only says when to look: the
        /// network is rebuilt only when this world's own lifts changed, or a load beside it would
        /// rebuild the traffic of a game that never saw an edit and it would no longer replay the same.
        /// </summary>
        bool LiftsChanged()
        {
            if (m_LiftVersion == Transport.StreetLiftEditor.Version)
            {
                return false;
            }

            m_LiftVersion = Transport.StreetLiftEditor.Version;
            return m_LiftSpans == null || !OpenSkylines.Core.Transit.StreetLifts.SameSpans(m_LiftSpans, Transport.StreetLiftEditor.Spans(EntityManager));
        }

        /// <summary>Road segment of each traffic lane of the running network (Entity.Null for none).</summary>
        Entity[] m_LaneSegment;

        /// <summary>Road node of each intersection of the running network (the lane network's junctions, in the same order).</summary>
        Entity[] m_IntersectionNode;

        TrafficSim m_WateredSim;
        uint m_WaterRevision;
        TrafficSim m_SnowedSim;
        uint m_SnowRevision;
        TrafficSim m_WornSim;
        uint m_WearRevision;

        /// <summary>The running traffic, or null before any lane network exists.</summary>
        public TrafficSim Sim { get; private set; }

        /// <summary>True while a demo grid runs instead of the player's roads.</summary>
        public bool DemoActive { get; private set; }

        /// <summary>
        /// Runs a demo network instead of the roads until <see cref="UseRoads"/>. With the
        /// <paramref name="grid"/> it was built from, the demo is saved with its traffic (the grid is
        /// built again on loading), so a machine that loads the game, a multiplayer joiner too, runs
        /// the same demo (#373); without, it is this machine's only and not saved.
        /// </summary>
        public void StartDemo(TrafficSim demo, Core.Traffic.GridNetwork.Options grid = null)
        {
            Sim = demo;
            DemoActive = true;
            DemoGrid = grid;
        }

        /// <summary>The grid the running demo was built from (saved with it), or null.</summary>
        public Core.Traffic.GridNetwork.Options DemoGrid { get; private set; }

        /// <summary>Back to traffic on the player's roads, rebuilt on the next tick.</summary>
        public void UseRoads()
        {
            DemoGrid = null;
            DemoActive = false;
            Sim = null;
            m_TollCentsBooked = 0;
            m_Lanes = null;
        }

        /// <summary>Movement-clock tick of the last update.</summary>
        public ulong Tick { get; private set; }

        EntityQuery m_ClockQuery;

        /// <summary>The clock as it is now, for delivery windows: its tick, the calendar time and the calendar's pace.</summary>
        (ulong tick, long calendarMs, int msPerTick) CalendarNow()
        {
            if (m_ClockQuery.IsEmptyIgnoreFilter)
            {
                return (0, 0, 0);
            }

            SimClock clock = m_ClockQuery.GetSingleton<SimClock>();
            return (clock.Tick, clock.CalendarMs, clock.CalendarMsPerTick);
        }

        /// <summary>The delivery window of the district a place is in (none outside districts, or with no map).</summary>
        static Core.Transport.DeliveryWindow DeliveryWindowAt(MapPoint at)
        {
            if (!Core.Terrain.MapSession.HasMap)
            {
                return Core.Transport.DeliveryWindow.AnyTime;
            }

            Core.Terrain.TerrainMap map = Core.Terrain.MapSession.Current;
            byte district = Core.Terrain.Layers.DistrictLayer.At(map, new Unity.Mathematics.float2(at.X, at.Z));
            return map.Districts.LorryWindowOf(district);
        }

        /// <summary>For EconomySession.Services: shipments by truck over the traffic network.</summary>
        public TrafficFreightCarrier Freight { get; private set; }

        /// <summary>For EconomySession.Services: commute times over the traffic network.</summary>
        public TrafficTravelTimes TravelTimes { get; private set; }

        /// <summary>For EconomySession.Services: roads leaving the map.</summary>
        public RoadExternalConnections ExternalConnections { get; private set; }

        protected override void OnCreate()
        {
            RequireForUpdate<SimClock>();
            Freight = new TrafficFreightCarrier(() => Sim, () => Tick)
            {
                // Delivery windows (issue #182): the district's, by the calendar of the clock.
                WindowAt = DeliveryWindowAt,
                Calendar = CalendarNow,
            };
            m_ClockQuery = GetEntityQuery(typeof(SimClock));
            TravelTimes = new TrafficTravelTimes(() => Sim)
            {
                // Commutes by public transport too (issue #179): the route graph of the lines in play.
                TransitSeconds = (from, to) => World.GetExistingSystemManaged<OpenSkylines.Simulation.Transport.TransitDemandSystem>()?.CommuteTransitSeconds(from, to) ?? -1,
            };
            ExternalConnections = new RoadExternalConnections(World);

            // Cargo ships (issue #216) sail inside the map from where the port's sea lane leaves it (#223).
            Freight.SeaMetres = SeaLaneMetres;
        }

        /// <summary>
        /// Metres from where a sea link's lane leaves the map to its port's quay:
        /// the container feeder's route on the water network (#214), else 1.3
        /// times the straight line; 0 when the connections do not say.
        /// </summary>
        long SeaLaneMetres(ExternalLinkView link, OpenSkylines.Core.Transit.CargoPort port)
        {
            foreach (SeaLinkInfo sea in ExternalConnections.SeaLinks)
            {
                if (sea.Id != link.Id) continue;
                long sailed = OpenSkylines.Simulation.Shipping.ShippingSession.CargoLaneMetres(EntityManager,
                    new System.Numerics.Vector2(sea.Exit.X, sea.Exit.Z), new System.Numerics.Vector2(port.Quay.X, port.Quay.Z));
                return sailed > 0 ? sailed : OpenSkylines.Core.Transit.SeaFreight.LaneMetres(sea.Exit, port.Quay);
            }

            return 0;
        }

        protected override void OnUpdate()
        {
            SimClock clock = SystemAPI.GetSingleton<SimClock>();
            Tick = clock.Tick;
            PlugIntoEconomy();
            if (!DemoActive)
            {
                FollowRoads();
            }
            else
            {
                m_LaneSegment = null;
            }

            ApplyStreetWater();
            ApplyRoadSnow();
            ApplyRoadWear();
            ApplyTerritory(); // TrafficSystem.Territory.cs
            ApplyWeather();
            if (Sim != null)
            {
                Sim.SignalPreemptionEnabled = TrafficPriorityRules.Current.EmergencyPreemption; // issue #157
                Sim.TransitSignalPriorityEnabled = TrafficPriorityRules.Current.TransitSignalPriority; // #430
                Sim.TramPriorityEnabled = TrafficPriorityRules.Current.TramPriority;
            }

            PrepareIncidents(clock); // crashes and flood stalls on the player's roads (TrafficSystem.Incidents.cs, #580)
            Sim?.Step(Tick);
            TakeIncidentCasualties(clock);
            BookTolls();
            ReportGridlocks(clock.CalendarMs);
        }

        /// <summary>Movement-clock ticks between two reports of gridlock removals on the timeline (five minutes).</summary>
        const ulong GridlockReportTicks = 5UL * 60 * SimConstants.TicksPerSecond;

        readonly System.Collections.Generic.Dictionary<long, (int takenOff, int givenUp, ulong since)> m_GridlocksReported =
            new System.Collections.Generic.Dictionary<long, (int takenOff, int givenUp, ulong since)>();

        GridlockLog m_ReportedLog;

        /// <summary>
        /// One timeline entry every <see cref="GridlockReportTicks"/> at most, for all the vehicles
        /// taken off in gridlocks since the last: how many, at how many places, and the camera
        /// goes to the worst. Output only: it reads the log and never changes the traffic.
        /// </summary>
        void ReportGridlocks(long calendarMs)
        {
            if (Sim == null || DemoActive)
            {
                return;
            }

            GridlockLog log = Sim.Gridlocks;
            if (log != m_ReportedLog)
            {
                // A new game or a loaded one: what its log holds already is not news.
                m_ReportedLog = log;
                log.MarkReported(m_GridlocksReported);
                return;
            }

            if (Tick % GridlockReportTicks != 0)
            {
                return;
            }

            GridlockReport report = log.Report(m_GridlocksReported);
            if (report.TakenOff == 0)
            {
                return;
            }

            string title = Translations.N(report.TakenOff, "Gridlock: {0} vehicle taken off the road", "Gridlock: {0} vehicles taken off the road", report.TakenOff);
            string where = report.Places == 1
                ? Translations.T("All at the junction shown.")
                : Translations.T("At {0} places; {1} at the junction shown.", report.Places, report.AtWorst);
            string after = report.GivenUp == 0
                ? Translations.T("They will try again in a few minutes.")
                : Translations.T("Trips given up after too many tries: {0}. The others will try again in a few minutes.", report.GivenUp);
            NotificationFeed.Post(calendarMs, NotificationArea.Transport, Importance.Warning, title, where + " " + after,
                new Unity.Mathematics.float3(report.Worst.X, report.Worst.Y, report.Worst.Z), "transport");
        }

        long m_TollCentsBooked;

        // Tolls collected at the city's barriers and gantries go to the municipal budget as a fee.
        void BookTolls()
        {
            if (Sim == null || DemoActive)
            {
                return;
            }

            long collected = Sim.Stats.TollCents;
            if (collected < m_TollCentsBooked)
            {
                m_TollCentsBooked = 0; // a new simulation
            }

            long due = collected - m_TollCentsBooked;
            if (due > 0)
            {
                EconomySession.Current?.Budget?.Receive("fee:tolls", due);
                m_TollCentsBooked = collected;
            }
        }

        /// <summary>
        /// Puts the water the storm drains left on each street (<see cref="StreetWater"/>)
        /// on its lanes, whenever it changed or the network was rebuilt. Lanes
        /// slow down or close; agents find out at the next junction.
        /// </summary>
        void ApplyStreetWater()
        {
            if (Sim == null || m_LaneSegment == null || (Sim == m_WateredSim && StreetWater.Revision == m_WaterRevision))
            {
                return;
            }

            m_WateredSim = Sim;
            m_WaterRevision = StreetWater.Revision;
            TrafficNetwork network = Sim.Network;
            for (int lane = 0; lane < m_LaneSegment.Length && lane < network.Lanes.Count; lane++)
            {
                network.SetWater(lane, StreetWater.DepthMmOf(m_LaneSegment[lane]));
            }

            // Junctions flood too: every turn through one wades through its water.
            for (int j = 0; m_IntersectionNode != null && j < m_IntersectionNode.Length && j < network.Intersections.Count; j++)
            {
                network.SetJunctionWater(j, StreetWater.JunctionDepthMmOf(m_IntersectionNode[j]));
            }
        }

        /// <summary>
        /// Puts the snow and ice on each road (<see cref="RoadSnowSession"/>) on its
        /// lanes, whenever it changed or the network was rebuilt: road users slow
        /// down on snowy lanes, more than the city-wide weather factor. Volcanic
        /// ash lying on a road (issue #580, <see cref="Disasters.VolcanoSession.AshSpeedLossPermilleOf"/>)
        /// slows it the same way: the larger of the two counts.
        /// </summary>
        void ApplyRoadSnow()
        {
            // After a load the ash on the roads is worked out again by the eruptions' step, which runs after
            // this one: have it now, or the first tick after a snapshot runs ash-free (SnapshotDeterminismTests).
            Disasters.VolcanoSession.RefreshAshRoads(EntityManager);
            if (Sim == null || m_LaneSegment == null
                || (Sim == m_SnowedSim && RoadSnowSession.Revision == m_SnowRevision && Disasters.VolcanoSession.AshRoadsRevision == m_AshRevision))
            {
                return;
            }

            m_SnowedSim = Sim;
            m_SnowRevision = RoadSnowSession.Revision;
            m_AshRevision = Disasters.VolcanoSession.AshRoadsRevision;
            TrafficNetwork network = Sim.Network;
            for (int lane = 0; lane < m_LaneSegment.Length && lane < network.Lanes.Count; lane++)
            {
                Entity segment = m_LaneSegment[lane];
                network.SetSnowLoss(lane, System.Math.Max(RoadSnowSession.SpeedLossPermilleOf(segment), Disasters.VolcanoSession.AshSpeedLossPermilleOf(segment)));
            }
        }

        uint m_AshRevision;

        /// <summary>
        /// Puts the wear of each road (<see cref="RoadWearSession"/>) on its lanes,
        /// whenever it changed or the network was rebuilt: road users slow down on
        /// worn roads (potholes, ruts).
        /// </summary>
        void ApplyRoadWear()
        {
            if (Sim == null || m_LaneSegment == null || (Sim == m_WornSim && RoadWearSession.Revision == m_WearRevision))
            {
                return;
            }

            m_WornSim = Sim;
            m_WearRevision = RoadWearSession.Revision;
            TrafficNetwork network = Sim.Network;
            for (int lane = 0; lane < m_LaneSegment.Length && lane < network.Lanes.Count; lane++)
            {
                network.SetWearLoss(lane, RoadWearSession.SpeedLossPermilleOf(m_LaneSegment[lane]));
            }
        }

        /// <summary>
        /// Adds the road vehicles on each road segment's lanes now, light (cars,
        /// vans, bikes) to <paramref name="light"/> and heavy (lorries, buses) to
        /// <paramref name="heavy"/>, for the wear they put on the road. People on foot and trains are left out.
        /// </summary>
        public void CountRoadVehiclesBySegment(System.Collections.Generic.Dictionary<Entity, int> light, System.Collections.Generic.Dictionary<Entity, int> heavy)
        {
            if (Sim == null || DemoActive || m_LaneSegment == null)
            {
                return;
            }

            int lanes = System.Math.Min(m_LaneSegment.Length, Sim.Network.Lanes.Count);
            for (int lane = 0; lane < lanes; lane++)
            {
                Entity segment = m_LaneSegment[lane];
                System.Collections.Generic.IReadOnlyList<int> queue = Sim.QueueOf(lane);
                if (segment == Entity.Null || queue.Count == 0)
                {
                    continue;
                }

                for (int q = 0; q < queue.Count; q++)
                {
                    TrafficAgent agent = Sim.Agents[queue[q]];
                    if (agent == null || (agent.Mode != TravelMode.Car && agent.Mode != TravelMode.Bus && agent.Mode != TravelMode.Bike))
                    {
                        continue;
                    }

                    System.Collections.Generic.Dictionary<Entity, int> into = agent.Profile.IsHeavy(agent.Mode) ? heavy : light;
                    into.TryGetValue(segment, out int before);
                    into[segment] = before + 1;
                }
            }
        }

        /// <summary>Adds the trains and the trams on each segment's lanes now to <paramref name="trains"/> and <paramref name="trams"/> (for the noise they make, issue #110).</summary>
        public void CountRailVehiclesBySegment(System.Collections.Generic.Dictionary<Entity, int> trains, System.Collections.Generic.Dictionary<Entity, int> trams)
        {
            if (Sim == null || DemoActive || m_LaneSegment == null)
            {
                return;
            }

            int lanes = System.Math.Min(m_LaneSegment.Length, Sim.Network.Lanes.Count);
            for (int lane = 0; lane < lanes; lane++)
            {
                Entity segment = m_LaneSegment[lane];
                System.Collections.Generic.IReadOnlyList<int> queue = Sim.QueueOf(lane);
                if (segment == Entity.Null || queue.Count == 0)
                {
                    continue;
                }

                for (int q = 0; q < queue.Count; q++)
                {
                    TrafficAgent agent = Sim.Agents[queue[q]];
                    System.Collections.Generic.Dictionary<Entity, int> into =
                        agent == null ? null : agent.Mode == TravelMode.Train ? trains : agent.Mode == TravelMode.Tram ? trams : null;
                    if (into == null)
                    {
                        continue;
                    }

                    into.TryGetValue(segment, out int before);
                    into[segment] = before + 1;
                }
            }
        }

        /// <summary>Adds the road users on each road segment's lanes now to <paramref name="into"/> (for the snow they pack).</summary>
        public void CountUsersBySegment(System.Collections.Generic.Dictionary<Entity, int> into)
        {
            if (Sim == null || DemoActive || m_LaneSegment == null)
            {
                return;
            }

            int lanes = System.Math.Min(m_LaneSegment.Length, Sim.Network.Lanes.Count);
            for (int lane = 0; lane < lanes; lane++)
            {
                Entity segment = m_LaneSegment[lane];
                int users = Sim.QueueOf(lane).Count;
                if (segment == Entity.Null || users == 0)
                {
                    continue;
                }

                into.TryGetValue(segment, out int before);
                into[segment] = before + users;
            }
        }

        /// <summary>
        /// Slows road users and lengthens drivers' gaps for the weather. Read once a
        /// tick from the simulated weather (the <see cref="WeatherNow"/> singleton,
        /// which is saved and changed only by the weather system and commands), never
        /// from what the sky shows, so every machine and every replay drives alike.
        /// Dry roads when there is no weather yet.
        /// </summary>
        void ApplyWeather()
        {
            if (Sim == null)
            {
                return;
            }

            if (SystemAPI.TryGetSingleton(out WeatherNow now))
            {
                // Lying snow and ice are on each road's lanes instead (ApplyRoadSnow).
                Sim.SetWeather(WeatherEffects.TrafficSpeedFactor(now.State, snowPerRoad: true), WeatherEffects.TrafficHeadwayFactor(now.State, snowPerRoad: true));
            }
            else
            {
                Sim.SetWeather(1f, 1f);
            }
        }

        /// <summary>Whether the traffic is on the current roads' lanes (false for a frame or so after a road change, and with the demo network).</summary>
        public bool FollowsRoads => Sim != null && !DemoActive && m_Lanes != null && m_Lanes == LaneNetworkSystem.Get(EntityManager)?.Network;

        // The lane network is replaced (never edited) after each road change, so a new reference means new roads.
        // Who goes first is built into the traffic network, so a change of those rules rebuilds it too.
        void FollowRoads()
        {
            LaneNetwork lanes = LaneNetworkSystem.Get(EntityManager)?.Network;
            TrafficPriorityRules rules = TrafficPriorityRules.Current;
            if (lanes == m_Lanes && rules.Equals(m_Rules) && !LiftsChanged())
            {
                return;
            }

            m_Lanes = lanes;
            m_Rules = rules;
            m_LiftVersion = Transport.StreetLiftEditor.Version;
            if (lanes == null)
            {
                Sim = null;
                m_TollCentsBooked = 0;
                return;
            }

            TrafficNetwork network = BuildNetwork(LaneNetworkSystem.Get(EntityManager), rules);
            if (Sim == null)
            {
                Sim = new TrafficSim(network);
                return;
            }

            Sim = TrafficSim.Rebuild(Sim, network);

            // After a road edit the freight carrier follows its vehicles onto the new traffic now, not at the next
            // hour: vans and lorries arriving meanwhile stand at the kerb, use their bays and keep delivery windows (#540).
            Freight?.FollowTraffic();
        }

        /// <summary>The traffic network of a lane network under the ruleset's priority rules; notes each lane's road segment.</summary>
        TrafficNetwork BuildNetwork(LaneNetworkSingleton singleton, TrafficPriorityRules rules)
        {
            System.Collections.Generic.List<OpenSkylines.Core.Transit.StreetLiftSpan> lifts = Transport.StreetLiftEditor.Spans(EntityManager);
            TrafficNetworkAdapter.Result built = TrafficNetworkAdapter.Build(singleton.Network, rules.Junction, rules.PedestriansFirstAtCrossings,
                rules.RoundaboutEntriesGiveWay, rules.TurnOnRed, lifts);
            m_LiftVersion = Transport.StreetLiftEditor.Version;
            m_LiftSpans = lifts;
            m_LaneSegment = LaneSegments(singleton, built);
            m_IntersectionNode = singleton?.Nodes;
            return built.Network;
        }

        // ---------------------------------------------------------------- saved games

        /// <summary>
        /// Writes the traffic for a save (see <see cref="TrafficSaveSection"/>): the tick, the
        /// traffic on the player's roads (a demo grid is not saved) and the freight on it.
        /// </summary>
        internal void WriteState(System.IO.BinaryWriter w)
        {
            w.Write(Tick);
            bool live = Sim != null && !DemoActive;
            w.Write(live);
            if (live)
            {
                using var block = new System.IO.MemoryStream();
                using (var bw = new System.IO.BinaryWriter(block, System.Text.Encoding.UTF8, leaveOpen: true))
                {
                    Sim.WriteState(bw);
                }

                byte[] bytes = block.ToArray();
                w.Write(bytes.Length);
                w.Write(bytes);
            }

            // Version 11 (#373): a demo grid that can be built again (started by its command), with its traffic.
            bool demo = Sim != null && DemoActive && DemoGrid != null;
            w.Write(demo);
            if (demo)
            {
                WriteGrid(w, DemoGrid);
                using var block = new System.IO.MemoryStream();
                using (var bw = new System.IO.BinaryWriter(block, System.Text.Encoding.UTF8, leaveOpen: true))
                {
                    Sim.WriteState(bw);
                }

                byte[] bytes = block.ToArray();
                w.Write(bytes.Length);
                w.Write(bytes);
            }

            Freight.WriteState(w, live || demo ? Sim : null);
        }

        static void WriteGrid(System.IO.BinaryWriter w, Core.Traffic.GridNetwork.Options g)
        {
            w.Write(g.Columns);
            w.Write(g.Rows);
            w.Write(g.BlockSize);
            w.Write(g.JunctionRadius);
            w.Write(g.LaneOffset);
            w.Write(g.SidewalkOffset);
            w.Write(g.SpeedLimit);
            w.Write(g.DriveOnRight);
            w.Write((byte)g.FourWayControl);
            w.Write((byte)g.ThreeWayControl);
            w.Write((byte)g.Priority);
            w.Write(g.PedestriansFirstAtCrossings);
            w.Write(g.Origin.x);
            w.Write(g.Origin.y);
            w.Write(g.Origin.z);
        }

        static Core.Traffic.GridNetwork.Options ReadGrid(System.IO.BinaryReader r)
        {
            var g = new Core.Traffic.GridNetwork.Options
            {
                Columns = r.ReadInt32(),
                Rows = r.ReadInt32(),
                BlockSize = r.ReadSingle(),
                JunctionRadius = r.ReadSingle(),
                LaneOffset = r.ReadSingle(),
                SidewalkOffset = r.ReadSingle(),
                SpeedLimit = r.ReadSingle(),
                DriveOnRight = r.ReadBoolean(),
                FourWayControl = (Core.Traffic.IntersectionControl)r.ReadByte(),
                ThreeWayControl = (Core.Traffic.IntersectionControl)r.ReadByte(),
                Priority = (Core.Traffic.PriorityRule)r.ReadByte(),
                PedestriansFirstAtCrossings = r.ReadBoolean(),
                Origin = new Unity.Mathematics.float3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle()),
            };

            // As the demo command bounds it: a save naming a huge grid builds a small one.
            g.Columns = Unity.Mathematics.math.clamp(g.Columns, 2, 12);
            g.Rows = Unity.Mathematics.math.clamp(g.Rows, 2, 12);
            return g;
        }

        /// <summary>
        /// Reads what <see cref="WriteState"/> wrote, at once: builds the lane network from the
        /// loaded roads, puts the traffic back on it, and the freight. Whatever ran before goes.
        /// </summary>
        internal void ReadState(System.IO.BinaryReader r, System.Collections.Generic.List<string> warnings, int version = TrafficSim.StateVersion)
        {
            ulong tick = r.ReadUInt64();
            UseRoads();
            Tick = tick;
            byte[] saved = r.ReadBoolean() ? r.ReadBytes(r.ReadInt32()) : null;
            if (saved != null)
            {
                using EntityQuery roads = EntityManager.CreateEntityQuery(typeof(OpenSkylines.Core.Roads.RoadNetwork));
                if (roads.IsEmpty)
                {
                    warnings.Add("The traffic of the save was left out: the city has no roads.");
                }
                else
                {
                    // The lanes as they will be after the first tick, built now, so the traffic goes on from the saved one.
                    LaneNetworkSingleton singleton = LaneNetworkSystem.Rebuild(EntityManager);
                    TrafficPriorityRules rules = TrafficPriorityRules.Current;
                    TrafficNetwork network = BuildNetwork(singleton, rules);
                    using var block = new System.IO.MemoryStream(saved);
                    using var br = new System.IO.BinaryReader(block, System.Text.Encoding.UTF8);
                    Sim = TrafficSim.ReadState(br, network, version);
                    m_Lanes = singleton.Network;
                    m_Rules = rules;
                    m_TollCentsBooked = Sim.Stats.TollCents;
                    ApplyStreetWater();
                    ApplyRoadSnow();
                    ApplyRoadWear();
                    ApplyTerritory();
                }
            }

            // Version 11: the demo grid, built again from its options, with its traffic (it replaces any other).
            if (version >= 11 && r.ReadBoolean())
            {
                Core.Traffic.GridNetwork.Options grid = ReadGrid(r);
                int length = r.ReadInt32();
                if (length < 0 || length > r.BaseStream.Length - r.BaseStream.Position)
                {
                    throw new System.IO.InvalidDataException("The saved demo traffic is damaged.");
                }

                byte[] bytes = r.ReadBytes(length);
                using var block = new System.IO.MemoryStream(bytes);
                using var br = new System.IO.BinaryReader(block, System.Text.Encoding.UTF8);
                StartDemo(TrafficSim.ReadState(br, Core.Traffic.GridNetwork.Build(grid), version), grid);
            }

            Freight.ReadState(r, Sim, version);
        }

        static Entity[] LaneSegments(LaneNetworkSingleton singleton, TrafficNetworkAdapter.Result built)
        {
            var result = new Entity[built.Network.Lanes.Count];
            int[] starts = singleton?.Network?.SegmentLaneStart;
            if (starts == null || singleton.Segments == null)
            {
                return result;
            }

            for (int s = 0; s < singleton.Segments.Length && s + 1 < starts.Length; s++)
            {
                for (int roadLane = starts[s]; roadLane < starts[s + 1]; roadLane++)
                {
                    int lane = built.TrafficLane[roadLane];
                    if (lane >= 0)
                    {
                        result[lane] = singleton.Segments[s];
                    }
                }
            }

            return result;
        }

        // The economy forgets its services on every new game, so check each tick (three reference compares).
        void PlugIntoEconomy()
        {
            EconomyServices services = EconomySession.Services;
            if (services.Freight != Freight)
            {
                services.Freight = Freight;
            }

            if (services.Travel != TravelTimes)
            {
                services.Travel = TravelTimes;
            }

            if (services.Connections != ExternalConnections)
            {
                services.Connections = ExternalConnections;
            }
        }

        /// <summary>The traffic of a world, or null when the world has no traffic system or no network yet.</summary>
        public static TrafficSim Of(World world) => world?.GetExistingSystemManaged<TrafficSystem>()?.Sim;
    }
}
