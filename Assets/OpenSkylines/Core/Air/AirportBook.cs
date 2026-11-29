using System;
using System.Collections.Generic;
using System.IO;
using OpenSkylines.Core.Economy;

namespace OpenSkylines.Core.Air
{
    /// <summary>
    /// A built airport (issue #219): its number, type, runway and which side
    /// of it the terminal stands, what it cost and when it opened. Its layout
    /// (<see cref="Layout"/>) and capacity (<see cref="Capacity"/>) follow from
    /// these. Part of the save format (<see cref="AirportBook"/>).
    /// </summary>
    public sealed class Airport
    {
        /// <summary>From 1, never reused while the game goes on: how the airport is known (commands, other systems, its height limits).</summary>
        public int Number;

        /// <summary><see cref="AirportType.Id"/>.</summary>
        public string TypeId;

        public AirportRunway Runway;

        /// <summary>+1: the terminal to the right of the runway's heading; -1: to its left.</summary>
        public int Side = 1;

        /// <summary>What it cost to build, cents (0 when the scenario editor placed it).</summary>
        public long CostCents;

        /// <summary>The simulation tick it was ordered (placed).</summary>
        public ulong OpenedTick;

        /// <summary>
        /// The calendar day number it opens (issue #570, <see cref="AirportType.ConstructionDays"/>
        /// after it was ordered); <see cref="long.MinValue"/>: open from the start
        /// (the scenario editor's, and every airport of a save before construction times).
        /// </summary>
        public long OpensDay = long.MinValue;

        /// <summary>
        /// An airport still being built takes the new construction speed (#633)
        /// for the days left on day <paramref name="today"/> (rounded up).
        /// </summary>
        public void Reschedule(long today, Setup.ConstructionSpeed from, Setup.ConstructionSpeed to)
        {
            if (from == to || today == long.MinValue || IsOpenOn(today)) return;
            long left = OpensDay - today;
            int now = Setup.ConstructionSpeeds.Permille(from), then = Setup.ConstructionSpeeds.Permille(to);
            OpensDay = today + Math.Max(1L, (left * then + now - 1) / now);
        }

        /// <summary>Whether it is built on day <paramref name="day"/> (<see cref="AirportBook.Day"/>).</summary>
        public bool IsOpenOn(long day) => OpensDay == long.MinValue || (day != long.MinValue && day >= OpensDay);

        AirportLayout m_Layout;

        public AirportType Type => Airports.Type(TypeId);

        /// <summary>Where everything stands (worked out once; null for an unknown type).</summary>
        public AirportLayout Layout
        {
            get
            {
                if (m_Layout == null && Type != null) m_Layout = new AirportLayout(Type, Runway, Side);
                return m_Layout;
            }
        }

        /// <summary>What it handles, from its runway and the aerodrome's elevation.</summary>
        public AirportCapacity Capacity => Airports.Capacity(Type, (int)Math.Round(Runway.LengthM), Runway.Elevation);

        /// <summary>
        /// The airport as its flights see it (issue #220, <see cref="Airfield"/>):
        /// id its <see cref="Number"/>; its runway end A to end B; its stands,
        /// each where the nose stops at the stop bar, the nose towards the
        /// terminal; the parallel taxiway between the link taxiways (planes
        /// leave the runway's end across the link onto it); and the movements
        /// an hour its capacity allows. Heights are the aerodrome's elevation.
        /// </summary>
        public Airfield ToAirfield()
        {
            var f = new Airfield(Number);
            AirportLayout layout = Layout;
            if (layout == null) return f;
            f.Runways.Add(Runway.ToFlightRunway());
            double y = Runway.Elevation;
            foreach (AirportStand s in layout.Stands)
            {
                f.Stands.Add(new Stand(s.StopX, y, s.StopZ, s.NoseDeg * Math.PI / 180.0));
            }

            (float ax, float az) = layout.Point(layout.LinkAlongA, layout.TaxiwayAcross);
            (float bx, float bz) = layout.Point(layout.LinkAlongB, layout.TaxiwayAcross);
            f.Taxiway.Add(new FlightPoint(ax, y, az));
            f.Taxiway.Add(new FlightPoint(bx, y, bz));
            f.MovementsPerHour = Capacity.MovementsPerHour;
            return f;
        }

