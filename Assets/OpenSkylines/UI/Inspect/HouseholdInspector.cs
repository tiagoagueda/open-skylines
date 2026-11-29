using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.People;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Zoning;
using OpenSkylines.Simulation.People;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.UIElements;

namespace OpenSkylines.UI
{
    /// <summary>
    /// Inspects a household and its people (issue #89). A target with
    /// <see cref="InspectTarget.Id"/> 0 is the household: its kind, home,
    /// income, rent, savings, satisfaction, cars, members and the day's
    /// trips. A target whose id is a <see cref="Person.Id"/> is that person:
    /// age, health, schooling, skill, job or school, and their trips today.
    /// <para>
    /// Opened from the building panel (its residents, once homes are in
    /// zoned buildings), from the population panel (one household after
    /// another), and from a member row or the household link. Someone
    /// travelling is a vehicle or pedestrian of traffic, picked by that
    /// inspector, which can open the household with <see cref="Open"/>; so
    /// <see cref="TryPick"/> finds nothing and this inspector is not
    /// registered for clicks.
    /// </para>
    /// </summary>
    public sealed class HouseholdInspector : IInspector
    {
        public static readonly HouseholdInspector Instance = new HouseholdInspector();

        /// <summary>The household last opened from the population panel, to show the next one.</summary>
        static uint s_LastShown;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => s_LastShown = 0;

        public bool TryPick(EntityManager em, Ray ray, float groundDistance, out InspectTarget target, out float distance)
        {
            target = default;
            distance = float.MaxValue;
            return false;
        }

        public bool Exists(EntityManager em, in InspectTarget target)
        {
            if (!em.Exists(target.Entity) || !em.HasComponent<Household>(target.Entity) || !em.HasBuffer<Person>(target.Entity))
            {
                return false;
            }

            return target.Id == 0 || IndexOf(em.GetBuffer<Person>(target.Entity, true), (ulong)target.Id) >= 0;
        }

        public void Fill(EntityManager em, in InspectTarget target, InspectView view)
        {
            SimClock clock = Clock(em);
            int today = (int)clock.DayNumber;
            if (target.Id == 0)
            {
                FillHousehold(em, target.Entity, clock, today, view);
            }
            else
            {
                FillPerson(em, target.Entity, (ulong)target.Id, clock, today, view);
            }
        }

        // ---- Opening ----

        /// <summary>Opens the inspect panel on a household (<paramref name="personId"/> 0) or one of its people.</summary>
        public static void Open(Entity household, ulong personId = 0)
        {
            InspectPanel panel = Object.FindAnyObjectByType<InspectPanel>();
            if (panel != null) panel.Show(Instance, new InspectTarget(household, (long)personId));
        }

        /// <summary>Opens the inspect panel on a building, from a home, work or school link.</summary>
        static void OpenBuilding(Entity building)
        {
            InspectPanel panel = Object.FindAnyObjectByType<InspectPanel>();
            if (panel != null) panel.Show(BuildingInspector.Instance, new InspectTarget(building));
        }

        /// <summary>
        /// Opens the household after the one last opened this way, by id, back
        /// to the first after the last: the population panel's way in.
        /// Returns false when nobody lives in the city.
        /// </summary>
        public static bool OpenNext()
        {
            World world = World.DefaultGameObjectInjectionWorld;
            if (world == null || !world.IsCreated)
            {
                return false;
            }

            EntityManager em = world.EntityManager;
            using EntityQuery query = em.CreateEntityQuery(ComponentType.ReadOnly<Household>());
            using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
            using NativeArray<Household> households = query.ToComponentDataArray<Household>(Allocator.Temp);
            int next = -1, first = -1;
            for (int i = 0; i < households.Length; i++)
            {
                uint id = households[i].Id;
                if (first < 0 || id < households[first].Id) first = i;
                if (id > s_LastShown && (next < 0 || id < households[next].Id)) next = i;
            }

            int chosen = next >= 0 ? next : first;
            if (chosen < 0)
            {
                return false;
            }

            s_LastShown = households[chosen].Id;
            Open(entities[chosen]);
            return true;
        }

