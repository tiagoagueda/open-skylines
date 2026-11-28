using System;
using System.Collections.Generic;
using System.IO;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Services;

namespace OpenSkylines.Core.People
{
    /// <summary>Where an attraction comes from: a service building whose type has an <c>attraction</c>, a placed landmark asset, or a balloon or airship launch site (issue #222).</summary>
    public enum AttractionSource : byte
    {
        Service,
        Landmark,
        AirTour,
        /// <summary>A ski lift and the runs it serves, by the lift's number (issue #426).</summary>
        SkiLift,
        /// <summary>A rack railway's mountain line, by the line's number (issue #427).</summary>
        MountainRailway,
    }

    /// <summary>One attraction in town today (issue #308).</summary>
    public struct Attraction
    {
        public AttractionSource Source;

        /// <summary>The service building's id, the placed asset's id, or the launch site's number.</summary>
        public int Id;
        public MapPoint Position;
        public AttractionSpec Spec;

        /// <summary>Keys of launch sites start here (<see cref="AirTourKey"/>), clear of the buildings' ids.</summary>
        public const long AirTourKeyBase = 1L << 40;

        /// <summary>
        /// A key unique over every source: the building's id, minus one minus
        /// the placed asset's, or <see cref="AirTourKeyBase"/> plus the launch site's number.
        /// </summary>
        public long Key => Source switch
        {
            AttractionSource.Service => Id,
            AttractionSource.AirTour => AirTourKey(Id),
            AttractionSource.SkiLift => SkiLiftKeyBase + Id,
            AttractionSource.MountainRailway => MountainRailwayKeyBase + Id,
            _ => -(long)Id - 1,
        };

        /// <summary>Keys of ski lifts and of mountain lines start here (#426, #427), clear of the launch sites'.</summary>
        public const long SkiLiftKeyBase = 2L << 40, MountainRailwayKeyBase = 3L << 40;

        /// <summary>The tourism log's key of launch site <paramref name="number"/>.</summary>
        public static long AirTourKey(int number) => AirTourKeyBase + number;
    }

    /// <summary>
    /// A hotel party in town on a day (from <c>EconomyWorld.HotelStays</c>, issue #307),
    /// or a cruise ship's party ashore for the day (<see cref="Cruise"/>, issue #217:
    /// its "hotel" is the ship's terminal).
    /// </summary>
    public struct TouristParty
    {
        public long PartyId;

        /// <summary>The hotel's firm id; for a cruise party, the terminal's service building id.</summary>
        public int HotelId;

        /// <summary>The hotel; for a cruise party, the terminal where the ship is alongside.</summary>
        public MapPoint Hotel;
        public int Guests;
        public StayPurpose Purpose;

        /// <summary>It comes today (in the afternoon or evening), or leaves today (in the morning).</summary>
        public bool ArrivesToday;
        public bool LeavesToday;

        /// <summary>A cruise ship's passengers (<see cref="CruiseCalls.Parties"/>): off the ship at <see cref="AshoreMinute"/>, back aboard by <see cref="AllAboardMinute"/>.</summary>
        public bool Cruise;
        public int AshoreMinute;
        public int AllAboardMinute;
    }

    /// <summary>What a stop of a tourist's day is.</summary>
    public enum TouristStopKind : byte
    {
        Hotel,
        Attraction,

        /// <summary>A shop, restaurant or bar of the economy (<see cref="TripVenues"/>, #297).</summary>
        Venue,

        /// <summary>A sports event today (#295): the venue's service building.</summary>
        Event,

        /// <summary>A cruise party's ship (#217): the terminal's service building, where its day starts and ends.</summary>
        Ship,
    }

    public struct TouristStop
    {
        public TouristStopKind Kind;

        /// <summary>The hotel's or venue's firm id, the attraction's <see cref="Attraction.Id"/>, or the event venue's building id.</summary>
        public int Id;
        public MapPoint Position;

        /// <summary>For a venue: which kind.</summary>
        public VenueKind Venue;
    }

    /// <summary>One trip of a hotel party's day in town, as <see cref="Tourism.PlanDays"/> plans it.</summary>
    public struct TouristTrip
    {
        public ulong PersonId;
        public TouristStop From;
        public TouristStop To;

