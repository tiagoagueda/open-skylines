using System;
using System.Collections.Generic;

namespace OpenSquare.Core.Transit
{
    /// <summary>
    /// A line as the fleet planner sees it: how long one round is, how long
    /// vehicles spend driving it, and how many stops they call at. The same
    /// for every vehicle; what a vehicle changes is the dwell at each stop.
    /// </summary>
    public struct LineGeometry
    {
        public TransitMode Mode;

        /// <summary>Length of one round, km.</summary>
        public double RoundKm;

        /// <summary>Seconds of driving over one round, without stopping.</summary>
        public double DrivingSeconds;

        /// <summary>Stops called at over one round, and termini where vehicles rest.</summary>
        public int Calls;
        public int Termini;

        /// <summary>
        /// From a line's legs as a running service knows them: metres and
        /// expected seconds (dwell included) of each, and the dwell it planned
        /// per stop.
        /// </summary>
        public static LineGeometry FromLegs(TransitMode mode, IReadOnlyList<float> legMetres, IReadOnlyList<float> legSeconds, float plannedDwell, int termini)
        {
            double metres = 0, seconds = 0;
            for (int i = 0; i < legMetres.Count; i++)
            {
                metres += legMetres[i];
                seconds += Math.Max(0, legSeconds[i] - plannedDwell);
            }

            return new LineGeometry { Mode = mode, RoundKm = metres / 1000.0, DrivingSeconds = seconds, Calls = legMetres.Count, Termini = Math.Max(1, termini) };
        }

        /// <summary>From straight-line stop spacing (before any vehicle has run it): streets a quarter longer, at <paramref name="metresPerSecond"/>.</summary>
        public static LineGeometry FromStraightLine(TransitMode mode, double roundMetres, int calls, int termini, double metresPerSecond, double detour = 1.25)
        {
            double metres = roundMetres * detour;
            return new LineGeometry { Mode = mode, RoundKm = metres / 1000.0, DrivingSeconds = metres / Math.Max(0.1, metresPerSecond), Calls = calls, Termini = Math.Max(1, termini) };
        }
    }

    /// <summary>
    /// What running a line with one vehicle type takes and costs on its
    /// timetable: the fleet, the places it offers, the kilometres and hours,
    /// money and CO₂. The lines panel shows one per vehicle the line could
    /// choose, so a player sees what changing the vehicle means before doing it.
    /// </summary>
    public sealed class FleetEstimate
    {
        public TransitVehicleType Type;

        /// <summary>Seconds of one round with stops and rests.</summary>
        public double CycleSeconds;

        /// <summary>Vehicles in service at the busiest headway.</summary>
        public int PeakVehicles;

        /// <summary>Vehicles needed so none runs out of charge or fuel in a weekday, at <see cref="UsableRangeShare"/> of its range (0 when not limited).</summary>
        public int RangeVehicles;

        /// <summary>In service at once (the larger of the two), and with spares.</summary>
        public int Vehicles;
        public int Fleet;

        /// <summary>Comfortable places an hour past a stop in one direction at the busiest headway.</summary>
        public int PeakPlacesPerHour;

        /// <summary>A weekday's departures, vehicle-km and vehicle-hours.</summary>
        public int WeekdayDepartures;
        public double WeekdayVehicleKm;
        public double WeekdayVehicleHours;

        /// <summary>Running costs over a weekday (energy, maintenance, crew), cents.</summary>
        public long WeekdayRunningCents;

        /// <summary>Over a year: running costs on every kind of day, plus the fleet's fixed costs, cents.</summary>
        public long YearlyRunningCents;
        public long YearlyFixedCents;
        public long YearlyCents => YearlyRunningCents + YearlyFixedCents;

        /// <summary>What buying the fleet new costs, cents.</summary>
        public long FleetPurchaseCents;

        /// <summary>Exhaust CO₂ over a year, tonnes.</summary>
        public double YearlyCo2Tonnes;

        /// <summary>Cost per place-km offered over the year, cents (what a seat or standing place costs to run a kilometre).</summary>
        public double CentsPerPlaceKm;

        /// <summary>Share of a full charge or tank a vehicle may use in a day, leaving a reserve.</summary>
        public const double UsableRangeShare = 0.85;

        /// <summary>
        /// Days of each kind in a year (weekdays, Saturdays, and Sundays with
        /// the public holidays), from the holidays in force
        /// (<c>PublicHolidayCalendar.ServiceDaysPerYear</c>, issue #829).
        /// </summary>
        public static int[] DaysPerYear => Core.People.PublicHolidayCalendar.Current.ServiceDaysPerYear();

