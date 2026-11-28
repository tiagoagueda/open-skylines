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

        /// <summary>The simulation tick it opened.</summary>
        public ulong OpenedTick;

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
        public AirportSite ToSite()
        {
            AirportLayout layout = Layout;
            (float x, float z) = layout != null ? layout.Terminal : (Runway.CentreX, Runway.CentreZ);
            return new AirportSite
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
        /// <summary>Layout written by <see cref="Write"/>; <see cref="Read"/> reads it and every older one.</summary>
        public const int SaveVersion = 1;

        readonly List<Airport> m_Airports = new List<Airport>();

        /// <summary>The number the next airport gets.</summary>
        public int NextNumber { get; private set; } = 1;

        public uint Revision { get; private set; }

        public IReadOnlyList<Airport> All => m_Airports;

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

        /// <summary>Every airport as its flights see it (<see cref="Airport.ToAirfield"/>), by number.</summary>
        public void GetAirfields(List<Airfield> into)
        {
            foreach (Airport a in m_Airports)
            {
                if (a.Type != null) into.Add(a.ToAirfield());
            }
        }

        /// <summary>Every airport as the external connections see it (<see cref="Airport.ToSite"/>), by number.</summary>
        public void GetSites(List<AirportSite> into)
        {
            foreach (Airport a in m_Airports)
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
        /// price and the tick it opened.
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
                m_Airports.Add(a);
                NextNumber = Math.Max(NextNumber, a.Number + 1);
            }

            m_Airports.Sort((x, y) => x.Number.CompareTo(y.Number));
            Revision++;
        }
    }
}