        /// <summary>Minutes from the start of the planned day (the last trip back may leave after midnight).</summary>
        public int DepartMinute;

        /// <summary>How many real trips this one stands for (the pace's sampling).</summary>
        public int Weight;

        /// <summary>Back to the hotel, or a cruise party back to its ship (a trip home, for the statistics).</summary>
        public bool BackToHotel => To.Kind == TouristStopKind.Hotel || To.Kind == TouristStopKind.Ship;
    }

    /// <summary>A day of tourists in town as planned: the trips and what they did (planned in full, not only the sampled parties).</summary>
    public sealed class TourismPlan
    {
        public readonly List<TouristTrip> Trips = new List<TouristTrip>();

        /// <summary>Hotel parties in town today and those that went out at all.</summary>
        public int Parties;
        public int PartiesOut;

        /// <summary>The cruise ships alongside today (#217, <see cref="CruiseCalls.Draw"/>; set by the caller, empty for none).</summary>
        public CruiseDay Cruise = new CruiseDay();

        /// <summary>Cruise parties ashore, those that went anywhere, and their passengers' visits to attractions (also in <see cref="AttractionVisits"/>).</summary>
        public int CruiseParties;
        public int CruisePartiesOut;
        public int CruiseVisits;

        /// <summary>Trips planned in full (one a party a leg), and the sampled ones added.</summary>
        public int PlannedTrips;

        /// <summary>Guests' visits to attractions, meals out, and guests at today's events.</summary>
        public int AttractionVisits;
        public int Meals;
        public long TicketCents;

        /// <summary>Visitors and ticket money by attraction (<see cref="Attraction.Key"/>).</summary>
        public readonly SortedDictionary<long, int> VisitorsByAttraction = new SortedDictionary<long, int>();
        public readonly SortedDictionary<long, long> TicketsByAttraction = new SortedDictionary<long, long>();

        /// <summary>Guests going to each of today's events, in the events' order: they are among its fans from outside.</summary>
        public int[] EventGuests = Array.Empty<int>();

        public int EventGuestsTotal
        {
            get
            {
                int n = 0;
                foreach (int g in EventGuests) n += g;
                return n;
            }
        }
    }

    /// <summary>
    /// Hotel guests' days in town (issue #308, docs/ECONOMY.md "Tourists and
    /// attractions"). Every party staying in town between the day it arrives
    /// and the day it leaves (<see cref="InTown"/>) goes out as one group:
    /// <list type="bullet">
    /// <item>on holiday (and business guests at weekends), from the hotel in
    /// the morning to an attraction, lunch at a restaurant nearby, an
    /// afternoon at a second attraction or the shops (or a sports event of the
    /// day, #295), back to the hotel, and out to dinner in the evening (some
    /// on to a bar) or to an evening event;</item>
    /// <item>on business on weekdays, and everyone the evening they arrive,
    /// out to dinner only.</item>
    /// </list>
    /// An attraction is drawn among those open on arrival and for the visit,
    /// with room left today (each party's guests count against its
    /// capacity), by its points, nearer ones more, open-air ones less in bad
    /// weather; restaurants, shops and bars likewise among the economy's
    /// venues (<see cref="TripVenues"/>) open then, by size and distance.
    /// Whole numbers and draws keyed by seed, day and party, parties in
    /// booking order, so the same inputs always give the same day; the picks
    /// are made for every party and only the sampled ones' trips added, so
    /// the attractions' visitors do not depend on the pace.
    /// </summary>
    public static class Tourism
    {
        /// <summary>The sampling key of a party's day out (passed to <see cref="OutsideVisitors.Sampled"/>).</summary>
        const int SamplePurpose = 12;

        /// <summary>A sight nearer than this weighs about twice one this far further away.</summary>
        public const long NearMetres = 4_000;

        /// <summary>A restaurant, shop or bar nearer than this weighs about twice one this far further away.</summary>
        public const long VenueNearMetres = 1_500;

        /// <summary>Share of parties at a full day in town who go to one of the day's events when there is room, percent.</summary>
        public const int EventPercent = 30;

        /// <summary>Share of leisure parties who go on from dinner to a bar, percent.</summary>
        public const int NightOutPercent = 25;

