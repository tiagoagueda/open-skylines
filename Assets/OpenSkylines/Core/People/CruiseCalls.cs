using System;
using System.Collections.Generic;
using System.IO;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Services;
using OpenSkylines.Core.Sky;
using OpenSkylines.Core.Transport;

namespace OpenSkylines.Core.People
{
    /// <summary>The sizes of cruise ship there are (issue #217): what each needs of a berth and how many it carries.</summary>
    public enum CruiseShipClass : byte
    {
        /// <summary>An expedition or yacht-like ship: some 110 m, 200 passengers.</summary>
        Expedition,

        /// <summary>A small or premium ship: some 180 m, 700 passengers.</summary>
        Small,

        /// <summary>A mid-sized ship: some 240 m, 1 800 passengers.</summary>
        Midsize,

        /// <summary>A large ship: some 290 m, 3 000 passengers (the boats' <c>cruise-ship</c>, #214).</summary>
        Large,

        /// <summary>The largest ships: some 360 m, 5 500 passengers.</summary>
        Mega,
    }

    /// <summary>One class of cruise ship: its size, draught, air draught (height above the water) and passengers at full berths.</summary>
    public readonly struct CruiseShip
    {
        public readonly CruiseShipClass Class;
        public readonly int LengthMetres;
        public readonly int BeamMetres;
        public readonly int DraughtDecimetres;
        public readonly int AirDraughtMetres;
        public readonly int Passengers;

        /// <summary>Its share of the calls the cruise lines would make, thousandths of the whole fleet.</summary>
        public readonly int SharePermille;

        /// <summary>Hours alongside on a call (it sails at <see cref="CruiseCall.AllAboardMinute"/> plus half an hour).</summary>
        public readonly int HoursAlongside;

        public CruiseShip(CruiseShipClass c, int length, int beam, int draughtDm, int airDraught, int passengers, int share, int hours)
        {
            Class = c;
            LengthMetres = length;
            BeamMetres = beam;
            DraughtDecimetres = draughtDm;
            AirDraughtMetres = airDraught;
            Passengers = passengers;
            SharePermille = share;
            HoursAlongside = hours;
        }

        public float DraughtMetres => DraughtDecimetres / 10f;
    }

    /// <summary>
    /// A cruise terminal as a service building (issue #217): an open, staffed
    /// building whose type has a <c>cruise</c> (<see cref="CruiseBerthSpec"/>).
    /// The port facilities' cruise berths (#213) are the other kind (<see cref="PortCruiseBerths"/>).
    /// </summary>
    public struct CruiseTerminal
    {
        /// <summary>The service building's id.</summary>
        public int Id;
        public MapPoint Position;
        public CruiseBerthSpec Spec;
    }

    /// <summary>Where a cruise ship was given a berth (<see cref="ICruiseBerths.TryBerth"/>).</summary>
    public struct CruiseBerthing
    {
        /// <summary>The terminal's service building id, or the port facility's (its placed asset's) id.</summary>
        public int TerminalId;

        /// <summary>Which of its berths (the first, when the ship lies along several).</summary>
        public int Berth;

        /// <summary>Where the passengers come ashore (the terminal, or the berth on the quay's edge).</summary>
        public MapPoint Position;

        /// <summary>Where the ship lies, its middle on the water (the terminal itself when unknown).</summary>
        public MapPoint ShipAt;

        /// <summary>The city's charge for each passenger aboard, cents.</summary>
        public long FeeCentsPerPassenger;
    }

    /// <summary>The cruise berths of the city: whether a ship gets one for its call, held from arrival until it sails.</summary>
    public interface ICruiseBerths
    {
        /// <summary>
        /// A free berth for <paramref name="ship"/> from <paramref name="arriveMs"/>
        /// to <paramref name="sailMs"/> (calendar ms), held for
        /// <paramref name="vessel"/>; false when there is none it fits.
        /// </summary>
        bool TryBerth(in CruiseShip ship, long vessel, long arriveMs, long sailMs, out CruiseBerthing berthing);
    }