        /// <summary>The airport as the external connections see it (issue #223): its terminal, one runway, a day's passengers.</summary>
        public Economy.AirportSite ToSite()
        {
            AirportLayout layout = Layout;
            (float x, float z) = layout != null ? layout.Terminal : (Runway.CentreX, Runway.CentreZ);
            return new Economy.AirportSite
            {
                Position = new MapPoint((int)Math.Round(x), (int)Math.Round(z)),
                Runways = 1,
                LongestRunwayM = (int)Math.Round(Runway.LengthM),
                TerminalPassengersPerDay = Capacity.PassengersPerDay,
            };
        }
    }

    /// <summary>
    /// The city's airports, in number order, and the number the next one
    /// gets. <see cref="Revision"/> changes whenever one is built, removed
    /// or the book is read, so whatever follows them (the view, the flights,
    /// the height limits, the air routes) knows to look again. Plain C#;
    /// saved by <see cref="Write"/> and <see cref="Read"/>. It is where the
    /// flights find their airports (<see cref="IAirfieldSource"/>, issue
    /// #220); <see cref="GetSites"/> gives the air routes theirs (#223).
    /// </summary>
    public sealed class AirportBook : IAirfieldSource
    {
        /// <summary>
        /// Layout written by <see cref="Write"/>; <see cref="Read"/> reads it and every older one.
        /// 2: each airport's opening day (<see cref="Airport.OpensDay"/>, issue #570).
        /// </summary>
        public const int SaveVersion = 2;

        readonly List<Airport> m_Airports = new List<Airport>();

        /// <summary>The number the next airport gets.</summary>
        public int NextNumber { get; private set; } = 1;

        public uint Revision { get; private set; }

        /// <summary>
        /// Today's calendar day number, as the simulation last said
        /// (<see cref="Advance"/>); <see cref="long.MinValue"/> before. Airports
        /// still being built (<see cref="Airport.IsOpenOn"/>) have no flights,
        /// no air routes, no staff and no upkeep. Not saved.
        /// </summary>
        public long Day { get; private set; } = long.MinValue;

        public IReadOnlyList<Airport> All => m_Airports;

        /// <summary>The airports open today, by number.</summary>
        public IEnumerable<Airport> Open
        {
            get
            {
                foreach (Airport a in m_Airports)
                {
                    if (a.IsOpenOn(Day)) yield return a;
                }
            }
        }

        /// <summary>Moves to day <paramref name="day"/>; when an airport opens (or closes, going back) the <see cref="Revision"/> changes. True if one did.</summary>
        public bool Advance(long day)
        {
            if (day == Day) return false;
            bool changed = false;
            foreach (Airport a in m_Airports)
            {
                changed |= a.IsOpenOn(day) != a.IsOpenOn(Day);
            }

            Day = day;
            if (changed) Revision++;
            return changed;
        }

        public int Count => m_Airports.Count;

        public Airport Find(int number)
        {
            foreach (Airport a in m_Airports)
            {
                if (a.Number == number) return a;
            }

            return null;
        }

        /// <summary>The airport whose ground (<see cref="AirportLayout.Area"/>) holds a point, with <paramref name="margin"/> metres more, the nearest runway first (the lower number on a tie); null when none.</summary>
        public Airport FindAt(float x, float z, float margin = 0f)
        {
            Airport best = null;
            float bestDistance = float.MaxValue;
            foreach (Airport a in m_Airports)
            {
                AirportLayout layout = a.Layout;
                if (layout == null || !layout.Area.Contains(x, z, margin)) continue;
                float d = a.Runway.DistanceToCentreLine(x, z);
                if (best == null || d < bestDistance)
                {
                    best = a;
                    bestDistance = d;
                }
            }

            return best;
        }