        /// <summary>
        /// The parties of <paramref name="economy"/> in town on <paramref name="day"/>:
        /// from the day they arrive to the day they leave, at hotels still open, in booking order.
        /// </summary>
        public static void InTown(EconomyWorld economy, int day, List<TouristParty> into)
        {
            if (economy == null) return;
            IReadOnlyList<Firm> firms = economy.Firms;
            foreach (HotelStay s in economy.HotelStays)
            {
                if (s.ArrivalDay > day || s.DepartureDay < day) continue;
                if (s.FirmId < 0 || s.FirmId >= firms.Count || firms[s.FirmId] == null || firms[s.FirmId].State != FirmState.Active) continue;
                into.Add(new TouristParty
                {
                    PartyId = s.PartyId, HotelId = s.FirmId, Hotel = firms[s.FirmId].Position, Guests = Math.Max(1, s.Guests), Purpose = s.Purpose,
                    ArrivesToday = s.ArrivalDay == day, LeavesToday = s.DepartureDay == day,
                });
            }
        }

        /// <summary>Thousandths more leisure guests the attractions bring (<see cref="AttractionSpec.DrawPermille"/> of their points together).</summary>
        public static int DrawPermille(IReadOnlyList<Attraction> attractions)
        {
            long points = 0;
            if (attractions != null)
            {
                foreach (Attraction a in attractions)
                {
                    if (a.Spec != null) points += Math.Max(0, a.Spec.Points);
                }
            }

            return AttractionSpec.DrawPermille(points);
        }

        /// <summary>
        /// Plans the day out of every party in <paramref name="parties"/> into
        /// <paramref name="plan"/> (see the class). <paramref name="events"/> are
        /// today's sports events with their fans from outside; guests going to
        /// one are among them (<see cref="TourismPlan.EventGuests"/>), up to their
        /// number. <paramref name="weatherPercent"/>: the share of open-air
        /// outings the weather lets go ahead (100 in fine weather). Cruise
        /// parties (<see cref="TouristParty.Cruise"/>, #217; put them after the
        /// hotel guests) spend a day ashore from their ship instead and are
        /// counted apart (<see cref="TourismPlan.CruiseParties"/>).
        /// </summary>
        public static void PlanDays(int day, uint seed, int sampleEvery, IReadOnlyList<TouristParty> parties, IReadOnlyList<Attraction> attractions,
            IReadOnlyList<VisitorVenue> venues, IReadOnlyList<OutsideCrowd> events, int weatherPercent, TourismPlan plan)
        {
            if (plan == null) throw new ArgumentNullException(nameof(plan));
            int eventCount = events?.Count ?? 0;
            if (plan.EventGuests.Length != eventCount) plan.EventGuests = new int[eventCount];
            if (parties == null) return;
            sampleEvery = Math.Max(1, sampleEvery);
            weatherPercent = Math.Max(0, Math.Min(100, weatherPercent));
            attractions ??= Array.Empty<Attraction>();
            venues ??= Array.Empty<VisitorVenue>();
            int dow = OutsideVisitors.DayOfWeek(day);
            long dayStart = (long)day * GameCalendar.MsPerDay;
            var visitors = new int[attractions.Count];
            foreach (TouristParty p in parties)
            {
                if (p.Cruise)
                {
                    // A day ashore from the ship (#217), after the hotel guests have had their pick.
                    plan.CruiseParties++;
                    var ashore = new PartyDay(p, day, seed, sampleEvery, dayStart, plan);
                    CruiseOuting(ref ashore, attractions, visitors, venues, weatherPercent);
                    if (ashore.Legs > 0) plan.CruisePartiesOut++;
                    continue;
                }

                plan.Parties++;
                if (p.LeavesToday) continue;
                var day1 = new PartyDay(p, day, seed, sampleEvery, dayStart, plan);
                bool business = p.Purpose == StayPurpose.Business;
                if (p.ArrivesToday)
                {
                    int arrive = OutsideVisitors.HotelArrivalMinute(seed, day, day1.Person, business);
                    day1.Now = arrive;
                    if (arrive <= 20 * 60) day1.Dinner(Math.Max(arrive + 30, 19 * 60 + 30 + (int)(day1.Draw % 61)), venues, nightOut: false);
                }
                else if (business && dow < 5)
                {
                    day1.Now = 18 * 60 + 30;
                    day1.Dinner(19 * 60 + 30 + (int)(day1.Draw % 61), venues, nightOut: false);
                }
                else
                {
                    FullDay(ref day1, attractions, visitors, venues, events, weatherPercent);
                }

                if (day1.Legs > 0) plan.PartiesOut++;
            }

            for (int i = 0; i < attractions.Count; i++)
            {
                if (visitors[i] <= 0) continue;
                long key = attractions[i].Key;
                plan.VisitorsByAttraction.TryGetValue(key, out int v);
                plan.VisitorsByAttraction[key] = v + visitors[i];
            }
        }

