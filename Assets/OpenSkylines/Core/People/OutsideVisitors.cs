using System;
using System.Collections.Generic;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Economy;

namespace OpenSkylines.Core.People
{
    /// <summary>How people from outside come into town (issue #212).</summary>
    public enum GatewayKind : byte
    {
        /// <summary>A road leaving the map (an external link of the economy): they drive in.</summary>
        Road,

        /// <summary>A station of a train line that leaves the map (#211): they get off and go on through town.</summary>
        Rail,

        /// <summary>A stop of a coach line that leaves the map (#185), the coach terminal among them.</summary>
        Coach,

        /// <summary>A port with a sea lane and berths for ferries or cruise ships (#223): hotel guests only.</summary>
        Sea,

        /// <summary>An airport with air routes (#223): hotel guests only.</summary>
        Air,
    }

    /// <summary>A place people from outside come into town at, and leave by.</summary>
    public struct Gateway
    {
        public GatewayKind Kind;

        /// <summary>The road link's id, or the stop's or station's key (as an int).</summary>
        public int Id;
        public MapPoint Position;
    }

    /// <summary>Why someone from outside travels in town.</summary>
    public enum VisitPurpose : byte
    {
        Work,
        Shopping,
        Leisure,

        /// <summary>Back to where they came in, and home beyond the map.</summary>
        Home,
    }

    /// <summary>A shop, restaurant or bar visitors may go to (from <see cref="TripVenues"/>).</summary>
    public struct VisitorVenue
    {
        public VenueKind Kind;
        public int FirmId;
        public MapPoint Position;
        public OpeningHours Hours;
        public int CapacityPerDay;
    }

    /// <summary>People from outside going to an event in town (the fans from outside of a sports event, #295).</summary>
    public struct OutsideCrowd
    {
        public int VenueId;
        public MapPoint Position;
        public int StartMinute;
        public int DurationMinutes;
        public int People;
    }

    /// <summary>One trip of someone from outside, as <see cref="OutsideVisitors"/> plans it.</summary>
    public struct VisitorTrip
    {
        public ulong PersonId;
        public VisitPurpose Purpose;

        /// <summary>Where they come in and leave by.</summary>
        public Gateway Gateway;

        /// <summary>True from the gateway to the place, false from the place back to the gateway.</summary>
        public bool Inbound;

        /// <summary>The place in town: the firm they work at or visit, or the venue of the event.</summary>
        public int PlaceId;
        public MapPoint Place;

        /// <summary>What they came for (the place's kind on the way back too).</summary>
        public VisitPurpose Visit;

        /// <summary>Minutes from the start of the planned day (trips back may leave after midnight).</summary>
        public int DepartMinute;

        /// <summary>They came by car (by a road) and may drive in town.</summary>
        public bool Car;

        /// <summary>How many real trips this one stands for (the pace's sampling).</summary>
        public int Weight;
    }

    /// <summary>
    /// People from outside who travel in town (issue #212, docs/PEOPLE.md,
    /// "People from outside"): in-commuters to their jobs, day visitors to
    /// shops, restaurants and bars, and fans from outside to sports events.
    /// They come in at a <see cref="Gateway"/> (a road off the map edge by car,
    /// a station of a train line or a stop of a coach line that leaves the map
    /// on foot) and leave there again; in between they go through the city's
    /// networks like residents (the game makes their trips ordinary
    /// <c>TripRequest</c>s). Each day plans them afresh from the economy and
    /// the networks; trips are sampled at faster paces like residents'. Whole
    /// numbers and draws keyed by seed, day and person only, so the same
    /// inputs always give the same trips.
    /// </summary>
    public static class OutsideVisitors
    {
        public const uint StreamId = 0x50454F15u;

        /// <summary>The household id of everyone from outside; real households start at 1.</summary>
        public const uint HouseholdId = 0;

        /// <summary>Every person id from outside carries this bit; residents' never do.</summary>
        public const ulong PersonTag = 1UL << 63;