        /// <summary>
        /// The residents section of the building panel: who lives in the
        /// building's homes (<see cref="Household.HomeBuilding"/>), each a link
        /// to their household. While the city only has stand-in homes, which
        /// are not in buildings, says so instead.
        /// </summary>
        public static void Residents(EntityManager em, Entity buildingEntity, in Building building, InspectView view)
        {
            using EntityQuery query = em.CreateEntityQuery(ComponentType.ReadOnly<Household>(), ComponentType.ReadOnly<Person>());
            using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
            using NativeArray<Household> households = query.ToComponentDataArray<Household>(Allocator.Temp);
            var living = new List<(uint id, int index)>();
            for (int i = 0; i < households.Length; i++)
            {
                Household h = households[i];
                if (!h.IsHomeless && h.HomeBuilding == buildingEntity)
                {
                    living.Add((h.Id, i));
                }
            }

            if (living.Count == 0)
            {
                if (CityMarkets.Housing is StubHousingMarket)
                {
                    view.Note(Translations.T("Who lives here is not known yet: households still live in stand-in homes that are not matched to buildings."));
                }
                else
                {
                    view.Row(IconKind.Vacant, Translations.T("Nobody lives here yet"));
                }

                return;
            }

            living.Sort((a, b) => a.id.CompareTo(b.id));
            int people = 0;
            foreach (var (_, index) in living)
            {
                people += em.GetBuffer<Person>(entities[index], true).Length;
            }

            view.Row(IconKind.Residents, Translations.T("{0} living in {1}", Translations.N(people, "{0} person", "{0} people"), Translations.N(living.Count, "{0} household", "{0} households")),
                Translations.T("{0} of {1} homes taken", living.Count, building.Homes));

            int today = (int)Clock(em).DayNumber;
            foreach (var (_, index) in living)
            {
                Entity e = entities[index];
                Household h = households[index];
                DynamicBuffer<Person> members = em.GetBuffer<Person>(e, true);
                Link(view.Row(IconKind.Home, Translations.T("{0}: {1}", Translations.T(HouseholdFacts.Kind((int)h.Kind)), Ages(members, today)),
                    Translations.T("{0} a month coming in, satisfaction {1} of 100. Click to look inside.", DisplayUnits.Money(h.MonthlyIncomeCents / 100.0), h.Satisfaction),
                    HouseholdFacts.Satisfaction(h.Satisfaction).Tone), () => Open(e));
            }
        }

        // ---- The household ----

        /// <summary>The wellbeing where a housed household lives (issue #126), or null (homeless, no map).</summary>
        static WellbeingBreakdown HomeWellbeing(EntityManager em, in Household h)
        {
            if (h.IsHomeless) return null;
            Wellbeing map = WellbeingSession.Current(em);
            return map?.At(h.HomePosition.x, h.HomePosition.z);
        }

        /// <summary>The wellbeing row: the index, and the weakest and strongest parts where they live.</summary>
        static void WellbeingRow(InspectView view, WellbeingBreakdown b)
        {
            int weakest = -1, strongest = -1;
            for (int p = 0; p < Wellbeing.PartCount; p++)
            {
                if (!b.Present[p]) continue;
                if (weakest < 0 || b.Grades[p] < b.Grades[weakest]) weakest = p;
                if (strongest < 0 || b.Grades[p] > b.Grades[strongest]) strongest = p;
            }

            string detail = weakest < 0 ? Translations.T("Nothing measured here yet")
                : weakest == strongest ? WellbeingOverlay.PartLine((WellbeingPart)weakest, b)
                : Translations.T("Weakest: {0}. Strongest: {1}", WellbeingOverlay.PartLine((WellbeingPart)weakest, b), WellbeingOverlay.PartLine((WellbeingPart)strongest, b));
            FactTone tone = b.Index >= 60f ? FactTone.Good : b.Index >= 45f ? FactTone.Normal : b.Index >= 30f ? FactTone.Warning : FactTone.Bad;
            view.Row(IconKind.Health, Translations.T("Wellbeing where they live: {0} of 100, {1}", Mathf.RoundToInt(b.Index), Translations.T(Wellbeing.IndexLabel(b.Index))),
                detail, tone);
        }

