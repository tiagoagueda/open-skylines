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
        public bool TryPick(VenueKind kind, MapPoint home, long departCalendarMs, bool car, ulong personKey, uint seed, int weight, out Venue venue)
        {
            venue = default;
            List<Venue> list = m_ByKind[(int)kind];
            long reach = kind == VenueKind.Shop ? MaxShopMetres : MaxOutingMetres;
            long bestScore = long.MaxValue;
            int best = -1;
            for (int i = 0; i < list.Count; i++)
            {
                Venue v = list[i];
                long d = v.Position.DistanceTo(home);
                if (d > reach) continue;
                long arrive = departCalendarMs + TravelSeconds(d, car) * GameCalendar.MsPerSecond;
                if (!v.Hours.IsOpenAt(arrive) || !v.Hours.IsOpenAt(arrive + StayMinutes * GameCalendar.MsPerMinute)) continue;
                long load = VisitsTo(v.FirmId);
                if (load >= 2L * v.CapacityPerDay) continue;
                long score = d + BusyPenaltyMetres * load / v.CapacityPerDay + Spread(seed, personKey, v.FirmId);
                if (score < bestScore)
                {
                    bestScore = score;
                    best = i;
                }
            }

            if (best < 0) return false;
            venue = list[best];
            m_Visits[venue.FirmId] = VisitsTo(venue.FirmId) + System.Math.Max(1, weight);
            return true;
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
}
