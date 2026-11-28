using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Assets;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.People;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Services;
using OpenSkylines.Core.Transport;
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
    /// <item>The same day, cruise ships call at the cruise terminals (#217,
    /// <see cref="CruiseTerminals"/>, <see cref="CruiseCalls"/>): their
    /// passengers ashore spend the day as the hotel guests do and are back
    /// aboard before the ship sails; the fees for their passengers come in on
    /// the budget (line <c>fee:cruise-passengers</c>) and the calls go into
    /// the log.</item>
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

        /// <summary>Budget line of the fees cruise ships pay for their passengers (#217): current revenue, as the other fees.</summary>
        public const string CruiseFeeLine = "fee:cruise-passengers";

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
        /// then landmark assets placed by hand, by id, then balloon fields and
        /// airship masts by number (issue #222).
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

            List<float2> works = null;
            foreach (PlacedAsset p in PlacedAssets.All(em))
            {
                AttractionSpec spec = LandmarkSpec(catalog, p.AssetKey);
                if (spec == null) continue;

                // Role interactions (#418): a structure closed for works (its roads under works across it) closes its visits too.
                AssetDefinition def = catalog?.Find(p.AssetKey)?.Definition;
                if (def?.Structure != null && def.Structure.IsSet)
                {
                    works ??= ClosedWorks(em);
                    if (UnderWorks(works, p, def)) continue;
                }

                list.Add(new Attraction { Source = AttractionSource.Landmark, Id = p.Id, Position = Point(p.Position), Spec = spec });
            }

            // Balloon fields and airship masts, by number (issue #222): their flights take the tourists who choose them.
            Transport.AirTourEditor.AddAttractions(em, list);
            // Ski lifts with their runs, and rack railways' mountain lines (#426, #427).
            Transport.SkiRunEditor.AddAttractions(em, list);
            return list;
        }

        /// <summary>
        /// An asset as an attraction (#418, <see cref="AssetAttraction.Of"/>):
        /// its declared [attraction], none when it opts out, else a landmark
        /// from its size; null for any other asset.
        /// </summary>
        static AttractionSpec LandmarkSpec(AssetCatalog catalog, uint assetKey) =>
            AssetAttraction.Of(catalog?.Find(assetKey)?.Definition);

        /// <summary>The middle of every road segment closed whole for works (phased works leave it open), sorted for a stable answer.</summary>
        static List<float2> ClosedWorks(EntityManager em)
        {
            var list = new List<float2>();
            using EntityQuery q = em.CreateEntityQuery(ComponentType.ReadOnly<Core.Roads.RoadSegment>(), ComponentType.ReadOnly<Roads.RoadWorks>());
            using Unity.Collections.NativeArray<Core.Roads.RoadSegment> segments = q.ToComponentDataArray<Core.Roads.RoadSegment>(Unity.Collections.Allocator.Temp);
            using Unity.Collections.NativeArray<Roads.RoadWorks> works = q.ToComponentDataArray<Roads.RoadWorks>(Unity.Collections.Allocator.Temp);
            for (int i = 0; i < segments.Length; i++)
            {
                if (works[i].Phased) continue;
                float3 mid = segments[i].Curve.Position(0.5f);
                list.Add(new float2(mid.x, mid.z));
            }

            list.Sort((a, b) => a.x != b.x ? a.x.CompareTo(b.x) : a.y.CompareTo(b.y));
            return list;
        }

        static bool UnderWorks(List<float2> works, in PlacedAsset p, AssetDefinition def)
        {
            foreach (float2 w in works)
            {
                if (AssetAttraction.OnFootprint(p.Position.x, p.Position.y, def.WidthMetres, def.DepthMetres, p.Yaw, w.x, w.y)) return true;
            }

            return false;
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

            // Cruise ships alongside today (#217): their passengers ashore come after the hotel guests.
            TourismLog log = Log(em);
            ICruiseBerths berths = CruiseBerths(em, day);
            if (berths != null)
            {
                int season = CruiseCalls.SeasonPermille(day, Core.Sky.SkySession.Climate, TourismSeason.Southern(Core.Sky.SkySession.Latitude));
                CruiseCalls.Draw(day, clock.WorldSeed, berths, log.AttractionPermille, season, weatherPercent, plan.Cruise, CruiseReach());
                for (int i = 0; i < plan.Cruise.Calls.Count; i++) CruiseCalls.Parties(day, clock.WorldSeed, i, plan.Cruise.Calls[i], parties);
            }

            // A day of storms closes what closes in storms (#418: an observation deck), not the asset's other roles.
            List<Attraction> attractions = parties.Count == 0 ? null : Attractions(em);
            bool storm = Core.Sky.WeatherOutlook.TryForDay(em, day, clock.WorldSeed, out Core.Sky.WeatherState today) && today.DayStorm;
            if (storm && attractions != null) attractions.RemoveAll(a => a.Spec != null && a.Spec.ClosesInStorms);
            Tourism.PlanDays(day, clock.WorldSeed, sampleEvery, parties, attractions, venues, events, weatherPercent, plan);

            if (log.LastDay < day)
            {
                // Owner and revenue per role (#418): only the city's own attractions' tickets come in on its budget.
                economy?.Budget.Receive(TicketLine, attractions == null ? plan.TicketCents : AssetAttraction.CityTicketCents(plan.TicketsByAttraction, attractions));
                economy?.Budget.Receive(CruiseFeeLine, plan.Cruise.FeeCents);
                // Skiers ride the lifts they came for (#426): the lifts' riders this month.
                Transport.SkiRunEditor.CountLiftRiders(em, plan.VisitorsByAttraction, attractions);
                log.Add(day, plan);
            }

            return plan;
        }

        /// <summary>
        /// Where cruise ships may berth today (#217): the cruise terminals
        /// (<see cref="CruiseTerminals"/>), then the port facilities' berths
        /// that handle cruise passengers (#213, <see cref="Transport.PortSession"/>); null when
        /// the city has neither.
        /// </summary>
        static ICruiseBerths CruiseBerths(EntityManager em, int day)
        {
            List<CruiseTerminal> terminals = CruiseTerminals(em);
            PortFacilities ports = Transport.PortSession.Refresh(em);
            bool anyPort = false;
            if (ports != null)
            {
                foreach (PortLine _ in ports.Handling(PortCargo.Cruise))
                {
                    anyPort = true;
                    break;
                }
            }

            if (terminals.Count == 0 && !anyPort) return null;
            long dayStart = (long)day * GameCalendar.MsPerDay;
            return new CruiseBerthsChain(new TerminalCruiseBerths(terminals), anyPort ? new PortCruiseBerths(ports, day, dayStart) : null);
        }

        /// <summary>
        /// Whether a ship can come in from the sea to its berth (#214): with a
        /// water network, a route from an edge of the map that fits its
        /// draught, beam and height under the bridges (movable ones open);
        /// without one, every ship can.
        /// </summary>
        static System.Func<CruiseShip, CruiseBerthing, bool> CruiseReach()
        {
            if (!Shipping.ShippingSession.HasNetwork) return null;
            Core.Shipping.WaterwayNetwork network = Shipping.ShippingSession.Network;
            List<int> edges = network.EdgeNodes();
            if (edges.Count == 0) return null;
            return (ship, berth) => CruiseFleet.CanReach(network, edges, ship, berth.ShipAt, Shipping.ShippingSession.Traffic);
        }

        /// <summary>
        /// The cruise terminals now (#217): open, staffed service buildings whose
        /// type has a <c>cruise</c> (<see cref="CruiseBerthSpec"/>), by id.
        /// </summary>
        public static List<CruiseTerminal> CruiseTerminals(EntityManager em)
        {
            var list = new List<CruiseTerminal>();
            ServiceRegistry registry = ServiceRegistry.Current;
            if (registry == null) return list;
            foreach (ServiceBuilding b in ServiceBuildings.All(em))
            {
                if (!b.Open || b.StaffingBp <= 0) continue;
                CruiseBerthSpec spec = registry.Find(b.TypeKey)?.Cruise;
                if (spec == null) continue;
                list.Add(new CruiseTerminal { Id = b.Id, Position = Point(b.Position), Spec = spec });
            }

            return list;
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
                    TouristStopKind.Ship => TripPurpose.Home,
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
        /// <summary>2: the season in force (#309); 3: the cruise ships (#217). The log's own format version reads older saves.</summary>
        public override int Version => 3;

        /// <summary>After the households (450).</summary>
        public override int Order => 455;

        public override void Write(SaveWriter w) => TourismSystem.Log(w.EntityManager).Write(w.Out);

        public override void Read(SaveReader r) => TourismSystem.Replace(r.EntityManager, TourismLog.Read(r.In));

        public override void ReadMissing(SaveReader r) => TourismSystem.Replace(r.EntityManager, new TourismLog());
    }
}
