using OpenSkylines.Core;
using OpenSkylines.Core.Economy;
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

        /// <summary>Road segment of each traffic lane of the running network (Entity.Null for none).</summary>
        Entity[] m_LaneSegment;

        TrafficSim m_WateredSim;
        uint m_WaterRevision;

        /// <summary>The running traffic, or null before any lane network exists.</summary>
        public TrafficSim Sim { get; private set; }

        /// <summary>True while a demo grid runs instead of the player's roads.</summary>
        public bool DemoActive { get; private set; }

        /// <summary>Runs a demo network instead of the roads until <see cref="UseRoads"/>.</summary>
        public void StartDemo(TrafficSim demo)
        {
            Sim = demo;
            DemoActive = true;
        }

        /// <summary>Back to traffic on the player's roads, rebuilt on the next tick.</summary>
        public void UseRoads()
        {
            DemoActive = false;
            Sim = null;
            m_TollCentsBooked = 0;
            m_Lanes = null;
        }

        /// <summary>Movement-clock tick of the last update.</summary>
        public ulong Tick { get; private set; }

        /// <summary>For EconomySession.Services: shipments by truck over the traffic network.</summary>
        public TrafficFreightCarrier Freight { get; private set; }

        /// <summary>For EconomySession.Services: commute times over the traffic network.</summary>
        public TrafficTravelTimes TravelTimes { get; private set; }

        /// <summary>For EconomySession.Services: roads leaving the map.</summary>
        public RoadExternalConnections ExternalConnections { get; private set; }

        protected override void OnCreate()
        {
            RequireForUpdate<SimClock>();
            Freight = new TrafficFreightCarrier(() => Sim, () => Tick);
            TravelTimes = new TrafficTravelTimes(() => Sim);
            ExternalConnections = new RoadExternalConnections(World);
        }

        protected override void OnUpdate()
        {
            Tick = SystemAPI.GetSingleton<SimClock>().Tick;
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
            ApplyWeather();
            Sim?.Step(Tick);
            BookTolls();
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
                Sim.SetWeather(WeatherEffects.TrafficSpeedFactor(now.State), WeatherEffects.TrafficHeadwayFactor(now.State));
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
            if (lanes == m_Lanes && rules.Equals(m_Rules))
            {
                return;
            }

            m_Lanes = lanes;
            m_Rules = rules;
            if (lanes == null)
            {
                Sim = null;
                m_TollCentsBooked = 0;
                return;
            }

            TrafficNetwork network = BuildNetwork(LaneNetworkSystem.Get(EntityManager), rules);
            Sim = Sim == null ? new TrafficSim(network) : TrafficSim.Rebuild(Sim, network);
        }

        /// <summary>The traffic network of a lane network under the ruleset's priority rules; notes each lane's road segment.</summary>
        TrafficNetwork BuildNetwork(LaneNetworkSingleton singleton, TrafficPriorityRules rules)
        {
            TrafficNetworkAdapter.Result built = TrafficNetworkAdapter.Build(singleton.Network, rules.Junction, rules.PedestriansFirstAtCrossings,
                rules.RoundaboutEntriesGiveWay, rules.TurnOnRed);
            m_LaneSegment = LaneSegments(singleton, built);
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

            Freight.WriteState(w, live ? Sim : null);
        }

        /// <summary>
        /// Reads what <see cref="WriteState"/> wrote, at once: builds the lane network from the
        /// loaded roads, puts the traffic back on it, and the freight. Whatever ran before goes.
        /// </summary>
        internal void ReadState(System.IO.BinaryReader r, System.Collections.Generic.List<string> warnings)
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
                    Sim = TrafficSim.ReadState(br, network);
                    m_Lanes = singleton.Network;
                    m_Rules = rules;
                    m_TollCentsBooked = Sim.Stats.TollCents;
                    ApplyStreetWater();
                }
            }

            Freight.ReadState(r, Sim);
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
