using System.Collections.Generic;
using OpenSkylines.Core.Calendar;

namespace OpenSkylines.Core.Economy
{
    /// <summary>What a trip can go to among the economy's firms (issue #297).</summary>
    public enum VenueKind : byte
    {
        /// <summary>A shop (a retail firm) with something on its shelves that households buy.</summary>
        Shop,

        /// <summary>A restaurant, café or salon (a service firm) that is not a night venue.</summary>
        Eatery,

        /// <summary>A bar or club: a service firm open past midnight or opening only in the evening (<see cref="TripVenues.IsNightVenue"/>).</summary>
        Nightlife,
    }

    /// <summary>A firm's premises people can travel to.</summary>
    public struct Venue
    {
        public VenueKind Kind;
        public int FirmId;
        public int SiteId;
        public MapPoint Position;
        public OpeningHours Hours;

        /// <summary>Visits a day it takes before it counts as busy (from its floor area).</summary>
        public int CapacityPerDay;
    }

    /// <summary>
    /// The shops, restaurants and night venues of the economy that people's
    /// trips go to (issue #297), built each morning when the households plan
    /// their day. <see cref="TryPick"/> chooses one for a trip: open when the
    /// person gets there and for a while after, within reach, nearest first
    /// but less so the busier it already is today (each visit counts by the
    /// trip's weight against <see cref="Venue.CapacityPerDay"/>), with a
    /// small spread by person so a street's shoppers don't all pick the same
    /// door. Integer arithmetic only, candidates in firm order, so the same
    /// trips in the same order always pick the same places. Not saved: the
    /// day's picks are saved in the trips themselves, and the load only
    /// spreads the trips planned together.
    /// </summary>
    public sealed class TripVenues
    {
        /// <summary>Farthest a shopper goes, straight line (the economy's <c>MaxShoppingDistanceM</c> by default).</summary>
        public const long DefaultMaxShopMetres = 6_000;

        /// <summary>Farthest someone goes out to eat or drink.</summary>
        public const long MaxOutingMetres = 8_000;

        /// <summary>A venue must stay open at least this long after the person arrives.</summary>
        public const int StayMinutes = 30;

        /// <summary>Visits a day per 100 m² of floor: shops, restaurants, bars.</summary>
        public const int ShopVisitsPer100M2 = 40, EateryVisitsPer100M2 = 20, NightlifeVisitsPer100M2 = 30;

        /// <summary>Fewest visits a day any venue takes before it counts as busy.</summary>
        public const int MinCapacity = 10;

        /// <summary>A venue full for the day weighs as if this many metres further; at twice its capacity it takes nobody else.</summary>
        public const long BusyPenaltyMetres = 3_000;

        /// <summary>Up to this many metres added by person and venue, to spread neighbours over nearby shops.</summary>
        public const int SpreadMetres = 400;

        readonly List<Venue>[] m_ByKind = { new List<Venue>(), new List<Venue>(), new List<Venue>() };
        readonly Dictionary<int, int> m_Visits = new Dictionary<int, int>();

        public long MaxShopMetres = DefaultMaxShopMetres;

        public int Count(VenueKind kind) => m_ByKind[(int)kind].Count;

        public IReadOnlyList<Venue> Of(VenueKind kind) => m_ByKind[(int)kind];

        /// <summary>Weighted visits picked today for firm <paramref name="firmId"/>.</summary>
        public int VisitsTo(int firmId) => m_Visits.TryGetValue(firmId, out int n) ? n : 0;

        public void Add(Venue venue)
        {
            if (venue.CapacityPerDay < MinCapacity) venue.CapacityPerDay = MinCapacity;
            m_ByKind[(int)venue.Kind].Add(venue);
            m_Grids[(int)venue.Kind] = null;
        }

        /// <summary>Side of the squares venues are filed in for <see cref="TryPick"/>, metres (issue #556).</summary>
        public const int GridMetres = 1000;

        /// <summary>Below this many venues of a kind, <see cref="TryPick"/> looks at each in turn rather than square by square.</summary>
        public const int ScanBelow = 32;

