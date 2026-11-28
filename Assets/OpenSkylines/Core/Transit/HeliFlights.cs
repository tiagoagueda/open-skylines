using System;
using System.Collections.Generic;

namespace OpenSkylines.Core.Transit
{
    /// <summary>One shuttle helicopter in the air: how far along its flight (0 at the pad it left, 1 at the one it lands on), which way, and how high above the line between the pads, metres.</summary>
    public struct HeliInAir
    {
        public double Share;
        public bool Outbound;
        public float Lift;

        /// <summary>The flight's departure, minutes after midnight, as a stable key for the craft drawn.</summary>
        public int DepartureMinute;
    }

    /// <summary>
    /// Where a passenger helicopter line's craft are at a moment of the day
    /// (issue #425), for drawing them: a departure each way every
    /// <see cref="HelicopterServiceType.HeadwayMinutes"/> from the opening to
    /// the closing minute, each flight taking its
    /// <see cref="HelicopterServiceType.FlightMinutes"/>; a climb to
    /// <see cref="CruiseHeightM"/> over the first share of the flight, level,
    /// and a descent over the last. Pure and deterministic: it follows the
    /// timetable the line's day is counted from (<see cref="HeliShuttles.Day"/>),
    /// so nothing of it is saved.
    /// </summary>
    public static class HeliFlights
    {
        /// <summary>Height above the pads a shuttle cruises at, metres (a city helicopter route, 1 000 ft).</summary>
        public const float CruiseHeightM = 300f;

        /// <summary>The share of a flight spent climbing at its start, and descending at its end.</summary>
        public const double ClimbShare = 0.2;

        /// <summary>Adds to <paramref name="into"/> the line's flights in the air at <paramref name="minuteOfDay"/> (fractional), both ways; a flight takes <paramref name="extraMinutes"/> longer on a route flown high over the dense town (#425).</summary>
        public static void InAir(HelicopterServiceType type, double km, double minuteOfDay, List<HeliInAir> into, float extraMinutes = 0f)
        {
            if (type == null || into == null || type.Charter || type.HeadwayMinutes <= 0 || type.CloseMinute <= type.OpenMinute) return;
            double flight = Math.Max(1.0, type.FlightMinutes(km) + Math.Max(0f, extraMinutes));
            int departures = type.DeparturesPerDay;
            for (int k = 0; k < departures; k++)
            {
                int departs = type.OpenMinute + k * type.HeadwayMinutes;
                double since = minuteOfDay - departs;
                if (since < 0 || since >= flight) continue;
                double share = since / flight;
                foreach (bool outbound in new[] { true, false })
                {
                    into.Add(new HeliInAir { Share = share, Outbound = outbound, Lift = Lift(share), DepartureMinute = departs });
                }
            }
        }

        /// <summary>Height above the pads' line at a share of the flight: up over the climb, level, down over the descent.</summary>
        public static float Lift(double share)
        {
            share = Math.Max(0.0, Math.Min(1.0, share));
            double up = share < ClimbShare ? share / ClimbShare : share > 1.0 - ClimbShare ? (1.0 - share) / ClimbShare : 1.0;
            // Eased, so it lifts off and touches down gently.
            double eased = up * up * (3.0 - 2.0 * up);
            return (float)(CruiseHeightM * eased);
        }
    }
}