        /// <summary>Visitors' ids (not in-commuters') carry this bit too; fans of an event also <see cref="CrowdBit"/>.</summary>
        public const ulong VisitorBit = 1UL << 62;
        public const ulong CrowdBit = 1UL << 61;

        /// <summary>Hotel guests' ids (issue #307) carry <see cref="VisitorBit"/> and this bit, over their party's number.</summary>
        public const ulong GuestBit = 1UL << 60;

        /// <summary>Visitors a day at most (their number fits the low 32 bits of the id).</summary>
        public const int MaxVisitors = 1 << 24;

        /// <summary>Day visitors a day per thousand people living around the city, Monday to Sunday.</summary>
        public static int VisitPermille(int dayOfWeek) => (((dayOfWeek % 7) + 7) % 7) switch { 4 => 5, 5 => 8, 6 => 6, _ => 3 };

        /// <summary>The people around the city when no neighbouring municipalities are known.</summary>
        public const int DefaultRegionPopulation = 50_000;

        /// <summary>Visitors take at most this share of what the venues can take in a day, percent.</summary>
        public const int VenueSharePercent = 25;

        /// <summary>How visitors come in, percent, by road, rail and coach (shared out over the kinds the city has).</summary>
        public const int RoadPercent = 70, RailPercent = 20, CoachPercent = 10;

        /// <summary>
        /// How hotel guests also come, percent, when the city has a port with passenger
        /// berths or an airport (#223): against the shares above, so with all five about
        /// a quarter fly in and one in twenty comes by ferry or cruise ship.
        /// </summary>
        public const int SeaPercent = 7, AirPercent = 33;

        /// <summary>A venue must be open on arrival and this long after.</summary>
        public const int StayAtLeastMinutes = 60;

        /// <summary>Latest a trip back may leave, minutes from the start of the planned day (as residents': 08:00 the next morning).</summary>
        public const int LatestReturnMinute = 32 * 60;

        /// <summary>Whether a person id belongs to someone from outside.</summary>
        public static bool IsOutsidePerson(ulong personId) => (personId & PersonTag) != 0;

        /// <summary>Whether a trip is someone's from outside: household <see cref="HouseholdId"/> and a tagged person.</summary>
        public static bool IsOutsideTrip(uint householdId, ulong personId) => householdId == HouseholdId && IsOutsidePerson(personId);

        /// <summary>The person id of an in-commuter from the economy's (negative) id.</summary>
        public static ulong CommuterId(long economyPersonId) => PersonTag | ((ulong)Math.Abs(economyPersonId) & ~(PersonTag | VisitorBit | CrowdBit));

        /// <summary>The person id of visitor <paramref name="n"/> of <paramref name="day"/> (<paramref name="crowd"/>: a fan of an event).</summary>
        public static ulong VisitorId(int day, int n, bool crowd) =>
            PersonTag | VisitorBit | (crowd ? CrowdBit : 0UL) | (((ulong)(uint)day & 0x1FFFFFFFUL) << 32) | (uint)n;

        /// <summary>The person id of hotel party <paramref name="partyId"/> (<see cref="HotelStay.PartyId"/>): the same on the day it arrives and the day it leaves.</summary>
        public static ulong GuestId(long partyId) => PersonTag | VisitorBit | GuestBit | ((ulong)partyId & (GuestBit - 1));

        /// <summary>Whether a person id is a hotel guest's.</summary>
        public static bool IsHotelGuest(ulong personId) => (personId & (PersonTag | CrowdBit | GuestBit)) == (PersonTag | GuestBit);

        /// <summary>
        /// The person id of cruise party <paramref name="partyId"/> ashore on
        /// <paramref name="day"/> (issue #217, <see cref="CruiseCalls.PartyId"/>):
        /// <see cref="VisitorBit"/>, <see cref="CrowdBit"/> and <see cref="GuestBit"/> together, the day and the party.
        /// </summary>
        public static ulong CruiseId(int day, long partyId) =>
            PersonTag | VisitorBit | CrowdBit | GuestBit | (((ulong)(uint)day & 0xFFFFFFUL) << 32) | ((ulong)partyId & 0xFFFFFFFFUL);