    /// <summary>
    /// Cruise terminals as service buildings (<see cref="CruiseTerminal"/>):
    /// a ship takes the shortest free berth it fits (no longer than the
    /// berths, its draught and <see cref="CruiseCalls.UnderKeelDecimetres"/>
    /// within their depth), ties to the first terminal. Each holds its berths
    /// for the day it is made for.
    /// </summary>
    public sealed class TerminalCruiseBerths : ICruiseBerths
    {
        readonly IReadOnlyList<CruiseTerminal> m_Terminals;
        readonly int[] m_Free;

        public TerminalCruiseBerths(IReadOnlyList<CruiseTerminal> terminals)
        {
            m_Terminals = terminals ?? Array.Empty<CruiseTerminal>();
            m_Free = new int[m_Terminals.Count];
            for (int i = 0; i < m_Terminals.Count; i++) m_Free[i] = m_Terminals[i].Spec == null ? 0 : Math.Max(0, m_Terminals[i].Spec.Berths);
        }

        public static bool Fits(in CruiseShip ship, in CruiseTerminal terminal) =>
            terminal.Spec != null && ship.LengthMetres <= terminal.Spec.LengthMetres
            && ship.DraughtDecimetres + CruiseCalls.UnderKeelDecimetres <= terminal.Spec.DepthDecimetres;

        public bool TryBerth(in CruiseShip ship, long vessel, long arriveMs, long sailMs, out CruiseBerthing berthing)
        {
            berthing = default;
            int best = -1;
            for (int i = 0; i < m_Terminals.Count; i++)
            {
                if (m_Free[i] <= 0 || !Fits(ship, m_Terminals[i])) continue;
                if (best < 0 || m_Terminals[i].Spec.LengthMetres < m_Terminals[best].Spec.LengthMetres) best = i;
            }

            if (best < 0) return false;
            CruiseTerminal t = m_Terminals[best];
            berthing = new CruiseBerthing
            {
                TerminalId = t.Id, Berth = t.Spec.Berths - m_Free[best], Position = t.Position, ShipAt = t.Position,
                FeeCentsPerPassenger = t.Spec.FeeCentsPerPassenger,
            };
            m_Free[best]--;
            return true;
        }
    }

    /// <summary>
    /// The port facilities' cruise berths (#213): lines that handle
    /// <see cref="PortCargo.Cruise"/>, a ship placed by
    /// <see cref="PortFacilities.FindBerth"/> (the fewest free berths in a row
    /// long enough, each deep enough at low tide for its draught) and booked
    /// from now until it sails (<see cref="PortFacilities.Book(PortMooring, long, long, long)"/>),
    /// so ferries and freighters keep off it. Fees as <see cref="CruiseCalls.DefaultFeeCentsPerPassenger"/>
    /// unless given.
    /// </summary>
    public sealed class PortCruiseBerths : ICruiseBerths
    {
        readonly PortFacilities m_Ports;
        readonly long m_NowMs;
        readonly long m_Fee;

        /// <param name="day">The day the calls are for: berths its ships hold already (the day drawn again, as after loading at midnight) are let go first, so it comes out the same.</param>
        /// <param name="nowMs">When the calls are drawn (the start of the day): the berths are booked from then.</param>
        public PortCruiseBerths(PortFacilities ports, int day, long nowMs, long feeCentsPerPassenger = CruiseCalls.DefaultFeeCentsPerPassenger)
        {
            m_Ports = ports;
            m_NowMs = nowMs;
            m_Fee = Math.Max(0, feeCentsPerPassenger);
            if (ports == null) return;
            for (int k = 0; k < CruiseCalls.MaxCallsPerDay; k++) ports.Release(CruiseCalls.Vessel(day, k));
        }

