using System;
using System.Collections.Generic;
using System.IO;
using OpenSquare.Core.Calendar;
using OpenSquare.Core.Localization;

namespace OpenSquare.Core.Transit
{
    /// <summary>What a helicopter shuttle line has done since it opened (saved).</summary>
    public sealed class HeliLineStats
    {
        public long Days;
        public long Flights;
        public long Passengers;
        public long AirportPassengers;
        public long FareCents;
        public long CostCents;
        public long Movements;

        /// <summary>Yesterday's day, for the line's panel.</summary>
        public HeliShuttleDay LastDay;
    }

    /// <summary>A helicopter shuttle line between two pads (issue #425). Read only outside <see cref="HeliLineSet"/>.</summary>
    public sealed class HeliLine
    {
        public int Number { get; internal set; }
        public string TypeId { get; internal set; }
        public long FromPad { get; internal set; }
        public long ToPad { get; internal set; }

        /// <summary>The name the player gave it (issues #721, #828), cleaned like a street's; empty for none.</summary>
        public string Name { get; internal set; } = string.Empty;

        /// <summary>Its colour, 0xRRGGBB; 0 for its number's.</summary>
        public int Colour { get; internal set; }

        public int ColourRgb => LineColours.Of(Colour, Number);

        /// <summary>Whether it flew on its last day (false: a pad or its type is gone, or its year has not come).</summary>
        public bool Flying { get; internal set; }

        public HeliLineStats Stats { get; internal set; } = new HeliLineStats();

        /// <summary>The way it flies (issue #425, <see cref="HeliCorridors.Plan"/>): round the dense town along a corridor, or high over it; null for straight (a save from before corridors).</summary>
        public HeliRoute Route { get; internal set; }

        /// <summary>The km a flight covers: along its route, else straight between the pads.</summary>
        public double FlightKm(in HeliPad from, in HeliPad to) => Route != null && Route.Ok ? Route.Km : HeliShuttles.Km(from, to);
    }

    /// <summary>
    /// The city's helicopter shuttle lines (issue #425; docs/TRANSIT.md
    /// "Passenger helicopters"): each between two passenger pads (a heliport,
    /// a building's rooftop helipad, the airport), flown on its type's
    /// timetable every calendar day by <see cref="HeliShuttles.Day"/>. The
    /// municipality runs them: the fares come in and the flight hours and the
    /// craft's lease go out. Lines whose pad went stay but do not fly. Pure,
    /// deterministic (lines by number, whole calendar days) and saved (<see cref="Write"/>).
    /// </summary>
    public sealed class HeliLineSet
    {
        /// <summary>Format of <see cref="Write"/>. 2: each line's route over the corridors (#425). 3: the corridors the player drew. 4: each line's name and colour (#828).</summary>
        public const int SaveVersion = 4;

        /// <summary>Changes whenever a line opens, closes, is renamed or recoloured, or the lines are cleared or read (the lines panel redraws on it; not saved).</summary>
        public uint Version { get; private set; }

        /// <summary>Names a line (cleaned like a street's; empty takes the name off). False when there is no such line.</summary>
        public bool SetName(int number, string name)
        {
            HeliLine line = Line(number);
            if (line == null) return false;
            line.Name = Roads.StreetNames.Clean(name);
            Version++;
            return true;
        }

        /// <summary>Sets a line's colour (0xRRGGBB; 0 for its number's). False when there is no such line.</summary>
        public bool SetColour(int number, int colour)
        {
            HeliLine line = Line(number);
            if (line == null) return false;
            line.Colour = colour & 0xFFFFFF;
            Version++;
            return true;
        }

        /// <summary>The flight corridors the player drew (#425), saved with the lines.</summary>
        public HeliCorridorSet Corridors { get; } = new HeliCorridorSet();

        /// <summary>Most lines a city runs (and a save may hold).</summary>
        public const int MaxLines = 64;

        /// <summary>Most days caught up in one update (a long pause, a jump in the calendar).</summary>
        public const int MaxDaysPerUpdate = 31;

        readonly SortedDictionary<int, HeliLine> m_Lines = new SortedDictionary<int, HeliLine>();
        int m_NextNumber = 1;
        long m_LastDay = long.MinValue;
        long m_PendingIncome;
        long m_PendingCost;

