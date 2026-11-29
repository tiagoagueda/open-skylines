using System;
using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Notifications;
using OpenSkylines.Core.People;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Services;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Terrain.Layers;
using OpenSkylines.Core.Utilities;
using OpenSkylines.Simulation.People;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Services
{
    /// <summary>
    /// What disease means for the rest of the game today (issue #290): who is
    /// ill (they make no trips, <see cref="DayPlanSystem"/>), and the chronic
    /// ill health of living by polluted water (<see cref="HouseholdMonthSystem"/>).
    /// The ill are worked out each morning from saved state, so they are not saved.
    /// </summary>
    public static class DiseaseSession
    {
        static readonly HashSet<ulong> s_Ill = new HashSet<ulong>();

        /// <summary>People ill today, by person id (empty before the first morning).</summary>
        public static IReadOnlyCollection<ulong> IllToday => s_Ill;

        public static bool IsIll(ulong personId) => s_Ill.Contains(personId);

        /// <summary>The same, for the day's plan to look people up in.</summary>
        internal static HashSet<ulong> Ill => s_Ill;

        internal static void SetIll(HashSet<ulong> ill)
        {
            s_Ill.Clear();
            if (ill != null) s_Ill.UnionWith(ill);
        }

        /// <summary>Raw-sewage ppm in the water at or near a place (a riverside home), as wellbeing reads it; 0 with no map.</summary>
        public static float WaterPpmNear(float x, float z)
        {
            NumberLayer water = MapSession.HasMap ? MapSession.Current.NumberLayers.Get(SurfaceWaterPollution.LayerName) : null;
            if (water == null) return 0f;
            const float reach = Wellbeing.ShoreReach;
            float ppm = water.Sample(x, z);
            ppm = math.max(ppm, water.Sample(x - reach, z));
            ppm = math.max(ppm, water.Sample(x + reach, z));
            ppm = math.max(ppm, water.Sample(x, z - reach));
            return math.max(ppm, water.Sample(x, z + reach));
        }

        /// <summary>Health points chronic illness from polluted water nearby takes (<see cref="DiseaseRules.WaterHealthPenalty"/>).</summary>
        public static int ChronicPenaltyAt(float3 home) => DiseaseRules.WaterHealthPenalty(WaterPpmNear(home.x, home.z));

        public static void Reset() => s_Ill.Clear();

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => Reset();
    }

    /// <summary>
    /// Infectious disease (issue #290, docs/design/SERVICES.md "Disease"), on
    /// <see cref="Epidemics"/>. Every morning:
    /// <list type="bullet">
    /// <item>counts each neighbourhood's people, homes, those a clinic serves,
    /// those with this season's flu vaccine and the environmental risk at
    /// their homes (sewage and dirty wells, rubbish, polluted water), and steps
    /// every disease a day;</item>
    /// <item>works out who is ill (they stay home from work and school), and
    /// what comes of each new case: death (by age, health and the care at
    /// home), an ambulance (<see cref="HealthCare.Report"/>, <see cref="EmergencyCause.Disease"/>),
    /// or a hospital bed (<see cref="HealthCare.SetExtraInpatients"/>);</item>
    /// <item>tells the player when an outbreak takes hold.</item>
    /// </list>
    /// Saved by <see cref="DiseaseSaveSection"/>.
    /// </summary>
    [UpdateInGroup(typeof(PeopleSystemGroup))]
    [UpdateAfter(typeof(HealthSystem))]
    [UpdateAfter(typeof(HouseholdMonthSystem))]
    [UpdateBefore(typeof(DayPlanSystem))]
    public sealed partial class DiseaseSystem : SystemBase
    {
        /// <summary>Random stream of the time of day a disease emergency is called.</summary>
        public const uint StreamId = 0x44495301u; // "DIS" 1

        /// <summary>The world's diseases.</summary>
        public Epidemics Epidemics { get; } = new Epidemics();

        /// <summary>People ill this morning (all diseases).</summary>
        public int IllToday { get; private set; }

        protected override void OnCreate()
        {
            RequireForUpdate<SimClock>();
            RequireForUpdate<PeopleSingleton>();

            // The epidemic disaster (issue #353) brings its disease into these.
            OpenSkylines.Core.Disasters.EpidemicDisaster.Diseases = Epidemics;
        }

        protected override void OnDestroy()
        {
            DiseaseSession.Reset();
            if (OpenSkylines.Core.Disasters.EpidemicDisaster.Diseases == Epidemics) OpenSkylines.Core.Disasters.EpidemicDisaster.Diseases = null;
        }

        /// <summary>The diseases of a world, or null when it has none.</summary>
        public static Epidemics Of(World world) => world == null || !world.IsCreated ? null : world.GetExistingSystemManaged<DiseaseSystem>()?.Epidemics;

        /// <summary>A game without disease state was loaded: start afresh.</summary>
        internal void Reset()
        {
            Epidemics.Clear();
            DiseaseSession.Reset();
            IllToday = 0;
        }

        protected override void OnUpdate()
        {
            SimClock clock = SystemAPI.GetSingleton<SimClock>();
            if (!clock.StartedNewDay) return;
            CompleteDependency();
            Day(clock);
        }

        struct Home
        {
            public Entity Entity;
            public long Cell;
            public bool Vaccines;
        }

        void Day(SimClock clock)
        {
            int today = (int)clock.DayNumber;
            GameCalendar.CivilFromDays(today, out int year, out int month, out _);
            int seasonYear = DiseaseRules.SeasonYear(year, month);
            bool weekday = DayPlanner.DayOfWeek(today) < 5;
            bool schoolHoliday = SchoolCalendar.Current.IsSchoolHoliday(today);
            uint seed = clock.WorldSeed;
            if (clock.StartedNewMonth) Epidemics.StartMonth();

            ServiceCoverageMap coverage = ServiceBuildings.Coverage(EntityManager);
            WasteLedger waste = WasteCollectionSystem.Of(World);
            var cells = new SortedDictionary<long, DiseaseCell>();
            var homesSeen = new HashSet<int>();
            var homes = new List<Home>();
            using NativeArray<Entity> households = HouseholdOps.SortedHouseholds(EntityManager, Allocator.Temp);

            // The neighbourhoods as they are this morning.
            foreach (Entity e in households)
            {
                Household h = EntityManager.GetComponentData<Household>(e);
                DynamicBuffer<Person> members = EntityManager.GetBuffer<Person>(e, true);
                if (members.Length == 0) continue;
                float3 at = h.HomePosition;
                long cell = DiseaseRules.CellOf(at.x, at.z);
                bool clinic = !h.IsHomeless && coverage.ServedBy(at.x, at.z, HealthRules.ClinicCategory) != 0;
                int risk = h.IsHomeless && !h.Sheltered ? 50 : DiseaseRules.EnvironmentRisk(
                    CityMarkets.Hazards.At(at).HealthPenalty, waste?.NuisanceAt(at.x, at.z) ?? 0, DiseaseSession.WaterPpmNear(at.x, at.z));
                cells.TryGetValue(cell, out DiseaseCell c);
                c.Cell = cell;
                c.People += members.Length;
                if (!h.IsHomeless && homesSeen.Add(h.HomeId)) c.Homes++;
                if (clinic) c.ClinicPeople += members.Length;
                c.RiskPoints += (long)risk * members.Length;
                for (int i = 0; i < members.Length; i++)
                {
                    Person p = members[i];
                    int uptake = DiseaseRules.VaccineUptakePercent(Demography.AgeOn(p.BirthDay, today), clinic, Epidemics.Campaign);
                    if (DiseaseRules.Vaccinated(seed, p.Id, seasonYear, uptake)) c.VaccinatedPeople++;
                }

                cells[cell] = c;
                homes.Add(new Home { Entity = e, Cell = cell, Vaccines = clinic });
            }

            var list = new List<DiseaseCell>(cells.Values);

            // Epidemics (issue #353): one whose day has come brings its cases into today's step.
            var news = new List<EpidemicNews>();
            Epidemics.Outbreaks.Day(Epidemics, today, list, seed, news);
            Epidemics.Step(month, schoolHoliday, list);
            Cases(clock, today, seasonYear, weekday, schoolHoliday || EpidemicRules.SchoolsShut(Epidemics.Response), homes, cells);
            foreach (EpidemicNews n in news) Tell(clock, today, n);
        }

        static float3 StartOf(Epidemic e)
        {
            DiseaseRules.CentreOf(e.StartCell, out float x, out float z);
            return new float3(x, MapSession.GroundHeight(x, z), z);
        }

        /// <summary>The epidemic's warning, its arrival and its end, as notifications (issue #353).</summary>
        void Tell(SimClock clock, int today, EpidemicNews news)
        {
            Epidemic e = news.Epidemic;
            string name = Translations.T(e.Name);
            switch (news.Kind)
            {
                case EpidemicNewsKind.Reported:
                    NotificationFeed.Post(clock.CalendarMs, NotificationArea.Services, Importance.Critical,
                        Translations.T("Epidemic warning: {0}", name),
                        Translations.T("{0} is spreading abroad and is expected here in about {1} days. There is no vaccine. Advise the public, ready the hospitals, and be prepared to shut the schools or lock the city down.",
                            name, e.DaysToArrival(today)), alert: AlertKind.DisasterWarning);
                    break;
                case EpidemicNewsKind.Arrived:
                    NotificationFeed.Post(clock.CalendarMs, NotificationArea.Services, Importance.Critical,
                        Translations.T("Epidemic: {0}", name),
                        e.Kind == EpidemicType.Cholera
                            ? Translations.T("Cholera has been found in the city. It spreads through sewage and dirty water: clean water, sewers and rubbish collection stop it; hospitals save the ill.")
                            : Translations.T("The first cases of {0} are in the city. Public health advice, shutting the schools and a lockdown slow it; clinics and hospitals save lives.", name),
                        StartOf(e));
                    break;
                case EpidemicNewsKind.Over:
                    NotificationFeed.Post(clock.CalendarMs, NotificationArea.Services, Importance.Notable,
                        Translations.T("Epidemic over: {0}", name),
                        Translations.T("{0} fell ill and {1} died. The response can now be lifted.", e.Totals.Cases, e.Totals.Deaths));
                    break;
            }
        }

        /// <summary>Who is ill today, and what comes of each new case.</summary>
        void Cases(SimClock clock, int today, int seasonYear, bool weekday, bool schoolHoliday, List<Home> homes, SortedDictionary<long, DiseaseCell> cells)
        {
            uint seed = clock.WorldSeed;
            HealthCare care = HealthSystem.CareOf(World);
            int occupancy = care?.CityOccupancyBp ?? 0;
            int sampleEvery = TripSampling.SampleEvery(clock.Pace);
            long dayStart = clock.DayNumber * GameCalendar.MsPerDay;
            var pathogens = new List<Pathogen>(Epidemics.Pathogens);
            var ill = new HashSet<ulong>();
            var illBy = new long[pathogens.Count];
            var deaths = new List<(Entity household, ulong person, string pathogen)>();
            DiseaseStats month = Epidemics.Month;
            Epidemics.Discharge(today);

            foreach (Home home in homes)
            {
                Household h = EntityManager.GetComponentData<Household>(home.Entity);
                DynamicBuffer<Person> members = EntityManager.GetBuffer<Person>(home.Entity, true);
                cells.TryGetValue(home.Cell, out DiseaseCell cell);
                for (int k = 0; k < pathogens.Count; k++)
                {
                    Pathogen pathogen = pathogens[k];
                    long infected = Epidemics.InfectedPpb(pathogen.Id, home.Cell);
                    if (infected <= 0) continue;
                    int protectedPpm = cell.ProtectedPpm(pathogen.VaccinePercent);
                    for (int i = 0; i < members.Length; i++)
                    {
                        Person p = members[i];
                        int age = Demography.AgeOn(p.BirthDay, today);
                        bool vaccinated = pathogen.VaccinePercent > 0
                            && DiseaseRules.Vaccinated(seed, p.Id, seasonYear, DiseaseRules.VaccineUptakePercent(age, home.Vaccines, Epidemics.Campaign));
                        if (!DiseaseRules.IsIll(seed, pathogen, p.Id, today, infected, vaccinated, protectedPpm, out bool starts)) continue;
                        if (ill.Add(p.Id))
                        {
                            if (weekday && p.Activity == Activity.Working && p.JobId >= 0) month.WorkAbsences++;
                            if (weekday && !schoolHoliday && (p.Activity == Activity.Pupil || p.Activity == Activity.Student)) month.SchoolAbsences++;
                        }

                        illBy[k]++;
                        if (!starts) continue;
                        month.Cases++;
                        Epidemics.CountCase(pathogen.Id);
                        int severity = DiseaseRules.SeverityPercent(age, Demography.HealthMortalityPercent(p.Health, age));
                        int carePercent = DiseaseRules.CarePercent(h.IsHomeless ? 0 : CityMarkets.Life.HealthcareAccess(h.HomePosition), occupancy);
                        DiseaseRules.Outcome(seed, pathogen, p.Id, today, severity, carePercent, out bool dies, out bool critical, out bool admitted);
                        if (dies)
                        {
                            deaths.Add((home.Entity, p.Id, pathogen.Id));
                        }
                        else if (critical && care != null)
                        {
                            month.Critical++;
                            Unity.Mathematics.Random random = SimRandom.ForKey(seed, StreamId, today, p.Id ^ pathogen.Key);
                            long due = dayStart + random.NextInt(0, (int)GameCalendar.MsPerDay);
                            uint draw = random.NextUInt();
                            bool dispatch = sampleEvery <= 1 || random.NextInt(0, sampleEvery) == 0;
                            care.Report(h.Id, p.Id, age, EmergencyCause.Disease, true, h.HomePosition.x, h.HomePosition.z, due, draw, dispatch);
                        }
                        else if (admitted)
                        {
                            month.Admitted++;
                            Epidemics.Admit(today + pathogen.StayDays);
                        }
                    }
                }
            }

            care?.SetExtraInpatients(DiseaseRules.InpatientSource, Epidemics.Inpatients);
            month.PeakIll = Math.Max(month.PeakIll, ill.Count);
            IllToday = ill.Count;
            Die(deaths);
            foreach ((Entity household, ulong person, string pathogen) dead in deaths) ill.Remove(dead.person);
            for (int k = 0; k < pathogens.Count; k++) Epidemics.NoteIll(pathogens[k].Id, illBy[k]);
            DiseaseSession.SetIll(ill);

            long people = 0;
            foreach (DiseaseCell c in cells.Values) people += c.People;
            for (int k = 0; k < pathogens.Count; k++)
            {
                if (Epidemics.Announce(pathogens[k].Id, illBy[k], people))
                {
                    NotificationFeed.Post(clock.CalendarMs, NotificationArea.Services, Importance.Warning,
                        Translations.T("Outbreak: {0}", Translations.T(pathogens[k].Name)),
                        Translations.T("{0} people are ill. Clinics and vaccination slow the spread; the hospitals will fill.", illBy[k]));
                }
            }
        }

        /// <summary>The cases that did not survive: their jobs given back, the statistics counted.</summary>
        void Die(List<(Entity household, ulong person, string pathogen)> deaths)
        {
            if (deaths.Count == 0) return;
            int n = 0;
            foreach ((Entity e, ulong id, string pathogen) in deaths)
            {
                if (!EntityManager.Exists(e)) continue;
                DynamicBuffer<Person> members = EntityManager.GetBuffer<Person>(e);
                for (int i = 0; i < members.Length; i++)
                {
                    if (members[i].Id != id) continue;
                    if (members[i].JobId >= 0) CityMarkets.Jobs.Release(members[i].JobId, id);
                    members.RemoveAt(i);
                    Epidemics.CountDeath(pathogen);
                    n++;
                    break;
                }
            }

            Epidemics.Month.Deaths += n;
            if (n == 0) return;
            using (EntityQuery q = EntityManager.CreateEntityQuery(typeof(PopulationStats)))
            {
                if (q.CalculateEntityCount() == 1)
                {
                    Entity statsEntity = q.GetSingletonEntity();
                    PopulationStats stats = EntityManager.GetComponentData<PopulationStats>(statsEntity);
                    stats.DeathsThisMonth += n;
                    stats.DeathsThisYear += n;
                    EntityManager.SetComponentData(statsEntity, stats);
                }
            }

            HouseholdOps.RemoveEmptyHouseholds(EntityManager);
        }
    }

    /// <summary>
    /// Disease in saved games (<see cref="Epidemics.Write"/>): the vaccination
    /// campaign, this and last month's numbers, every disease (its rates, so
    /// an epidemic's own survives) with its neighbourhoods (people, shares
    /// infected and immune, today's new infections), cases seeded for the next
    /// day, and the patients in hospital by the day they go home. A save
    /// without it had no disease.
    /// </summary>
    [SaveSection]
    public sealed class DiseaseSaveSection : SaveSection
    {
        public override string Id => "services.disease";
        public override int Version => Epidemics.SaveVersion;
        public override int Order => 547;

        public override void Write(SaveWriter w)
        {
            DiseaseSystem system = w.EntityManager.World.GetExistingSystemManaged<DiseaseSystem>();
            w.Out.Write(system != null);
            system?.Epidemics.Write(w.Out);
        }

        public override void Read(SaveReader r)
        {
            DiseaseSystem system = r.EntityManager.World.GetExistingSystemManaged<DiseaseSystem>();
            if (!r.In.ReadBoolean())
            {
                system?.Reset();
                return;
            }

            Epidemics epidemics = system?.Epidemics ?? new Epidemics();
            epidemics.Read(r.In, r.Version);
            DiseaseSession.Reset();
        }

        public override void ReadMissing(SaveReader r) =>
            r.EntityManager.World.GetExistingSystemManaged<DiseaseSystem>()?.Reset();
    }
}