        /// <summary>Each kind's venues by square (their indexes, in order); null until a pick needs them, again after an <see cref="Add"/>.</summary>
        readonly Dictionary<long, List<int>>[] m_Grids = new Dictionary<long, List<int>>[3];

        static long SquareKey(long x, long z) => (x << 32) ^ (uint)z;

        Dictionary<long, List<int>> GridOf(VenueKind kind)
        {
            Dictionary<long, List<int>> grid = m_Grids[(int)kind];
            if (grid != null) return grid;
            grid = new Dictionary<long, List<int>>();
            List<Venue> list = m_ByKind[(int)kind];
            for (int i = 0; i < list.Count; i++)
            {
                long key = SquareKey(EconomyMath.FloorDiv(list[i].Position.X, GridMetres), EconomyMath.FloorDiv(list[i].Position.Z, GridMetres));
                if (!grid.TryGetValue(key, out List<int> square)) grid[key] = square = new List<int>();
                square.Add(i);
            }

            m_Grids[(int)kind] = grid;
            return grid;
        }

        /// <summary>
        /// The venues of <paramref name="economy"/> now: every active firm
        /// working today (not shut by an outage) with hours, shops only with
        /// some consumer good in stock, restaurants and bars by their hours.
        /// Null economy: none.
        /// </summary>
        public static TripVenues From(EconomyWorld economy)
        {
            var venues = new TripVenues();
            if (economy == null) return venues;
            venues.MaxShopMetres = economy.Tuning.MaxShoppingDistanceM;
            IReadOnlyList<Firm> firms = economy.Firms;
            for (int i = 0; i < firms.Count; i++)
            {
                Firm f = firms[i];
                if (f == null || f.State != FirmState.Active || f.WorkPermille <= 0 || f.Industry == null) continue;
                OpeningHours hours = f.Hours;
                if (!hours.IsSet) continue;
                VenueKind kind;
                int per100;
                if (f.Industry.Kind == IndustryKind.Retail)
                {
                    if (!SellsToHouseholds(f, economy.Catalog)) continue;
                    kind = VenueKind.Shop;
                    per100 = ShopVisitsPer100M2;
                }
                else if (f.Industry.Kind == IndustryKind.Service && ServesHouseholds(f, economy.Catalog))
                {
                    kind = IsNightVenue(hours) ? VenueKind.Nightlife : VenueKind.Eatery;
                    per100 = kind == VenueKind.Nightlife ? NightlifeVisitsPer100M2 : EateryVisitsPer100M2;
                }
                else
                {
                    continue;
                }

                venues.Add(new Venue
                {
                    Kind = kind,
                    FirmId = f.Id,
                    SiteId = f.SiteId,
                    Position = f.Position,
                    Hours = hours,
                    CapacityPerDay = (int)System.Math.Min(int.MaxValue, (long)System.Math.Max(0, f.FloorAreaM2) * per100 / 100),
                });
            }

            return venues;
        }

        /// <summary>
        /// A bar or club rather than a restaurant: open past midnight, or
        /// opening from 17:00 (a restaurant open 10:00 to 23:00 is not, though
        /// <see cref="OpeningHours.Nightlife"/> counts it for lit windows).
        /// </summary>
        public static bool IsNightVenue(in OpeningHours hours) =>
            hours.IsSet && !hours.AlwaysOpen && (hours.PastMidnight || hours.OpenMinute >= 17 * 60);

        static bool SellsToHouseholds(Firm f, GoodsCatalog catalog)
        {
            foreach (int g in f.Industry.Offers())
            {
                if (g >= 0 && g < catalog.Goods.Count && catalog.Goods[g].IsConsumer && g < f.Stock.Length && f.Stock[g] > 0) return true;
            }

            return false;
        }

        static bool ServesHouseholds(Firm f, GoodsCatalog catalog)
        {
            foreach (int g in f.Industry.Offers())
            {
                if (g >= 0 && g < catalog.Goods.Count && catalog.Goods[g].IsConsumer) return true;
            }

            return false;
        }

