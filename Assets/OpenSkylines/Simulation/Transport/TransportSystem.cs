using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Notifications;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Transit;
using OpenSkylines.Core.Transport;
using OpenSkylines.Core.Zoning;
using OpenSkylines.Simulation.Traffic;
using OpenSkylines.Simulation.Utilities;
using OpenSkylines.Simulation.Zoning;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Transport
{
    /// <summary>
    /// Car parks, depots, stops and bus lines in motion. Runs after the
    /// traffic step each movement-clock tick: rebuilds the parking supply and
    /// the bus runs when the traffic network or the facilities change, parks
    /// the cars and moves on the buses whose trips ended in the step, and
    /// keeps the municipality's monthly running cost of what it owns in the
    /// budget. Everything it does follows the traffic's own order, so it
    /// replays the same.
    /// </summary>
    [UpdateInGroup(typeof(SimulationTickGroup))]
    [UpdateAfter(typeof(TrafficSystem))]
    public sealed partial class TransportSystem : SystemBase
    {
        TrafficSim m_Sim;
        uint m_Version = uint.MaxValue;
        uint m_BuildingsVersion = uint.MaxValue;
        TransportRules m_Rules;
        MunicipalBudget m_Budget;
        long m_Upkeep = -1;
        IReadOnlyList<TransitVehicleType> m_Types;

        public ParkingTraffic Parking { get; } = new ParkingTraffic();
        public BusService Buses { get; } = new BusService();

        /// <summary>Budget line of the running costs.</summary>
        public const string UpkeepId = "transport.facilities";

        protected override void OnCreate()
        {
            RequireForUpdate<SimClock>();
        }

        protected override void OnUpdate()
        {
            ulong tick = SystemAPI.GetSingleton<SimClock>().Tick;
            TransitVehicleCatalog.Refresh(Core.Assets.AssetCatalog.Current);
            TrafficSim sim = TrafficSystem.Of(World);
            uint version = TransportEditor.Version(EntityManager);
            TransportRules rules = TransportRules.Current;
            uint buildings = BuildingPlacement.Version(EntityManager);
            if (sim != m_Sim || version != m_Version || rules != m_Rules || TransitVehicleCatalog.Types != m_Types)
            {
                m_Types = TransitVehicleCatalog.Types;
                Rebuild(sim, tick, rules);
                m_Sim = sim;
                m_Version = version;
                m_Rules = rules;
                m_Upkeep = -1;
                m_BuildingsVersion = buildings;
            }
            else if (buildings != m_BuildingsVersion)
            {
                // A building went up or came down: only the parking changes (its yard and basement bays).
                RebuildParking(sim, rules, null);
                m_BuildingsVersion = buildings;
            }

            SimClock clock = SystemAPI.GetSingleton<SimClock>();
            Parking.Update(tick);
            Buses.TimeScale = TransitSampling.Factor(clock.CalendarMsPerTick, 1);
            KeepTraction();
            Buses.Update(tick, clock.CalendarMs);
            NotifyCuts(clock.CalendarMs);
            KeepUpkeep();
            PayTransit();
        }

        /// <summary>Builds the parking supply and bus runs now, rather than on the next tick (commands and tests that need them at once).</summary>
        public void Refresh()
        {
            using EntityQuery query = EntityManager.CreateEntityQuery(typeof(SimClock));
            ulong tick = query.TryGetSingleton(out SimClock clock) ? clock.Tick : 0;
            TrafficSim sim = TrafficSystem.Of(World);
            m_Rules = TransportRules.Current;
            TransitVehicleCatalog.Refresh(Core.Assets.AssetCatalog.Current);
            m_Types = TransitVehicleCatalog.Types;
            Rebuild(sim, tick, m_Rules);
            m_Sim = sim;
            m_Version = TransportEditor.Version(EntityManager);
            m_BuildingsVersion = BuildingPlacement.Version(EntityManager);
            m_Upkeep = -1;
        }

        /// <summary>
        /// The bays of every finished building with parking (<see cref="Building.ParkingSurface"/>
        /// in the yard, <see cref="Building.ParkingUnderground"/> in the basement), in persistent-id
        /// order, entered from the front of the plot.
        /// </summary>
        public static List<BuildingBays> BuildingBaysOf(EntityManager em)
        {
            var bays = new List<BuildingBays>();
            using EntityQuery query = em.CreateEntityQuery(new EntityQueryDesc
            {
                All = new[] { ComponentType.ReadOnly<Building>(), ComponentType.ReadOnly<PersistentId>() },
                None = new[] { ComponentType.ReadOnly<UnderConstruction>(), ComponentType.ReadOnly<UnderDemolition>() },
            });
            using NativeArray<Building> buildings = query.ToComponentDataArray<Building>(Allocator.Temp);
            using NativeArray<PersistentId> ids = query.ToComponentDataArray<PersistentId>(Allocator.Temp);
            for (int i = 0; i < buildings.Length; i++)
            {
                Building b = buildings[i];
                if (b.ParkingSurface <= 0 && b.ParkingUnderground <= 0)
                {
                    continue;
                }

                // The driveway: the middle of the plot's front, a couple of metres in from the pavement.
                Rect2 plot = b.Plot;
                float2 entrance = plot.Centre + plot.Forward * math.max(0f, plot.HalfSize.y - 2f);
                Rect2 f = b.Footprint;
                bays.Add(new BuildingBays
                {
                    Building = ids[i].Value,
                    Footprint = new BuildingFootprint(f.Centre.x, f.Centre.y, f.Forward.x, f.Forward.y, f.HalfSize.x, f.HalfSize.y),
                    EntranceX = entrance.x,
                    EntranceZ = entrance.y,
                    Yard = math.max(0, b.ParkingSurface),
                    Basement = math.max(0, b.ParkingUnderground),
                });
            }

            bays.Sort((a, b) => a.Building.CompareTo(b.Building));
            return bays;
        }

        /// <summary>The parking supply alone, on the same traffic: car parks, kerbs and buildings. Returns the car parks' keys by entity.</summary>
        Dictionary<Entity, long> RebuildParking(TrafficSim sim, TransportRules rules, Dictionary<Entity, long> keys)
        {
            EntityManager em = EntityManager;
            var carParks = new List<(long, TransportFacility)>();
            keys ??= new Dictionary<Entity, long>();
            foreach ((Entity e, TransportFacility f) in TransportEditor.Facilities(em))
            {
                long key = (long)PersistentIds.Of(em, e);
                keys[e] = key;
                carParks.Add((key, f));
            }

            Parking.Rebuild(sim, carParks, rules, BuildingBaysOf(em));
            return keys;
        }

        void Rebuild(TrafficSim sim, ulong tick, TransportRules rules)
        {
            EntityManager em = EntityManager;
            Dictionary<Entity, long> keys = RebuildParking(sim, rules, null);
            TrafficFreightCarrier freight = World.GetExistingSystemManaged<TrafficSystem>()?.Freight;
            if (freight != null && freight.Parking == null)
            {
                freight.Parking = () => Parking.Supply;
            }

            var lines = new List<BusLineInput>();
            foreach ((Entity e, BusLine line) in TransportEditor.Lines(em))
            {
                if (!em.Exists(line.Depot) || !em.HasComponent<TransportFacility>(line.Depot))
                {
                    continue;
                }

                TransportFacility depot = em.GetComponentData<TransportFacility>(line.Depot);
                TransportFacilityType depotType = TransportCatalog.Type(depot.Type.ToString());
                if (depotType == null)
                {
                    continue;
                }

                var input = new BusLineInput
                {
                    Powered = DepotPowered(em, line.Depot),
                    Number = line.Number,
                    Shape = (LineShape)line.Shape,
                    Timetable = TransportEditor.TimetableOf(em, e, line),
                    VehicleType = line.VehicleTypeId,
                    Operator = line.OperatorId,
                    Depot = (keys.TryGetValue(line.Depot, out long dk) ? dk : 0, depot.Entrance(depotType)),
                    Buses = line.Buses,
                };
                foreach (BusLineStop s in em.GetBuffer<BusLineStop>(e, true))
                {
                    if (em.Exists(s.Stop) && em.HasComponent<TransportFacility>(s.Stop))
                    {
                        input.Stops.Add((keys.TryGetValue(s.Stop, out long k) ? k : 0, em.GetComponentData<TransportFacility>(s.Stop).Position.xz));
                    }
                }

                lines.Add(input);
            }

            Buses.Rebuild(sim, lines, tick);
            DescribeCuts(keys);
        }

        readonly HashSet<int> m_Cut = new HashSet<int>();
        readonly List<(int line, string reason)> m_NewlyCut = new List<(int, string)>();
        readonly List<int> m_Restored = new List<int>();

        /// <summary>
        /// Puts a suspended line's cut leg in words (the depot, or a stop by its
        /// place in the line) and notes which lines were cut or opened again by
        /// this rebuild, for the news on the next update.
        /// </summary>
        void DescribeCuts(Dictionary<Entity, long> keys)
        {
            EntityManager em = EntityManager;
            var cutNow = new HashSet<int>();
            foreach ((Entity e, BusLine line) in TransportEditor.Lines(em))
            {
                BusService.Line running = Buses.LineByNumber(line.Number);
                if (running == null || !running.Suspended)
                {
                    continue;
                }

                var stops = new List<long>();
                foreach (BusLineStop s in em.GetBuffer<BusLineStop>(e, true)) stops.Add(keys.TryGetValue(s.Stop, out long k) ? k : 0);
                long depotKey = keys.TryGetValue(line.Depot, out long dk) ? dk : 0;
                string Name(long key) => key == depotKey ? Translations.T("the depot") : Translations.T("stop {0}", stops.IndexOf(key) + 1);
                (long from, long to) = running.CutLeg.Value;
                TransitVehicleType type = TransitVehicleCatalog.Type(line.VehicleTypeId);
                string vehicles = type == null ? Translations.T("buses") : TrainRoutes.KindOf(type.Mode) != null ? Translations.T("trains") : type.Mode == TransitMode.Tram ? Translations.T("trams") : Translations.T("buses");
                running.CutReason = Translations.T("Suspended: its {0} cannot get from {1} to {2}.", vehicles, Name(from), Name(to));
                cutNow.Add(line.Number);
                if (!m_Cut.Contains(line.Number)) m_NewlyCut.Add((line.Number, running.CutReason));
            }

            foreach (int n in m_Cut)
            {
                if (!cutNow.Contains(n) && Buses.LineByNumber(n) != null) m_Restored.Add(n);
            }

            m_Cut.Clear();
            m_Cut.UnionWith(cutNow);
        }

        /// <summary>News of lines cut off by a road change, and of lines running again.</summary>
        void NotifyCuts(long now)
        {
            foreach ((int line, string reason) in m_NewlyCut)
            {
                NotificationFeed.Post(now, NotificationArea.Transport, Importance.Warning, Translations.T("Line {0} suspended", line), reason);
            }

            foreach (int line in m_Restored)
            {
                NotificationFeed.Post(now, NotificationArea.Transport, Importance.Info, Translations.T("Line {0} is running again", line));
            }

            m_NewlyCut.Clear();
            m_Restored.Clear();
        }

        readonly Dictionary<int, Entity> m_LineDepot = new Dictionary<int, Entity>();
        readonly Dictionary<Entity, (float3 at, long watts)> m_Traction = new Dictionary<Entity, (float3, long)>();
        ulong m_NextTractionTick;

        /// <summary>
        /// Tells the utility system what each tram and trolleybus depot draws
        /// for its lines' wires (every few seconds), and the lines whether their
        /// depot's feed has power.
        /// </summary>
        void KeepTraction()
        {
            EntityManager em = EntityManager;
            ulong tick = SystemAPI.GetSingleton<SimClock>().Tick;
            if (tick >= m_NextTractionTick)
            {
                m_NextTractionTick = tick + (ulong)(5 * SimConstants.TicksPerSecond);
                m_Traction.Clear();
                m_LineDepot.Clear();
                foreach ((Entity _, BusLine line) in TransportEditor.Lines(em))
                {
                    TransitVehicleType type = TransitVehicleCatalog.Type(line.VehicleTypeId);
                    if (type == null || !type.UsesWire || !em.Exists(line.Depot) || !em.HasComponent<TransportFacility>(line.Depot))
                    {
                        continue;
                    }

                    m_LineDepot[line.Number] = line.Depot;
                    if (OnNationalGrid(em, line.Depot))
                    {
                        continue; // Fed by the railway's own substations, not the city's network.
                    }

                    BusService.Line running = Buses.LineByNumber(line.Number);
                    int out_ = running == null || running.HeadwayNow <= 0 ? 0 : running.Runs.Count;
                    long watts = Traction.LineWatts(type, out_);
                    float3 at = em.GetComponentData<TransportFacility>(line.Depot).Position;
                    m_Traction[line.Depot] = m_Traction.TryGetValue(line.Depot, out (float3 at, long watts) d) ? (at, d.watts + watts) : (at, watts);
                }

                var loads = new List<(Entity, float3, long)>();
                foreach (KeyValuePair<Entity, (float3 at, long watts)> kv in m_Traction)
                {
                    loads.Add((kv.Key, kv.Value.at, kv.Value.watts));
                }

                TractionPower.SetLoads(loads);
            }

            foreach (KeyValuePair<int, Entity> kv in m_LineDepot)
            {
                Buses.SetPowered(kv.Key, DepotPowered(em, kv.Value));
            }
        }

        /// <summary>
        /// Whether a depot's trains draw on the national grid: a train depot of
        /// a railway the state or region runs, fed by its own traction
        /// substations rather than the city's network.
        /// </summary>
        static bool OnNationalGrid(EntityManager em, Entity depot) =>
            em.HasComponent<TransportFacility>(depot) &&
            TransportCatalog.Type(em.GetComponentData<TransportFacility>(depot).Type.ToString())?.Kind == TransportFacilityKind.RailDepot &&
            TransportRules.Current.RailOwner != TransportOwner.Municipal;

        /// <summary>Whether a depot's lines have power: the national grid's for the state's railways, else its feed from the city's network.</summary>
        static bool DepotPowered(EntityManager em, Entity depot) => OnNationalGrid(em, depot) || TractionPower.IsPowered(depot);

        readonly List<(string line, long cents)> m_Income = new List<(string, long)>();
        readonly List<(string line, long cents)> m_Costs = new List<(string, long)>();

        /// <summary>Budget line of the buses' fixed yearly costs (leasing, insurance), paid monthly.</summary>
        public const string FleetId = "transit.fleet";

        // Fares in, running costs and concession payments out, as the buses earn and spend them.
        void PayTransit()
        {
            m_Income.Clear();
            m_Costs.Clear();
            Buses.TakeMoney(m_Income, m_Costs);
            MunicipalBudget budget = EconomySession.Current?.Budget;
            if (budget == null)
            {
                return;
            }

            foreach ((string line, long cents) in m_Income)
            {
                budget.Receive(line, cents);
            }

            foreach ((string line, long cents) in m_Costs)
            {
                budget.Pay(line, cents);
            }
        }

        /// <summary>Fixed yearly costs a month of every bus the municipality's own company runs, cents.</summary>
        long FleetMonthlyCents()
        {
            long total = 0;
            foreach ((Entity _, BusLine line) in TransportEditor.Lines(EntityManager))
            {
                TransitOperator op = TransitRules.Current.Operator(line.OperatorId);
                TransitVehicleType type = TransitVehicleCatalog.Type(line.VehicleTypeId);
                if (op != null && op.Kind == OperatorKind.Municipal && type != null)
                {
                    int fleet = line.Buses + ServicePlan.Spares(line.Buses);
                    total += type.CostPerYearCents * fleet / 12;
                }
            }

            return total;
        }

        // The economy is replaced on every new game, so check the budget each tick (a reference compare).
        void KeepUpkeep()
        {
            MunicipalBudget budget = EconomySession.Current?.Budget;
            if (budget == null)
            {
                m_Budget = null;
                return;
            }

            if (budget == m_Budget && m_Upkeep >= 0)
            {
                return;
            }

            m_Budget = budget;
            m_Upkeep = TransportEditor.MonthlyUpkeepCents(EntityManager);
            budget.SetRecurring(UpkeepId, Translations.Mark("Car parks, bus depots and stops"), m_Upkeep);
            budget.SetRecurring(FleetId, Translations.Mark("Buses: leasing and insurance"), FleetMonthlyCents());
        }

        /// <summary>
        /// For saves: the lines cut off now (so a loaded game does not announce them again), and
        /// the wires' load as last worked out and when it is next (see <see cref="KeepTraction"/>).
        /// </summary>
        internal void WriteState(SaveWriter w)
        {
            var cut = new List<int>(m_Cut);
            cut.Sort();
            w.Out.Write(cut.Count);
            foreach (int line in cut)
            {
                w.Out.Write(line);
            }

            w.Out.Write(m_NextTractionTick);
            var lines = new List<int>(m_LineDepot.Keys);
            lines.Sort();
            w.Out.Write(lines.Count);
            foreach (int line in lines)
            {
                w.Out.Write(line);
                w.WriteEntity(m_LineDepot[line]);
            }

            // In the order they were worked out, which is the order they are handed to the utilities.
            w.Out.Write(m_Traction.Count);
            foreach (KeyValuePair<Entity, (float3 at, long watts)> kv in m_Traction)
            {
                w.WriteEntity(kv.Key);
                w.Write(kv.Value.at);
                w.Out.Write(kv.Value.watts);
            }
        }

        internal void ReadState(SaveReader r)
        {
            m_Cut.Clear();
            int count = r.In.ReadInt32();
            for (int i = 0; i < count; i++)
            {
                m_Cut.Add(r.In.ReadInt32());
            }

            // The lines were built on the loaded traffic before this was read: their cuts are old news.
            m_NewlyCut.RemoveAll(c => m_Cut.Contains(c.line));
            m_Restored.RemoveAll(n => m_Cut.Contains(n));
            m_NextTractionTick = r.In.ReadUInt64();
            m_LineDepot.Clear();
            count = r.In.ReadInt32();
            for (int i = 0; i < count; i++)
            {
                int line = r.In.ReadInt32();
                m_LineDepot[line] = r.ReadEntity();
            }

            m_Traction.Clear();
            var loads = new List<(Entity, float3, long)>();
            count = r.In.ReadInt32();
            for (int i = 0; i < count; i++)
            {
                Entity depot = r.ReadEntity();
                float3 at = r.ReadFloat3();
                long watts = r.In.ReadInt64();
                m_Traction[depot] = (at, watts);
                loads.Add((depot, at, watts));
            }

            TractionPower.SetLoads(loads);
        }

        /// <summary>The transport of a world, or null when it has none.</summary>
        public static TransportSystem Of(World world) => world?.GetExistingSystemManaged<TransportSystem>();
    }
}
