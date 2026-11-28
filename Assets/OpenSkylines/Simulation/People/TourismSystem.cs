using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Assets;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.People;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Services;
using OpenSkylines.Simulation.Assets;
using OpenSkylines.Simulation.Economy;
using OpenSkylines.Simulation.Services;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.People
{
    /// <summary>Singleton holding the world's <see cref="TourismLog"/> (issue #308).</summary>
    public sealed class TourismState : IComponentData
    {
        public TourismLog Log = new TourismLog();
    }

    /// <summary>
    /// Attractions and the tourists' days in town (issue #308, docs/ECONOMY.md
    /// "Tourists and attractions").
    /// <list type="bullet">
    /// <item>The attractions (<see cref="Attractions"/>): open, staffed service
    /// buildings whose type has an <c>attraction</c>, service buildings on a
    /// landmark asset, and the landmark assets placed by hand
    /// (<see cref="AttractionSpec.ForLandmark"/>, read from the asset catalogue).</item>
    /// <item>At the start of each day, before the economy's morning, their
    /// points together give <see cref="EconomyWorld.TourismAttractionPermille"/>,
    /// the extra leisure guests the hotels book (#307). The value is kept in the
    /// log, so a loaded game books as the one never saved.</item>
    /// <item>With it, the season of the next day's arrivals (issue #309,
    /// <see cref="TourismSeason"/>: the map's climate and hemisphere, the
    /// school calendar, the festivals, the beaches' share of the points) gives
    /// <see cref="EconomyWorld.TourismSeasonPermille"/> and
    /// <see cref="EconomyWorld.TourismBusinessSeasonPermille"/>, also kept in
    /// the log.</item>
    /// <item><see cref="OutsideVisitorSystem"/> plans the hotel guests' days
    /// out with <see cref="PlanDay"/>: trips from the hotel to sights,
    /// restaurants, shops, bars and the day's events and back, in the day's
    /// schedule; tickets come in on the budget (line <c>attractions:tickets</c>).</item>
    /// </list>
    /// Deterministic (buildings and assets by id, parties in booking order,
    /// draws keyed by seed, day and party) and saved: the trips with the
    /// schedule, the log in <c>people.tourism</c>.
    /// </summary>
    [UpdateInGroup(typeof(SimulationTickGroup))]
    [UpdateAfter(typeof(SimTickBeginGroup))]
    [UpdateBefore(typeof(EconomySystem))]
    public partial class TourismSystem : SystemBase
    {
        /// <summary>Budget line of the tickets hotel guests buy at attractions.</summary>
        public const string TicketLine = "attractions:tickets";

        protected override void OnCreate()
        {
            RequireForUpdate<SimClock>();
        }

        protected override void OnUpdate()
        {
            SimClock clock = SystemAPI.GetSingleton<SimClock>();
            TourismLog log = Log(EntityManager);
            int day = (int)clock.DayNumber;
            bool draw = log.PermilleDay == int.MinValue || (clock.StartedNewDay && log.PermilleDay < day);
            bool season = log.SeasonDay == int.MinValue || (clock.StartedNewDay && log.SeasonDay < day);
            if (draw || season)
            {
                CompleteDependency();
                List<Attraction> attractions = Attractions(EntityManager);
                if (draw)
                {
                    log.AttractionPermille = Tourism.DrawPermille(attractions);
                    log.PermilleDay = day;
                }

                if (season)
                {
                    // The economy's morning books tomorrow's arrivals: their season (#309).
                    int arrivals = day + 1;
                    bool south = TourismSeason.Southern(Core.Sky.SkySession.Latitude);
                    log.SeasonPermille = TourismSeason.LeisurePermille(arrivals, Core.Sky.SkySession.Climate, south,
                        SchoolCalendar.Current.IsSchoolHoliday(arrivals), TourismSeason.BeachPermille(attractions));
                    log.BusinessSeasonPermille = TourismSeason.BusinessPermille(arrivals, south);
                    log.SeasonDay = day;
                }
            }

            EconomyWorld economy = EconomySession.Current;
            if (economy != null)
            {
                economy.TourismAttractionPermille = log.AttractionPermille;
                economy.TourismSeasonPermille = log.SeasonPermille;
                economy.TourismBusinessSeasonPermille = log.BusinessSeasonPermille;
            }
        }

        /// <summary>The world's tourism log.</summary>
        public static TourismLog Log(EntityManager em) => State(em).Log;

        internal static void Replace(EntityManager em, TourismLog log) => State(em).Log = log ?? new TourismLog();

        static TourismState State(EntityManager em)
        {
            using EntityQuery q = em.CreateEntityQuery(typeof(TourismState));
            if (!q.IsEmpty) return em.GetComponentData<TourismState>(q.GetSingletonEntity());
            Entity e = em.CreateEntity();
            em.SetName(e, "Tourism"); // i18n-ignore: entity name for the debugger
            var state = new TourismState();
            em.AddComponentData(e, state);
            return state;
        }

        /// <summary>
        /// The attractions now: service buildings by id (open and staffed; their
        /// type's <c>attraction</c>, else their asset's if it is a landmark),
        /// then landmark assets placed by hand, by id.
        /// </summary>
        public static List<Attraction> Attractions(EntityManager em)
        {
            var list = new List<Attraction>();
            AssetCatalog catalog = AssetCatalog.Current;
            foreach (ServiceBuilding b in ServiceBuildings.All(em))
            {
                if (!b.Open || b.StaffingBp <= 0) continue;
                AttractionSpec spec = ServiceRegistry.Current?.Find(b.TypeKey)?.Attraction ?? LandmarkSpec(catalog, b.AssetKey);
                if (spec == null) continue;
                list.Add(new Attraction { Source = AttractionSource.Service, Id = b.Id, Position = Point(b.Position), Spec = spec });
            }

            foreach (PlacedAsset p in PlacedAssets.All(em))
            {
                AttractionSpec spec = LandmarkSpec(catalog, p.AssetKey);
                if (spec != null) list.Add(new Attraction { Source = AttractionSource.Landmark, Id = p.Id, Position = Point(p.Position), Spec = spec });
            }

            return list;
        }

        /// <summary>A landmark asset as an attraction, from its size (null for any other asset).</summary>
        static AttractionSpec LandmarkSpec(AssetCatalog catalog, uint assetKey)
        {
            AssetDefinition a = catalog?.Find(assetKey)?.Definition;
            if (a == null || a.Type != BuildingType.Landmark) return null;
            return AttractionSpec.ForLandmark(a.HeightMetres, a.WidthMetres, a.DepthMetres, !string.IsNullOrEmpty(a.RealName));
        }

        static MapPoint Point(float2 p) => new MapPoint((int)math.round(p.x), (int)math.round(p.y));

        /// <summary>
        /// Plans the day out of the hotel guests in town (<see cref="Tourism.PlanDays"/>):
        /// <paramref name="venues"/> are the economy's shops, restaurants and bars,
        /// <paramref name="events"/> today's events with their fans from outside.
        /// The first time a day is planned its tickets come in on the budget and
        /// it goes into the log; planned again (a game loaded at midnight) the
        /// trips are the same and nothing is counted twice.
        /// </summary>
        public static TourismPlan PlanDay(EntityManager em, in SimClock clock, int sampleEvery, EconomyWorld economy,
            IReadOnlyList<VisitorVenue> venues, IReadOnlyList<OutsideCrowd> events)
        {
            int day = (int)clock.DayNumber;
            var plan = new TourismPlan();
            var parties = new List<TouristParty>();
            Tourism.InTown(economy, day, parties);
            int weatherPercent = 100;
            if (Core.Sky.WeatherOutlook.TryForDay(em, day, clock.WorldSeed, out Core.Sky.WeatherState outlook))
                weatherPercent = Core.Sky.WeatherEffects.LeisureTripPercent(outlook);
            Tourism.PlanDays(day, clock.WorldSeed, sampleEvery, parties, parties.Count == 0 ? null : Attractions(em), venues, events, weatherPercent, plan);

            TourismLog log = Log(em);
            if (log.LastDay < day)
            {
                economy?.Budget.Receive(TicketLine, plan.TicketCents);
                log.Add(day, plan);
            }

            return plan;
        }

        /// <summary>A tourist's trip as the people's trip exchange carries it: no car (it stays at the hotel), from and to places in town.</summary>
        public static TripRequest ToRequest(in TouristTrip t, long dayStartMs)
        {
            return new TripRequest
            {
                Household = Entity.Null,
                HouseholdId = OutsideVisitors.HouseholdId,
                PersonId = t.PersonId,
                DepartCalendarMs = dayStartMs + t.DepartMinute * GameCalendar.MsPerMinute,
                From = Place(t.From),
                To = Place(t.To),
                Purpose = t.To.Kind switch
                {
                    TouristStopKind.Hotel => TripPurpose.Home,
                    TouristStopKind.Venue when t.To.Venue == VenueKind.Shop => TripPurpose.Shopping,
                    _ => TripPurpose.Leisure,
                },
                CarAvailable = 0,
                Weight = (ushort)math.clamp(t.Weight, 1, ushort.MaxValue),
            };
        }

        static PlaceRef Place(in TouristStop s)
        {
            PlaceKind kind = s.Kind == TouristStopKind.Venue && s.Venue == VenueKind.Shop ? PlaceKind.Shops : PlaceKind.Leisure;
            return new PlaceRef(kind, s.Id, new float3(s.Position.X, 0f, s.Position.Z));
        }
    }

    /// <summary>
    /// Saves the tourism log (<see cref="TourismLog.Write"/>): the last day
    /// planned, the attractions' draw and the season in force, totals and per attraction. The
    /// tourists' trips are saved with the people's schedule. A save without it
    /// had no tourists' days yet.
    /// </summary>
    [SaveSection]
    public sealed class TourismSaveSection : SaveSection
    {
        public override string Id => "people.tourism";
        /// <summary>2: the season in force (#309; the log's own format version reads older saves).</summary>
        public override int Version => 2;

        /// <summary>After the households (450).</summary>
        public override int Order => 455;

        public override void Write(SaveWriter w) => TourismSystem.Log(w.EntityManager).Write(w.Out);

        public override void Read(SaveReader r) => TourismSystem.Replace(r.EntityManager, TourismLog.Read(r.In));

        public override void ReadMissing(SaveReader r) => TourismSystem.Replace(r.EntityManager, new TourismLog());
    }
}