        static void FullDay(ref PartyDay d, IReadOnlyList<Attraction> attractions, int[] visitors, IReadOnlyList<VisitorVenue> venues,
            IReadOnlyList<OutsideCrowd> events, int weatherPercent)
        {
            ulong draw = d.Draw;
            d.Now = 9 * 60 + 30 + (int)(draw % 91);

            // One of today's events with room left for the party, now and then.
            int ev = -1;
            if (events != null && events.Count > 0 && (int)((draw >> 8) % 100) < EventPercent)
            {
                int start = (int)((draw >> 16) % (ulong)events.Count);
                for (int k = 0; k < events.Count; k++)
                {
                    int i = (start + k) % events.Count;
                    if (events[i].People - d.Plan.EventGuests[i] >= d.Party.Guests && events[i].StartMinute >= 12 * 60)
                    {
                        ev = i;
                        break;
                    }
                }
            }

            // The morning at a sight (or the shops when there is none).
            int first = -1;
            if (!d.Sight(attractions, visitors, weatherPercent, -1, draw >> 24, out first)) d.Venue(VenueKind.Shop, venues, 60, draw >> 32);

            // Lunch nearby.
            d.Venue(VenueKind.Eatery, venues, 60 + (int)((draw >> 40) % 16), draw >> 44);
            d.Plan.Meals += d.LastWasVenue ? d.Party.Guests : 0;

            if (ev >= 0 && events[ev].StartMinute < 17 * 60)
            {
                // An afternoon event, then back to the hotel; dinner only if it ends early enough.
                if (d.Event(events, ev, draw >> 20))
                {
                    d.Back();
                    if (d.Now <= 19 * 60 + 30) d.Dinner(Math.Max(d.Now + 60, 19 * 60 + 30 + (int)((draw >> 48) % 61)), venues, false);
                    return;
                }

                ev = -1;
            }

            // The afternoon: a second sight, or the shops.
            bool shops = (draw >> 50) % 2 == 0;
            if (shops || !d.Sight(attractions, visitors, weatherPercent, first, draw >> 52, out _)) d.Venue(VenueKind.Shop, venues, 75 + (int)((draw >> 54) % 46), draw >> 56);
            d.Back();

            if (ev >= 0 && d.Event(events, ev, draw >> 20))
            {
                d.Back();
                return;
            }

            bool nightOut = d.Party.Purpose == StayPurpose.Leisure && (int)((draw >> 58) % 100) < NightOutPercent;
            d.Dinner(Math.Max(d.Now + 60, 19 * 60 + 30 + (int)((draw >> 48) % 61)), venues, nightOut);
        }

        /// <summary>
        /// A cruise party's day ashore (#217): off the ship to a sight (or the
        /// shops), lunch nearby, a second sight or the shops if there is time,
        /// and back aboard by all aboard; nothing that would make it late.
        /// </summary>
        static void CruiseOuting(ref PartyDay d, IReadOnlyList<Attraction> attractions, int[] visitors, IReadOnlyList<VisitorVenue> venues, int weatherPercent)
        {
            ulong draw = d.Draw;
            d.Now = Math.Max(0, d.Party.AshoreMinute);
            int before = d.Plan.AttractionVisits;
            int first = -1;
            // Off the ship before the sights and shops open, they stroll by the quay and try again at half past nine and at half past ten.
            foreach (int tryAt in new[] { d.Now, 9 * 60 + 30, 10 * 60 + 30 })
            {
                if (tryAt < d.Now) continue;
                d.Now = tryAt;
                if (d.Sight(attractions, visitors, weatherPercent, -1, draw >> 24, out first)) break;
                if (d.Venue(VenueKind.Shop, venues, 45 + (int)((draw >> 32) % 31), draw >> 36)) break;
            }

            d.Venue(VenueKind.Eatery, venues, 60 + (int)((draw >> 40) % 16), draw >> 44);
            d.Plan.Meals += d.LastWasVenue ? d.Party.Guests : 0;

            bool shops = (draw >> 50) % 2 == 0;
            if (shops || !d.Sight(attractions, visitors, weatherPercent, first, draw >> 52, out _)) d.Venue(VenueKind.Shop, venues, 45 + (int)((draw >> 54) % 46), draw >> 56);
            d.Back();
            d.Plan.CruiseVisits += d.Plan.AttractionVisits - before;
        }