        /// <summary>
        /// Seconds of a typical door-to-door trip at a straight-line
        /// distance (as <c>DayPlanner.EstimateTravelSeconds</c>): by car at
        /// 30 km/h, else walking under 1.5 km, else by bus at 18 km/h, on
        /// streets 1.3 times the straight line, plus five minutes.
        /// </summary>
        public static long TravelSeconds(long metres, bool car) =>
            300 + metres * 13 / (car ? 83 : metres < 1500 ? 13 : 50);

        /// <summary>
        /// Chooses the venue of <paramref name="kind"/> for a trip leaving
        /// <paramref name="home"/> at <paramref name="departCalendarMs"/>:
        /// open on arrival and for <see cref="StayMinutes"/> more, within
        /// reach, best by distance plus how busy it is plus a spread keyed by
        /// <paramref name="personKey"/>. Counts the visit (by
        /// <paramref name="weight"/>). False when none qualifies.
        /// </summary>
        public bool TryPick(VenueKind kind, MapPoint home, long departCalendarMs, bool car, ulong personKey, uint seed, int weight, out Venue venue) =>
            TryPick(kind, home, departCalendarMs, car, personKey, seed, weight, m_ByKind[(int)kind].Count < ScanBelow, out venue);

        /// <summary>
        /// <see cref="TryPick(VenueKind, MapPoint, long, bool, ulong, uint, int, out Venue)"/>
        /// looking at every venue in turn (<paramref name="scan"/>) or square by
        /// square outwards from home (issue #556): the same pick either way.
        /// </summary>
        internal bool TryPick(VenueKind kind, MapPoint home, long departCalendarMs, bool car, ulong personKey, uint seed, int weight, bool scan, out Venue venue)
        {
            venue = default;
            List<Venue> list = m_ByKind[(int)kind];
            long reach = kind == VenueKind.Shop ? MaxShopMetres : MaxOutingMetres;
            long bestScore = long.MaxValue;
            int best = -1;
            if (scan)
            {
                for (int i = 0; i < list.Count; i++) Consider(list, i, home, reach, departCalendarMs, car, personKey, seed, ref best, ref bestScore);
            }
            else
            {
                // A score is at least the distance, so once the best so far beats the nearest
                // a further ring of squares can hold, nothing further can win. Ties go to the
                // lower index, as in firm order.
                Dictionary<long, List<int>> grid = GridOf(kind);
                long cx = EconomyMath.FloorDiv(home.X, GridMetres), cz = EconomyMath.FloorDiv(home.Z, GridMetres);
                long rings = System.Math.Max(0, reach) / GridMetres + 1;
                for (long ring = 0; ring <= rings; ring++)
                {
                    for (long dx = -ring; dx <= ring; dx++)
                    {
                        for (long dz = -ring; dz <= ring; dz++)
                        {
                            if (System.Math.Abs(dx) != ring && System.Math.Abs(dz) != ring) continue;
                            if (!grid.TryGetValue(SquareKey(cx + dx, cz + dz), out List<int> square)) continue;
                            foreach (int i in square) Consider(list, i, home, reach, departCalendarMs, car, personKey, seed, ref best, ref bestScore);
                        }
                    }

                    // Venues in a further ring are at least ring * GridMetres away.
                    if (best >= 0 && bestScore < ring * GridMetres) break;
                }
            }

            if (best < 0) return false;
            venue = list[best];
            m_Visits[venue.FirmId] = VisitsTo(venue.FirmId) + System.Math.Max(1, weight);
            return true;
        }

        void Consider(List<Venue> list, int i, MapPoint home, long reach, long departCalendarMs, bool car, ulong personKey, uint seed, ref int best, ref long bestScore)
        {
            Venue v = list[i];
            long d = v.Position.DistanceTo(home);
            if (d > reach) return;
            long arrive = departCalendarMs + TravelSeconds(d, car) * GameCalendar.MsPerSecond;
            if (!v.Hours.IsOpenAt(arrive) || !v.Hours.IsOpenAt(arrive + StayMinutes * GameCalendar.MsPerMinute)) return;
            long load = VisitsTo(v.FirmId);
            if (load >= 2L * v.CapacityPerDay) return;
            long score = d + BusyPenaltyMetres * load / v.CapacityPerDay + Spread(seed, personKey, v.FirmId);
            if (score < bestScore || score == bestScore && i < best)
            {
                bestScore = score;
                best = i;
            }
        }

