using System;
using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Disasters;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Notifications;
using OpenSkylines.Core.People;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Services;
using OpenSkylines.Simulation.Services;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.People
{
    /// <summary>
    /// Shelters and evacuation (issue #358, docs/design/SERVICES.md
    /// "Emergency shelters and evacuation"). Each step it follows the city's
    /// warnings (<see cref="Warnings"/>, issue #357: a warning of a flood, a
    /// dam break, a tsunami, a wildfire... orders its area evacuated, all
    /// clear lifts it); then, at once after an order or a lift and every game
    /// hour while an evacuation is on, runs the <see cref="EvacuationLedger"/>
    /// over the city's housed households, its open shelters and its roads out
    /// of the map, and puts the trips it asks for into the day's schedule:
    /// each household leaving goes as one <see cref="TripPurpose.Evacuation"/>
    /// trip to its shelter or out of town (its other trips today are dropped)
    /// and, once the order is lifted, one trip home. While away a household
    /// plans no trips (<see cref="DayPlanSystem"/>). Notices when an
    /// evacuation is ordered and lifted. Deterministic (the ledger's order
    /// and draws), saved by <see cref="EvacuationSaveSection"/>; the trips are
    /// saved with the people's schedule.
    /// </summary>
    [UpdateInGroup(typeof(PeopleSystemGroup))]
    [UpdateAfter(typeof(DayPlanSystem))]
    [UpdateBefore(typeof(TripDispatchSystem))]
    public sealed partial class EvacuationSystem : SystemBase
    {
        /// <summary>Low bits of an evacuation trip's id: above any day schedule's own numbering.</summary>
        const uint TripIdTag = 0x4000_0000u;

        /// <summary>
        /// The city's warnings active now (issue #357), read each step; null
        /// (the default) reads the game's warning centre
        /// (<c>WarningSession.Centre.Active</c>). The evacuation follows those
        /// of the kinds people should leave for (<see cref="EvacuationWarnings"/>).
        /// </summary>
        public static Func<IReadOnlyList<DisasterWarning>> Warnings;

        /// <summary>The world's evacuation: zones in force, households away, people in each shelter.</summary>
        public EvacuationLedger Ledger { get; } = new EvacuationLedger();

        protected override void OnCreate()
        {
            RequireForUpdate<SimClock>();
            RequireForUpdate<PeopleSingleton>();
        }

        protected override void OnUpdate()
        {
            SimClock clock = SystemAPI.GetSingleton<SimClock>();
            long now = clock.CalendarMs;
            // The game's warning centre (issue #357), unless a test or a mod hands it its own.
            Func<IReadOnlyList<DisasterWarning>> source = Warnings;
            IReadOnlyList<DisasterWarning> active = source != null ? source() : OpenSkylines.Simulation.Disasters.WarningSession.Centre.Active;
            EvacuationWarnings.Follow(Ledger, active, now);

            bool newHour = Hour(clock.CalendarMs) != Hour(clock.PreviousCalendarMs);
            if (!Ledger.Pending && !(newHour && Ledger.Busy)) return;
            CompleteDependency();
            Run(EntityManager, Ledger, clock);
        }

        static long Hour(long calendarMs)
        {
            long h = calendarMs / GameCalendar.MsPerHour;
            return calendarMs % GameCalendar.MsPerHour < 0 ? h - 1 : h;
        }

        /// <summary>The evacuation of a world, or null when it has no such system.</summary>
        public static EvacuationLedger Of(World world) => world == null || !world.IsCreated ? null : world.GetExistingSystemManaged<EvacuationSystem>()?.Ledger;

        /// <summary>Whether a household is away from home under an evacuation order now (out of harm's way, for the disasters' casualties).</summary>
        public static bool IsAway(World world, uint householdId, long nowMs) => Of(world)?.IsAway(householdId, nowMs) ?? false;

        /// <summary>Runs the evacuation now and schedules its trips: public so tests and scripts can run it. Returns the trips scheduled (the sampled ones).</summary>
        public static int Run(EntityManager em, EvacuationLedger ledger, in SimClock clock)
        {
            if (ledger == null) return 0;
            using EntityQuery pq = em.CreateEntityQuery(typeof(PeopleSingleton));
            if (!pq.TryGetSingletonEntity<PeopleSingleton>(out Entity people)) return 0;
            long now = clock.CalendarMs;

            // The housed households, with who drives, by id.
            var homes = new List<EvacuationHome>();
            var byId = new Dictionary<uint, (Entity entity, Household household, ulong driver)>();
            using (EntityQuery hq = em.CreateEntityQuery(ComponentType.ReadOnly<Household>(), ComponentType.ReadOnly<Person>()))
            using (NativeArray<Entity> entities = hq.ToEntityArray(Allocator.Temp))
            {
                foreach (Entity e in entities)
                {
                    Household h = em.GetComponentData<Household>(e);
                    if (h.IsHomeless) continue;
                    DynamicBuffer<Person> members = em.GetBuffer<Person>(e, true);
                    if (members.Length == 0) continue;
                    ulong driver = members[0].Id;
                    for (int i = 0; i < members.Length; i++)
                    {
                        if (members[i].Role == HouseholdRole.Head)
                        {
                            driver = members[i].Id;
                            break;
                        }
                    }

                    homes.Add(new EvacuationHome { HouseholdId = h.Id, X = h.HomePosition.x, Z = h.HomePosition.z, People = members.Length, Car = h.Cars > 0 });
                    byId[h.Id] = (e, h, driver);
                }
            }

            homes.Sort((a, b) => a.HouseholdId.CompareTo(b.HouseholdId));
            List<EvacuationTrip> trips = ledger.Step(now, clock.WorldSeed, homes, Shelters(em), Exits(EconomySession.Current));

            TripExchange exchange = em.GetComponentData<TripExchange>(people);
            int sampleEvery = math.max(1, exchange.SampleEvery);
            var added = new List<TripRequest>();
            var leaving = new HashSet<uint>();
            var called = new HashSet<uint>();
            foreach (EvacuationTrip t in trips)
            {
                if (!byId.TryGetValue(t.HouseholdId, out (Entity entity, Household household, ulong driver) hh)) continue;
                if (t.Leg == EvacuationLeg.Cancel)
                {
                    called.Add(t.HouseholdId);
                    continue;
                }

                if (t.Leg == EvacuationLeg.Out) leaving.Add(t.HouseholdId);
                if (EvacuationLedger.Draw(clock.WorldSeed, 0, t.HouseholdId, 3) % (ulong)sampleEvery != 0) continue;
                var home = new PlaceRef(PlaceKind.Home, hh.household.HomeId, hh.household.HomePosition);
                var away = t.ShelterId >= 0
                    ? new PlaceRef(PlaceKind.Leisure, t.ShelterId, new float3(t.X, 0f, t.Z))
                    : new PlaceRef(PlaceKind.Outside, t.ExitId, new float3(t.X, 0f, t.Z));
                bool back = t.Leg == EvacuationLeg.Back;
                long dayBits = GameCalendar.DayNumber(t.DepartMs);
                added.Add(new TripRequest
                {
                    TripId = ((ulong)(uint)dayBits << 32) | TripIdTag | ((t.HouseholdId & 0x1FFF_FFFFu) << 1) | (back ? 1u : 0u),
                    Household = hh.entity,
                    HouseholdId = t.HouseholdId,
                    PersonId = hh.driver,
                    DepartCalendarMs = t.DepartMs,
                    From = back ? away : home,
                    To = back ? home : away,
                    Purpose = back ? TripPurpose.Home : TripPurpose.Evacuation,
                    CarAvailable = (byte)(t.Car ? 1 : 0),
                    Weight = (ushort)sampleEvery,
                });
            }

            if (added.Count > 0 || leaving.Count > 0 || called.Count > 0) Merge(em, people, added, leaving, called, now);
            ShowLoads(em, ledger);
            Announce(ledger, now);
            return added.Count;
        }

        /// <summary>The open service buildings with places for evacuees (<see cref="EvacuationLedger.ShelterPlaces"/>), by id.</summary>
        public static List<ShelterPlace> Shelters(EntityManager em)
        {
            var list = new List<ShelterPlace>();
            foreach (ServiceBuilding b in ServiceBuildings.All(em))
            {
                if (!b.Open) continue;
                int places = EvacuationLedger.ShelterPlaces(ServiceRegistry.Current.Find(b.TypeKey));
                if (places > 0) list.Add(new ShelterPlace { Id = b.Id, X = b.Position.x, Z = b.Position.y, Places = places });
            }

            list.Sort((a, b) => a.Id.CompareTo(b.Id));
            return list;
        }

        /// <summary>Where the city's housed households live and how many they are, for the preview of a zone being drawn (issue #615).</summary>
        public static List<EvacuationHome> Homes(EntityManager em)
        {
            var homes = new List<EvacuationHome>();
            using EntityQuery query = em.CreateEntityQuery(ComponentType.ReadOnly<Household>(), ComponentType.ReadOnly<Person>());
            using NativeArray<Entity> entities = query.ToEntityArray(Allocator.Temp);
            foreach (Entity e in entities)
            {
                Household h = em.GetComponentData<Household>(e);
                int people = h.IsHomeless ? 0 : em.GetBuffer<Person>(e, true).Length;
                if (people > 0) homes.Add(new EvacuationHome { HouseholdId = h.Id, X = h.HomePosition.x, Z = h.HomePosition.z, People = people, Car = h.Cars > 0 });
            }

            return homes;
        }

        /// <summary>The roads out of the map (the economy's road links that carry people), by id.</summary>
        static List<EvacuationExit> Exits(EconomyWorld economy)
        {
            var list = new List<EvacuationExit>();
            if (economy == null) return list;
            foreach (ExternalLink l in economy.Links)
            {
                if (l.View.Mode != TransportMode.Road || l.View.CommutersPerDay < 0) continue;
                list.Add(new EvacuationExit { Id = l.Id, X = l.View.Position.X, Z = l.View.Position.Z });
            }

            list.Sort((a, b) => a.Id.CompareTo(b.Id));
            return list;
        }

        /// <summary>
        /// Puts the evacuation trips into the schedule in departure order, and
        /// takes out what the households leaving would have done today (and
        /// the trip out of those whose order was lifted before they left).
        /// Trips already handed to traffic stay as they are.
        /// </summary>
        static void Merge(EntityManager em, Entity people, List<TripRequest> added, HashSet<uint> leaving, HashSet<uint> called, long nowMs)
        {
            TripExchange exchange = em.GetComponentData<TripExchange>(people);
            DynamicBuffer<ScheduledTrip> schedule = em.GetBuffer<ScheduledTrip>(people);
            int cursor = math.clamp(exchange.Cursor, 0, schedule.Length);
            var list = new List<TripRequest>(schedule.Length - cursor + added.Count);
            for (int i = cursor; i < schedule.Length; i++)
            {
                TripRequest t = schedule[i].Trip;
                if (leaving.Contains(t.HouseholdId)) continue;
                if (called.Contains(t.HouseholdId) && t.Purpose == TripPurpose.Evacuation) continue;
                list.Add(t);
            }

            long nextDayMs = (GameCalendar.DayNumber(nowMs) + 1) * GameCalendar.MsPerDay;
            foreach (TripRequest t in added)
            {
                list.Add(t);
                if (t.DepartCalendarMs < nextDayMs) exchange.PlannedToday += t.Weight;
            }

            list.Sort(new DayPlanner.DepartureOrder());
            schedule = em.GetBuffer<ScheduledTrip>(people);
            schedule.Clear();
            schedule.ResizeUninitialized(list.Count);
            for (int i = 0; i < list.Count; i++) schedule[i] = new ScheduledTrip { Trip = list[i] };
            exchange.Cursor = 0;
            em.SetComponentData(people, exchange);
        }

        /// <summary>An emergency shelter's load is the people in it (a school's stays its pupils).</summary>
        static void ShowLoads(EntityManager em, EvacuationLedger ledger)
        {
            using EntityQuery q = em.CreateEntityQuery(typeof(ServiceBuilding));
            using NativeArray<Entity> entities = q.ToEntityArray(Allocator.Temp);
            foreach (Entity e in entities)
            {
                ServiceBuilding b = em.GetComponentData<ServiceBuilding>(e);
                ServiceType t = ServiceRegistry.Current.Find(b.TypeKey);
                if (t == null || t.Demand != ServiceDemand.Evacuees) continue;
                int load = ledger.PeopleIn(b.Id);
                if (load == b.Load) continue;
                b.Load = load;
                em.SetComponentData(e, b);
            }
        }

        /// <summary>Notices: an evacuation ordered (with where its people went), and lifted.</summary>
        static void Announce(EvacuationLedger ledger, long nowMs)
        {
            foreach (EvacuationZone z in ledger.Zones)
            {
                (float x, float zz) = z.Centre;
                var where = new float3(x, 0f, zz);
                string why = string.IsNullOrEmpty(z.Reason) ? Translations.T("Evacuation") : Translations.T(z.Reason);
                if (!z.Announced)
                {
                    z.Announced = true;
                    string body = z.Households == 0
                        ? Translations.T("{0}: nobody lives in the area ordered evacuated.", why)
                        : Translations.T("{0}: {1} households ({2} people) told to leave. {3} are going to shelters, {4} to family or out of town; {5} stayed at home.", why,
                            Core.Setup.DisplayUnits.Count(z.Households), Core.Setup.DisplayUnits.Count(z.People), Core.Setup.DisplayUnits.Count(z.Sheltered),
                            Core.Setup.DisplayUnits.Count(z.Elsewhere), Core.Setup.DisplayUnits.Count(z.Stayed));
                    NotificationFeed.Post(nowMs, NotificationArea.Citizens, Importance.Critical, Translations.T("Evacuation ordered"), body, where);
                    ReportToll(z, nowMs);
                }

                if (!z.InForce && !z.LiftAnnounced)
                {
                    z.LiftAnnounced = true;
                    NotificationFeed.Post(nowMs, NotificationArea.Citizens, Importance.Notable, Translations.T("Evacuation lifted"),
                        Translations.T("{0}: the evacuation order is lifted and people are going home.", why), where);
                }
            }
        }

        /// <summary>The people a warning's evacuation moved, added to its disaster's toll (<see cref="DisasterToll.Evacuated"/>).</summary>
        static void ReportToll(EvacuationZone z, long nowMs)
        {
            // A warning's own order, or the player's order of its zone (#615).
            if (z.Source != EvacuationSource.Warning && !(z.Source == EvacuationSource.Order && z.SourceId > 0)) return;
            int moved = z.People - z.Stayed;
            DisasterWarning w = OpenSkylines.Simulation.Disasters.WarningSession.Centre.Get(z.SourceId);
            DisasterScheduler scheduler = OpenSkylines.Simulation.Disasters.DisasterSession.Scheduler;
            if (moved <= 0 || w == null || scheduler == null || w.DisasterId <= 0 || w.DisasterId > int.MaxValue) return;
            Disaster d = scheduler.Get((int)w.DisasterId);
            if (d == null || d.KindId != w.Kind) return;
            scheduler.Report(d, new DisasterToll { Evacuated = moved }, nowMs);
        }

        public void Clear() => Ledger.Clear();
    }

    /// <summary>
    /// Shelters and evacuation in saved games (<see cref="EvacuationLedger.Write"/>):
    /// the zones in force and the latest lifted ones, every household told
    /// to leave and where it went, the totals. The trips are in the people's
    /// schedule. A save without it (before #358) had no evacuation.
    /// </summary>
    [SaveSection]
    public sealed class EvacuationSaveSection : SaveSection
    {
        public override string Id => "people.evacuation";
        public override int Version => EvacuationLedger.SaveVersion;

        /// <summary>After the households (450) and the service buildings it refers to by id.</summary>
        public override int Order => 551;

        public override void Write(SaveWriter w)
        {
            EvacuationLedger ledger = EvacuationSystem.Of(w.EntityManager.World);
            w.Out.Write(ledger != null);
            ledger?.Write(w.Out);
        }

        public override void Read(SaveReader r)
        {
            EvacuationLedger ledger = EvacuationSystem.Of(r.EntityManager.World);
            if (!r.In.ReadBoolean())
            {
                ledger?.Clear();
                return;
            }

            (ledger ?? new EvacuationLedger()).Read(r.In, r.Version);
        }

        public override void ReadMissing(SaveReader r) => EvacuationSystem.Of(r.EntityManager.World)?.Clear();
    }
}