        public bool TryBerth(in CruiseShip ship, long vessel, long arriveMs, long sailMs, out CruiseBerthing berthing)
        {
            berthing = default;
            if (m_Ports == null) return false;
            PortMooring m = m_Ports.FindBerth(PortCargo.Cruise, ship.LengthMetres, ship.DraughtMetres, ship.BeamMetres, m_NowMs);
            if (m == null || m.Berths.Count == 0 || !m_Ports.Book(m, vessel, m_NowMs, sailMs)) return false;
            PortBerth first = m_Ports.Berth(m.Berths[0]) ?? default;
            berthing = new CruiseBerthing
            {
                TerminalId = first.FacilityId, Berth = first.Index,
                Position = new MapPoint((int)Math.Round(first.X), (int)Math.Round(first.Z)),
                ShipAt = new MapPoint((int)Math.Round(m.X), (int)Math.Round(m.Z)),
                FeeCentsPerPassenger = m_Fee,
            };
            return true;
        }
    }

    /// <summary>Several sources of cruise berths, tried in order (the terminals, then the port facilities).</summary>
    public sealed class CruiseBerthsChain : ICruiseBerths
    {
        readonly ICruiseBerths[] m_Sources;

        public CruiseBerthsChain(params ICruiseBerths[] sources) => m_Sources = sources ?? Array.Empty<ICruiseBerths>();

        public bool TryBerth(in CruiseShip ship, long vessel, long arriveMs, long sailMs, out CruiseBerthing berthing)
        {
            foreach (ICruiseBerths s in m_Sources)
            {
                if (s != null && s.TryBerth(ship, vessel, arriveMs, sailMs, out berthing)) return true;
            }

            berthing = default;
            return false;
        }
    }

    /// <summary>A cruise ship alongside one day (<see cref="CruiseCalls.Draw"/>), as the tourism log keeps it.</summary>
    public struct CruiseCall
    {
        /// <summary>The ship's id in the berth bookings and on the water (<see cref="CruiseCalls.Vessel"/>).</summary>
        public long Vessel;

        /// <summary>The terminal's service building id (or the port facility's), and which of its berths.</summary>
        public int TerminalId;
        public int Berth;
        public CruiseShipClass Ship;

        /// <summary>Passengers aboard, and those who go ashore for the day.</summary>
        public int Passengers;
        public int Ashore;

        /// <summary>Minutes from the start of the day: alongside, last passenger back aboard (it sails half an hour later).</summary>
        public int ArriveMinute;
        public int AllAboardMinute;

        /// <summary>What the city charges for the call (passengers aboard times the fee), cents.</summary>
        public long FeeCents;

        /// <summary>Where the passengers come ashore, and where the ship lies.</summary>
        public MapPoint Position;
        public MapPoint ShipAt;

        public int SailMinute => AllAboardMinute + CruiseCalls.SailAfterAllAboardMinutes;
    }

    /// <summary>A day of cruise calls: the ships alongside and the ones the city had no berth for.</summary>
    public sealed class CruiseDay
    {
        public readonly List<CruiseCall> Calls = new List<CruiseCall>();

        /// <summary>Ships that would have called and found no free berth long or deep enough (or no way in under the bridges).</summary>
        public int TurnedAway;

        public int Passengers
        {
            get
            {
                int n = 0;
                foreach (CruiseCall c in Calls) n += c.Passengers;
                return n;
            }
        }

        public int Ashore
        {
            get
            {
                int n = 0;
                foreach (CruiseCall c in Calls) n += c.Ashore;
                return n;
            }
        }

        public long FeeCents
        {
            get
            {
                long n = 0;
                foreach (CruiseCall c in Calls) n += c.FeeCents;
                return n;
            }
        }
    }

    /// <summary>
    /// Cruise ships calling at the city (issue #217, docs/ECONOMY.md "Cruise
    /// ships"). How many ships would call on a day follows what the city has to
    /// see (the attractions' draw, <see cref="AttractionSpec.DrawPermille"/>)
    /// and the cruise season (the climate's swing in full, as for a beach
    /// city: <see cref="SeasonPermille"/>); each is drawn from the world's
    /// fleet (<see cref="Fleet"/>) and needs a free berth it fits
    /// (<see cref="ICruiseBerths"/>: length, depth with a metre under the
    /// keel) and a way in from the sea under the bridges; a ship with none
    /// goes elsewhere. Alongside from early morning to late afternoon, its
    /// passengers go ashore in small parties (<see cref="Parties"/>) and spend
    /// the day as hotel guests do (<see cref="Tourism.PlanDays"/>), back aboard
    /// before it sails. The city charges a fee for each passenger aboard.
    /// Whole numbers and draws keyed by seed and day only, so the same inputs
    /// give the same ships.
    /// </summary>
    public static class CruiseCalls
    {
        const int Salt = 217;