        /// <summary>Whether a person id is a cruise passenger's ashore for the day.</summary>
        public static bool IsCruisePassenger(ulong personId) =>
            (personId & (PersonTag | VisitorBit | CrowdBit | GuestBit)) == (PersonTag | VisitorBit | CrowdBit | GuestBit);

        /// <summary>Monday = 0 ... Sunday = 6 (day 0, 1 January 1970, was a Thursday).</summary>
        public static int DayOfWeek(int day) => (int)(((long)day + 3) % 7 + 7) % 7;

        /// <summary>
        /// Seconds of a typical trip from <paramref name="metres"/> away: by car at
        /// 30 km/h, else on foot and by bus at 18 km/h, on streets 1.3 times the
        /// straight line, plus five minutes (as <see cref="TripVenues.TravelSeconds"/>).
        /// </summary>
        public static int TravelSeconds(long metres, bool car) => (int)Math.Min(int.MaxValue, TripVenues.TravelSeconds(metres, car));

        // ------------------------------------------------------------ in-commuters

        /// <summary>
        /// The day's trips of the in-commuters: those who work today (96 % on
        /// weekdays, 12 % at weekends, as residents) come in before their shift
        /// and leave after it, eight and a half hours on. By the railway they
        /// come in by: at the station of a line leaving the map nearest their
        /// work (else by road); by road: at their link, by car. Only the sampled
        /// ones are added; returns the trips made in full.
        /// </summary>
        public static int PlanCommuters(int day, uint seed, int sampleEvery, IReadOnlyList<InCommuterPlace> commuters,
            IReadOnlyList<Gateway> gateways, List<VisitorTrip> into, bool publicHoliday = false)
        {
            if (commuters == null) return 0;
            sampleEvery = Math.Max(1, sampleEvery);
            bool weekday = DayOfWeek(day) < 5 && !publicHoliday;
            int planned = 0;
            foreach (InCommuterPlace c in commuters)
            {
                ulong person = CommuterId(c.PersonId);
                ulong draw = Draw(seed, day, person, 0);
                if ((int)(draw % 100) >= (weekday ? 96 : 12)) continue;
                if (!TryCommuterGateway(c, gateways, out Gateway gate)) continue;
                planned += 2;
                if (!Sampled(seed, day, person, (int)VisitPurpose.Work, sampleEvery)) continue;

                bool car = gate.Kind == GatewayKind.Road;
                int travel = TravelSeconds(gate.Position.DistanceTo(c.Work), car) / 60;
                int leave = c.ShiftStartMinute - travel - (int)((draw >> 8) % 16);
                int back = c.ShiftStartMinute + 8 * 60 + 30 + (int)((draw >> 16) % 31);
                AddPair(into, person, gate, c.FirmId, c.Work, VisitPurpose.Work, leave, back, car, sampleEvery);
            }

            return planned;
        }

        /// <summary>Where an in-commuter comes in: a station by rail, else their road link, else the road off the map nearest their work. False: no way in.</summary>
        public static bool TryCommuterGateway(in InCommuterPlace c, IReadOnlyList<Gateway> gateways, out Gateway gate)
        {
            if (c.LinkId >= 0 && c.LinkMode == TransportMode.Rail && TryNearest(gateways, GatewayKind.Rail, c.Work, out gate)) return true;
            if (c.LinkId >= 0 && c.LinkMode == TransportMode.Road)
            {
                gate = new Gateway { Kind = GatewayKind.Road, Id = c.LinkId, Position = c.LinkPosition };
                return true;
            }

            return TryNearest(gateways, GatewayKind.Road, c.Work, out gate);
        }

        // ------------------------------------------------------------ day visitors