        public IEnumerable<HeliLine> Lines => m_Lines.Values;
        public int Count => m_Lines.Count;

        public HeliLine Line(int number) => m_Lines.TryGetValue(number, out HeliLine l) ? l : null;

        /// <summary>
        /// Opens a line; its number, or 0 with why not (untranslated, marked by the caller).
        /// <paramref name="route"/> is the way it would fly (<see cref="HeliCorridors.Plan"/>):
        /// refused when no corridor goes round the dense town and the rules forbid flying over it.
        /// </summary>
        public int Add(string typeId, in HeliPad from, in HeliPad to, HelicopterServiceType type, out string reason, HeliRoute route = null)
        {
            reason = m_Lines.Count >= MaxLines ? Translations.Mark("There are as many helicopter lines as a city can run.") : HeliShuttles.Refusal(from, to, type);
            if (reason == null && route != null && !route.Ok) reason = route.Refusal ?? Translations.Mark("No flight corridor goes round the dense town between these pads, and the rules forbid flying low over it.");
            if (reason == null && route != null && type != null && route.Km > type.RangeKm) reason = Translations.Mark("The pads are beyond the craft's range.");
            if (reason == null)
            {
                foreach (HeliLine l in m_Lines.Values)
                {
                    if (l.TypeId == typeId && ((l.FromPad == from.Id && l.ToPad == to.Id) || (l.FromPad == to.Id && l.ToPad == from.Id)))
                    {
                        reason = Translations.Mark("A shuttle of that kind already flies between these pads.");
                        break;
                    }
                }
            }

            if (reason != null) return 0;
            var line = new HeliLine { Number = m_NextNumber++, TypeId = typeId, FromPad = from.Id, ToPad = to.Id, Flying = true, Route = route };
            m_Lines[line.Number] = line;
            Version++;
            return line.Number;
        }

        public bool Remove(int number)
        {
            if (!m_Lines.Remove(number)) return false;
            Version++;
            return true;
        }

        /// <summary>
        /// Flies every calendar day begun since the last update (at most
        /// <see cref="MaxDaysPerUpdate"/>): each line whose pads (<paramref name="padOf"/>, null when
        /// gone) and type are there and whose year has come flies its day; the drive between
        /// its pads takes <paramref name="driveMinutes"/>. With <paramref name="routeOf"/>, each line's
        /// way over the town is planned again for the day (#425: the town grows under it), and a
        /// line whose way the rules now refuse does not fly.
        /// </summary>
        public void Update(long calendarMs, Func<long, HeliPad?> padOf, Func<HeliPad, HeliPad, float> driveMinutes, int residents, int airportPassengersPerDay,
            Func<string, HelicopterServiceType> typeOf, Func<HeliPad, HeliPad, HeliRoute> routeOf = null)
        {
            long day = GameCalendar.DayNumber(calendarMs);
            if (m_LastDay == long.MinValue || day < m_LastDay)
            {
                m_LastDay = day;
                return;
            }

            int days = (int)Math.Min(MaxDaysPerUpdate, day - m_LastDay);
            m_LastDay = day;
            if (days <= 0) return;
            int year = GameCalendar.YearOf(calendarMs);
            foreach (HeliLine l in m_Lines.Values)
            {
                HelicopterServiceType type = typeOf?.Invoke(l.TypeId);
                HeliPad? a = padOf?.Invoke(l.FromPad), b = padOf?.Invoke(l.ToPad);
                l.Flying = type != null && a.HasValue && b.HasValue && year >= type.AvailableYear;
                if (!l.Flying) continue;
                if (routeOf != null)
                {
                    l.Route = routeOf(a.Value, b.Value);
                    l.Flying = l.Route == null || (l.Route.Ok && l.Route.Km <= type.RangeKm);
                    if (!l.Flying) continue;
                }

                float drive = driveMinutes?.Invoke(a.Value, b.Value) ?? (float)(HeliShuttles.Km(a.Value, b.Value) * 1.3 / 30.0 * 60.0);
                HeliShuttleDay d = HeliShuttles.Day(type, a.Value, b.Value, drive, residents, airportPassengersPerDay, l.Route);
                l.Stats.LastDay = d;
                l.Stats.Days += days;
                l.Stats.Flights += (long)d.Departures * days;
                l.Stats.Passengers += (long)d.Passengers * days;
                l.Stats.AirportPassengers += (long)d.AirportPassengers * days;
                l.Stats.FareCents += d.FareCents * days;
                l.Stats.CostCents += d.CostCents * days;
                l.Stats.Movements += (long)d.Movements * days;
                m_PendingIncome += d.FareCents * days;
                m_PendingCost += d.CostCents * days;
            }
        }

