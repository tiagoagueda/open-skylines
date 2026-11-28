using System;
using System.Collections.Generic;

namespace OpenSkylines.Core.Transit
{
    /// <summary>
    /// Supply and demand of one line, by hour of the calendar day, so peaks
    /// show. Counts are riders as simulated, one place each on the vehicle;
    /// <see cref="TransitStatsBook.TripsPerRider"/> turns them into real trips
    /// (see docs/TRANSIT.md on sampling). Kept for today and yesterday.
    /// </summary>
    public sealed class LineDayStats
    {
        public const int Hours = 24;

        public readonly int[] Departures = new int[Hours];
        public readonly int[] Boardings = new int[Hours];
        public readonly int[] Alightings = new int[Hours];

        /// <summary>People left behind at stops because the vehicle was full.</summary>
        public readonly int[] Denied = new int[Hours];

        /// <summary>Places offered and used over distance: place-km and passenger-km.</summary>
        public readonly double[] PlaceKm = new double[Hours];
        public readonly double[] PassengerKm = new double[Hours];

        /// <summary>Highest load seen leaving a stop, and the comfort capacity it was measured against.</summary>
        public readonly int[] MaxLoad = new int[Hours];

        /// <summary>Total seconds boarders waited, for the average.</summary>
        public readonly double[] WaitSeconds = new double[Hours];

        /// <summary>Calls where the vehicle left above comfort load.</summary>
        public readonly int[] CrowdedCalls = new int[Hours];
        public readonly int[] Calls = new int[Hours];

        public double VehicleKm;
        public double VehicleHours;
        public long FaresCents;

        public int TotalBoardings => Sum(Boardings);
        public int TotalDenied => Sum(Denied);

        /// <summary>Passenger-km over place-km, basis points: how full the line runs on average.</summary>
        public int LoadFactorBp => Ratio(Sum(PassengerKm), Sum(PlaceKm));

        public int LoadFactorBpAt(int hour) => Ratio(PassengerKm[hour], PlaceKm[hour]);

        /// <summary>Average wait of those who boarded, seconds.</summary>
        public double AverageWaitSeconds
        {
            get
            {
                int b = TotalBoardings;
                return b == 0 ? 0 : Sum(WaitSeconds) / b;
            }
        }

        /// <summary>The hour with the most boardings, or -1 on a day without riders.</summary>
        public int PeakHour
        {
            get
            {
                int best = -1, most = 0;
                for (int h = 0; h < Hours; h++)
                {
                    if (Boardings[h] > most)
                    {
                        most = Boardings[h];
                        best = h;
                    }
                }

                return best;
            }
        }

        static int Ratio(double a, double b) => b <= 0 ? 0 : (int)Math.Round(a * 10_000 / b);

        static int Sum(int[] a)
        {
            int s = 0;
            foreach (int x in a) s += x;
            return s;
        }

        static double Sum(double[] a)
        {
            double s = 0;
            foreach (double x in a) s += x;
            return s;
        }
    }

    /// <summary>How the day's trips were made: the demand side, all modes, real trips.</summary>
    public sealed class ModeSplit
    {
        public long Walk;
        public long Bike;
        public long Car;
        public long PublicTransport;

        /// <summary>Trips by taxi (issue #184).</summary>
        public long Taxi;

        /// <summary>Trips that chose a taxi but none came in time (they count under <see cref="Taxi"/> too).</summary>
        public long TaxiGaveUp;

        /// <summary>Trips on a shared bike or e-scooter (issue #175).</summary>
        public long SharedBike;

        /// <summary>Trips that drove or cycled to a station and rode on (issue #180), and their ways home fetching the vehicle.</summary>
        public long ParkAndRide;
        public long BikeAndRide;

        /// <summary>Trips in a car booked by app (ride-hailing or a robotaxi, #422, #423) and in a shared car (#424).</summary>
        public long RideHail;
        public long CarShare;

        /// <summary>Trips that wanted public transport but found no journey (no stop in reach, nothing connects).</summary>
        public long NoTransitJourney;

        /// <summary>Riders who gave up waiting.</summary>
        public long GaveUp;

        public long Total => Walk + Bike + Car + PublicTransport + Taxi + SharedBike + ParkAndRide + BikeAndRide + RideHail + CarShare;

