using System;

namespace OpenSkylines.Core.Transit
{
    /// <summary>
    /// What an electric line vehicle needs from the street: track of its gauge
    /// (trams), overhead wire, or enough battery to bridge the gaps between
    /// wires (trolleybuses), slopes it can climb, and the power its line draws
    /// from the electricity network. Pure rules; the bus service applies them
    /// to the lanes of the traffic network (see docs/TRANSIT.md, "Trams and
    /// trolleybuses").
    /// </summary>
    public static class Traction
    {
        /// <summary>Track gauge when a road does not say, millimetres: standard gauge.</summary>
        public const int StandardGaugeMm = 1435;

        /// <summary>
        /// Battery range a trolleybus gets back per metre it runs under the wire,
        /// in basis points (5 000 = half a metre per metre). In-motion charging
        /// fills the battery while the poles are up, slower than the bus spends
        /// it off the wire; a full charge at the depot.
        /// </summary>
        public const int RechargeBpPerWiredMetre = 5_000;

        /// <summary>Average speed of a line vehicle in service, stops and lights included, km/h: sets the power a line draws.</summary>
        public const int ServiceSpeedKmh = 18;

        /// <summary>The track gauge of a road: its own, or standard gauge when it has none set.</summary>
        public static int TrackGauge(int roadGaugeMm) => roadGaugeMm > 0 ? roadGaugeMm : StandardGaugeMm;

        /// <summary>Whether a rail vehicle of <paramref name="vehicleGaugeMm"/> runs on track of <paramref name="trackGaugeMm"/> (0: standard).</summary>
        public static bool GaugeFits(int vehicleGaugeMm, int trackGaugeMm) =>
            TrackGauge(vehicleGaugeMm) == TrackGauge(trackGaugeMm);

        /// <summary>Whether a vehicle climbs a slope of <paramref name="gradePermille"/> (rise per thousand, either way).</summary>
        public static bool Climbs(TransitVehicleType type, int gradePermille)
        {
            if (type == null || type.MaxGradientPermille <= 0)
            {
                return true;
            }

            return Math.Abs(gradePermille) <= type.MaxGradientPermille;
        }

        /// <summary>
        /// The power a line's vehicles draw while they run, watts: energy per
        /// kilometre on the wire times the service speed, for each vehicle out.
        /// Zero for vehicles that do not draw from wires.
        /// </summary>
        public static long LineWatts(TransitVehicleType type, int vehiclesOut)
        {
            if (type == null || !type.UsesWire || vehiclesOut <= 0)
            {
                return 0;
            }

            // Wh per km times km per h is W.
            return type.WireWhPerKm * ServiceSpeedKmh * vehiclesOut;
        }

        /// <summary>Share of its top speed a guideway train averages between stations, percent.</summary>
        public const int GuidewayCruisePercent = 60;

        /// <summary>
        /// What a maglev or vacuum-tube line draws from the city's grid while
        /// its trains run (issue #420): the guideway's linear motors, fed by
        /// substations along it, push each train at its cruising speed (60 %
        /// of its top speed between stops), so energy per km times that. A
        /// Transrapid-style train of 30 kWh/km at 430 km/h draws some 8 MW.
        /// Zero for trains whose track does not drive them.
        /// </summary>
        public static long GuidewayWatts(TransitVehicleType type, int vehiclesOut)
        {
            if (type == null || vehiclesOut <= 0 || !(TrainRoutes.KindOf(type.Mode) is Rail.RailKind kind) || !Rail.RailRules.Current.PoweredGuideway(kind))
            {
                return 0;
            }

            long kmh = (long)Math.Round(type.MaxSpeedKmh * GuidewayCruisePercent / 100.0);
            return type.WireWhPerKm * kmh * vehiclesOut;
        }
    }

    /// <summary>
    /// A trolleybus's traction battery, in metres of range: it charges under
    /// the wire and runs down off it. A trolleybus without one (range 0) cannot
    /// leave the wires at all.
    /// </summary>
    public struct TrolleyBattery
    {
        /// <summary>Full range, metres.</summary>
        public int RangeMetres;

        /// <summary>Range left, metres.</summary>
        public int ChargeMetres;

        public static TrolleyBattery Full(TransitVehicleType type)
        {
            int range = type?.BatteryRangeMetres ?? 0;
            return new TrolleyBattery { RangeMetres = range, ChargeMetres = range };
        }

        public bool HasBattery => RangeMetres > 0;

        /// <summary>
        /// Runs a stretch: under the wire it charges (<see cref="Traction.RechargeBpPerWiredMetre"/>),
        /// off it it spends a metre a metre. False when the battery ran out on
        /// the way (the charge is then 0).
        /// </summary>
        public bool Run(int metres, bool wired)
        {
            if (metres <= 0)
            {
                return true;
            }

            if (wired)
            {
                long gain = (long)metres * Traction.RechargeBpPerWiredMetre / 10_000;
                ChargeMetres = (int)Math.Min(RangeMetres, ChargeMetres + gain);
                return true;
            }

            if (metres > ChargeMetres)
            {
                ChargeMetres = 0;
                return false;
            }

            ChargeMetres -= metres;
            return true;
        }

        /// <summary>
        /// Whether a route made of stretches (metres, under wire or not) can be
        /// driven from this charge, without changing it.
        /// </summary>
        public readonly bool CanRun(System.Collections.Generic.IEnumerable<(int metres, bool wired)> stretches)
        {
            TrolleyBattery copy = this;
            foreach ((int metres, bool wired) in stretches)
            {
                if (!copy.Run(metres, wired))
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>Back at the depot: charged full.</summary>
        public void Recharge() => ChargeMetres = RangeMetres;
    }
}
