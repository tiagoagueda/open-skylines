using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.People;
using OpenSkylines.Core.Saving;
using OpenSkylines.Simulation.Traffic;
using OpenSkylines.Simulation.Transport;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.People
{
    /// <summary>
    /// Hands household trips to traffic (see <see cref="HouseholdTraffic"/>):
    /// every tick, after mode choice (<see cref="TransitDemandSystem"/>) and
    /// before the stand-in, the walking, cycling and car trips due now go onto
    /// the traffic on the player's roads, and the outcomes of those that ended
    /// go back into the <see cref="TripOutcome"/> buffer. What traffic can't
    /// carry stays in the <see cref="TripRequest"/> buffer for the stand-in.
    /// Stands aside while <see cref="TripExchange.ExternalTraffic"/> is set
    /// (another consumer, such as a mod or a test, takes the requests), and
    /// while there are no roads or a demo grid runs. Car trips park in the
    /// city's bays (<see cref="TransportSystem.Parking"/>, built on the same
    /// traffic first if it lags); once a calendar day every household's cars
    /// are put in order (<see cref="HouseholdTraffic.Sweep"/>).
    /// </summary>
    [UpdateInGroup(typeof(PeopleSystemGroup))]
    [UpdateAfter(typeof(TransitDemandSystem))]
    [UpdateBefore(typeof(TripStandInSystem))]
    public sealed partial class HouseholdTrafficSystem : SystemBase
    {
        readonly List<TripOutcome> m_Ended = new List<TripOutcome>();
        readonly List<TripRequest> m_Keep = new List<TripRequest>();
        readonly List<(uint id, HouseholdCars cars)> m_Households = new List<(uint id, HouseholdCars cars)>();

        /// <summary>The household trips in traffic, for saves and the panels.</summary>
        public HouseholdTraffic Trips { get; } = new HouseholdTraffic();

        protected override void OnCreate()
        {
            RequireForUpdate<PeopleSingleton>();
            RequireForUpdate<SimClock>();
        }

        protected override void OnUpdate()
        {
            SimClock clock = SystemAPI.GetSingleton<SimClock>();
            Entity singleton = SystemAPI.GetSingletonEntity<PeopleSingleton>();
            TrafficSystem traffic = World.GetExistingSystemManaged<TrafficSystem>();
            TrafficSim sim = traffic != null && !traffic.DemoActive ? traffic.Sim : null;
            TransportSystem transport = World.GetExistingSystemManaged<TransportSystem>();
            if (transport != null && sim != null && transport.Parking.Traffic != sim)
            {
                // The bays on the traffic the trips go into, before any car looks for one this tick.
                transport.Refresh();
            }

            Trips.Parking = transport?.Parking;
            Trips.Follow(sim, clock.Tick);
            Trips.HoldBays();
            Trips.Cruise(clock.Tick);

            Trips.TakeEnded(m_Ended);
            if (m_Ended.Count > 0)
            {
                DynamicBuffer<TripOutcome> inbox = EntityManager.GetBuffer<TripOutcome>(singleton);
                foreach (TripOutcome o in m_Ended)
                {
                    inbox.Add(o);
                }

                m_Ended.Clear();
            }

            if (sim == null || EntityManager.GetComponentData<TripExchange>(singleton).ExternalTraffic != 0)
            {
                return;
            }

            ComponentLookup<PersistentId> ids = GetComponentLookup<PersistentId>(true);
            long day = GameCalendar.DayNumber(clock.CalendarMs);
            if (Trips.SweepDue(day))
            {
                // Once a day: cars of households that left go, cars left out are fetched, cars at home take their bays.
                m_Households.Clear();
                using (NativeArray<Entity> all = HouseholdOps.SortedHouseholds(EntityManager, Allocator.Temp))
                {
                    foreach (Entity e in all)
                    {
                        Household h = EntityManager.GetComponentData<Household>(e);
                        m_Households.Add((h.Id, CarsOf(h, ids)));
                    }
                }

                Trips.Sweep(day, clock.CalendarMs, m_Households);
                m_Households.Clear();
            }

            DynamicBuffer<TripRequest> outbox = EntityManager.GetBuffer<TripRequest>(singleton);
            if (outbox.Length == 0)
            {
                return;
            }

            ComponentLookup<Household> households = GetComponentLookup<Household>(true);
            m_Keep.Clear();
            for (int i = 0; i < outbox.Length; i++)
            {
                TripRequest t = outbox[i];
                HouseholdCars cars = households.TryGetComponent(t.Household, out Household h) && h.Id == t.HouseholdId ? CarsOf(h, ids) : HouseholdTraffic.CarsFor(t, 0);
                if (!Trips.TryHandOver(ref t, cars, clock.Tick))
                {
                    m_Keep.Add(t);
                }
            }

            outbox = EntityManager.GetBuffer<TripRequest>(singleton);
            outbox.Clear();
            foreach (TripRequest t in m_Keep)
            {
                outbox.Add(t);
            }
        }

        /// <summary>A household's cars for traffic: none while homeless; its home building's bays are its own (<see cref="Household.HomeBuilding"/>).</summary>
        static HouseholdCars CarsOf(in Household h, ComponentLookup<PersistentId> ids) => new HouseholdCars
        {
            Cars = h.IsHomeless ? 0 : h.Cars,
            HomeId = h.HomeId,
            HomeBuilding = h.HomeBuilding != Entity.Null && ids.TryGetComponent(h.HomeBuilding, out PersistentId id) ? id.Value : 0UL,
            Home = h.HomePosition.xz,
        };

        /// <summary>The household trips of a world, or null when it has no such system.</summary>
        public static HouseholdTraffic Of(World world) => world?.GetExistingSystemManaged<HouseholdTrafficSystem>()?.Trips;
    }
}
