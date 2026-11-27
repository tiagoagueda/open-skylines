using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.People;
using OpenSkylines.Core.Transit;
using OpenSkylines.Simulation.People;
using OpenSkylines.Simulation.Traffic;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Transport
{
    /// <summary>
    /// Where public transport demand comes from: every trip the people model
    /// hands out chooses how it is made, by <see cref="ModeChoice"/> on
    /// walking, cycling, driving (when the household has a car) and the best
    /// public transport journey the <see cref="JourneyPlanner"/> finds on the
    /// lines running now. Trips that go by public transport pay their fare;
    /// one in <see cref="TransitSampling.Factor"/> rides the buses as a
    /// <see cref="Rider"/> and is reported back when it arrives, the others
    /// at once with the planned journey time. Walking, cycling and driving
    /// trips keep going to the trip stand-in (or traffic) with their mode set.
    /// Runs between handing out the trips and the stand-in, every tick; all
    /// draws come from the trip's own seeded random number, so it replays the same.
    /// </summary>
    [UpdateInGroup(typeof(PeopleSystemGroup))]
    [UpdateAfter(typeof(TripDispatchSystem))]
    [UpdateBefore(typeof(TripStandInSystem))]
    public sealed partial class TransitDemandSystem : SystemBase
    {
        public const uint StreamId = 0x5452414Eu;

        readonly Dictionary<Rider, TripRequest> m_Riding = new Dictionary<Rider, TripRequest>();
        readonly List<TripRequest> m_Keep = new List<TripRequest>();

        /// <summary>Riders on their way now.</summary>
        public int Riding => m_Riding.Count;

        /// <summary>For saves: the trip each rider stands for (see <see cref="TransitRunsSaveSection"/>).</summary>
        internal IReadOnlyDictionary<Rider, TripRequest> RidingTrips => m_Riding;

        /// <summary>A loaded game's riders and their trips.</summary>
        internal void RestoreRiding(List<(Rider rider, TripRequest trip)> riding)
        {
            m_Riding.Clear();
            foreach ((Rider rider, TripRequest trip) in riding)
            {
                m_Riding[rider] = trip;
            }
        }

        protected override void OnCreate()
        {
            RequireForUpdate<PeopleSingleton>();
            RequireForUpdate<SimClock>();
        }

        protected override void OnUpdate()
        {
            SimClock clock = SystemAPI.GetSingleton<SimClock>();
            Entity singleton = SystemAPI.GetSingletonEntity<PeopleSingleton>();
            BusService buses = TransportSystem.Of(World)?.Buses;
            DynamicBuffer<TripOutcome> inbox = EntityManager.GetBuffer<TripOutcome>(singleton);

            if (buses != null)
            {
                foreach ((Rider rider, bool arrived, ulong tick) in buses.TakeFinished())
                {
                    if (m_Riding.TryGetValue(rider, out TripRequest trip))
                    {
                        m_Riding.Remove(rider);
                        int seconds = (int)math.ceil((tick - rider.StartTick) / (double)SimConstants.TicksPerSecond + rider.EgressSeconds);
                        inbox.Add(Outcome(trip, TravelMode.PublicTransport, seconds, arrived));
                    }
                }
            }
            else if (m_Riding.Count > 0)
            {
                // The buses went (a new game): nobody is riding any more.
                m_Riding.Clear();
            }

            DynamicBuffer<TripRequest> outbox = EntityManager.GetBuffer<TripRequest>(singleton);
            if (outbox.Length == 0)
            {
                return;
            }

            TransitRules rules = TransitRules.Current;
            // Rain, snow, ice, heat and wind put people off walking and cycling (issue #339): the simulated weather, saved, so choices replay.
            float walkWeather = 1f, bikeWeather = 1f;
            if (SystemAPI.TryGetSingleton(out Core.Sky.WeatherNow weatherNow))
            {
                walkWeather = Core.Sky.WeatherEffects.WalkWeatherFactor(weatherNow.State);
                bikeWeather = Core.Sky.WeatherEffects.BikeWeatherFactor(weatherNow.State);
            }

            FareRules fares = FaresInForce(rules);
            JourneyPlanner planner = buses != null && buses.Lines.Count > 0 ? new JourneyPlanner(buses.Graph) : null;
            TrafficTravelTimes driving = World.GetExistingSystemManaged<TrafficSystem>()?.TravelTimes;
            BufferLookup<Person> members = GetBufferLookup<Person>(true);
            long day = GameCalendar.DayNumber(clock.CalendarMs);
            HouseholdTraffic inTraffic = HouseholdTrafficSystem.Of(World);
            m_Keep.Clear();
            for (int i = 0; i < outbox.Length; i++)
            {
                TripRequest t = outbox[i];
                if (t.Mode == TravelMode.None && t.Purpose == TripPurpose.Home && inTraffic != null && inTraffic.HasCarAway(t.HouseholdId, t.PersonId))
                {
                    // The car this person drove there is parked where they are: it comes home with them.
                    t.Mode = TravelMode.Car;
                }

                if (t.Mode != TravelMode.None)
                {
                    m_Keep.Add(t);
                    continue;
                }

                float3 from = t.From.Position, to = t.To.Position;
                float metres = math.distance(from.xz, to.xz);
                Journey journey = planner?.Plan(from.x, from.z, to.x, to.z);
                (int age, bool student) = AgeOf(members, t.Household, t.PersonId, (int)day);
                bool commute = t.Purpose == TripPurpose.Work || t.Purpose == TripPurpose.School
                    || (t.Purpose == TripPurpose.Home && (t.From.Kind == PlaceKind.Work || t.From.Kind == PlaceKind.School));
                long fare = journey == null ? 0 : fares.FareFor(journey, fares.GroupOf(age, student), commute, buses?.Graph);

                float carSeconds = 0f;
                if (t.CarAvailable != 0 && driving != null)
                {
                    int s = driving.CommuteSeconds(new MapPoint((int)math.round(from.x), (int)math.round(from.z)), new MapPoint((int)math.round(to.x), (int)math.round(to.z)));
                    carSeconds = s > 0 ? s : 0f;
                }

                var options = new TripOptions
                {
                    Metres = metres,
                    CarAvailable = t.CarAvailable != 0,
                    CarSeconds = carSeconds,
                    Transit = journey,
                    FareCents = fare,
                    WalkWeatherFactor = walkWeather,
                    BikeWeatherFactor = bikeWeather,
                };
                double draw = SimRandom.ForKey(clock.WorldSeed, StreamId, (long)day, t.TripId ^ (t.PersonId * 0x9E3779B97F4A7C15UL)).NextDouble();
                ModeChoiceResult choice = ModeChoice.Choose(options, rules.ModeChoice, draw);
                int weight = math.max(1, (int)t.Weight);
                buses?.Book.Modes.Add(choice.Mode, weight);
                if (journey == null && metres > 800f && buses != null)
                {
                    buses.Book.Modes.NoTransitJourney += weight;
                }

                if (choice.Mode != TripMode.PublicTransport || buses == null)
                {
                    t.Mode = choice.Mode switch
                    {
                        TripMode.Walk => TravelMode.Walk,
                        TripMode.Bike => TravelMode.Bike,
                        TripMode.Car => TravelMode.Car,
                        _ => TravelMode.PublicTransport,
                    };
                    m_Keep.Add(t);
                    continue;
                }

                buses.ChargeFare(journey.Legs[0].Line, fare * weight);
                int factor = TransitSampling.Factor(clock.CalendarMsPerTick, weight);
                buses.Book.TripsPerRider = TransitSampling.RealTripsPerRider(clock.CalendarMsPerTick, weight);
                if (TransitSampling.Rides(t.TripId, t.PersonId, factor))
                {
                    var rider = new Rider
                    {
                        TripId = t.TripId,
                        FarePaidCents = fare,
                        EgressSeconds = journey.AccessSeconds + journey.TransferWalkSeconds + journey.EgressSeconds,
                    };
                    rider.Legs.AddRange(journey.Legs);
                    if (buses.AddRider(rider, clock.Tick))
                    {
                        m_Riding[rider] = t;
                        continue;
                    }
                }

                inbox.Add(Outcome(t, TravelMode.PublicTransport, (int)math.ceil(journey.TotalSeconds), true));
            }

            outbox.Clear();
            foreach (TripRequest t in m_Keep)
            {
                outbox.Add(t);
            }
        }

        /// <summary>The ruleset's fares with the player's over them (<see cref="FareState"/>).</summary>
        FareRules FaresInForce(TransitRules rules) => FareState.Effective(EntityManager, rules.Fares);

        static (int age, bool student) AgeOf(BufferLookup<Person> members, Entity household, ulong personId, int day)
        {
            if (members.TryGetBuffer(household, out DynamicBuffer<Person> people))
            {
                foreach (Person p in people)
                {
                    if (p.Id == personId)
                    {
                        return (Demography.AgeOn(p.BirthDay, day), p.Activity == Activity.Student || p.Activity == Activity.Pupil);
                    }
                }
            }

            return (30, false);
        }

        static TripOutcome Outcome(in TripRequest t, TravelMode mode, int seconds, bool arrived) => new TripOutcome
        {
            TripId = t.TripId,
            Household = t.Household,
            HouseholdId = t.HouseholdId,
            PersonId = t.PersonId,
            Purpose = t.Purpose,
            Mode = mode,
            TravelSeconds = seconds,
            Arrived = (byte)(arrived ? 1 : 0),
            Weight = t.Weight,
        };
    }
}
