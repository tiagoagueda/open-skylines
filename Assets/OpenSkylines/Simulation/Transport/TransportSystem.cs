using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Transit;
using OpenSkylines.Core.Transport;
using OpenSkylines.Simulation.Traffic;
using OpenSkylines.Simulation.Utilities;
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
            if (sim != m_Sim || version != m_Version || rules != m_Rules || TransitVehicleCatalog.Types != m_Types)
            {
                m_Types = TransitVehicleCatalog.Types;
                Rebuild(sim, tick, rules);
                m_Sim = sim;
                m_Version = version;
                m_Rules = rules;
                m_Upkeep = -1;
            }

            SimClock clock = SystemAPI.GetSingleton<SimClock>();
            Parking.Update(tick);
            Buses.TimeScale = TransitSampling.Factor(clock.CalendarMsPerTick, 1);
            KeepTraction();
            Buses.Update(tick, clock.CalendarMs);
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
            Rebuild(sim, tick, m_Rules);
            m_Sim = sim;
            m_Version = TransportEditor.Version(EntityManager);
            m_Upkeep = -1;
        }

        void Rebuild(TrafficSim sim, ulong tick, TransportRules rules)
        {
            EntityManager em = EntityManager;
            var carParks = new List<(long, TransportFacility)>();
            var keys = new Dictionary<Entity, long>();
            foreach ((Entity e, TransportFacility f) in TransportEditor.Facilities(em))
            {
                long key = (long)PersistentIds.Of(em, e);
                keys[e] = key;
                carParks.Add((key, f));
            }

            Parking.Rebuild(sim, carParks, rules);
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

        /// <summary>The transport of a world, or null when it has none.</summary>
        public static TransportSystem Of(World world) => world?.GetExistingSystemManaged<TransportSystem>();
    }
}