        /// <summary>One party's day being planned: where it is and when.</summary>
        struct PartyDay
        {
            public readonly TouristParty Party;
            public readonly ulong Person;
            public readonly ulong Draw;
            public readonly TourismPlan Plan;
            readonly int m_Day;
            readonly uint m_Seed;
            readonly int m_Weight;
            readonly bool m_Sampled;
            readonly long m_DayStart;

            /// <summary>Minute it must be back at its hotel or ship by: a cruise party's all aboard, else no limit.</summary>
            readonly int m_Deadline;

            /// <summary>Minute it is free to leave where it is.</summary>
            public int Now;
            public TouristStop At;
            public int Legs;
            public bool LastWasVenue;

            public PartyDay(in TouristParty party, int day, uint seed, int sampleEvery, long dayStart, TourismPlan plan)
            {
                Party = party;
                Person = party.Cruise ? OutsideVisitors.CruiseId(day, party.PartyId) : OutsideVisitors.GuestId(party.PartyId);
                Draw = OutsideVisitors.Draw(seed, day, Person, 40);
                Plan = plan;
                m_Day = day;
                m_Seed = seed;
                m_Weight = sampleEvery;
                m_Sampled = OutsideVisitors.Sampled(seed, day, Person, SamplePurpose, sampleEvery);
                m_DayStart = dayStart;
                m_Deadline = party.Cruise ? party.AllAboardMinute : int.MaxValue;
                Now = 0;
                At = HomeOf(party);
                Legs = 0;
                LastWasVenue = false;
            }

            /// <summary>Where the party's day starts and ends: its hotel, or its ship's terminal.</summary>
            static TouristStop HomeOf(in TouristParty p) =>
                new TouristStop { Kind = p.Cruise ? TouristStopKind.Ship : TouristStopKind.Hotel, Id = p.HotelId, Position = p.Hotel };

            int TravelMinutes(MapPoint to) => OutsideVisitors.TravelSeconds(At.Position.DistanceTo(to), false) / 60;

            /// <summary>Whether, leaving <paramref name="from"/> at <paramref name="leave"/>, it is back at its hotel or ship by its deadline.</summary>
            bool BackInTime(MapPoint from, int leave) =>
                m_Deadline == int.MaxValue || leave + OutsideVisitors.TravelSeconds(from.DistanceTo(Party.Hotel), false) / 60 <= m_Deadline;

            long Ms(int minute) => m_DayStart + minute * (long)GameCalendar.MsPerMinute;

            /// <summary>Goes from where it is to <paramref name="to"/>, leaving at <paramref name="leave"/>; false (and stays) if too late in the day.</summary>
            bool Go(in TouristStop to, int leave, bool back = false)
            {
                if (leave >= (back ? OutsideVisitors.LatestReturnMinute : 24 * 60 - 1)) return false;
                leave = Math.Max(leave, Now);
                Plan.PlannedTrips++;
                if (m_Sampled)
                {
                    Plan.Trips.Add(new TouristTrip { PersonId = Person, From = At, To = to, DepartMinute = leave, Weight = m_Weight });
                }

                Now = leave + TravelMinutes(to.Position);
                At = to;
                Legs++;
                return true;
            }

            /// <summary>Back to the hotel (or the ship), unless there already.</summary>
            public void Back()
            {
                TouristStop home = HomeOf(Party);
                if (At.Kind == home.Kind) return;
                Go(home, Now, back: true);
                LastWasVenue = false;
            }

