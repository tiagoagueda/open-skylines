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

        /// <summary>Trips that wanted public transport but found no journey (no stop in reach, nothing connects).</summary>
        public long NoTransitJourney;

        /// <summary>Riders who gave up waiting.</summary>
        public long GaveUp;

        public long Total => Walk + Bike + Car + PublicTransport + Taxi + SharedBike + ParkAndRide + BikeAndRide;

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
                default: PublicTransport += weight; break;
            }
        }

        /// <summary>Share of a mode, basis points.</summary>
        public int ShareBp(TripMode mode)
        {
            long total = Total;
            if (total == 0) return 0;
            long n = mode switch { TripMode.Walk => Walk, TripMode.Bike => Bike, TripMode.Car => Car, TripMode.Taxi => Taxi, TripMode.SharedBike => SharedBike, TripMode.ParkAndRide => ParkAndRide, TripMode.BikeAndRide => BikeAndRide, _ => PublicTransport };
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
    }
}