        /// <summary>Ships a day that would call at a city with nothing to see, thousandths, in an average season (about one a week).</summary>
        public const int BaseCallsPermille = 150;

        /// <summary>Thousandths of a call a day more for each thousandth of the attractions' draw, thousandths (a draw of 1000, some 1 500 points: 0.75 calls a day).</summary>
        public const int CallsPerDrawPermille = 600;

        /// <summary>Most ships calling on one day.</summary>
        public const int MaxCallsPerDay = 40;

        /// <summary>Water a ship needs under its keel at a terminal's berth, decimetres.</summary>
        public const int UnderKeelDecimetres = 10;

        /// <summary>Least and most of an average season's ships, thousandths.</summary>
        public const int MinSeasonPermille = 150;
        public const int MaxSeasonPermille = 2500;

        /// <summary>Half an hour between the last passenger aboard and sailing.</summary>
        public const int SailAfterAllAboardMinutes = 30;

        /// <summary>Most passengers of a party ashore together.</summary>
        public const int MaxPartyGuests = 4;

        /// <summary>Most parties ashore from one ship.</summary>
        public const int MaxPartiesPerCall = 1 << 20;

        /// <summary>The charge for each passenger aboard at a port facility's berth (8 euros: port dues and the passenger fee), cents.</summary>
        public const long DefaultFeeCentsPerPassenger = 800;

        /// <summary>The world's cruise fleet by class, smallest first.</summary>
        public static readonly CruiseShip[] Fleet =
        {
            new CruiseShip(CruiseShipClass.Expedition, 110, 18, 50, 30, 200, 60, 10),
            new CruiseShip(CruiseShipClass.Small, 180, 25, 62, 40, 700, 160, 10),
            new CruiseShip(CruiseShipClass.Midsize, 240, 32, 75, 52, 1800, 280, 9),
            new CruiseShip(CruiseShipClass.Large, 290, 36, 85, 60, 3000, 340, 9),
            new CruiseShip(CruiseShipClass.Mega, 360, 47, 93, 72, 5500, 160, 9),
        };

        public static CruiseShip Ship(CruiseShipClass c) => Fleet[Math.Max(0, Math.Min(Fleet.Length - 1, (int)c))];

        /// <summary>The ship's id of call <paramref name="k"/> of <paramref name="day"/> in the berth bookings and on the water.</summary>
        public static long Vessel(int day, int k) => (1L << 62) | ((long)(uint)day << 8) | (uint)(k & 0xFF);

        /// <summary>Ships a day that would call, thousandths, before the season: <see cref="BaseCallsPermille"/> plus <see cref="CallsPerDrawPermille"/> of the attractions' draw.</summary>
        public static long CallsPermille(int attractionPermille) =>
            BaseCallsPermille + (long)Math.Max(0, attractionPermille) * CallsPerDrawPermille / 1000;

        /// <summary>
        /// The cruise season on <paramref name="day"/>, thousandths of an average
        /// day's ships: the climate's swing in full (<see cref="TourismSeason.ClimatePermille"/>
        /// as for a city of beaches), between <see cref="MinSeasonPermille"/> and <see cref="MaxSeasonPermille"/>.
        /// </summary>
        public static int SeasonPermille(int day, Climate climate, bool southern) =>
            Math.Max(MinSeasonPermille, Math.Min(MaxSeasonPermille, TourismSeason.ClimatePermille(day, climate, southern, 1000)));