        /// <summary>Noise movements (take-offs and landings) a day at a pad, by the lines flying from it on their last day.</summary>
        public int MovementsAt(long pad)
        {
            int n = 0;
            foreach (HeliLine l in m_Lines.Values)
            {
                if (l.Flying && (l.FromPad == pad || l.ToPad == pad)) n += l.Stats.LastDay.Movements / 2;
            }

            return n;
        }

        /// <summary>The fares that came in and the costs paid since the last call.</summary>
        public void TakeMoney(out long incomeCents, out long costCents)
        {
            incomeCents = m_PendingIncome;
            costCents = m_PendingCost;
            m_PendingIncome = 0;
            m_PendingCost = 0;
        }

        public void Clear()
        {
            m_Lines.Clear();
            Version++;
            m_NextNumber = 1;
            m_LastDay = long.MinValue;
            m_PendingIncome = 0;
            m_PendingCost = 0;
            Corridors.Clear();
        }

        public void Write(BinaryWriter w)
        {
            w.Write(m_NextNumber);
            w.Write(m_LastDay);
            w.Write(m_PendingIncome);
            w.Write(m_PendingCost);
            w.Write(m_Lines.Count);
            foreach (HeliLine l in m_Lines.Values)
            {
                w.Write(l.Number);
                w.Write(l.TypeId);
                w.Write(l.FromPad);
                w.Write(l.ToPad);
                w.Write(l.Flying);
                HeliLineStats s = l.Stats;
                w.Write(s.Days);
                w.Write(s.Flights);
                w.Write(s.Passengers);
                w.Write(s.AirportPassengers);
                w.Write(s.FareCents);
                w.Write(s.CostCents);
                w.Write(s.Movements);
                HeliShuttleDay d = s.LastDay;
                w.Write(d.Departures);
                w.Write(d.Passengers);
                w.Write(d.FareCents);
                w.Write(d.CostCents);
                w.Write(d.FlightHours);
                w.Write(d.Movements);
                w.Write(d.AirportPassengers);
                // 2: the route (#425).
                w.Write(l.Route != null);
                l.Route?.Write(w);
                // 4: its name and colour (#828).
                w.Write(l.Name ?? string.Empty);
                w.Write(l.Colour);
            }

            // 3: the corridors the player drew.
            Corridors.Write(w);
        }

        public void Read(BinaryReader r, int version = SaveVersion)
        {
            if (version < 1 || version > SaveVersion) throw new InvalidDataException($"Helicopter lines format {version} is not supported.");
            Clear();
            m_NextNumber = r.ReadInt32();
            m_LastDay = r.ReadInt64();
            m_PendingIncome = r.ReadInt64();
            m_PendingCost = r.ReadInt64();
            int n = r.ReadInt32();
            if (n < 0 || n > MaxLines) throw new InvalidDataException($"Helicopter lines: {n} lines is not a count a save holds.");
            for (int i = 0; i < n; i++)
            {
                var l = new HeliLine { Number = r.ReadInt32(), TypeId = r.ReadString(), FromPad = r.ReadInt64(), ToPad = r.ReadInt64(), Flying = r.ReadBoolean() };
                l.Stats = new HeliLineStats
                {
                    Days = r.ReadInt64(), Flights = r.ReadInt64(), Passengers = r.ReadInt64(), AirportPassengers = r.ReadInt64(),
                    FareCents = r.ReadInt64(), CostCents = r.ReadInt64(), Movements = r.ReadInt64(),
                    LastDay = new HeliShuttleDay
                    {
                        Departures = r.ReadInt32(), Passengers = r.ReadInt32(), FareCents = r.ReadInt64(), CostCents = r.ReadInt64(),
                        FlightHours = r.ReadSingle(), Movements = r.ReadInt32(), AirportPassengers = r.ReadInt32(),
                    },
                };
                if (version >= 2 && r.ReadBoolean()) l.Route = HeliRoute.Read(r);
                if (version >= 4)
                {
                    l.Name = Roads.StreetNames.Clean(r.ReadString());
                    l.Colour = r.ReadInt32() & 0xFFFFFF;
                }

                m_Lines[l.Number] = l;
            }

            if (version >= 3) Corridors.Read(r);
        }
    }

