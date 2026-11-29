using System;
using System.Collections.Generic;
using System.IO;
using OpenSkylines.Core.Calendar;

namespace OpenSkylines.Core.Economy
{
    /// <summary>Why a party stays in a hotel (issue #307).</summary>
    public enum StayPurpose : byte
    {
        /// <summary>Travelling for work: one guest a room, one to three nights, mostly Sunday to Thursday nights, pays more.</summary>
        Business,

        /// <summary>On holiday or visiting: one to four guests, one to five nights, mostly at weekends, watches the price.</summary>
        Leisure,
    }

    /// <summary>
    /// A party staying in a hotel: booked the day before it arrives, it takes
    /// its rooms the nights from <see cref="ArrivalDay"/> to the one before
    /// <see cref="DepartureDay"/> and pays each night at the price it booked.
    /// </summary>
    public struct HotelStay
    {
        /// <summary>Running number of the party, all game (person ids of its guests come from it, <c>OutsideVisitors.GuestId</c>).</summary>
        public long PartyId;

        /// <summary>The hotel (a firm whose industry makes <see cref="HotelDemand.LodgingGoodId"/>).</summary>
        public int FirmId;

        /// <summary>Calendar day number it arrives (in the afternoon or evening).</summary>
        public int ArrivalDay;
        public int Nights;
        public int Guests;
        public int Rooms;
        public StayPurpose Purpose;

        /// <summary>Price of a room a night as booked, cents, before taxes.</summary>
        public long RoomPriceCents;

        /// <summary>The day it leaves (in the morning).</summary>
        public int DepartureDay => ArrivalDay + Nights;

        /// <summary>Whether it sleeps at the hotel the night that starts on <paramref name="day"/>.</summary>
        public bool StaysNight(int day) => day >= ArrivalDay && day < ArrivalDay + Nights;
    }

    /// <summary>A party arriving at or leaving its hotel today (for the trips of people from outside, #212).</summary>
    public struct GuestMove
    {
        public long PartyId;
        public int FirmId;
        public MapPoint Hotel;
        public int Guests;
        public StayPurpose Purpose;

        /// <summary>True: it arrives today; false: it leaves today.</summary>
        public bool Arriving;
    }

    /// <summary>The city's hotels one night: what was let, who came, who found no room (<see cref="EconomyWorld.LastHotelNight"/>).</summary>
    public struct HotelNight
    {
        /// <summary>The night's day number (the night that starts that day).</summary>
        public int Day;
        public int Hotels;
        public int Rooms;
        public int OccupiedRooms;
        public int Guests;

        /// <summary>Parties booked for the next day, and parties that wanted to come and found no room they would pay for.</summary>
        public int Booked;
        public int TurnedAway;

        /// <summary>What the guests paid for the night's rooms, and the tourist tax and sales taxes on top, cents.</summary>
        public long RoomRevenueCents;
        public long TouristTaxCents;
        public long SalesTaxCents;

        public int OccupancyPermille => Rooms <= 0 ? 0 : (int)Math.Min(1000L, (long)OccupiedRooms * 1000 / Rooms);
    }

    /// <summary>One party wanting to come, as <see cref="HotelDemand.DrawParty"/> draws it.</summary>
    public struct GuestParty
    {
        public StayPurpose Purpose;
        public int Guests;
        public int Rooms;
        public int Nights;

        /// <summary>Most it pays for a room a night, taxes included, in thousandths of the world price of a night.</summary>
        public int BudgetPermille;
    }

    /// <summary>
    /// How many people from beyond the neighbours want a hotel room (issue
    /// #307, docs/ECONOMY.md "Hotels and tourism"). Business travel follows the
    /// jobs in town, leisure the city's size times what draws visitors
    /// (attractions, #308) and the season (#309), business also by the season. Whole numbers and a draw
    /// per call only, so the same inputs give the same guests.
    /// </summary>
    public static class HotelDemand
    {
        /// <summary>The good hotels sell: a room for a night. Any industry making it is a hotel (mods add hostels and campsites the same way).</summary>
        public const string LodgingGoodId = "lodging";

        /// <summary>Most parties that book in one day.</summary>
        public const int MaxPartiesPerDay = 200_000;

        /// <summary>Business parties arriving a day per 10 000 jobs in town, by the arrival's day (Monday = 0): the week's travel, little at weekends.</summary>
        public static int BusinessPer10kJobs(int dayOfWeek) => Wrap(dayOfWeek) switch { 3 => 15, 4 => 4, 5 => 3, _ => 30 };