        /// <summary>
        /// Day visitors today: <paramref name="regionPopulation"/> people around the city
        /// make <see cref="VisitPermille"/> visits a thousand (most on Saturdays), at most
        /// <see cref="VenueSharePercent"/> of what the venues take in a day.
        /// </summary>
        public static int DayVisitors(long regionPopulation, int dayOfWeek, long venueCapacityPerDay)
        {
            long wanted = Math.Max(0, regionPopulation) * VisitPermille(dayOfWeek) / 1000;
            long room = Math.Max(0, venueCapacityPerDay) * VenueSharePercent / 100;
            return (int)Math.Min(MaxVisitors, Math.Min(wanted, room));
        }

        /// <summary>
        /// The day's trips of <paramref name="visitors"/> day visitors: three in four
        /// come in the day (leaving between 09:30 and 15:30) to a shop or restaurant,
        /// the others in the evening (18:30 to 21:30) to a restaurant or bar; each
        /// stays one and a half to four hours. The venue is drawn among those open on
        /// arrival and for <see cref="StayAtLeastMinutes"/> more, by what they take a
        /// day; how they come by <see cref="RoadPercent"/>, <see cref="RailPercent"/>
        /// and <see cref="CoachPercent"/> (by rail and coach at the stop nearest the
        /// venue). Only the sampled ones are added; returns the trips made in full.
        /// </summary>
        public static int PlanDayVisitors(int day, uint seed, int sampleEvery, int visitors, IReadOnlyList<VisitorVenue> venues,
            IReadOnlyList<Gateway> gateways, List<VisitorTrip> into)
        {
            if (visitors <= 0 || venues == null || venues.Count == 0 || gateways == null || gateways.Count == 0) return 0;
            sampleEvery = Math.Max(1, sampleEvery);
            visitors = Math.Min(visitors, MaxVisitors);
            long dayStart = (long)day * GameCalendar.MsPerDay;
            int planned = 0;
            for (int n = 0; n < visitors; n++)
            {
                ulong person = VisitorId(day, n, false);
                planned += 2;
                if (!Sampled(seed, day, person, (int)VisitPurpose.Leisure, sampleEvery)) continue;

                ulong draw = Draw(seed, day, person, 1);
                bool evening = draw % 4 == 0;
                int leave = evening ? 18 * 60 + 30 + (int)((draw >> 4) % 181) : 9 * 60 + 30 + (int)((draw >> 4) % 361);
                int stay = 90 + (int)((draw >> 16) % 151);
                GatewayKind kind = PickKind(gateways, draw >> 24);
                VenueKind first = evening ? VenueKind.Eatery : (draw >> 40) % 2 == 0 ? VenueKind.Shop : VenueKind.Eatery;
                VenueKind second = evening ? VenueKind.Nightlife : first == VenueKind.Shop ? VenueKind.Eatery : VenueKind.Shop;
                ulong pick = Draw(seed, day, person, 2);
                if (!TryVenue(venues, first, second, gateways, kind, dayStart, leave, pick, out VisitorVenue venue, out Gateway gate)) continue;
                bool car = gate.Kind == GatewayKind.Road;
                VisitPurpose purpose = venue.Kind == VenueKind.Shop ? VisitPurpose.Shopping : VisitPurpose.Leisure;
                AddPair(into, person, gate, venue.FirmId, venue.Position, purpose, leave, leave + stay, car, sampleEvery);
            }

            return planned;
        }

        /// <summary>The venue a visitor goes to and the gateway they come by; false when none is open.</summary>
        static bool TryVenue(IReadOnlyList<VisitorVenue> venues, VenueKind first, VenueKind second, IReadOnlyList<Gateway> gateways,
            GatewayKind kind, long dayStart, int leave, ulong draw, out VisitorVenue venue, out Gateway gate)
        {
            gate = default;
            venue = default;
            // Road visitors come from every direction: one of the roads, then the venue; by rail and coach, the stop nearest the venue.
            if (kind == GatewayKind.Road && !TryAny(gateways, GatewayKind.Road, draw >> 32, out gate)) return false;
            long arriveMs = dayStart + (leave + 30) * GameCalendar.MsPerMinute;
            if (!TryPickVenue(venues, first, arriveMs, draw, out venue) && !TryPickVenue(venues, second, arriveMs, draw, out venue)) return false;
            return kind == GatewayKind.Road || TryNearest(gateways, kind, venue.Position, out gate);
        }

