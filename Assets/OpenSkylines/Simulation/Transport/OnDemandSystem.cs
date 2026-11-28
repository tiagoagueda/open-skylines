using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Assets;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.People;
using OpenSkylines.Core.Politics.Policies;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Terrain.Layers;
using OpenSkylines.Core.Transit;
using OpenSkylines.Core.Transport;
using OpenSkylines.Simulation.Assets;
using OpenSkylines.Simulation.Traffic;
using AgentMode = OpenSkylines.Core.Traffic.TravelMode;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Transport
{
    /// <summary>
    /// On-demand mobility (issues #422 to #424, docs/TRANSIT.md "On-demand
    /// mobility"), once per movement-clock tick after the transport: the
    /// services of the <c>mobility</c> catalogue (<see cref="MobilityCatalog"/>)
    /// under the ruleset's <c>transit.on_demand</c> and the policies in force
    /// (<see cref="PolicyEffects.OnDemandAt"/>), the car sharing stations
    /// (placed assets that are some scheme's station), the hour's surge and
    /// drivers, rentals ending, and the levies and licences to the budget.
    /// Mode choice (<see cref="TransitDemandSystem"/>) asks it for quotes and
    /// books the trips that choose a ride or a shared car. It also sets what the
    /// rest of the game reads: whether self-driving line vehicles may run
    /// (<see cref="AutonomousPolicy"/>) and where shared cars are near homes
    /// (<see cref="CarShareOwnership"/>). Saved by <see cref="OnDemandSaveSection"/>.
    /// </summary>
    [UpdateInGroup(typeof(SimulationTickGroup))]
    [UpdateAfter(typeof(TransportSystem))]
    public sealed partial class OnDemandSystem : SystemBase
    {
        /// <summary>Budget line of the ride-hailing levies and car sharing licences.</summary>
        public const string IncomeLine = "fee:on_demand_mobility";

        uint m_SyncedVersion;
        bool m_Synced;
        int m_TypesSeen = -1;

        public OnDemandMobility Mobility { get; } = new OnDemandMobility();

        /// <summary>The rules (the ruleset's) and the city-wide policy as of this tick.</summary>
        public OnDemandRules Rules => TransitRules.Current.OnDemand;
        public OnDemandPolicy City { get; private set; }

        protected override void OnCreate()
        {
            RequireForUpdate<SimClock>();
            CarShareOwnership.Covered = null;
        }

        protected override void OnDestroy()
        {
            CarShareOwnership.Covered = null;
        }

        protected override void OnUpdate()
        {
            SimClock clock = SystemAPI.GetSingleton<SimClock>();
            int residents = SystemAPI.TryGetSingleton(out PopulationStats pop) ? pop.Residents : 0;
            IReadOnlyList<MobilityServiceType> types = MobilityCatalog.Types;
            City = PolicyAt(0);
            AutonomousPolicy.CityPermit = City.Autonomous;
            SyncStations(types);
            bool zone = PolicySession.Book != null && PolicySession.Catalog != null && PolicyEffects.AnyCarShareZone(PolicySession.Book, PolicySession.Catalog);
            // Pick-up zones (#422: taxi ranks, stations' and airports' forecourts) and the public chargers (#424), before the hour's sums.
            SyncPickupZones();
            Mobility.Update(clock.CalendarMs, residents, types, City, zone);
            MunicipalBudget budget = EconomySession.Current?.Budget;
            long income = Mobility.TakeIncome();
            budget?.Receive(IncomeLine, income);
            AccidentsTotal += Mobility.TakeAccidents();


            // The booked rides and rentals go on the traffic as cars (#422, #424).
            Roads.Follow(TaxiSystem.TrafficOf(World));
            foreach (OnDemandDrive d in Mobility.TakeDrives())
            {
                if (!d.Shared) Roads.Drive(d.StartX, d.StartZ, d.FromX, d.FromZ, clock.Tick); // empty, to the passenger
                Roads.Drive(d.FromX, d.FromZ, d.ToX, d.ToZ, clock.Tick);
            }

            CarShareOwnership.ForgoPermille = Rules.CarShareForgoPermille;
            CarShareOwnership.Covered = (x, z) => Mobility.CarShareNear(x, z, InZone(x, z), types);
        }

        /// <summary>The placed asset of the base game's car sharing stations (#424), for the kerb-bay tool.</summary>
        public const string CarShareStationAsset = "core.europe-transit/car-share-station";

        /// <summary>Collisions of on-demand cars since this session started (issue #423; the totals per service are saved in its stats).</summary>
        public long AccidentsTotal { get; private set; }

        /// <summary>Booked rides and rentals as cars on the traffic.</summary>
        public OnDemandTrafficRoads Roads { get; } = new OnDemandTrafficRoads();

        ParkingSupply m_ZonesSupply;
        bool m_ZonesSynced;
        int m_ZoneAirports = -1;
        readonly List<Core.Economy.AirportSite> m_Airports = new List<Core.Economy.AirportSite>();

        void SyncPickupZones()
        {
            ParkingSupply supply = TransportSystem.Of(World)?.Parking.Supply;
            m_Airports.Clear();
            PortSession.Sites.GetAirports(m_Airports);
            if (m_ZonesSynced && ReferenceEquals(supply, m_ZonesSupply) && m_Airports.Count == m_ZoneAirports) return;
            m_ZonesSynced = true;
            m_ZonesSupply = supply;
            m_ZoneAirports = m_Airports.Count;
            // Electric free-floating cars charge at the public kerb chargers (#424).
            Mobility.PublicChargePoints = supply != null ? supply.BaysFor(Core.Transport.BayUse.EvCharging) : 0;
            var zones = new List<(float x, float z)>();
            // The airports' forecourts (#422): where their terminals stand.
            foreach (Core.Economy.AirportSite a in m_Airports) zones.Add((a.Position.X, a.Position.Z));
            if (supply != null)
            {
                foreach (Core.Transport.ParkingPlace p in supply.Places)
                {
                    if (p.Use == Core.Transport.BayUse.Taxi && p.Capacity > 0) zones.Add(((float)p.X, (float)p.Z));
                }
            }

            foreach ((Entity _, TransportFacility f) in TransportEditor.Facilities(EntityManager))
            {
                Core.Transport.TransportFacilityType type = Core.Transport.TransportCatalog.Type(f.Type.ToString());
                if (type != null && (type.Kind == Core.Transport.TransportFacilityKind.RailStation || type.Kind == Core.Transport.TransportFacilityKind.CoachTerminal))
                {
                    zones.Add((f.Position.x, f.Position.z));
                }
            }

            Mobility.SetPickupZones(zones);
        }

        /// <summary>
        /// The charging load of the electric shared cars at their stations (#424), for the
        /// power network: each station's position and average watts (<see cref="OnDemandMobility.StationCharging"/>).
        /// Empty without the system.
        /// </summary>
        public static List<(float3 at, long watts, int tag)> ChargingLoads(World world)
        {
            var loads = new List<(float3, long, int)>();
            OnDemandSystem system = Of(world);
            if (system == null) return loads;
            foreach ((long station, float x, float z, long watts) in system.Mobility.StationCharging(MobilityCatalog.Types))
            {
                loads.Add((new float3(x, 0f, z), watts, (int)(station & int.MaxValue)));
            }

            return loads;
        }

        /// <summary>The district at a point, 0 for none (or no map).</summary>
        public static byte DistrictAt(float x, float z) => MapSession.HasMap ? DistrictLayer.At(MapSession.Current, new float2(x, z)) : (byte)0;

        /// <summary>The rules on-demand mobility keeps to in a district (0: city-wide).</summary>
        public OnDemandPolicy PolicyAt(byte district) => PolicyEffects.OnDemandAt(PolicySession.Book, PolicySession.Catalog, district, Rules);

        /// <summary>Whether a point is in a free-floating car sharing zone.</summary>
        public static bool InZone(float x, float z)
        {
            byte d = DistrictAt(x, z);
            return d != 0 && PolicySession.Book != null && PolicySession.Catalog != null && PolicyEffects.CarShareZone(PolicySession.Book, PolicySession.Catalog, d);
        }

        /// <summary>The stations again whenever a placed asset came or went (and after a load, or when the types change).</summary>
        void SyncStations(IReadOnlyList<MobilityServiceType> types)
        {
            uint version = PlacedAssets.Version(EntityManager);
            if (m_Synced && version == m_SyncedVersion && types.Count == m_TypesSeen) return;
            m_Synced = true;
            m_SyncedVersion = version;
            m_TypesSeen = types.Count;
            var byKey = new Dictionary<uint, MobilityServiceType>();
            foreach (MobilityServiceType t in types)
            {
                if (t.Kind == MobilityKind.CarShare && t.StationAsset != null)
                {
                    uint key = AssetCatalog.KeyOf(t.StationAsset);
                    if (!byKey.ContainsKey(key)) byKey[key] = t;
                }
            }

            var sites = new List<CarShareSite>();
            if (byKey.Count > 0)
            {
                foreach (PlacedAsset a in PlacedAssets.All(EntityManager))
                {
                    if (byKey.TryGetValue(a.AssetKey, out MobilityServiceType t))
                    {
                        sites.Add(new CarShareSite { Id = a.Id, TypeId = t.Id, X = a.Position.x, Z = a.Position.y, Bays = math.max(1, t.StationBays) });
                    }
                }
            }

            Mobility.SetStations(sites);
        }

        /// <summary>The stations and pick-up zones are read again at the next update (a loaded game).</summary>
        internal void Resync()
        {
            m_Synced = false;
            m_ZonesSynced = false;
        }

        public static OnDemandSystem Of(World world) => world == null || !world.IsCreated ? null : world.GetExistingSystemManaged<OnDemandSystem>();
    }

    /// <summary>
    /// Ride-hailing cars and shared cars as traffic agents (issues #422, #424): each
    /// booked ride drives empty to its passenger and then to the destination, each
    /// rental from the car to the destination, as car trips on the player's roads.
    /// They are not followed back (the booking already counted the trip): they load
    /// the streets as the cars do, and the traffic keeps and saves them as it does
    /// every agent. Where the traffic has no route the drive is left out.
    /// </summary>
    public sealed class OnDemandTrafficRoads
    {
        public const float MaxAccessMetres = 500f;
        const float LaneSpread = 15f;
        const int MaxLaneTries = 4;

        static readonly AgentProfile Profile = new AgentProfile
        {
            Length = 4.6f, MaxSpeed = 16.7f, Accel = 1.6f, Decel = 2.5f, MinGap = 2f, Headway = 1.2f, Role = "car",
        };

        TrafficSim m_Bound;
        LaneLocator m_Locator;

        /// <summary>Cars put on the traffic since the session started.</summary>
        public long Driven { get; private set; }

        public void Follow(TrafficSim sim)
        {
            if (sim == m_Bound) return;
            m_Bound = sim;
            m_Locator = sim == null ? null : new LaneLocator(sim.Network);
        }

        /// <summary>Puts one car trip on the traffic; false when there is no traffic or no route.</summary>
        public bool Drive(float fromX, float fromZ, float toX, float toZ, ulong tick)
        {
            if (m_Bound == null || m_Locator == null) return false;
            var from = new float2(fromX, fromZ);
            var to = new float2(toX, toZ);
            if (math.distancesq(from, to) < 1f) return false;
            if (!m_Locator.TryNearest(from, AgentMode.Car, MaxAccessMetres, out _, out _, out float nearFrom)
                || !m_Locator.TryNearest(to, AgentMode.Car, MaxAccessMetres, out _, out _, out float nearTo))
            {
                return false;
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

                    m_Bound.AddTrip(AgentMode.Car, starts[a].lane, starts[a].along, ends[b].lane, ends[b].along, tick, Profile);
                    Driven++;
                    return true;
                }
            }

            return false;
        }
    }

    /// <summary>
    /// On-demand mobility in saved games (<see cref="OnDemandMobility.Write"/>: the
    /// services with their cars, surge and totals, the car sharing stations and the
    /// rentals under way). A save without it had none: services start afresh.
    /// </summary>
    [SaveSection]
    public sealed class OnDemandSaveSection : SaveSection
    {
        public override string Id => "transport.on-demand";
        public override int Version => OnDemandMobility.SaveVersion;
        public override int Order => 539;

        public override void Write(SaveWriter w)
        {
            OnDemandSystem system = OnDemandSystem.Of(w.EntityManager.World);
            w.Out.Write(system != null);
            system?.Mobility.Write(w.Out);
        }

        public override void Read(SaveReader r)
        {
            OnDemandSystem system = OnDemandSystem.Of(r.EntityManager.World);
            if (!r.In.ReadBoolean())
            {
                Reset(system);
                return;
            }

            OnDemandMobility mobility = system?.Mobility ?? new OnDemandMobility();
            mobility.Read(r.In, r.Version);
            system?.Resync();
        }

        public override void ReadMissing(SaveReader r) => Reset(OnDemandSystem.Of(r.EntityManager.World));

        static void Reset(OnDemandSystem system)
        {
            if (system == null) return;
            system.Mobility.Clear();
            system.Resync();
        }
    }
}