            /// <summary>A sight open from arrival through the visit with room for the party, drawn by points and distance; not <paramref name="except"/>.</summary>
            public bool Sight(IReadOnlyList<Attraction> attractions, int[] visitors, int weatherPercent, int except, ulong draw, out int picked)
            {
                picked = -1;
                long total = 0;
                var weights = new long[attractions.Count];
                for (int i = 0; i < attractions.Count; i++)
                {
                    long w = SightWeight(attractions[i], i, visitors, weatherPercent, except);
                    weights[i] = w;
                    total += w;
                }

                if (total <= 0) return false;
                long at = (long)(draw % (ulong)total);
                for (int i = 0; i < weights.Length; i++)
                {
                    if (weights[i] <= 0) continue;
                    at -= weights[i];
                    if (at >= 0) continue;
                    picked = i;
                    break;
                }

                if (picked < 0) return false;
                Attraction a = attractions[picked];
                if (!Go(new TouristStop { Kind = TouristStopKind.Attraction, Id = a.Id, Position = a.Position }, Now)) return false;
                visitors[picked] += Party.Guests;
                Plan.AttractionVisits += Party.Guests;
                long ticket = a.Spec.TicketCents * Party.Guests;
                if (ticket > 0)
                {
                    Plan.TicketCents += ticket;
                    Plan.TicketsByAttraction.TryGetValue(a.Key, out long t);
                    Plan.TicketsByAttraction[a.Key] = t + ticket;
                }

                Now += Math.Max(15, a.Spec.StayMinutes - 15 + (int)((draw >> 32) % 31));
                LastWasVenue = false;
                return true;
            }

            long SightWeight(in Attraction a, int i, int[] visitors, int weatherPercent, int except)
            {
                if (i == except || a.Spec == null || a.Spec.Points <= 0) return 0;
                if (visitors[i] + Party.Guests > a.Spec.CapacityPerDay) return 0;
                int arrive = Now + TravelMinutes(a.Position);
                if (arrive + a.Spec.StayMinutes >= 24 * 60) return 0;
                if (!a.Spec.Hours.IsOpenAt(Ms(arrive)) || !a.Spec.Hours.IsOpenAt(Ms(arrive + a.Spec.StayMinutes - 1))) return 0;
                if (!BackInTime(a.Position, arrive + a.Spec.StayMinutes + 15)) return 0;
                long w = (long)a.Spec.Points * 1000 * NearMetres / (NearMetres + At.Position.DistanceTo(a.Position));
                if (a.Spec.Outdoor) w = w * weatherPercent / 100;
                return w;
            }

            /// <summary>A shop, restaurant or bar of <paramref name="kind"/> open on arrival and for a while, drawn by size and distance; stays <paramref name="minutes"/>.</summary>
            public bool Venue(VenueKind kind, IReadOnlyList<VisitorVenue> venues, int minutes, ulong draw)
            {
                LastWasVenue = false;
                long total = 0;
                var weights = new long[venues.Count];
                for (int i = 0; i < venues.Count; i++)
                {
                    VisitorVenue v = venues[i];
                    if (v.Kind != kind) continue;
                    long dist = At.Position.DistanceTo(v.Position);
                    if (dist > TripVenues.MaxOutingMetres) continue;
                    int arrive = Now + OutsideVisitors.TravelSeconds(dist, false) / 60;
                    if (!v.Hours.IsOpenAt(Ms(arrive)) || !v.Hours.IsOpenAt(Ms(arrive + Math.Min(minutes, OutsideVisitors.StayAtLeastMinutes)))) continue;
                    if (!BackInTime(v.Position, arrive + minutes)) continue;
                    long w = (long)Math.Max(1, v.CapacityPerDay) * 1000 * VenueNearMetres / (VenueNearMetres + dist);
                    weights[i] = Math.Max(1, w);
                    total += weights[i];
                }

                if (total <= 0) return false;
                long at = (long)(draw % (ulong)total);
                for (int i = 0; i < weights.Length; i++)
                {
                    if (weights[i] <= 0) continue;
                    at -= weights[i];
                    if (at >= 0) continue;
                    VisitorVenue v = venues[i];
                    if (!Go(new TouristStop { Kind = TouristStopKind.Venue, Id = v.FirmId, Position = v.Position, Venue = kind }, Now)) return false;
                    Now += minutes;
                    LastWasVenue = true;
                    return true;
                }

                return false;
            }