        /// <summary>A venue of <paramref name="kind"/> open at <paramref name="arriveMs"/> and an hour after, drawn by what it takes a day.</summary>
        public static bool TryPickVenue(IReadOnlyList<VisitorVenue> venues, VenueKind kind, long arriveMs, ulong draw, out VisitorVenue venue)
        {
            venue = default;
            long total = 0;
            long until = arriveMs + StayAtLeastMinutes * GameCalendar.MsPerMinute;
            for (int i = 0; i < venues.Count; i++)
            {
                VisitorVenue v = venues[i];
                if (v.Kind == kind && v.Hours.IsOpenAt(arriveMs) && v.Hours.IsOpenAt(until)) total += Math.Max(1, v.CapacityPerDay);
            }

            if (total <= 0) return false;
            long at = (long)(draw % (ulong)total);
            for (int i = 0; i < venues.Count; i++)
            {
                VisitorVenue v = venues[i];
                if (v.Kind != kind || !v.Hours.IsOpenAt(arriveMs) || !v.Hours.IsOpenAt(until)) continue;
                at -= Math.Max(1, v.CapacityPerDay);
                if (at < 0)
                {
                    venue = v;
                    return true;
                }
            }

            return false;
        }

        // ------------------------------------------------------------ crowds

        /// <summary>
        /// The trips of fans from outside to the day's events: each comes in to arrive
        /// half an hour to an hour and a quarter before the start and leaves within
        /// half an hour of the end; how they come as day visitors do. Only the
        /// sampled ones are added; returns the trips made in full.
        /// </summary>
        public static int PlanCrowds(int day, uint seed, int sampleEvery, IReadOnlyList<OutsideCrowd> crowds, IReadOnlyList<Gateway> gateways,
            List<VisitorTrip> into)
        {
            if (crowds == null || gateways == null || gateways.Count == 0) return 0;
            sampleEvery = Math.Max(1, sampleEvery);
            int planned = 0, n = 0;
            foreach (OutsideCrowd crowd in crowds)
            {
                for (int i = 0; i < crowd.People && n < MaxVisitors; i++, n++)
                {
                    ulong person = VisitorId(day, n, true);
                    planned += 2;
                    if (!Sampled(seed, day, person, (int)VisitPurpose.Leisure, sampleEvery)) continue;
                    ulong draw = Draw(seed, day, person, 3);
                    GatewayKind kind = PickKind(gateways, draw >> 24);
                    Gateway gate;
                    if (kind == GatewayKind.Road ? !TryAny(gateways, kind, draw >> 32, out gate) : !TryNearest(gateways, kind, crowd.Position, out gate)) continue;
                    bool car = gate.Kind == GatewayKind.Road;
                    int travel = TravelSeconds(gate.Position.DistanceTo(crowd.Position), car) / 60;
                    int leave = crowd.StartMinute - 30 - (int)(draw % 46) - travel;
                    int back = crowd.StartMinute + Math.Max(0, crowd.DurationMinutes) + (int)((draw >> 8) % 31);
                    AddPair(into, person, gate, crowd.VenueId, crowd.Position, VisitPurpose.Leisure, leave, back, car, sampleEvery);
                }
            }

            return planned;
        }

        // ------------------------------------------------------------ hotel guests

