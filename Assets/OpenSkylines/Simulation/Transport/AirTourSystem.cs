using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.People;
using OpenSkylines.Core.Sky;
using OpenSkylines.Core.Transit;
using OpenSkylines.Simulation.People;
using Unity.Entities;

namespace OpenSkylines.Simulation.Transport
{
    /// <summary>
    /// Balloon and airship flights (issue #222, docs/TRANSIT.md "Balloons and
    /// airships"). At each of a site's launch times the hour's weather
    /// decides whether its craft go up (<see cref="AirTourWeather.Verdict"/>);
    /// the tourists who chose the site that day (it is an attraction, so the
    /// tourism plan sends them, <see cref="AirTourEditor.AddAttractions"/>)
    /// and a few residents take the seats (<see cref="AirTourSlot.Plan"/>);
    /// the tickets come in on the budget (<see cref="TourismSystem.TicketLine"/>)
    /// and the craft fly with the hour's wind until they land
    /// (<see cref="AirTourPath"/>). Counts by calendar month; the running
    /// costs are a recurring budget line. Everything follows the saved sites,
    /// the saved weather, the tourism log and the clock, so it replays the same.
    /// </summary>
    [UpdateInGroup(typeof(SimulationTickGroup))]
    [UpdateAfter(typeof(TransportSystem))]
    public sealed partial class AirTourSystem : SystemBase
    {
        /// <summary>Budget line of the running costs.</summary>
        public const string UpkeepId = "transport.air_tours";

        readonly List<(long launchMs, int slot)> m_Crossed = new List<(long, int)>();
        MunicipalBudget m_Budget;
        uint m_UpkeepVersion = uint.MaxValue;

        protected override void OnCreate()
        {
            RequireForUpdate<SimClock>();
        }

        protected override void OnUpdate()
        {
            SimClock clock = SystemAPI.GetSingleton<SimClock>();
            EntityManager em = EntityManager;
            RollMonth(clock.CalendarMs);
            KeepUpkeep();

            List<(Entity entity, AirTourSite site)> sites = AirTourEditor.Sites(em);
            if (sites.Count == 0)
            {
                return;
            }

            WeatherState weather = AirTourWeather.Fair;
            if (SystemAPI.TryGetSingleton(out WeatherNow now) && now.State.Visibility > 0f)
            {
                weather = now.State;
            }

            int population = -1;
            foreach ((Entity e, AirTourSite s) in sites)
            {
                AirTourType type = AirTourCatalog.Type(s.TypeId);
                if (type == null || !em.HasBuffer<AirTourFlightElement>(e))
                {
                    continue;
                }

                DynamicBuffer<AirTourFlightElement> flights = em.GetBuffer<AirTourFlightElement>(e);
                for (int i = flights.Length - 1; i >= 0; i--)
                {
                    if (clock.CalendarMs >= flights[i].Flight.LandMs(type))
                    {
                        flights.RemoveAt(i);
                    }
                }

                m_Crossed.Clear();
                AirTourSchedule.Crossed(type, clock.PreviousCalendarMs, clock.CalendarMs, m_Crossed);
                if (m_Crossed.Count == 0)
                {
                    continue;
                }

                if (population < 0)
                {
                    population = System.Math.Max(0, EconomySession.Current?.Services?.Households?.Population ?? 0);
                }

                AirTourSite site = s;
                foreach ((long launchMs, int slot) in m_Crossed)
                {
                    Fly(em, e, type, ref site, launchMs, slot, clock.MovementSeconds, weather, population);
                }

                em.SetComponentData(e, site);
            }
        }