        /// <summary>Adds an airport, giving it the next number (any number it had is replaced). Returns it.</summary>
        public Airport Add(Airport airport)
        {
            if (airport == null) throw new ArgumentNullException(nameof(airport));
            airport.Number = NextNumber++;
            m_Airports.Add(airport);
            Revision++;
            return airport;
        }

        /// <summary>Removes an airport by number; whether it was there.</summary>
        public bool Remove(int number)
        {
            int at = m_Airports.FindIndex(a => a.Number == number);
            if (at < 0) return false;
            m_Airports.RemoveAt(at);
            Revision++;
            return true;
        }

        /// <summary><see cref="Revision"/>, for <see cref="IAirfieldSource"/>.</summary>
        public int Version => unchecked((int)Revision);

        /// <summary>Every open airport as its flights see it (<see cref="Airport.ToAirfield"/>), by number.</summary>
        public void GetAirfields(List<Airfield> into)
        {
            foreach (Airport a in Open)
            {
                if (a.Type != null) into.Add(a.ToAirfield());
            }
        }

        /// <summary>Every open airport as the external connections see it (<see cref="Airport.ToSite"/>), by number.</summary>
        public void GetSites(List<Economy.AirportSite> into)
        {
            foreach (Airport a in Open)
            {
                if (a.Type != null) into.Add(a.ToSite());
            }
        }

        public void Clear()
        {
            m_Airports.Clear();
            NextNumber = 1;
            Revision++;
        }

        /// <summary>
        /// Writes the book: the next number and the count, then each airport
        /// in number order: number, type id, the runway's middle (x, z),
        /// heading, length, width and the heights of its ends, the side, the
        /// price, the tick it was ordered and (version 2) the day it opens.
        /// </summary>
        public void Write(BinaryWriter w)
        {
            w.Write(NextNumber);
            w.Write(m_Airports.Count);
            foreach (Airport a in m_Airports)
            {
                w.Write(a.Number);
                w.Write(a.TypeId ?? "");
                AirportRunway r = a.Runway;
                w.Write(r.CentreX);
                w.Write(r.CentreZ);
                w.Write(r.HeadingDeg);
                w.Write(r.LengthM);
                w.Write(r.WidthM);
                w.Write(r.ElevationA);
                w.Write(r.ElevationB);
                w.Write((sbyte)(a.Side < 0 ? -1 : 1));
                w.Write(a.CostCents);
                w.Write(a.OpenedTick);
                w.Write(a.OpensDay);
            }
        }

        /// <summary>Replaces the book with what <see cref="Write"/> wrote (layout <paramref name="version"/>).</summary>
        public void Read(BinaryReader r, int version)
        {
            m_Airports.Clear();
            NextNumber = Math.Max(1, r.ReadInt32());
            int count = r.ReadInt32();
            for (int i = 0; i < count; i++)
            {
                var a = new Airport { Number = r.ReadInt32(), TypeId = r.ReadString() };
                float cx = r.ReadSingle(), cz = r.ReadSingle(), heading = r.ReadSingle(), length = r.ReadSingle(), width = r.ReadSingle();
                float ea = r.ReadSingle(), eb = r.ReadSingle();
                a.Runway = new AirportRunway(cx, cz, heading, length, width, ea, eb);
                a.Side = r.ReadSByte() < 0 ? -1 : 1;
                a.CostCents = r.ReadInt64();
                a.OpenedTick = r.ReadUInt64();
                a.OpensDay = version >= 2 ? r.ReadInt64() : long.MinValue; // before #570 airports opened at once
                m_Airports.Add(a);
                NextNumber = Math.Max(NextNumber, a.Number + 1);
            }

            m_Airports.Sort((x, y) => x.Number.CompareTo(y.Number));
            Revision++;
        }
    }