        public static FleetEstimate For(TransitVehicleType type, in LineGeometry line, Timetable timetable)
        {
            float dwell = DwellModel.PlannedSeconds(type);
            var plan = new ServicePlan(line.Mode, (float)(line.DrivingSeconds + line.Calls * dwell), line.Termini);
            var e = new FleetEstimate { Type = type, CycleSeconds = plan.CycleSeconds };
            int peak = timetable.PeakHeadwaySeconds;
            e.PeakVehicles = plan.VehiclesFor(peak);
            e.PeakPlacesPerHour = peak > 0 ? (int)(3600L * type.ComfortCapacity / peak) : 0;

            int[] daysPerYear = DaysPerYear;
            long yearlyRunning = 0;
            double yearlyKm = 0, placeKm = 0;
            for (int d = 0; d < 3; d++)
            {
                int departures = timetable.DepartureMinutes((ServiceDay)d).Count;
                double km = departures * line.RoundKm;
                double hours = departures * plan.CycleSeconds / 3600.0;
                long running = (long)Math.Round(type.CostPerKmCents * km + type.HourCostCents * hours);
                if (d == 0)
                {
                    e.WeekdayDepartures = departures;
                    e.WeekdayVehicleKm = km;
                    e.WeekdayVehicleHours = hours;
                    e.WeekdayRunningCents = running;
                }

                yearlyRunning += running * daysPerYear[d];
                yearlyKm += km * daysPerYear[d];
                placeKm += km * type.Capacity * daysPerYear[d];
            }

            if (type.RangeLimited && e.WeekdayVehicleKm > 0)
            {
                e.RangeVehicles = (int)Math.Ceiling(e.WeekdayVehicleKm / (type.RangeKm * UsableRangeShare) - 1e-6);
            }

            e.Vehicles = Math.Max(e.PeakVehicles, e.RangeVehicles);
            e.Fleet = e.Vehicles + ServicePlan.Spares(e.Vehicles);
            e.YearlyRunningCents = yearlyRunning;
            e.YearlyFixedCents = type.CostPerYearCents * e.Fleet;
            e.FleetPurchaseCents = type.PurchaseCents * e.Fleet;
            e.YearlyCo2Tonnes = yearlyKm * type.Co2GramsPerKm / 1_000_000.0;
            e.CentsPerPlaceKm = placeKm > 0 ? e.YearlyCents / placeKm : 0;
            return e;
        }

        /// <summary>One estimate for each vehicle a line of the mode may choose, in catalog order.</summary>
        public static List<FleetEstimate> Compare(in LineGeometry line, Timetable timetable) => Compare(line, timetable, TransitVehicleCatalog.ChoicesFor(line.Mode));

        /// <summary>One estimate for each of <paramref name="types"/>, in order (a bus depot's line may also run trolleybuses or coaches).</summary>
        public static List<FleetEstimate> Compare(in LineGeometry line, Timetable timetable, IEnumerable<TransitVehicleType> types)
        {
            var list = new List<FleetEstimate>();
            foreach (TransitVehicleType t in types)
            {
                list.Add(For(t, line, timetable));
            }

            return list;
        }
    }

    /// <summary>How a line did over a day, for the lines panel.</summary>
    public struct LineDayReport
    {
        public int Boardings;
        public int LeftBehind;

        /// <summary>Passenger-km over place-km, basis points.</summary>
        public int LoadFactorBp;

        public double AverageWaitSeconds;
        public int PeakHour;

        public long FaresCents;

        /// <summary>What the day cost the operator: running plus a day's share of the fleet's fixed costs, cents.</summary>
        public long CostCents;

        /// <summary>Fares over costs, basis points (10 000 pays its way); 0 with no costs.</summary>
        public int CostRecoveryBp => CostCents <= 0 ? 0 : (int)Math.Min(int.MaxValue, FaresCents * 10_000 / CostCents);

        public static LineDayReport Of(LineDayStats day, TransitVehicleType type, int fleet)
        {
            var r = new LineDayReport();
            if (day == null)
            {
                return r;
            }

            r.Boardings = day.TotalBoardings;
            r.LeftBehind = day.TotalDenied;
            r.LoadFactorBp = day.LoadFactorBp;
            r.AverageWaitSeconds = day.AverageWaitSeconds;
            r.PeakHour = day.PeakHour;
            r.FaresCents = day.FaresCents;
            if (type != null)
            {
                r.CostCents = (long)Math.Round(type.CostPerKmCents * day.VehicleKm + type.HourCostCents * day.VehicleHours)
                    + type.CostPerYearCents * fleet / 365;
            }

            return r;
        }
    }
}