        /// <summary>Leisure parties arriving a day per 10 000 residents, by the arrival's day (Monday = 0): weekends away, from Thursday to Saturday.</summary>
        public static int LeisurePer10kResidents(int dayOfWeek) => Wrap(dayOfWeek) switch { 3 => 10, 4 => 22, 5 => 14, 6 => 6, _ => 7 };

        /// <summary>Monday = 0 ... Sunday = 6 (day 0, 1 January 1970, was a Thursday).</summary>
        public static int DayOfWeek(int day) => (int)(((long)day + 3) % 7 + 7) % 7;

        static int Wrap(int dayOfWeek) => ((dayOfWeek % 7) + 7) % 7;

        /// <summary>
        /// Parties arriving: <paramref name="people"/> times <paramref name="per10k"/>
        /// a ten thousand, raised by <paramref name="extraPermille"/> (attractions)
        /// and scaled by <paramref name="seasonPermille"/>; the fraction left is
        /// one more party with that chance, by <paramref name="draw"/>.
        /// </summary>
        public static int Parties(long people, int per10k, int extraPermille, int seasonPermille, ulong draw)
        {
            if (people <= 0 || per10k <= 0 || seasonPermille <= 0) return 0;
            // In ten-millionths of a party: people x per 10 000 x (1000 + extra) x season / 1000.
            long scaled = EconomyMath.MulDiv(people * per10k, 1000L + Math.Max(0, extraPermille), 1000);
            scaled = EconomyMath.MulDiv(scaled, seasonPermille, 1000);
            long whole = scaled / 10_000;
            if ((long)(draw % 10_000) < scaled % 10_000) whole++;
            return (int)Math.Min(MaxPartiesPerDay, whole);
        }

        /// <summary>A party of <paramref name="purpose"/>: its size, stay and budget, by <paramref name="draw"/>.</summary>
        public static GuestParty DrawParty(StayPurpose purpose, ulong draw)
        {
            if (purpose == StayPurpose.Business)
            {
                return new GuestParty
                {
                    Purpose = purpose,
                    Guests = 1,
                    Rooms = 1,
                    Nights = 1 + (int)(draw % 3),
                    BudgetPermille = 1300 + (int)((draw >> 8) % 600),
                };
            }

            int g = (int)(draw % 100);
            int guests = g < 20 ? 1 : g < 75 ? 2 : g < 85 ? 3 : 4;
            int n = (int)((draw >> 8) % 100);
            int nights = n < 20 ? 1 : n < 50 ? 2 : n < 75 ? 3 : n < 90 ? 4 : 5;
            return new GuestParty
            {
                Purpose = purpose,
                Guests = guests,
                Rooms = (guests + 1) / 2,
                Nights = nights,
                BudgetPermille = 700 + (int)((draw >> 16) % 900),
            };
        }

        /// <summary>Rooms a hotel lets tonight: what its staff can keep (its lodging rate times its workers, in milli-units) as far as outages let it work.</summary>
        public static int Rooms(long lodgingMuPerWorkerDay, int workers, int workPermille) =>
            (int)Math.Min(int.MaxValue, Math.Max(0, lodgingMuPerWorkerDay) * Math.Max(0, workers) / EconomyMath.MilliPerUnit * Math.Max(0, workPermille) / FirmOutages.Full);
    }

    /// <summary>
    /// Hotels as firms with guests (issue #307): an industry making
    /// <see cref="HotelDemand.LodgingGoodId"/> lets rooms (its output a worker a
    /// day) to parties from beyond the neighbours. Each morning the guests of
    /// the night pay (exports of the city: the money comes from outside) with
    /// the sales taxes and the ruleset's tourist tax (<see cref="TaxBase.RoomPrice"/>)
    /// on top, and the next day's arrivals book: each party takes a hotel with
    /// rooms free that it can pay for, drawn by the free rooms and how far
    /// under its budget the price is; those that find none stay elsewhere,
    /// which shows as room for a new hotel. Occupancy moves the price and the
    /// staff as for any service. Deterministic (stays in booking order, draws
    /// keyed by seed and day) and saved (economy version 6).
    /// </summary>
    public sealed partial class EconomyWorld
    {
        const uint StreamHotels = 0xEC0F0004u;