        static void FillHousehold(EntityManager em, Entity e, in SimClock clock, int today, InspectView view)
        {
            // Before the buffers are read: building the wellbeing map may set up the services' singletons.
            WellbeingBreakdown wellbeing = HomeWellbeing(em, em.GetComponentData<Household>(e));
            Household h = em.GetComponentData<Household>(e);
            DynamicBuffer<Person> members = em.GetBuffer<Person>(e, true);
            PeopleSettings settings = Settings(em);

            view.Title(IconKind.Home, Translations.T(HouseholdFacts.Kind((int)h.Kind)),
                Translations.T("{0} · here since {1}", Translations.N(members.Length, "{0} person", "{0} people"), GameDates.Day(h.MovedInDay * GameCalendar.MsPerDay)));

            // Home.
            if (h.IsHomeless)
            {
                // Homelessness lasts (issue #268): in a shelter or sleeping rough, looking for a home every month.
                string months = h.HomelessMonths > 0 ? Translations.N(h.HomelessMonths, "homeless for {0} month", "homeless for {0} months") : Translations.T("homeless since this month");
                view.Row(IconKind.Home,
                    h.Sheltered ? Translations.T("Homeless, in a shelter: no home they can afford") : Translations.T("Homeless, sleeping rough: no home they can afford"),
                    h.OnNotice ? Translations.T("{0}; evicted, still looking for a home here", months) : Translations.T("{0}; they look for a home every month", months),
                    h.Sheltered ? FactTone.Warning : FactTone.Bad);
            }
            else
            {
                Entity home = h.HomeBuilding != Entity.Null && em.Exists(h.HomeBuilding) && em.HasComponent<Building>(h.HomeBuilding) ? h.HomeBuilding : Entity.Null;
                HomeOffer offer = CityMarkets.Housing.Get(h.HomeId);
                string rooms = offer.Bedrooms > 0 ? Translations.N(offer.Bedrooms, "{0} bedroom", "{0} bedrooms") : null;
                VisualElement row = view.Row(IconKind.Home, home != Entity.Null ? Translations.T("Home: {0}", BuildingName(em, home)) : Translations.T("Home: a stand-in flat"),
                    rooms != null ? Translations.T("{0}, quality {1} of 100", rooms, offer.Quality) : null);
                if (home != Entity.Null) Link(row, () => OpenBuilding(home));
            }

            // Money.
            int costs = HouseholdRules.LivingCosts(members.AsNativeArray(), today, settings);
            view.Section(IconKind.Money, Translations.T("Money, last month"));
            view.Row(IconKind.Income, Translations.T("Income: {0}", DisplayUnits.Money(h.MonthlyIncomeCents / 100.0)),
                Translations.T("Wages, pensions and benefits. This month so far: {0}", DisplayUnits.Money(h.IncomeThisMonthCents / 100.0)));
            view.Row(IconKind.Expense, Translations.T("Rent: {0} ({1} of income)", DisplayUnits.Money(h.MonthlyRentCents / 100.0),
                    DisplayUnits.Permille(HouseholdFacts.SharePermille(h.MonthlyRentCents, h.MonthlyIncomeCents))),
                Translations.T("Under 30% of income is easy; over 50% makes a household unhappy"),
                HouseholdFacts.RentTone(h.MonthlyRentCents, h.MonthlyIncomeCents));
            view.Row(IconKind.Shop, Translations.T("Living costs: {0}", DisplayUnits.Money(costs / 100.0)), Translations.T("Food, clothes and bills"));
            // The car bill (issue #575): this month so far, its kilometres as the household's car trips drove them.
            GameCalendar.CivilFromDays(today, out int carYear, out _, out _);
            OpenSkylines.Core.Transport.CarBill cars = OpenSkylines.Simulation.People.HouseholdCarBills.SoFar(em.World, h, carYear);
            if (h.Cars > 0 || cars.Running > 0)
            {
                view.Row(IconKind.Traffic, Translations.T("Cars: {0} this month so far", DisplayUnits.Money(cars.Running / 100.0)),
                    Translations.T("Owning {0}, insurance and road tax {1}, upkeep {2}, fuel {3}, charging {4}",
                        DisplayUnits.Money(cars.Owning / 100.0), DisplayUnits.Money(cars.Insurance / 100.0), DisplayUnits.Money(cars.Upkeep / 100.0),
                        DisplayUnits.Money(cars.Fuel / 100.0), DisplayUnits.Money(cars.Charging / 100.0)));
            }
            view.Row(IconKind.Savings, h.CashCents < 0 ? Translations.T("Debt: {0}", DisplayUnits.Money(-h.CashCents / 100.0)) : Translations.T("Savings: {0}", DisplayUnits.Money(h.CashCents / 100.0)),
                null, HouseholdFacts.SavingsTone(h.CashCents, costs + h.MonthlyRentCents));

            // How they feel and get about.
            view.Section(IconKind.Opinion, Translations.T("Life here"));
            view.Row(IconKind.Opinion, Translations.T("{0}: {1} of 100", Translations.T(HouseholdFacts.Satisfaction(h.Satisfaction).English), h.Satisfaction),
                Translations.T("Jobs, money, quality of life, commute, health and a place of worship nearby all count"),
                HouseholdFacts.Satisfaction(h.Satisfaction).Tone);
            if (wellbeing != null) WellbeingRow(view, wellbeing);
            if (h.CommuteMinutes > 0)
            {
                view.Row(IconKind.Clock, Translations.T("Commute: {0} min", h.CommuteMinutes), Translations.T("Average of its workers and pupils, from the last trips"),
                    h.CommuteMinutes > 45 ? FactTone.Warning : FactTone.Normal);
            }

            view.Row(IconKind.Traffic, h.Cars == 0 ? Translations.T("No car") : Translations.T("{0}, {1} electric", Translations.N(h.Cars, "{0} car", "{0} cars"), h.ElectricCars),
                Translations.T("Bought and sold as income changes; parked at home when nobody drives them"));

            // Members.
            view.Section(IconKind.Residents, Translations.N(members.Length, "{0} person", "{0} people"));
            for (int i = 0; i < members.Length; i++)
            {
                Person p = members[i];
                ulong id = p.Id;
                Link(view.Row(ActivityIcon(p.Activity), Translations.T("{0}, {1}: {2}", Translations.TC("household", HouseholdFacts.Role((int)p.Role)),
                        Demography.AgeOn(p.BirthDay, today), Doing(p)),
                    Translations.T("Click to look at this person")), () => Open(e, id));
            }

            Trips(em, e, h, members, clock, 0, view);
        }