        /// <summary>
        /// The trips of hotel guests (issue #307) arriving and leaving today
        /// (<c>EconomyWorld.HotelGuestMoves</c>). A party travels together, one
        /// trip each way: on business they arrive between 15:00 and 21:00 and
        /// leave between 07:00 and 09:30; on holiday they arrive between 11:00
        /// and 18:00 and leave between 09:00 and 12:00. How they come is drawn
        /// once for the party (not by day), as day visitors' but by ferry or
        /// plane too when the city has a port or airport (#223, at the one
        /// nearest the hotel): so a party that drove in drives out. Only the
        /// sampled ones are added; returns the
        /// trips made in full.
        /// </summary>
        public static int PlanHotelGuests(int day, uint seed, int sampleEvery, IReadOnlyList<GuestMove> moves, IReadOnlyList<Gateway> gateways,
            List<VisitorTrip> into)
        {
            if (moves == null || gateways == null || gateways.Count == 0) return 0;
            sampleEvery = Math.Max(1, sampleEvery);
            int planned = 0;
            foreach (GuestMove m in moves)
            {
                ulong person = GuestId(m.PartyId);
                // Keyed by the party, not the day: the same way in and out.
                ulong how = Draw(seed, 0, person, 5);
                // They come to stay: by ferry or plane too, when the city has a port or an airport (#223).
                GatewayKind kind = PickKind(gateways, how >> 24, staying: true);
                Gateway gate;
                if (kind == GatewayKind.Road ? !TryAny(gateways, kind, how >> 32, out gate) : !TryNearest(gateways, kind, m.Hotel, out gate)) continue;
                planned++;
                if (!Sampled(seed, day, person, (int)VisitPurpose.Leisure, sampleEvery)) continue;

                ulong draw = Draw(seed, day, person, 6);
                bool business = m.Purpose == StayPurpose.Business;
                bool car = gate.Kind == GatewayKind.Road;
                int minute;
                if (m.Arriving)
                {
                    int arrive = HotelArrivalMinute(seed, day, person, business);
                    minute = arrive - TravelSeconds(gate.Position.DistanceTo(m.Hotel), car) / 60;
                }
                else
                {
                    minute = business ? 7 * 60 + (int)(draw % 151) : 9 * 60 + (int)(draw % 181);
                }

                into.Add(new VisitorTrip
                {
                    PersonId = person, Purpose = m.Arriving ? VisitPurpose.Leisure : VisitPurpose.Home, Gateway = gate, Inbound = m.Arriving,
                    PlaceId = m.FirmId, Place = m.Hotel, Visit = VisitPurpose.Leisure, DepartMinute = Math.Max(0, Math.Min(24 * 60 - 1, minute)),
                    Car = car, Weight = sampleEvery,
                });
            }

            return planned;
        }

        /// <summary>
        /// Minute a hotel party gets to its hotel the day it arrives: on business
        /// 15:00 to 21:00, on holiday 11:00 to 18:00 (by the party and the day, so
        /// its day in town, issue #308, starts after it).
        /// </summary>
        public static int HotelArrivalMinute(uint seed, int day, ulong person, bool business)
        {
            ulong draw = Draw(seed, day, person, 6);
            return business ? 15 * 60 + (int)(draw % 361) : 11 * 60 + (int)(draw % 421);
        }

        // ------------------------------------------------------------ shared

        /// <summary>
        /// How a visitor comes, by the shares of the kinds of gateway there are. Ports and
        /// airports (<see cref="SeaPercent"/>, <see cref="AirPercent"/>) count only for those
        /// who come to stay (<paramref name="staying"/>: hotel guests), not for a day out.
        /// </summary>
        public static GatewayKind PickKind(IReadOnlyList<Gateway> gateways, ulong draw, bool staying = false)
        {
            bool road = false, rail = false, coach = false, sea = false, air = false;
            foreach (Gateway g in gateways)
            {
                road |= g.Kind == GatewayKind.Road;
                rail |= g.Kind == GatewayKind.Rail;
                coach |= g.Kind == GatewayKind.Coach;
                sea |= staying && g.Kind == GatewayKind.Sea;
                air |= staying && g.Kind == GatewayKind.Air;
            }

            int total = (road ? RoadPercent : 0) + (rail ? RailPercent : 0) + (coach ? CoachPercent : 0) + (sea ? SeaPercent : 0) + (air ? AirPercent : 0);
            if (total <= 0) return GatewayKind.Road;
            int at = (int)(draw % (ulong)total);
            if (road && (at -= RoadPercent) < 0) return GatewayKind.Road;
            if (rail && (at -= RailPercent) < 0) return GatewayKind.Rail;
            if (coach && (at -= CoachPercent) < 0) return GatewayKind.Coach;
            if (sea && (at -= SeaPercent) < 0) return GatewayKind.Sea;
            return air ? GatewayKind.Air : coach ? GatewayKind.Coach : rail ? GatewayKind.Rail : GatewayKind.Road;
        }