        static long Spread(uint seed, ulong personKey, int firmId)
        {
            unchecked
            {
                uint x = seed ^ (uint)personKey ^ (uint)(personKey >> 32) * 0x9E3779B9u ^ (uint)firmId * 0x85EBCA6Bu;
                x ^= x >> 16;
                x *= 0x7feb352du;
                x ^= x >> 15;
                x *= 0x846ca68bu;
                x ^= x >> 16;
                return x % (uint)(SpreadMetres + 1);
            }
        }
    }

    /// <summary>A household's planned shopping trip to a shop (issue #303): the firm and where its premises are.</summary>
    public struct ShoppingTrip
    {
        public int HouseholdId;
        public int FirmId;

        /// <summary>Where the trip goes; it counts only where the firm <see cref="FirmId"/> is (a stand-in shop is not a firm).</summary>
        public MapPoint Shop;
    }

    /// <summary>
    /// The people model's shopping trips (issue #303), offered by the
    /// household directory beside <see cref="IHouseholdDirectory"/> (as
    /// <see cref="IWorkShifts"/>). Main thread only.
    /// </summary>
    public interface IShoppingTrips
    {
        /// <summary>Adds the planned shopping trips of the city's households (not visitors from outside), in schedule order.</summary>
        void GetShoppingTrips(List<ShoppingTrip> into);
    }

    // Household purchases at the shop the shopping trip goes to (issue #303, docs/ECONOMY.md "Trade").
    public sealed partial class EconomyWorld
    {
        static readonly List<Firm> s_NoFirms = new List<Firm>();
        readonly List<ShoppingTrip> m_TripScratch = new List<ShoppingTrip>();
        readonly Dictionary<int, int> m_TripShops = new Dictionary<int, int>();

        /// <summary>Households whose shopping trip goes to a firm's shop, as read at the last hour's step.</summary>
        public int TripShopCount => m_TripShops.Count;

        /// <summary>The firm a household's shopping trip goes to, as read at the last hour's step.</summary>
        public bool TryGetTripShop(int householdId, out int firmId) => m_TripShops.TryGetValue(householdId, out firmId);

        /// <summary>
        /// Each hour, before the households shop: where the people model's
        /// planned shopping trips go (<see cref="IShoppingTrips"/>; nothing
        /// without one). Read from the trips themselves, which are saved, so a
        /// loaded game buys where the one never saved did. A trip to a place
        /// that is not a firm's premises (the household's stand-in shops) is
        /// passed over; a household's first trip in schedule order counts.
        /// </summary>
        void ReadShoppingTrips()
        {
            m_TripShops.Clear();
            if (!(Services.Households is IShoppingTrips trips)) return;
            m_TripScratch.Clear();
            trips.GetShoppingTrips(m_TripScratch);
            foreach (ShoppingTrip t in m_TripScratch)
            {
                if (m_TripShops.ContainsKey(t.HouseholdId)) continue;
                Firm f = FirmById(t.FirmId);
                if (f == null || !f.Position.Equals(t.Shop)) continue;
                m_TripShops.Add(t.HouseholdId, t.FirmId);
            }

            m_TripScratch.Clear();
        }

        /// <summary>
        /// The shop a household's trip goes to, when it can sell
        /// <paramref name="g"/> now: open for business (not shut by an
        /// outage), a shop or service firm that offers the good and has some
        /// in stock. Null otherwise, and the economy's own choice applies.
        /// </summary>
        Firm TripShop(int householdId, GoodDef g)
        {
            if (!m_TripShops.TryGetValue(householdId, out int id)) return null;
            Firm s = FirmById(id);
            if (s == null || s.State != FirmState.Active || s.WorkPermille == 0 || s.Industry == null) return null;
            if (s.Industry.Kind != IndustryKind.Retail && s.Industry.Kind != IndustryKind.Service) return null;
            if (g.Index >= s.Stock.Length || s.Stock[g.Index] <= 0) return null;
            foreach (int o in s.Industry.Offers())
            {
                if (o == g.Index) return s;
            }

            return null;
        }
    }
}