        // ---- A person ----

        static void FillPerson(EntityManager em, Entity e, ulong personId, in SimClock clock, int today, InspectView view)
        {
            Household h = em.GetComponentData<Household>(e);
            DynamicBuffer<Person> members = em.GetBuffer<Person>(e, true);
            Person p = members[IndexOf(members, personId)];
            int age = Demography.AgeOn(p.BirthDay, today);

            view.Title(IconKind.Person, Translations.T("{0}, aged {1}", Translations.TC("household", HouseholdFacts.Role((int)p.Role)), age),
                Translations.T("{0} · born {1}", p.Sex == Sex.Female ? Translations.T("Woman") : Translations.T("Man"), GameDates.Day(p.BirthDay * GameCalendar.MsPerDay)));

            Link(view.Row(IconKind.Home, Translations.T("Household: {0}", Translations.T(HouseholdFacts.Kind((int)h.Kind))), Translations.T("Click to look at the whole household")),
                () => Open(e));

            view.Row(ActivityIcon(p.Activity), Doing(p));
            view.Row(IconKind.Health, Translations.T("Health: {0} of 100", p.Health), Translations.T("Moves with age and healthcare; poor health raises the chance of dying"),
                HouseholdFacts.HealthTone(p.Health));
            view.Row(IconKind.Graduate, Translations.T(HouseholdFacts.Education((int)p.Education)), Translations.T("Highest education completed"));
            if (age >= Demography.AdultAge)
            {
                view.Row(IconKind.Work, Translations.T("Skill: {0}", Translations.TC("skill", HouseholdFacts.Skill((int)p.Skill))),
                    Translations.N(p.DaysWorked, "Worked {0} day in all", "Worked {0} days in all"));
            }

            if (p.IsReligious) view.Row(IconKind.Religious, Translations.T("Religious"), Translations.T("Happier with a place of worship nearby"));

            if (p.HasJob)
            {
                view.Section(IconKind.Work, Translations.T("Work"));
                view.Row(IconKind.Money, Translations.T("{0} a month", DisplayUnits.Money(p.MonthlyWageCents / 100.0)), Translations.T("Gross wage"));
                view.Row(IconKind.Clock, Translations.T("Starts at {0}", Clock(p.ShiftStartMinute)));
                Place(em, h, p.Work, CityMarkets.Jobs is StubJobMarket, view);
            }
            else if (p.Activity == Activity.JobSeeking)
            {
                view.Row(IconKind.JobSeeking, Translations.N(p.MonthsSeeking, "Looking for work for {0} month", "Looking for work for {0} months"),
                    null, p.MonthsSeeking >= 6 ? FactTone.Bad : FactTone.Warning);
            }

            if ((p.Activity == Activity.Pupil || p.Activity == Activity.Student) && p.School.IsSet)
            {
                view.Section(p.Activity == Activity.Pupil ? IconKind.Pupil : IconKind.Graduate, p.Activity == Activity.Pupil ? Translations.T("School") : Translations.T("University"));
                Place(em, h, p.School, Simulation.Services.ServiceCityLife.IsStandInPlace(p.School), view);
            }

            Trips(em, e, h, members, clock, personId, view);
        }