        // One round of flights at a site: who flies, the craft that go up, the tickets.
        static void Fly(EntityManager em, Entity e, AirTourType type, ref AirTourSite site, long launchMs, int slot, double movementSeconds, in WeatherState weather, int population)
        {
            long total = TourismSystem.Log(em).Of(Attraction.AirTourKey(site.Number)).Visitors;
            int waiting = (int)System.Math.Max(0L, System.Math.Min(int.MaxValue, total - site.TouristsSeen));
            AirTourSlot round = AirTourSlot.Plan(type, slot, waiting, population, AirTourWeather.Verdict(type, weather));
            site.TouristsSeen += round.TouristsServed;
            site.LastVerdict = (byte)round.Verdict;
            site.LastSlotMs = launchMs;
            site.TurnedAwayThisMonth += round.TurnedAway;
            if (round.Verdict != FlightVerdict.Fly)
            {
                if (round.Verdict != FlightVerdict.NoPassengers)
                {
                    site.GroundedThisMonth++;
                }

                return;
            }

            float wind = AirTourWeather.CruiseWind(type, weather);
            DynamicBuffer<AirTourFlightElement> flights = em.GetBuffer<AirTourFlightElement>(e);
            int left = round.Passengers;
            for (int c = 0; c < round.Craft; c++)
            {
                int aboard = System.Math.Min(type.Seats, (left + (round.Craft - c) - 1) / (round.Craft - c));
                left -= aboard;
                flights.Add(new AirTourFlightElement
                {
                    Flight = new AirTourFlight
                    {
                        LaunchMs = launchMs,
                        LaunchSeconds = movementSeconds,
                        Craft = (byte)c,
                        Passengers = (short)aboard,
                        WindFrom = weather.WindFrom,
                        WindSpeed = wind,
                    },
                });
            }

            site.FlightsThisMonth += round.Craft;
            site.PassengersThisMonth += round.Passengers;
            site.PassengersTotal += round.Passengers;
            site.TicketsThisMonthCents += round.TicketCents;
            if (round.TicketCents > 0)
            {
                EconomySession.Current?.Budget?.Receive(TourismSystem.TicketLine, round.TicketCents);
            }
        }

        // A new calendar month: this month's counts become last month's.
        void RollMonth(long calendarMs)
        {
            EntityManager em = EntityManager;
            using EntityQuery query = em.CreateEntityQuery(typeof(AirTourNetwork));
            if (!query.TryGetSingletonEntity<AirTourNetwork>(out Entity networkEntity))
            {
                return;
            }

            long month = GameCalendar.MonthNumber(calendarMs);
            AirTourNetwork network = em.GetComponentData<AirTourNetwork>(networkEntity);
            if (network.Month == month)
            {
                return;
            }

            bool first = network.Month == 0;
            network.Month = month;
            em.SetComponentData(networkEntity, network);
            if (first)
            {
                return;
            }

            foreach ((Entity e, AirTourSite site) in AirTourEditor.Sites(em))
            {
                AirTourSite s = site;
                s.FlightsLastMonth = s.FlightsThisMonth;
                s.GroundedLastMonth = s.GroundedThisMonth;
                s.PassengersLastMonth = s.PassengersThisMonth;
                s.TurnedAwayLastMonth = s.TurnedAwayThisMonth;
                s.TicketsLastMonthCents = s.TicketsThisMonthCents;
                s.FlightsThisMonth = s.GroundedThisMonth = s.PassengersThisMonth = s.TurnedAwayThisMonth = 0;
                s.TicketsThisMonthCents = 0;
                em.SetComponentData(e, s);
            }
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

            uint version = AirTourEditor.Version(EntityManager);
            if (budget == m_Budget && version == m_UpkeepVersion)
            {
                return;
            }

            m_Budget = budget;
            m_UpkeepVersion = version;
            budget.SetRecurring(UpkeepId, Translations.Mark("Balloon and airship flights"), AirTourEditor.MonthlyUpkeepCents(EntityManager));
        }

        /// <summary>Forget what was worked out from the sites (a game was loaded).</summary>
        public void Invalidate() => m_UpkeepVersion = uint.MaxValue;

        /// <summary>The flights of a world, or null when it has none.</summary>
        public static AirTourSystem Of(World world) => world?.GetExistingSystemManaged<AirTourSystem>();
    }
}