            /// <summary>Out from the hotel to dinner at <paramref name="leave"/> (on to a bar after if <paramref name="nightOut"/>), then back.</summary>
            public void Dinner(int leave, IReadOnlyList<VisitorVenue> venues, bool nightOut)
            {
                Back();
                Now = Math.Max(Now, leave);
                if (!Venue(VenueKind.Eatery, venues, 75 + (int)((Draw >> 36) % 31), Draw >> 12)) return;
                Plan.Meals += Party.Guests;
                if (nightOut) Venue(VenueKind.Nightlife, venues, 90 + (int)((Draw >> 28) % 61), Draw >> 4);
                Back();
            }

            /// <summary>To event <paramref name="i"/>, arriving 30 to 75 minutes before it starts, staying to the end; false when it can't be reached in time.</summary>
            public bool Event(IReadOnlyList<OutsideCrowd> events, int i, ulong draw)
            {
                OutsideCrowd e = events[i];
                int travel = TravelMinutes(e.Position);
                int leave = e.StartMinute - 30 - (int)(draw % 46) - travel;
                if (leave < Now) leave = Now;
                if (leave + travel > e.StartMinute) return false;
                if (!Go(new TouristStop { Kind = TouristStopKind.Event, Id = e.VenueId, Position = e.Position }, leave)) return false;
                Plan.EventGuests[i] += Party.Guests;
                Now = e.StartMinute + Math.Max(0, e.DurationMinutes) + (int)((draw >> 8) % 31);
                LastWasVenue = false;
                return true;
            }
        }
    }

    /// <summary>One attraction's totals in the <see cref="TourismLog"/>.</summary>
    public struct AttractionTotals
    {
        public long Visitors;
        public long TicketCents;
    }

    /// <summary>
    /// Tourists' days in town so far (issue #308): the last day planned (a
    /// loaded game does not charge its tickets twice), the draw the
    /// attractions give (<c>EconomyWorld.TourismAttractionPermille</c>, kept so
    /// a loaded game books as the one never saved), city totals, totals per
    /// attraction and the last day's figures; the season's guests (#309,
    /// <see cref="TourismSeason"/>) in force; the cruise ships (#217,
    /// <see cref="Cruise"/>). Saved (<c>people.tourism</c>; version 2 adds the
    /// season, version 3 the cruise ships).
    /// </summary>
    public sealed class TourismLog
    {
        public const int FormatVersion = 3;

        /// <summary>Cruise ships so far and the last day's (#217); empty in a save before version 3.</summary>
        public readonly CruiseLog Cruise = new CruiseLog();

        /// <summary>Cruise parties ashore on the last day planned, those that went anywhere, and their visits to attractions.</summary>
        public int TodayCruiseParties;
        public int TodayCruiseOut;
        public int TodayCruiseVisits;

        readonly SortedDictionary<long, AttractionTotals> m_Attractions = new SortedDictionary<long, AttractionTotals>();

        /// <summary>Last day tourists' days were planned; int.MinValue for none.</summary>
        public int LastDay = int.MinValue;

        /// <summary>The attractions' draw in force, and the day it was worked out (int.MinValue: not yet).</summary>
        public int AttractionPermille;
        public int PermilleDay = int.MinValue;

        /// <summary>
        /// The season's leisure and business guests in force (issue #309,
        /// <c>EconomyWorld.TourismSeasonPermille</c> and
        /// <c>TourismBusinessSeasonPermille</c>), thousandths, and the day they
        /// were worked out (int.MinValue: not yet, as in a save before version 2).
        /// </summary>
        public int SeasonPermille = 1000;
        public int BusinessSeasonPermille = 1000;
        public int SeasonDay = int.MinValue;

        public long PartyDays;
        public long AttractionVisits;
        public long Meals;
        public long EventGuests;
        public long TicketCents;

        /// <summary>The last day planned: parties in town, out, visits, meals, event guests, tickets.</summary>
        public int TodayParties;
        public int TodayOut;
        public int TodayVisits;
        public int TodayMeals;
        public int TodayEventGuests;
        public long TodayTicketCents;

        public IEnumerable<KeyValuePair<long, AttractionTotals>> Attractions => m_Attractions;

        public AttractionTotals Of(long key) => m_Attractions.TryGetValue(key, out AttractionTotals t) ? t : default;