        /// <summary>Where someone works or studies: the building (a link) when it is one, else how far.</summary>
        static void Place(EntityManager em, in Household h, PlaceRef place, bool standIn, InspectView view)
        {
            if (place.Kind == PlaceKind.Outside)
            {
                view.Row(IconKind.Departures, Translations.T("Outside the city"), Translations.T("Commutes across the map edge"));
                return;
            }

            float metres = math.distance(h.HomePosition, place.Position);
            Entity building = standIn ? Entity.Null : BuildingAt(em, place.Position);
            if (building != Entity.Null)
            {
                Link(view.Row(IconKind.Building, BuildingName(em, building), Translations.T("{0} from home. Click to look at the building.", DisplayUnits.Length(metres))),
                    () => OpenBuilding(building));
            }
            else
            {
                view.Row(IconKind.Building, Translations.T("{0} from home", DisplayUnits.Length(metres)));
            }
        }

        // ---- Trips ----

        /// <summary>
        /// The day's trips of the household, or of one person: planned again
        /// exactly as the morning's plan made them (same seed, every trip, not
        /// only the sample driven at fast paces), those already begun in green.
        /// </summary>
        static void Trips(EntityManager em, Entity e, in Household h, DynamicBuffer<Person> members, in SimClock clock, ulong personId, InspectView view)
        {
            var queue = new NativeQueue<TripRequest>(Allocator.TempJob);
            List<TripRequest> trips;
            try
            {
                DayPlanner.Plan(e, h, members.AsNativeArray(), (int)clock.DayNumber, clock.WorldSeed, 1, SchoolCalendar.Current,
                    PublicHolidayCalendar.Current.At((int)clock.DayNumber), queue.AsParallelWriter());
                trips = new List<TripRequest>(queue.Count);
                while (queue.TryDequeue(out TripRequest t))
                {
                    if (personId == 0 || t.PersonId == personId) trips.Add(t);
                }
            }
            finally
            {
                queue.Dispose();
            }

            trips.Sort(new DayPlanner.DepartureOrder());
            view.Section(IconKind.Calendar, Translations.N(trips.Count, "{0} trip today", "{0} trips today"));
            if (trips.Count == 0)
            {
                view.Note(h.IsHomeless ? Translations.T("Without a home there is nowhere to set out from.") : Translations.T("Staying in today."));
                return;
            }

            foreach (TripRequest t in trips)
            {
                bool begun = t.DepartCalendarMs <= clock.CalendarMs;
                float metres = math.distance(t.From.Position, t.To.Position);
                string who = personId != 0 ? null : Who(members, t.PersonId, (int)clock.DayNumber);
                string text = who == null
                    ? Translations.T("{0} {1}", GameDates.Time(t.DepartCalendarMs), Translations.T(HouseholdFacts.Purpose((int)t.Purpose)))
                    : Translations.T("{0} {1}: {2}", GameDates.Time(t.DepartCalendarMs), Translations.T(HouseholdFacts.Purpose((int)t.Purpose)), who);
                int minutes = DayPlanner.EstimateTravelSeconds(metres, t.CarAvailable != 0 && metres > 1500f) / 60;
                string tooltip = t.CarAvailable != 0
                    ? Translations.T("{0}, about {1} min; a car is free for it", DisplayUnits.Length(metres), minutes)
                    : Translations.T("{0}, about {1} min", DisplayUnits.Length(metres), minutes);
                view.Row(PurposeIcon(t.Purpose), text, tooltip, begun ? FactTone.Good : FactTone.Normal);
            }

            int sampleEvery = SampleEvery(em);
            if (sampleEvery > 1)
            {
                view.Note(Translations.T("At this pace only one trip in {0} is driven on the roads; every trip is listed.", sampleEvery));
            }
        }