        readonly List<HotelStay> m_Stays = new List<HotelStay>();
        long m_NextPartyId = 1;
        int m_LodgingGood = -2;

        /// <summary>
        /// Extra leisure guests that what draws visitors brings (attractions,
        /// landmarks: issue #308), thousandths on top: 0 for none, 1000 for twice
        /// as many. Not saved: the simulation sets it from what is built.
        /// </summary>
        public int TourismAttractionPermille { get; set; }

        /// <summary>
        /// The season's leisure guests, thousandths of an average day (issue
        /// #309, <c>TourismSeason.LeisurePermille</c>): 1000 when nothing sets
        /// it. Not saved here: the simulation sets it each day for the next
        /// day's arrivals from the calendar and the climate, and keeps it in
        /// the tourism log.
        /// </summary>
        public int TourismSeasonPermille { get; set; } = 1000;

        /// <summary>
        /// The season's business guests, thousandths of an average day (issue
        /// #309, <c>TourismSeason.BusinessPermille</c>: fewer in August and
        /// over Christmas). Set and kept as <see cref="TourismSeasonPermille"/>.
        /// </summary>
        public int TourismBusinessSeasonPermille { get; set; } = 1000;

        /// <summary>Parties booked, staying or leaving today, in booking order.</summary>
        public IReadOnlyList<HotelStay> HotelStays => m_Stays;

        /// <summary>The last night's figures (set each morning; saved).</summary>
        public HotelNight LastHotelNight { get; private set; }

        /// <summary>Index of the lodging good, or -1 when no package defines it.</summary>
        public int LodgingGood
        {
            get
            {
                if (m_LodgingGood == -2) m_LodgingGood = Catalog.Good(HotelDemand.LodgingGoodId)?.Index ?? -1;
                return m_LodgingGood;
            }
        }

        /// <summary>Whether firms of the industry are hotels (they make lodging).</summary>
        public bool IsHotel(IndustryDef industry) => industry != null && LodgingGood >= 0 && industry.Produces(LodgingGood);

        /// <summary>Rooms the hotel lets tonight (0 for a firm that is not an active hotel).</summary>
        public int HotelRooms(Firm f)
        {
            int g = LodgingGood;
            if (f == null || g < 0 || f.State != FirmState.Active) return 0;
            foreach (GoodRate r in f.Industry.Outputs)
            {
                if (r.Good == g) return HotelDemand.Rooms(r.MuPerWorkerDay, f.Workers, f.WorkPermille);
            }

            return 0;
        }

        /// <summary>Rooms of hotel <paramref name="firmId"/> taken the night that starts on <paramref name="day"/>.</summary>
        public int HotelRoomsTaken(int firmId, int day)
        {
            int n = 0;
            foreach (HotelStay s in m_Stays)
            {
                if (s.FirmId == firmId && s.StaysNight(day)) n += s.Rooms;
            }

            return n;
        }

        /// <summary>Guests in hotel <paramref name="firmId"/> the night that starts on <paramref name="day"/>.</summary>
        public int HotelGuests(int firmId, int day)
        {
            int n = 0;
            foreach (HotelStay s in m_Stays)
            {
                if (s.FirmId == firmId && s.StaysNight(day)) n += s.Guests;
            }

            return n;
        }

        /// <summary>
        /// The parties arriving at (booked the day before) and leaving their
        /// hotels on <paramref name="day"/>, in booking order: for the trips of
        /// people from outside (<c>OutsideVisitors.PlanHotelGuests</c>). The
        /// same whether asked before or after the economy's morning.
        /// </summary>
        public void HotelGuestMoves(int day, List<GuestMove> into)
        {
            foreach (HotelStay s in m_Stays)
            {
                bool arriving = s.ArrivalDay == day;
                if (!arriving && s.DepartureDay != day) continue;
                if (s.FirmId < 0 || s.FirmId >= m_Firms.Count) continue;
                into.Add(new GuestMove
                {
                    PartyId = s.PartyId, FirmId = s.FirmId, Hotel = m_Firms[s.FirmId].Position, Guests = s.Guests,
                    Purpose = s.Purpose, Arriving = arriving,
                });
            }
        }

        bool IsActiveHotel(int firmId) =>
            firmId >= 0 && firmId < m_Firms.Count && m_Firms[firmId].State == FirmState.Active && IsHotel(m_Firms[firmId].Industry);