    /// <summary>
    /// A passenger helicopter service (issue #425), as content: the
    /// <c>helicopters</c> catalogue of the transport types (core.transport's
    /// transport/helicopters.toml; docs/TRANSIT.md "Passenger helicopters").
    /// Scheduled shuttles between pads in town and the airport, and electric
    /// air taxis (eVTOL) from their year. The craft, its seats and speed, the
    /// timetable, the fare, and what a flight hour costs.
    /// </summary>
    public sealed class HelicopterServiceType
    {
        public string Id;

        /// <summary>English, translated when shown.</summary>
        public string Name;

        /// <summary>The first year it can be built, or 0 for any (the HUD greys the tool before it; see <see cref="Transport.TransportEra"/>).</summary>
        public int FirstYear;

        /// <summary>The group its tool is listed in (issue #610); left out, its kind's.</summary>
        public Transport.TransportGroup Group;

        /// <summary>The craft's model (full asset id).</summary>
        public string VehicleAsset;

        public int Seats;

        /// <summary>Cruising speed, m/s (a light twin about 70, an eVTOL about 50).</summary>
        public float CruiseSpeedMs;

        /// <summary>Whether it is an electric air taxi (vertical take-off, battery): quieter, no exhaust, a shorter range.</summary>
        public bool Evtol;

        /// <summary>Furthest a flight goes, km (an eVTOL's battery).</summary>
        public float RangeKm = 600f;

        /// <summary>First calendar year it flies.</summary>
        public int AvailableYear = 1960;

        /// <summary>The fare: on boarding and per km of the flight, cents.</summary>
        public long FlagFallCents;
        public long PerKmCents;

        /// <summary>Minutes between departures each way, from <see cref="OpenMinute"/> to <see cref="CloseMinute"/> (minutes after midnight).</summary>
        public int HeadwayMinutes = 60;
        public int OpenMinute = 7 * 60;
        public int CloseMinute = 21 * 60;

        /// <summary>A flight hour's cost (fuel or charge, crew, maintenance), cents, and a craft's cost a year whether it flies or not (lease, insurance), cents.</summary>
        public long CostPerFlightHourCents;
        public long CostPerYearCents;

        /// <summary>Minutes on the ground at each end (boarding, refuelling or charging).</summary>
        public int TurnaroundMinutes = 15;

        /// <summary>Noise at a take-off and landing, dB(A) at 150 m, for the noise layer.</summary>
        public float NoiseDb = 85f;

        /// <summary>A charter (issue #425): flies on demand, a craftload at a time, rather than to the timetable; the timetable's hours and headway are the most it flies.</summary>
        public bool Charter;

        /// <summary>Departures each way a day.</summary>
        public int DeparturesPerDay => HeadwayMinutes <= 0 || CloseMinute <= OpenMinute ? 0 : (CloseMinute - OpenMinute) / HeadwayMinutes + 1;

        /// <summary>Minutes of a flight of <paramref name="km"/>: climb and descent (two minutes each) and the cruise.</summary>
        public float FlightMinutes(double km) => 4f + (float)(Math.Max(0, km) * 1000.0 / Math.Max(1f, CruiseSpeedMs) / 60.0);

        public long FareCents(double km) => FlagFallCents + (long)Math.Round(PerKmCents * Math.Max(0, km));
    }

    /// <summary>A pad passenger helicopters use (issue #425): a heliport, a building's rooftop helipad, or the airport's.</summary>
    public struct HeliPad
    {
        public long Id;
        public float X;
        public float Z;