        // ---- Helpers ----

        /// <summary>A link row: clicking it opens something else in the panel.</summary>
        static void Link(VisualElement row, System.Action open)
        {
            row.Add(new Icon(IconKind.Next).Classes("os-lead-sm"));
            row.RegisterCallback<ClickEvent>(_ => open());
        }

        static string Doing(in Person p)
        {
            if (p.Activity == Activity.Working && p.Work.Kind == PlaceKind.Outside)
            {
                return Translations.T("Working outside the city");
            }

            return Translations.T(HouseholdFacts.Activity((int)p.Activity));
        }

        static string Who(DynamicBuffer<Person> members, ulong personId, int today)
        {
            int i = IndexOf(members, personId);
            return i < 0 ? Translations.T("someone who left") :
                Translations.T("{0}, {1}", Translations.TC("household", HouseholdFacts.Role((int)members[i].Role)), Demography.AgeOn(members[i].BirthDay, today));
        }

        /// <summary>The members' ages, eldest first: "42, 40, 9".</summary>
        static string Ages(DynamicBuffer<Person> members, int today)
        {
            var ages = new List<int>(members.Length);
            for (int i = 0; i < members.Length; i++) ages.Add(Demography.AgeOn(members[i].BirthDay, today));
            ages.Sort((a, b) => b.CompareTo(a));
            return string.Join(", ", ages);
        }

        static int IndexOf(DynamicBuffer<Person> members, ulong personId)
        {
            for (int i = 0; i < members.Length; i++)
            {
                if (members[i].Id == personId) return i;
            }

            return -1;
        }

        /// <summary>The building standing on a point, or Entity.Null.</summary>
        static Entity BuildingAt(EntityManager em, float3 position)
        {
            using EntityQuery query = em.CreateEntityQuery(ComponentType.ReadOnly<Building>());
            using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
            using NativeArray<Building> buildings = query.ToComponentDataArray<Building>(Allocator.Temp);
            var p = new float2(position.x, position.z);
            for (int i = 0; i < buildings.Length; i++)
            {
                if (buildings[i].Footprint.Contains(p, 0.5f)) return entities[i];
            }

            return Entity.Null;
        }

        static string BuildingName(EntityManager em, Entity building)
        {
            Building b = em.GetComponentData<Building>(building);
            ZoneRules zone = ZoneCatalog.FromValue(b.Zone);
            return zone != null ? Translations.T(zone.Name) : Translations.T("Building");
        }

        static string Clock(int minuteOfDay) => $"{minuteOfDay / 60 % 24:00}:{minuteOfDay % 60:00}";

        static SimClock Clock(EntityManager em)
        {
            using EntityQuery query = em.CreateEntityQuery(typeof(SimClock));
            return query.TryGetSingleton(out SimClock clock) ? clock : default;
        }

        static PeopleSettings Settings(EntityManager em)
        {
            using EntityQuery query = em.CreateEntityQuery(typeof(PeopleSingleton), typeof(PeopleSettings));
            return query.TryGetSingleton(out PeopleSettings settings) ? settings : PeopleSettings.Default;
        }

        static int SampleEvery(EntityManager em)
        {
            using EntityQuery query = em.CreateEntityQuery(typeof(PeopleSingleton), typeof(TripExchange));
            return query.TryGetSingleton(out TripExchange exchange) ? exchange.SampleEvery : 1;
        }

        static IconKind ActivityIcon(Activity activity) => activity switch
        {
            Activity.Infant => IconKind.Infant,
            Activity.Pupil => IconKind.Pupil,
            Activity.Student => IconKind.Graduate,
            Activity.Working => IconKind.Work,
            Activity.JobSeeking => IconKind.JobSeeking,
            _ => IconKind.Retired,
        };

        static IconKind PurposeIcon(TripPurpose purpose) => purpose switch
        {
            TripPurpose.Work => IconKind.Work,
            TripPurpose.School => IconKind.Pupil,
            TripPurpose.Escort => IconKind.Pupil,
            TripPurpose.Shopping => IconKind.Shop,
            TripPurpose.Leisure => IconKind.Trees,
            _ => IconKind.Home,
        };
    }
}