        /// <summary>
        /// The ships that call on <paramref name="day"/> into <paramref name="into"/>:
        /// the day's number from <see cref="CallsPermille"/> times
        /// <paramref name="seasonPermille"/> (the fraction one more with that
        /// chance), each drawn from the <see cref="Fleet"/> by its share; one
        /// that gets no berth from <paramref name="berths"/>, or (when
        /// <paramref name="canReach"/> is given) no way in to it, is turned away.
        /// <paramref name="weatherPercent"/>: the share of open-air outings the
        /// weather lets go ahead, which also keeps some passengers aboard.
        /// </summary>
        public static void Draw(int day, uint seed, ICruiseBerths berths, int attractionPermille, int seasonPermille, int weatherPercent, CruiseDay into,
            Func<CruiseShip, CruiseBerthing, bool> canReach = null)
        {
            if (into == null) throw new ArgumentNullException(nameof(into));
            if (berths == null || seasonPermille <= 0) return;
            long expected = CallsPermille(attractionPermille) * seasonPermille / 1000;
            ulong draw = OutsideVisitors.Draw(seed, day, 0, Salt);
            long ships = expected / 1000;
            if ((long)(draw % 1000) < expected % 1000) ships++;
            ships = Math.Min(ships, MaxCallsPerDay);
            weatherPercent = Math.Max(0, Math.Min(100, weatherPercent));
            long dayStart = (long)day * Calendar.GameCalendar.MsPerDay;

            int shares = 0;
            foreach (CruiseShip s in Fleet) shares += s.SharePermille;
            for (int k = 0; k < ships; k++)
            {
                ulong d = OutsideVisitors.Draw(seed, day, (ulong)(k + 1), Salt);
                int at = (int)(d % (ulong)shares);
                int cls = 0;
                while (cls < Fleet.Length - 1 && (at -= Fleet[cls].SharePermille) >= 0) cls++;
                CruiseShip ship = Fleet[cls];

                int arrive = 7 * 60 + (int)((d >> 32) % 91);
                int allAboard = Math.Min(19 * 60, arrive + ship.HoursAlongside * 60 - SailAfterAllAboardMinutes);
                long vessel = Vessel(day, k);
                long arriveMs = dayStart + arrive * Calendar.GameCalendar.MsPerMinute;
                long sailMs = dayStart + (allAboard + SailAfterAllAboardMinutes) * Calendar.GameCalendar.MsPerMinute;
                if (!berths.TryBerth(ship, vessel, arriveMs, sailMs, out CruiseBerthing b) || (canReach != null && !canReach(ship, b)))
                {
                    into.TurnedAway++;
                    continue;
                }

                int aboard = (int)((long)ship.Passengers * (900 + (int)((d >> 16) % 151)) / 1000);
                // Seven to eight in ten go ashore in fine weather, fewer in the rain.
                int ashorePercent = 70 + (int)((d >> 24) % 16);
                int ashore = (int)((long)aboard * ashorePercent * (50 + weatherPercent / 2) / 10_000);
                into.Calls.Add(new CruiseCall
                {
                    Vessel = vessel, TerminalId = b.TerminalId, Berth = b.Berth, Ship = ship.Class, Passengers = aboard, Ashore = ashore,
                    ArriveMinute = arrive, AllAboardMinute = allAboard, FeeCents = aboard * b.FeeCentsPerPassenger, Position = b.Position, ShipAt = b.ShipAt,
                });
            }
        }