        /// <summary>Each morning, after prices and staff: guests who left are gone, tonight's guests pay, tomorrow's book.</summary>
        void RunHotelNight()
        {
            int g = LodgingGood;
            if (g < 0) return;
            int today = (int)GameCalendar.DayNumber(NowMs);

            // Those who left before today are gone (today's leavers stay listed for their trips);
            // a hotel that closed sends its guests away.
            m_Stays.RemoveAll(s => s.DepartureDay < today || !IsActiveHotel(s.FirmId));

            var night = new HotelNight { Day = today };
            long revenue = 0;
            foreach (HotelStay s in m_Stays)
            {
                if (!s.StaysNight(today)) continue;
                Firm f = m_Firms[s.FirmId];
                long value = s.RoomPriceCents * s.Rooms;
                long mu = (long)s.Rooms * EconomyMath.MilliPerUnit;
                f.Cash += value;
                f.ThisMonth.Exports += value;
                f.SoldToday[g] += mu;
                m_ThisMonth[g].ExportedMu += mu;
                m_ThisMonth[g].ExportCents += value;
                m_ThisMonth[g].ConsumedMu += mu;
                m_ThisMonth[g].PriceSumCents += s.RoomPriceCents;
                m_ThisMonth[g].PriceCount++;
                night.OccupiedRooms += s.Rooms;
                night.Guests += s.Guests;
                revenue += value;
            }

            // Guests pay the taxes on top: the sales taxes as any customer, and the tourist tax.
            night.RoomRevenueCents = revenue;
            if (revenue > 0)
            {
                foreach (TaxRate t in Budget.TaxesOn(TaxBase.Sales))
                {
                    long due = EconomyMath.ApplyBp(revenue, t.RateBp);
                    night.SalesTaxCents += due;
                    ReceiveShare(t, due);
                }

                foreach (TaxRate t in Budget.TaxesOn(TaxBase.RoomPrice))
                {
                    long due = Budget.Rules.TaxDue(t.Id, revenue, t.RateBp);
                    night.TouristTaxCents += due;
                    ReceiveShare(t, due);
                }
            }

            BookArrivals(today + 1, ref night);
            LastHotelNight = night;
        }

        void BookArrivals(int day, ref HotelNight night)
        {
            int g = LodgingGood;
            var hotels = new List<Firm>();
            var free = new List<int>();
            var taken = new Dictionary<int, int>();
            foreach (HotelStay s in m_Stays)
            {
                if (!s.StaysNight(day)) continue;
                taken.TryGetValue(s.FirmId, out int t);
                taken[s.FirmId] = t + s.Rooms;
            }

            foreach (Firm f in m_Firms)
            {
                if (f.State != FirmState.Active || !IsHotel(f.Industry)) continue;
                int rooms = HotelRooms(f);
                night.Hotels++;
                night.Rooms += rooms;
                taken.TryGetValue(f.Id, out int used);
                if (rooms - used <= 0) continue;
                hotels.Add(f);
                free.Add(rooms - used);
            }

            // Nobody comes from beyond the neighbours to a city with no way in.
            if (m_Links.Count == 0) return;

            int dow = HotelDemand.DayOfWeek(day);
            long jobs = 0;
            foreach (SkillMarket m in Labour) jobs += m.Employed + m.InCommuters;
            var rng = new EconomyRandom(Seed, StreamHotels, day);
            int business = HotelDemand.Parties(jobs, HotelDemand.BusinessPer10kJobs(dow), 0, TourismBusinessSeasonPermille, rng.Next());
            int leisure = HotelDemand.Parties(Services.Households.Population, HotelDemand.LeisurePer10kResidents(dow),
                TourismAttractionPermille, TourismSeasonPermille, rng.Next());
            if (business + leisure == 0) return;

            long taxBp = 0;
            foreach (TaxRate t in Budget.TaxesOn(TaxBase.Sales)) taxBp += t.RateBp;
            foreach (TaxRate t in Budget.TaxesOn(TaxBase.RoomPrice)) taxBp += t.RateBp;
            long world = Catalog.Goods[g].WorldPriceCents;

            int businessLeft = business, leisureLeft = leisure;
            while (businessLeft + leisureLeft > 0)
            {
                // Business and leisure parties book in a drawn order, so neither takes every room first.
                StayPurpose purpose = (long)(rng.Next() % (ulong)(businessLeft + leisureLeft)) < businessLeft ? StayPurpose.Business : StayPurpose.Leisure;
                if (purpose == StayPurpose.Business) businessLeft--;
                else leisureLeft--;
                GuestParty party = HotelDemand.DrawParty(purpose, rng.Next());
                long budget = world * party.BudgetPermille / 1000;
                ulong pick = rng.Next();

                long total = 0;
                for (int i = 0; i < hotels.Count; i++) total += Weight(hotels[i], free[i], party, budget, taxBp, g);
                int chosen = -1;
                if (total > 0)
                {
                    long at = (long)(pick % (ulong)total);
                    for (int i = 0; i < hotels.Count; i++)
                    {
                        at -= Weight(hotels[i], free[i], party, budget, taxBp, g);
                        if (at < 0)
                        {
                            chosen = i;
                            break;
                        }
                    }
                }

                long roomNights = (long)party.Rooms * party.Nights;
                if (chosen < 0)
                {
                    // Stayed in another town: room for a hotel here.
                    night.TurnedAway++;
                    m_ThisMonth[g].UnmetMu += roomNights * EconomyMath.MilliPerUnit;
                    m_ThisMonth[g].ImportValueCents += roomNights * world;
                    continue;
                }

                Firm hotel = hotels[chosen];
                free[chosen] -= party.Rooms;
                night.Booked++;
                m_Stays.Add(new HotelStay
                {
                    PartyId = m_NextPartyId++, FirmId = hotel.Id, ArrivalDay = day, Nights = party.Nights, Guests = party.Guests,
                    Rooms = party.Rooms, Purpose = party.Purpose, RoomPriceCents = hotel.Price[g],
                });
            }
        }