    /// <summary>
    /// The city's airports in the budget (issue #570, docs/AVIATION.md
    /// "Money"): each open airport's staff as posts on the labour market
    /// (its type's <see cref="AirportType.Jobs"/>, by <see cref="Airports.StaffSkillsMilli"/>),
    /// and the landing fee and passenger charge each landing brings in, booked
    /// when it lands as <see cref="LandingLine"/> and <see cref="PassengerLine"/>.
    /// </summary>
    public static class AirportCharges
    {
        public const string LandingLine = "tariff:airport_landing";
        public const string PassengerLine = "tariff:airport_passengers";

        /// <summary>Airports' posts carry ids from here (plus the airport's number), above the service buildings'.</summary>
        public const int PostIdBase = 1 << 27;

        /// <summary>The post id of an airport.</summary>
        public static int PostId(int number) => PostIdBase + number;

        /// <summary>Books a landing's charges at the city's airport it landed at; nothing for an airfield that is none of the book's.</summary>
        public static void Book(AirportBook book, MunicipalBudget budget, Aircraft plane)
        {
            if (book == null || budget == null || plane?.Type == null || plane.AirfieldId <= 0 || plane.AirfieldId > int.MaxValue) return;
            Airport airport = book.Find((int)plane.AirfieldId);
            if (airport == null) return;
            int seats = Airports.AircraftOfLength(plane.Type.Length)?.Seats ?? 0;
            (long landing, long passengers) = Airports.LandingCharges(airport.Type, seats);
            budget.Receive(LandingLine, landing);
            budget.Receive(PassengerLine, passengers);
        }

        /// <summary>Every open airport's posts (<see cref="PostId"/>), at its terminal; none for one still being built.</summary>
        public static void AddPosts(AirportBook book, List<PublicPost> into)
        {
            if (book == null) return;
            foreach (Airport a in book.Open)
            {
                AirportType type = a.Type;
                if (type == null || type.Jobs <= 0) continue;
                into.Add(new PublicPost { Id = PostId(a.Number), Position = a.ToSite().Position, Posts = Split(type.Jobs, Airports.StaffSkillsMilli) });
            }
        }

        /// <summary>Splits <paramref name="jobs"/> by a skill mix in milli: the whole parts, then the largest remainders (the lower skill on a tie).</summary>
        public static int[] Split(int jobs, int[] mixMilli)
        {
            var posts = new int[GoodDef.SkillCount];
            if (jobs <= 0 || mixMilli == null) return posts;
            long total = 0;
            for (int s = 0; s < posts.Length && s < mixMilli.Length; s++) total += Math.Max(0, mixMilli[s]);
            if (total <= 0)
            {
                posts[0] = jobs;
                return posts;
            }

            var remainder = new long[posts.Length];
            int given = 0;
            for (int s = 0; s < posts.Length && s < mixMilli.Length; s++)
            {
                long exact = (long)jobs * Math.Max(0, mixMilli[s]);
                posts[s] = (int)(exact / total);
                remainder[s] = exact % total;
                given += posts[s];
            }

            for (int left = jobs - given; left > 0; left--)
            {
                int best = 0;
                for (int s = 1; s < posts.Length; s++)
                {
                    if (remainder[s] > remainder[best]) best = s;
                }

                posts[best]++;
                remainder[best] = -1;
            }

            return posts;
        }

        /// <summary>
        /// The airports' monthly cost, cents: each open airport's upkeep
        /// (<see cref="Airports.UpkeepCentsPerYear"/>) and the wages of the
        /// staff it employs (<paramref name="wages"/>, by post id; null: none known).
        /// </summary>
        public static long MonthlyCents(AirportBook book, Func<int, long> wages)
        {
            long yearly = 0, monthlyWages = 0;
            if (book == null) return 0;
            foreach (Airport a in book.Open)
            {
                yearly += Airports.UpkeepCentsPerYear(a.Type, a.CostCents > 0 ? a.CostCents : Airports.BuildCostCents(a.Type, (int)a.Runway.LengthM));
                if (wages != null) monthlyWages += wages(PostId(a.Number));
            }

            return yearly / 12 + monthlyWages;
        }
    }
}