        /// <summary>The gateway of a kind nearest a place (ties to the first in the list).</summary>
        public static bool TryNearest(IReadOnlyList<Gateway> gateways, GatewayKind kind, MapPoint to, out Gateway gate)
        {
            gate = default;
            long best = long.MaxValue;
            if (gateways == null) return false;
            foreach (Gateway g in gateways)
            {
                if (g.Kind != kind) continue;
                long d = g.Position.DistanceTo(to);
                if (d < best)
                {
                    best = d;
                    gate = g;
                }
            }

            return best != long.MaxValue;
        }

        /// <summary>One gateway of a kind, drawn evenly.</summary>
        static bool TryAny(IReadOnlyList<Gateway> gateways, GatewayKind kind, ulong draw, out Gateway gate)
        {
            gate = default;
            int count = 0;
            foreach (Gateway g in gateways)
            {
                if (g.Kind == kind) count++;
            }

            if (count == 0) return false;
            int at = (int)(draw % (ulong)count);
            foreach (Gateway g in gateways)
            {
                if (g.Kind != kind) continue;
                if (at-- == 0)
                {
                    gate = g;
                    return true;
                }
            }

            return false;
        }

        static void AddPair(List<VisitorTrip> into, ulong person, in Gateway gate, int placeId, MapPoint place, VisitPurpose purpose,
            int leave, int back, bool car, int weight)
        {
            leave = Math.Max(0, Math.Min(24 * 60 - 2, leave));
            back = Math.Max(leave + 1, Math.Min(LatestReturnMinute, back));
            var trip = new VisitorTrip
            {
                PersonId = person, Purpose = purpose, Gateway = gate, Inbound = true, PlaceId = placeId, Place = place,
                Visit = purpose, DepartMinute = leave, Car = car, Weight = weight,
            };
            into.Add(trip);
            trip.Purpose = VisitPurpose.Home;
            trip.Inbound = false;
            trip.DepartMinute = back;
            into.Add(trip);
        }

        /// <summary>Whether a person's trips today are driven at this pace (one in <paramref name="sampleEvery"/>, by person, day and purpose).</summary>
        public static bool Sampled(uint seed, int day, ulong person, int purpose, int sampleEvery) =>
            sampleEvery <= 1 || Draw(seed, day, person, 16 + purpose) % (ulong)sampleEvery == 0;

        /// <summary>A draw keyed by seed, day, person and what it is for (SplitMix64 finaliser).</summary>
        public static ulong Draw(uint seed, int day, ulong person, int salt)
        {
            unchecked
            {
                ulong x = ((ulong)seed << 32) ^ StreamId;
                x = Mix(x ^ (ulong)(uint)day * 0x9E3779B97F4A7C15UL);
                x = Mix(x ^ person);
                return Mix(x ^ (ulong)(uint)salt * 0xD1B54A32D192ED03UL);
            }
        }

        static ulong Mix(ulong x)
        {
            unchecked
            {
                x += 0x9E3779B97F4A7C15UL;
                x = (x ^ (x >> 30)) * 0xBF58476D1CE4E5B9UL;
                x = (x ^ (x >> 27)) * 0x94D049BB133111EBUL;
                return x ^ (x >> 31);
            }
        }
    }
}
