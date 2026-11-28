using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.People;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Transit;
using OpenSkylines.Core.Transport;
using OpenSkylines.Simulation.Traffic;
using Unity.Entities;
using Unity.Mathematics;
using AgentMode = OpenSkylines.Core.Traffic.TravelMode;
using PeopleMode = OpenSkylines.Core.People.TravelMode;

namespace OpenSkylines.Simulation.Transport
{
    /// <summary>
    /// The city's taxis (issue #184, docs/TRANSIT.md "Taxis"), once per
    /// movement-clock tick after the traffic and the parking supply: the ranks
    /// are the roads' taxi bays (<see cref="BayUse.Taxi"/>), the fleet is the
    /// ruleset's licences for the population (<see cref="TaxiRules.LicencesFor"/>,
    /// scaled down when only one trip in several is simulated), and each leg
    /// drives on the traffic as a "taxi" (<see cref="TaxiTrafficRoads"/>).
    /// Mode choice (<see cref="TransitDemandSystem"/>) asks the fleet for a
    /// quote and hails a taxi for the trips that choose one; the ends of
    /// their rides go back to the people model as trip outcomes.
    /// Saved by <see cref="TaxiSaveSection"/>.
    /// </summary>
    [UpdateInGroup(typeof(SimulationTickGroup))]
    [UpdateAfter(typeof(TransportSystem))]
    public sealed partial class TaxiSystem : SystemBase
    {
        readonly SortedDictionary<long, TripRequest> m_Trips = new SortedDictionary<long, TripRequest>();
        ParkingSupply m_Supply;
        bool m_Synced;

        public TaxiFleet Fleet { get; } = new TaxiFleet();
        public TaxiTrafficRoads Roads { get; private set; }

        /// <summary>The trip each ride stands for, by ride id (for saves).</summary>
        internal IReadOnlyDictionary<long, TripRequest> Trips => m_Trips;

        protected override void OnCreate()
        {
            RequireForUpdate<SimClock>();
            Roads = new TaxiTrafficRoads(Fleet);
        }

        protected override void OnUpdate()
        {
            ulong tick = SystemAPI.GetSingleton<SimClock>().Tick;
            Fleet.Rules = TransitRules.Current.Taxis;
            SyncRanks();
            Fleet.SetLicences(SimulatedLicences());
            Roads.Follow(TrafficOf(World), tick);
            Roads.Flush(tick);
            Fleet.Update(tick, Roads);
        }

        /// <summary>The licences for today's population, divided by the trip sampling (one taxi per sampled trip it stands for).</summary>
        int SimulatedLicences()
        {
            int residents = SystemAPI.TryGetSingleton(out PopulationStats pop) ? pop.Residents : 0;
            int licences = Fleet.Rules.LicencesFor(residents);
            int every = SystemAPI.TryGetSingleton(out TripExchange exchange) ? math.max(1, exchange.SampleEvery) : 1;
            return licences <= 0 ? 0 : math.max(1, (licences + every - 1) / every);
        }

        /// <summary>The ranks again whenever the parking supply was rebuilt (a road edit, new kerb bays, a loaded game).</summary>
        void SyncRanks()
        {
            ParkingSupply supply = TransportSystem.Of(World)?.Parking.Supply;
            if (m_Synced && ReferenceEquals(supply, m_Supply)) return;
            m_Synced = true;
            m_Supply = supply;
            var ranks = new List<TaxiRank>();
            if (supply != null)
            {
                foreach (ParkingPlace p in supply.Places)
                {
                    if (p.Use == BayUse.Taxi && p.Capacity > 0)
                    {
                        ranks.Add(new TaxiRank { Id = p.Key, X = (float)p.X, Z = (float)p.Z, Bays = p.Capacity });
                    }
                }
            }

            Fleet.SetRanks(ranks);
        }

        /// <summary>The ranks are read again at the next update (a loaded game).</summary>
        internal void Resync() => m_Synced = false;

        /// <summary>Hails a taxi for a trip that chose one.</summary>
        public void Hail(in TripRequest trip, ulong tick)
        {
            long ride = Fleet.Hail(trip.From.Position.x, trip.From.Position.z, trip.To.Position.x, trip.To.Position.z, tick);
            m_Trips[ride] = trip;
        }

        /// <summary>Reports the rides that ended to the people model, and counts those whose taxi never came.</summary>
        public void TakeOutcomes(DynamicBuffer<TripOutcome> inbox, ModeSplit modes)
        {
            foreach (TaxiRideEnd end in Fleet.TakeEnded())
            {
                if (!m_Trips.TryGetValue(end.Ride, out TripRequest t)) continue;
                m_Trips.Remove(end.Ride);
                if (!end.Arrived && modes != null) modes.TaxiGaveUp += math.max(1, (int)t.Weight);
                inbox.Add(new TripOutcome
                {
                    TripId = t.TripId,
                    Household = t.Household,
                    HouseholdId = t.HouseholdId,
                    PersonId = t.PersonId,
                    Purpose = t.Purpose,
                    Mode = PeopleMode.Taxi,
                    TravelSeconds = end.TravelSeconds,
                    Arrived = (byte)(end.Arrived ? 1 : 0),
                    Weight = t.Weight,
                });
            }
        }