        /// <summary>How likely a party takes a hotel: 0 when it has too few rooms free or costs more than the budget, else the free rooms times what the budget leaves over (plus the budget).</summary>
        static long Weight(Firm hotel, int free, in GuestParty party, long budget, long taxBp, int good)
        {
            if (free < party.Rooms) return 0;
            long price = hotel.Price[good];
            long withTax = price + EconomyMath.ApplyBp(price, taxBp);
            if (withTax > budget) return 0;
            return (long)free * (2 * budget - withTax);
        }

        void ClearHotels()
        {
            m_Stays.Clear();
            m_NextPartyId = 1;
            LastHotelNight = default;
        }

        void WriteHotels(BinaryWriter w)
        {
            w.Write(m_NextPartyId);
            w.Write(m_Stays.Count);
            foreach (HotelStay s in m_Stays)
            {
                w.Write(s.PartyId);
                w.Write(s.FirmId);
                w.Write(s.ArrivalDay);
                w.Write(s.Nights);
                w.Write(s.Guests);
                w.Write(s.Rooms);
                w.Write((byte)s.Purpose);
                w.Write(s.RoomPriceCents);
            }

            HotelNight n = LastHotelNight;
            w.Write(n.Day);
            w.Write(n.Hotels);
            w.Write(n.Rooms);
            w.Write(n.OccupiedRooms);
            w.Write(n.Guests);
            w.Write(n.Booked);
            w.Write(n.TurnedAway);
            w.Write(n.RoomRevenueCents);
            w.Write(n.TouristTaxCents);
            w.Write(n.SalesTaxCents);
        }

        void ReadHotels(BinaryReader r)
        {
            ClearHotels();
            m_NextPartyId = r.ReadInt64();
            int count = r.ReadInt32();
            for (int i = 0; i < count; i++)
            {
                m_Stays.Add(new HotelStay
                {
                    PartyId = r.ReadInt64(),
                    FirmId = r.ReadInt32(),
                    ArrivalDay = r.ReadInt32(),
                    Nights = r.ReadInt32(),
                    Guests = r.ReadInt32(),
                    Rooms = r.ReadInt32(),
                    Purpose = (StayPurpose)r.ReadByte(),
                    RoomPriceCents = r.ReadInt64(),
                });
            }

            LastHotelNight = new HotelNight
            {
                Day = r.ReadInt32(),
                Hotels = r.ReadInt32(),
                Rooms = r.ReadInt32(),
                OccupiedRooms = r.ReadInt32(),
                Guests = r.ReadInt32(),
                Booked = r.ReadInt32(),
                TurnedAway = r.ReadInt32(),
                RoomRevenueCents = r.ReadInt64(),
                TouristTaxCents = r.ReadInt64(),
                SalesTaxCents = r.ReadInt64(),
            };
        }
    }
}