        /// <summary>Adds a planned day.</summary>
        public void Add(int day, TourismPlan plan)
        {
            LastDay = day;
            TodayParties = plan.Parties;
            TodayOut = plan.PartiesOut;
            TodayVisits = plan.AttractionVisits;
            TodayMeals = plan.Meals;
            TodayEventGuests = plan.EventGuestsTotal;
            TodayTicketCents = plan.TicketCents;
            PartyDays += plan.Parties;
            AttractionVisits += plan.AttractionVisits;
            Meals += plan.Meals;
            EventGuests += TodayEventGuests;
            TicketCents += plan.TicketCents;
            TodayCruiseParties = plan.CruiseParties;
            TodayCruiseOut = plan.CruisePartiesOut;
            TodayCruiseVisits = plan.CruiseVisits;
            Cruise.Add(plan.Cruise);
            foreach (KeyValuePair<long, int> kv in plan.VisitorsByAttraction)
            {
                AttractionTotals t = Of(kv.Key);
                t.Visitors += kv.Value;
                m_Attractions[kv.Key] = t;
            }

            foreach (KeyValuePair<long, long> kv in plan.TicketsByAttraction)
            {
                AttractionTotals t = Of(kv.Key);
                t.TicketCents += kv.Value;
                m_Attractions[kv.Key] = t;
            }
        }

        /// <summary>Forgets an attraction's totals (it was pulled down).</summary>
        public void Forget(long key) => m_Attractions.Remove(key);

        public void Write(BinaryWriter o)
        {
            o.Write(FormatVersion);
            o.Write(LastDay);
            o.Write(AttractionPermille);
            o.Write(PermilleDay);
            o.Write(PartyDays);
            o.Write(AttractionVisits);
            o.Write(Meals);
            o.Write(EventGuests);
            o.Write(TicketCents);
            o.Write(TodayParties);
            o.Write(TodayOut);
            o.Write(TodayVisits);
            o.Write(TodayMeals);
            o.Write(TodayEventGuests);
            o.Write(TodayTicketCents);
            o.Write(SeasonPermille);
            o.Write(BusinessSeasonPermille);
            o.Write(SeasonDay);
            o.Write(TodayCruiseParties);
            o.Write(TodayCruiseOut);
            o.Write(TodayCruiseVisits);
            Cruise.Write(o);
            o.Write(m_Attractions.Count);
            foreach (KeyValuePair<long, AttractionTotals> kv in m_Attractions)
            {
                o.Write(kv.Key);
                o.Write(kv.Value.Visitors);
                o.Write(kv.Value.TicketCents);
            }
        }

        public static TourismLog Read(BinaryReader i)
        {
            int version = i.ReadInt32();
            if (version < 1 || version > FormatVersion) throw new InvalidDataException($"tourism log version {version} is not supported");
            var log = new TourismLog
            {
                LastDay = i.ReadInt32(),
                AttractionPermille = i.ReadInt32(),
                PermilleDay = i.ReadInt32(),
                PartyDays = i.ReadInt64(),
                AttractionVisits = i.ReadInt64(),
                Meals = i.ReadInt64(),
                EventGuests = i.ReadInt64(),
                TicketCents = i.ReadInt64(),
                TodayParties = i.ReadInt32(),
                TodayOut = i.ReadInt32(),
                TodayVisits = i.ReadInt32(),
                TodayMeals = i.ReadInt32(),
                TodayEventGuests = i.ReadInt32(),
                TodayTicketCents = i.ReadInt64(),
            };
            if (version >= 2)
            {
                log.SeasonPermille = i.ReadInt32();
                log.BusinessSeasonPermille = i.ReadInt32();
                log.SeasonDay = i.ReadInt32();
            }

            if (version >= 3)
            {
                log.TodayCruiseParties = i.ReadInt32();
                log.TodayCruiseOut = i.ReadInt32();
                log.TodayCruiseVisits = i.ReadInt32();
                log.Cruise.Read(i);
            }

            int n = i.ReadInt32();
            if (n < 0 || n > 10_000_000) throw new InvalidDataException("tourism log: bad attraction count");
            for (int k = 0; k < n; k++)
            {
                long key = i.ReadInt64();
                log.m_Attractions[key] = new AttractionTotals { Visitors = i.ReadInt64(), TicketCents = i.ReadInt64() };
            }

            return log;
        }
    }
}