        internal void Restore(List<(long ride, TripRequest trip)> trips)
        {
            m_Trips.Clear();
            foreach ((long ride, TripRequest trip) in trips) m_Trips[ride] = trip;
        }

        internal void ClearTrips() => m_Trips.Clear();

        /// <summary>The traffic on the player's roads, or null (none yet, or a demo grid runs).</summary>
        internal static TrafficSim TrafficOf(World world)
        {
            TrafficSystem traffic = world.GetExistingSystemManaged<TrafficSystem>();
            return traffic != null && !traffic.DemoActive ? traffic.Sim : null;
        }

        public static TaxiSystem Of(World world) => world == null || !world.IsCreated ? null : world.GetExistingSystemManaged<TaxiSystem>();
    }

    /// <summary>
    /// Taxis as traffic agents: each leg (to the passenger, to the destination,
    /// back to a rank) is a car trip of role "taxi" on the player's roads, and the
    /// fleet hears when it ended. Follows road edits as the service vehicles do
    /// (<see cref="Services.ServiceTrafficRoads"/>): agents the rebuilt traffic kept
    /// drive on, the others' legs end at once, by estimate.
    /// </summary>
    public sealed class TaxiTrafficRoads : ITaxiRoads
    {
        public const float MaxAccessMetres = 500f;
        const float LaneSpread = 15f;
        const int MaxLaneTries = 4;

        static readonly AgentProfile Profile = new AgentProfile
        {
            Length = 4.6f, MaxSpeed = 16.7f, Accel = 1.5f, Decel = 2.5f, MinGap = 2f, Headway = 1.2f, Role = "taxi",
        };

        readonly TaxiFleet m_Fleet;
        readonly List<int> m_Ended = new List<int>();
        TrafficSim m_Bound;
        LaneLocator m_Locator;

        public TaxiTrafficRoads(TaxiFleet fleet)
        {
            m_Fleet = fleet;
        }

        public TrafficSim Bound => m_Bound;

        public void Follow(TrafficSim sim, ulong tick)
        {
            if (sim == m_Bound) return;
            bool followed = sim != null && m_Bound != null && sim.Predecessor == m_Bound;
            Bind(sim, tick, followed);
        }

        /// <summary>After a loaded game: drives on <paramref name="sim"/>, keeping the agents it still has when <paramref name="sameTraffic"/>.</summary>
        public void Adopt(TrafficSim sim, ulong tick, bool sameTraffic)
        {
            m_Ended.Clear();
            Bind(sim, tick, sim != null && sameTraffic, flush: false);
        }

        void Bind(TrafficSim sim, ulong tick, bool keep, bool flush = true)
        {
            if (flush) Flush(tick);
            if (m_Bound != null) m_Bound.TripEnded -= OnTripEnded;
            System.Predicate<int> kept = null;
            if (keep) kept = a => a >= 0 && a < sim.Agents.Count && !sim.Agents[a].Finished;
            m_Fleet.LoseAgents(kept, tick);
            m_Bound = sim;
            m_Locator = sim == null ? null : new LaneLocator(sim.Network);
            if (sim != null) sim.TripEnded += OnTripEnded;
        }

        void OnTripEnded(TrafficAgent agent)
        {
            if (m_Fleet.TaxiOfAgent(agent.Id) != null) m_Ended.Add(agent.Id);
        }

        public void Flush(ulong tick)
        {
            foreach (int agent in m_Ended) m_Fleet.DriveEnded(agent, tick);
            m_Ended.Clear();
        }

        public int Drive(float fromX, float fromZ, float toX, float toZ, ulong tick)
        {
            if (m_Bound == null || m_Locator == null) return -1;
            var from = new float2(fromX, fromZ);
            var to = new float2(toX, toZ);
            if (!m_Locator.TryNearest(from, AgentMode.Car, MaxAccessMetres, out _, out _, out float nearFrom)
                || !m_Locator.TryNearest(to, AgentMode.Car, MaxAccessMetres, out _, out _, out float nearTo))
            {
                return -1;
            }

            List<(int lane, float along, float away)> starts = m_Locator.Nearby(from, AgentMode.Car, nearFrom + LaneSpread);
            List<(int lane, float along, float away)> ends = m_Locator.Nearby(to, AgentMode.Car, nearTo + LaneSpread);
            for (int a = 0; a < starts.Count && a < MaxLaneTries; a++)
            {
                for (int b = 0; b < ends.Count && b < MaxLaneTries; b++)
                {
                    if (m_Bound.Pathfinder.Find(AgentMode.Car, Profile.MaxSpeed, starts[a].lane, starts[a].along, ends[b].lane, ends[b].along, null, Profile.LaneFilter) == null)
                    {
                        continue;
                    }

                    return m_Bound.AddTrip(AgentMode.Car, starts[a].lane, starts[a].along, ends[b].lane, ends[b].along, tick, Profile);
                }
            }

            return -1;
        }
    }