        /// <summary>
        /// The parties ashore of call <paramref name="callIndex"/> (its place in
        /// the day's calls) as tourist parties for <see cref="Tourism.PlanDays"/>:
        /// one to <see cref="MaxPartyGuests"/> passengers each (mostly couples),
        /// off the ship 30 to 90 minutes after it is alongside, back aboard by
        /// all aboard. Their party ids are <see cref="PartyId"/>s, their person
        /// ids <see cref="OutsideVisitors.CruiseId"/>s.
        /// </summary>
        public static void Parties(int day, uint seed, int callIndex, in CruiseCall call, List<TouristParty> into)
        {
            int left = Math.Max(0, call.Ashore);
            int n = 0;
            while (left > 0 && n < MaxPartiesPerCall)
            {
                long id = PartyId(callIndex, n);
                ulong d = OutsideVisitors.Draw(seed, day, OutsideVisitors.CruiseId(day, id), Salt);
                int g = (int)(d % 100);
                int guests = Math.Min(left, g < 15 ? 1 : g < 75 ? 2 : g < 88 ? 3 : 4);
                left -= guests;
                into.Add(new TouristParty
                {
                    PartyId = id, HotelId = call.TerminalId, Hotel = call.Position, Guests = guests, Purpose = StayPurpose.Leisure,
                    Cruise = true, AshoreMinute = call.ArriveMinute + 30 + (int)((d >> 8) % 61), AllAboardMinute = call.AllAboardMinute,
                });
                n++;
            }
        }

        /// <summary>A cruise party's number: its call's place in the day and its own within the call.</summary>
        public static long PartyId(int callIndex, int party) => ((long)(callIndex & 0xFF) << 20) | (long)(party & (MaxPartiesPerCall - 1));
    }

    /// <summary>Cruise ships so far (issue #217), kept in the tourism log: totals and the last day's calls.</summary>
    public sealed class CruiseLog
    {
        public long Calls;
        public long Passengers;
        public long Ashore;
        public long TurnedAway;
        public long FeeCents;

        /// <summary>The last day's ships (the day of <see cref="TourismLog.LastDay"/>), and those turned away that day.</summary>
        public readonly List<CruiseCall> Today = new List<CruiseCall>();
        public int TodayTurnedAway;

        public void Add(CruiseDay day)
        {
            Today.Clear();
            TodayTurnedAway = 0;
            if (day == null) return;
            Today.AddRange(day.Calls);
            TodayTurnedAway = day.TurnedAway;
            Calls += day.Calls.Count;
            Passengers += day.Passengers;
            Ashore += day.Ashore;
            TurnedAway += day.TurnedAway;
            FeeCents += day.FeeCents;
        }

        public void Write(BinaryWriter o)
        {
            o.Write(Calls);
            o.Write(Passengers);
            o.Write(Ashore);
            o.Write(TurnedAway);
            o.Write(FeeCents);
            o.Write(TodayTurnedAway);
            o.Write(Today.Count);
            foreach (CruiseCall c in Today)
            {
                o.Write(c.Vessel);
                o.Write(c.TerminalId);
                o.Write(c.Berth);
                o.Write((byte)c.Ship);
                o.Write(c.Passengers);
                o.Write(c.Ashore);
                o.Write(c.ArriveMinute);
                o.Write(c.AllAboardMinute);
                o.Write(c.FeeCents);
                o.Write(c.Position.X);
                o.Write(c.Position.Z);
                o.Write(c.ShipAt.X);
                o.Write(c.ShipAt.Z);
            }
        }

        public void Read(BinaryReader i)
        {
            Calls = i.ReadInt64();
            Passengers = i.ReadInt64();
            Ashore = i.ReadInt64();
            TurnedAway = i.ReadInt64();
            FeeCents = i.ReadInt64();
            TodayTurnedAway = i.ReadInt32();
            int n = i.ReadInt32();
            if (n < 0 || n > 10_000) throw new InvalidDataException("cruise log: bad call count");
            Today.Clear();
            for (int k = 0; k < n; k++)
            {
                Today.Add(new CruiseCall
                {
                    Vessel = i.ReadInt64(),
                    TerminalId = i.ReadInt32(),
                    Berth = i.ReadInt32(),
                    Ship = (CruiseShipClass)i.ReadByte(),
                    Passengers = i.ReadInt32(),
                    Ashore = i.ReadInt32(),
                    ArriveMinute = i.ReadInt32(),
                    AllAboardMinute = i.ReadInt32(),
                    FeeCents = i.ReadInt64(),
                    Position = new MapPoint(i.ReadInt32(), i.ReadInt32()),
                    ShipAt = new MapPoint(i.ReadInt32(), i.ReadInt32()),
                });
            }
        }
    }
}