        public void Add(TripMode mode, long weight)
        {
            switch (mode)
            {
                case TripMode.Walk: Walk += weight; break;
                case TripMode.Bike: Bike += weight; break;
                case TripMode.Car: Car += weight; break;
                case TripMode.Taxi: Taxi += weight; break;
                case TripMode.SharedBike: SharedBike += weight; break;
                case TripMode.ParkAndRide: ParkAndRide += weight; break;
                case TripMode.BikeAndRide: BikeAndRide += weight; break;
                case TripMode.RideHail: RideHail += weight; break;
                case TripMode.CarShare: CarShare += weight; break;
                default: PublicTransport += weight; break;
            }
        }

        /// <summary>Share of a mode, basis points.</summary>
        public int ShareBp(TripMode mode)
        {
            long total = Total;
            if (total == 0) return 0;
            long n = mode switch { TripMode.Walk => Walk, TripMode.Bike => Bike, TripMode.Car => Car, TripMode.Taxi => Taxi, TripMode.SharedBike => SharedBike, TripMode.ParkAndRide => ParkAndRide, TripMode.BikeAndRide => BikeAndRide, TripMode.RideHail => RideHail, TripMode.CarShare => CarShare, _ => PublicTransport };
            return (int)(n * 10_000 / total);
        }
    }

    /// <summary>
    /// The statistics of every line and of trip-making as a whole, for today
    /// and yesterday. The day turns over on the calendar clock.
    /// </summary>
    public sealed class TransitStatsBook
    {
        readonly SortedDictionary<int, LineDayStats> m_Today = new SortedDictionary<int, LineDayStats>();
        SortedDictionary<int, LineDayStats> m_Yesterday = new SortedDictionary<int, LineDayStats>();

        public int Day { get; private set; } = int.MinValue;

        /// <summary>Real trips each simulated rider stands for (see <see cref="TransitSampling"/>).</summary>
        public int TripsPerRider = 1;
        public ModeSplit Modes { get; private set; } = new ModeSplit();
        public ModeSplit ModesYesterday { get; private set; } = new ModeSplit();

        public IReadOnlyDictionary<int, LineDayStats> Today => m_Today;
        public IReadOnlyDictionary<int, LineDayStats> Yesterday => m_Yesterday;

        public LineDayStats Line(int line)
        {
            if (!m_Today.TryGetValue(line, out LineDayStats s))
            {
                m_Today[line] = s = new LineDayStats();
            }

            return s;
        }

        /// <summary>
        /// Starts a new day when the calendar has moved on. The first roll only
        /// sets the day: anything recorded before it (a fare charged before the
        /// first tick) belongs to that day and is kept.
        /// </summary>
        public void Roll(int day)
        {
            if (day == Day)
            {
                return;
            }

            if (Day == int.MinValue)
            {
                Day = day;
                return;
            }

            m_Yesterday = new SortedDictionary<int, LineDayStats>(m_Today);
            ModesYesterday = Modes;
            m_Today.Clear();
            Modes = new ModeSplit();
            Day = day;
        }

        /// <summary>Records a vehicle's call at a stop and its run to the next one.</summary>
        public void RecordCall(int line, int hour, in StopCall call, float waitSeconds, int comfortCapacity, int capacity, float metresToNext)
        {
            LineDayStats s = Line(line);
            hour = Math.Max(0, Math.Min(LineDayStats.Hours - 1, hour));
            s.Calls[hour]++;
            s.Boardings[hour] += call.Boarded;
            s.Alightings[hour] += call.Alighted;
            s.Denied[hour] += call.Denied;
            s.WaitSeconds[hour] += waitSeconds;
            s.MaxLoad[hour] = Math.Max(s.MaxLoad[hour], call.Load);
            if (call.Load > comfortCapacity)
            {
                s.CrowdedCalls[hour]++;
            }

            double km = metresToNext / 1000.0;
            s.PlaceKm[hour] += capacity * km;
            s.PassengerKm[hour] += call.Load * km;
        }

        // ---------------------------------------------------------------- saved games (#567)

        /// <summary>The layout of <see cref="Write"/>.</summary>
        public const byte SaveFormat = 1;

        /// <summary>Most lines a saved book may hold (a hostile save is refused, not believed).</summary>
        public const int MaxSavedLines = 100_000;

        /// <summary>Back to a book that has seen no day (a new game, a save without one).</summary>
        public void Clear()
        {
            m_Today.Clear();
            m_Yesterday = new SortedDictionary<int, LineDayStats>();
            Modes = new ModeSplit();
            ModesYesterday = new ModeSplit();
            Day = int.MinValue;
            TripsPerRider = 1;
        }