    /// <summary>
    /// Taxis in saved games: the fleet (<see cref="TaxiFleet.Write"/>: every taxi
    /// with the agent driving it, every ride), the trip each ride stands for,
    /// and whether the agents are on the saved traffic. After the traffic (520)
    /// and the transit runs (530). A save without it had no taxis out.
    /// </summary>
    [SaveSection]
    public sealed class TaxiSaveSection : SaveSection
    {
        public override string Id => "transport.taxis";
        public override int Version => TaxiFleet.SaveVersion;
        public override int Order => 535;

        public override void Write(SaveWriter w)
        {
            World world = w.EntityManager.World;
            TaxiSystem system = TaxiSystem.Of(world);
            w.Out.Write(system != null);
            if (system == null) return;
            TrafficSim current = TaxiSystem.TrafficOf(world);
            w.Out.Write(current != null && system.Roads.Bound == current);
            system.Fleet.Write(w.Out);
            w.Out.Write(system.Trips.Count);
            foreach (KeyValuePair<long, TripRequest> kv in system.Trips)
            {
                TripRequest t = kv.Value;
                w.Out.Write(kv.Key);
                w.Out.Write(t.TripId);
                w.WriteEntity(t.Household);
                w.Out.Write(t.HouseholdId);
                w.Out.Write(t.PersonId);
                w.Out.Write(t.DepartCalendarMs);
                WritePlace(w, t.From);
                WritePlace(w, t.To);
                w.Out.Write((int)t.Purpose);
                w.Out.Write(t.CarAvailable);
                w.Out.Write((int)t.Mode);
                w.Out.Write(t.Weight);
            }
        }

        public override void Read(SaveReader r)
        {
            World world = r.EntityManager.World;
            TaxiSystem system = TaxiSystem.Of(world);
            if (!r.In.ReadBoolean())
            {
                Reset(world, system);
                return;
            }

            bool onTraffic = r.In.ReadBoolean();
            TaxiFleet fleet = system?.Fleet ?? new TaxiFleet();
            fleet.Read(r.In, r.Version);
            int count = r.ReadCount(64, what: "the taxi trips");
            var trips = new List<(long, TripRequest)>(count);
            for (int i = 0; i < count; i++)
            {
                long ride = r.In.ReadInt64();
                trips.Add((ride, new TripRequest
                {
                    TripId = r.In.ReadUInt64(),
                    Household = r.ReadEntity(),
                    HouseholdId = r.In.ReadUInt32(),
                    PersonId = r.In.ReadUInt64(),
                    DepartCalendarMs = r.In.ReadInt64(),
                    From = ReadPlace(r),
                    To = ReadPlace(r),
                    Purpose = (TripPurpose)r.In.ReadInt32(),
                    CarAvailable = r.In.ReadByte(),
                    Mode = (PeopleMode)r.In.ReadInt32(),
                    Weight = r.In.ReadUInt16(),
                }));
            }

            if (system == null) return;
            system.Restore(trips);
            system.Resync();
            TrafficSystem traffic = world.GetExistingSystemManaged<TrafficSystem>();
            system.Roads.Adopt(TaxiSystem.TrafficOf(world), traffic?.Tick ?? 0, onTraffic);
        }

        /// <summary>A save from before taxis: none are out; they take the ranks at the next tick.</summary>
        public override void ReadMissing(SaveReader r) => Reset(r.EntityManager.World, TaxiSystem.Of(r.EntityManager.World));

        static void Reset(World world, TaxiSystem system)
        {
            if (system == null) return;
            system.Fleet.Clear();
            system.ClearTrips();
            system.Resync();
            TrafficSystem traffic = world.GetExistingSystemManaged<TrafficSystem>();
            system.Roads.Adopt(TaxiSystem.TrafficOf(world), traffic?.Tick ?? 0, false);
        }

        static void WritePlace(SaveWriter w, PlaceRef p)
        {
            w.Out.Write((int)p.Kind);
            w.Out.Write(p.Id);
            w.Write(p.Position);
        }

        static PlaceRef ReadPlace(SaveReader r)
        {
            var kind = (PlaceKind)r.In.ReadInt32();
            int id = r.In.ReadInt32();
            return new PlaceRef(kind, id, r.ReadFloat3());
        }
    }
}