        /// <summary>The pad's height above the ground, metres (a rooftop's).</summary>
        public float HeightM;

        /// <summary>Whether it is the airport's: flights there connect with the external air link (planes beyond the map).</summary>
        public bool Airport;

        /// <summary>Whether passenger services may use it (not an air ambulance's pad only).</summary>
        public bool Passengers;
    }

    /// <summary>What a day of a helicopter shuttle carries and costs (<see cref="HeliShuttles.Day"/>).</summary>
    public struct HeliShuttleDay
    {
        public int Departures;
        public int Passengers;
        public long FareCents;
        public long CostCents;
        public float FlightHours;

        /// <summary>Take-offs and landings at each end: the noise events.</summary>
        public int Movements;

        /// <summary>Passengers to or from planes at the airport (the external air link).</summary>
        public int AirportPassengers;
    }

    /// <summary>
    /// Passenger helicopter shuttles (issue #425; docs/TRANSIT.md "Passenger
    /// helicopters"): a scheduled service between two pads. Planes bring
    /// passengers in and out of the map; helicopters only hop them about
    /// inside it, so a shuttle to the airport feeds its flights and nothing
    /// flies off the map on its own. Who flies is those for whom the time
    /// saved over driving is worth the fare: a premium value of time (the few
    /// who fly helicopters value an hour at about €200), on a share of the
    /// town's trips and of the airport's passengers. Pure and deterministic.
    /// </summary>
    public static class HeliShuttles
    {
        /// <summary>Shortest hop worth a helicopter, km.</summary>
        public const double MinKm = 3.0;

        /// <summary>What an hour is worth to those who might fly, cents.</summary>
        public const long PremiumCentsPerHour = 20_000;

        /// <summary>Trips a day between two places in town, per 1 000 residents, that could be made by air at all (business, the well-off), and the share of the airport's passengers who might.</summary>
        public const double TripsPer1000Residents = 0.4;
        public const int AirportShareBp = 30;

        /// <summary>Minutes to get to a pad, check in and board, and from the pad to the door: on top of the flight.</summary>
        public const float AccessMinutes = 15f;

        /// <summary>Why a shuttle may not fly between two pads, or null when it may. Marked for translation.</summary>
        public static string Refusal(in HeliPad from, in HeliPad to, HelicopterServiceType type)
        {
            if (type == null) return Translations.Mark("There is no such helicopter service.");
            if (!from.Passengers || !to.Passengers) return Translations.Mark("Passenger helicopters need pads open to passengers at both ends.");
            if (from.Id == to.Id) return Translations.Mark("A shuttle needs two pads.");
            double km = Km(from, to);
            if (km < MinKm) return Translations.Mark("The pads are too close for a helicopter shuttle.");
            if (km > type.RangeKm) return Translations.Mark("The pads are beyond the craft's range.");
            return null;
        }

        public static double Km(in HeliPad a, in HeliPad b)
        {
            double dx = a.X - b.X, dz = a.Z - b.Z;
            return Math.Sqrt(dx * dx + dz * dz) / 1000.0;
        }

        /// <summary>
        /// The share of those who might fly who do, basis points: the time saved over
        /// driving (<paramref name="driveMinutes"/>) at <see cref="PremiumCentsPerHour"/>
        /// against the fare, from none when the fare is worth more than the time saved
        /// to all when the time is worth twice the fare.
        /// </summary>
        public static int TakeUpBp(HelicopterServiceType type, double km, float driveMinutes, float extraFlightMinutes = 0f)
        {
            float saved = driveMinutes - (type.FlightMinutes(km) + Math.Max(0f, extraFlightMinutes) + AccessMinutes);
            if (saved <= 0f) return 0;
            double worth = saved / 60.0 * PremiumCentsPerHour;
            double fare = Math.Max(1, type.FareCents(km));
            double ratio = (worth - fare) / fare; // 0 at break-even, 1 when the time is worth twice the fare
            return (int)Math.Round(Math.Max(0, Math.Min(1, ratio)) * 10_000);
        }