        /// <summary>
        /// Today's and yesterday's statistics (issue #567, saved with the transit runs): the
        /// format, the day, trips per rider, the two mode splits (a count, then that many
        /// figures, so splits that gain modes stay readable), then today's and yesterday's lines
        /// by number (number, then each hourly table and the day's totals).
        /// </summary>
        public void Write(System.IO.BinaryWriter w)
        {
            w.Write(SaveFormat);
            w.Write(Day);
            w.Write(TripsPerRider);
            WriteModes(w, Modes);
            WriteModes(w, ModesYesterday);
            WriteLines(w, m_Today);
            WriteLines(w, m_Yesterday);
        }

        /// <summary>Reads what <see cref="Write"/> wrote, in place of what the book held.</summary>
        public void Read(System.IO.BinaryReader r)
        {
            byte format = r.ReadByte();
            if (format != SaveFormat)
            {
                throw new System.IO.InvalidDataException($"Transit statistics of format {format}, newer than this game.");
            }

            Clear();
            Day = r.ReadInt32();
            TripsPerRider = Math.Max(1, r.ReadInt32());
            Modes = ReadModes(r);
            ModesYesterday = ReadModes(r);
            ReadLines(r, m_Today);
            ReadLines(r, m_Yesterday);
        }

        // The mode split's figures in their saved order; new ones go at the end.
        static long[] FiguresOf(ModeSplit m) => new[]
        {
            m.Walk, m.Bike, m.Car, m.PublicTransport, m.Taxi, m.TaxiGaveUp, m.SharedBike, m.ParkAndRide, m.BikeAndRide,
            m.NoTransitJourney, m.GaveUp, m.RideHail, m.CarShare,
        };

        static void WriteModes(System.IO.BinaryWriter w, ModeSplit m)
        {
            long[] f = FiguresOf(m);
            w.Write(f.Length);
            foreach (long x in f) w.Write(x);
        }

        static ModeSplit ReadModes(System.IO.BinaryReader r)
        {
            int n = r.ReadInt32();
            if (n < 0 || n > 1_000) throw new System.IO.InvalidDataException("Transit statistics with a broken mode split.");
            var f = new long[Math.Max(n, 13)];
            for (int i = 0; i < n; i++) f[i] = r.ReadInt64();
            return new ModeSplit
            {
                Walk = f[0], Bike = f[1], Car = f[2], PublicTransport = f[3], Taxi = f[4], TaxiGaveUp = f[5], SharedBike = f[6],
                ParkAndRide = f[7], BikeAndRide = f[8], NoTransitJourney = f[9], GaveUp = f[10], RideHail = f[11], CarShare = f[12],
            };
        }

        static void WriteLines(System.IO.BinaryWriter w, SortedDictionary<int, LineDayStats> lines)
        {
            w.Write(lines.Count);
            foreach (KeyValuePair<int, LineDayStats> kv in lines)
            {
                w.Write(kv.Key);
                LineDayStats s = kv.Value;
                foreach (int[] a in new[] { s.Departures, s.Boardings, s.Alightings, s.Denied, s.MaxLoad, s.CrowdedCalls, s.Calls })
                {
                    foreach (int x in a) w.Write(x);
                }

                foreach (double[] a in new[] { s.PlaceKm, s.PassengerKm, s.WaitSeconds })
                {
                    foreach (double x in a) w.Write(x);
                }

                w.Write(s.VehicleKm);
                w.Write(s.VehicleHours);
                w.Write(s.FaresCents);
            }
        }

        static void ReadLines(System.IO.BinaryReader r, SortedDictionary<int, LineDayStats> into)
        {
            int count = r.ReadInt32();
            if (count < 0 || count > MaxSavedLines) throw new System.IO.InvalidDataException("Transit statistics with too many lines.");
            for (int i = 0; i < count; i++)
            {
                int line = r.ReadInt32();
                var s = new LineDayStats();
                foreach (int[] a in new[] { s.Departures, s.Boardings, s.Alightings, s.Denied, s.MaxLoad, s.CrowdedCalls, s.Calls })
                {
                    for (int h = 0; h < a.Length; h++) a[h] = r.ReadInt32();
                }

                foreach (double[] a in new[] { s.PlaceKm, s.PassengerKm, s.WaitSeconds })
                {
                    for (int h = 0; h < a.Length; h++) a[h] = r.ReadDouble();
                }

                s.VehicleKm = r.ReadDouble();
                s.VehicleHours = r.ReadDouble();
                s.FaresCents = r.ReadInt64();
                into[line] = s;
            }
        }
    }
}