        /// <summary>
        /// A day of the shuttle between <paramref name="from"/> and <paramref name="to"/>,
        /// driving taking <paramref name="driveMinutes"/>, in a town of
        /// <paramref name="residents"/> with <paramref name="airportPassengersPerDay"/>
        /// through its airport: departures each way by the timetable, the passengers
        /// who fly (spread evenly, at most the seats), fares, costs (flight hours and the
        /// craft's day of its yearly cost), and the noise movements. Along <paramref name="route"/>
        /// when given (#425): its length, and the longer climb of a route flown high over the dense
        /// town, are what the flight takes and what the fare is by.
        /// </summary>
        public static HeliShuttleDay Day(HelicopterServiceType type, in HeliPad from, in HeliPad to, float driveMinutes, int residents, int airportPassengersPerDay,
            HeliRoute route = null)
        {
            var d = new HeliShuttleDay();
            if (Refusal(from, to, type) != null || (route != null && !route.Ok)) return d;
            double km = route != null ? route.Km : Km(from, to);
            float extra = route?.ExtraMinutes ?? 0f;
            int departures = type.DeparturesPerDay * 2;
            double might = Math.Max(0, residents) / 1000.0 * TripsPer1000Residents;
            int airport = 0;
            if (from.Airport || to.Airport)
            {
                airport = (int)(Math.Max(0, airportPassengersPerDay) * (long)AirportShareBp / 10_000);
                might += airport;
            }

            int takeUp = TakeUpBp(type, km, driveMinutes, extra);
            long wanting = (long)Math.Round(might * takeUp / 10_000.0);
            if (type.Charter)
            {
                // On demand (#425): a charter flies only when booked, a craftload at a time, up to what the timetable's hours allow.
                long wantedFlights = (wanting + Math.Max(1, type.Seats) - 1) / Math.Max(1, type.Seats);
                departures = (int)Math.Min(departures, wantedFlights);
            }

            long seats = (long)departures * Math.Max(0, type.Seats);
            d.Departures = departures;
            d.Passengers = (int)Math.Min(seats, wanting);
            d.AirportPassengers = might > 0 ? (int)Math.Round(d.Passengers * (airport / might)) : 0;
            d.FareCents = d.Passengers * type.FareCents(km);
            d.FlightHours = departures * (type.FlightMinutes(km) + extra) / 60f;
            d.CostCents = (long)Math.Round(d.FlightHours * type.CostPerFlightHourCents) + type.CostPerYearCents / 365;
            d.Movements = departures * 2;
            return d;
        }

        /// <summary>Seconds a take-off or landing is heard at its loudest, for the day's mean.</summary>
        public const float MovementSeconds = 60f;

        /// <summary>
        /// The noise of a pad's take-offs and landings for the noise layer (issue #425):
        /// the craft's sound power (its <see cref="HelicopterServiceType.NoiseDb"/> at
        /// 150 m, spread over a sphere) for <see cref="MovementSeconds"/> a movement,
        /// as the day's mean, from a short line source 10 m over the pad.
        /// </summary>
        public static Traffic.NoiseLine PadNoise(float x, float groundY, float z, int movementsPerDay, float noiseDbAt150)
        {
            const float length = 10f;
            double power = noiseDbAt150 + 10.0 * Math.Log10(4.0 * Math.PI * 150.0 * 150.0);
            double mean = power + 10.0 * Math.Log10(Math.Max(1, movementsPerDay) * MovementSeconds / 86_400.0);
            float y = groundY + 10f;
            return new Traffic.NoiseLine(x - length / 2, y, z, x + length / 2, y, z, (float)(mean - 10.0 * Math.Log10(length)));
        }

        /// <summary>
        /// The obstacle surfaces round a helipad (issue #425), for the height limits
        /// (<c>HeightLimitSet</c>, <c>AerodromeClass.Heliport</c>): the pad, and the
        /// approach rising one in eight out to 1 km either way along its heading.
        /// The pad's two "runway" ends a metre either side of its middle along the heading.
        /// </summary>
        public static (float x0, float z0, float x1, float z1) PadLine(float x, float z, float headingDegrees)
        {
            double yaw = headingDegrees * Math.PI / 180.0;
            float fx = (float)Math.Sin(yaw), fz = (float)Math.Cos(yaw);
            return (x - fx, z - fz, x + fx, z + fz);
        }
    }
}
