using System;
using System.Collections.Generic;
using System.Numerics;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Shipping;

namespace OpenSkylines.Core.Fishing
{
    /// <summary>Where a fishing boat is in its day (issue #218).</summary>
    public enum TripPhase : byte
    {
        /// <summary>Moored at the landing place: before it sails, after it is back, on days off and in gales.</summary>
        InPort = 0,

        /// <summary>Steaming out to its ground.</summary>
        Out = 1,

        /// <summary>Trawling round its ground.</summary>
        Fishing = 2,

        /// <summary>Steaming back with the catch.</summary>
        Back = 3,
    }

    /// <summary>
    /// A boat's day at sea: its course from the landing place to its ground
    /// (along the waterway network, issue #214, or a straight line when there
    /// is none), and the minutes of the day it sails, reaches its ground,
    /// hauls its net and is back.
    /// </summary>
    public readonly struct FishingTrip
    {
        /// <summary>The way out, landing place first, ground last (at least two points); back is the same way in reverse.</summary>
        public readonly Vector2[] Course;

        /// <summary>Length of <see cref="Course"/>, metres.</summary>
        public readonly float CourseMetres;

        /// <summary>Minutes of the day: it sails, reaches its ground, leaves it, is back (all equal: it stays in port).</summary>
        public readonly int SailMinute, ArriveMinute, HaulMinute, BackMinute;

        public FishingTrip(Vector2[] course, int sail, int arrive, int haul, int back)
        {
            Course = course;
            CourseMetres = FishingTrips.LengthOf(course);
            SailMinute = sail;
            ArriveMinute = arrive;
            HaulMinute = haul;
            BackMinute = back;
        }

        public float LandX => Course[0].X;
        public float LandZ => Course[0].Y;
        public float SpotX => Course[Course.Length - 1].X;
        public float SpotZ => Course[Course.Length - 1].Y;

        /// <summary>Whether it goes to sea at all today.</summary>
        public bool Sails => BackMinute > SailMinute;
    }

    /// <summary>A boat where it is now (<see cref="FishingTrips.At"/>).</summary>
    public readonly struct BoatPosition
    {
        public readonly TripPhase Phase;
        public readonly float X, Z;

        /// <summary>The way it faces, a unit vector on the ground (x, z).</summary>
        public readonly float HeadingX, HeadingZ;

        public BoatPosition(TripPhase phase, float x, float z, float hx, float hz)
        {
            Phase = phase;
            X = x;
            Z = z;
            HeadingX = hx;
            HeadingZ = hz;
        }
    }

    /// <summary>
    /// A fishing fleet's boats going out and back (issue #218,
    /// docs/design/FISHING.md "Boats"): a boat for every six workers
    /// (a trawler's crew), each sailing from the landing place when the fleet
    /// opens, ten minutes after the one before, steaming to its ground at
    /// <see cref="CruiseKmh"/> along its course (the waterway network's
    /// route for a trawler's draught, <see cref="Course"/>), trawling round it
    /// at <see cref="TrawlKmh"/> and steaming back the same way to be in by
    /// closing time, ten minutes apart again. On a day the fleet is shut, or in
    /// a gale (<see cref="BoatsAtSea"/>), they stay in. Derived from the fleet,
    /// the day, the grounds and the network, on calendar time, so nothing is
    /// saved.
    /// </summary>
    public static class FishingTrips
    {
        /// <summary>A trawler's crew (core.europe-vehicles' fishing-trawler).</summary>
        public const int CrewPerBoat = 6;

        /// <summary>Steaming speed, km/h (the trawler's most is 20).</summary>
        public const float CruiseKmh = 18f;

        /// <summary>Speed with the net out, km/h (about 3 knots).</summary>
        public const float TrawlKmh = 6f;

        /// <summary>Radius of the circle a boat trawls round its ground, metres.</summary>
        public const float TrawlCircleMetres = 150f;

        /// <summary>Minutes between one boat sailing (or coming in) and the next.</summary>
        public const int StaggerMinutes = 10;

        /// <summary>Spacing of boats moored side by side, metres.</summary>
        public const float BerthSpacingMetres = 9f;

        /// <summary>How far from the landing place and the ground the network is joined, metres.</summary>
        public const float NetworkReachMetres = 1_000f;

        /// <summary>The waterway boat type fishing boats are (Core/Shipping's <c>BoatTypes</c>).</summary>
        public const string BoatTypeId = "fishing-trawler";

        /// <summary>The boats a fleet of that many workers has.</summary>
        public static int BoatsFor(int workers) => workers <= 0 ? 0 : (workers + CrewPerBoat - 1) / CrewPerBoat;

        /// <summary>How many of a fleet's boats go out in sea weather that allows that much work (thousandths, <c>WeatherEffects.SeaWorkPermille</c>).</summary>
        public static int BoatsAtSea(int boats, int seaWorkPermille) =>
            Math.Max(0, Math.Min(boats, (int)((long)boats * Math.Max(0, seaWorkPermille) / 1000)));

        /// <summary>Length of a polyline, metres.</summary>
        public static float LengthOf(IReadOnlyList<Vector2> points)
        {
            float sum = 0f;
            if (points == null) return 0f;
            for (int i = 1; i < points.Count; i++) sum += Vector2.Distance(points[i - 1], points[i]);
            return sum;
        }

        /// <summary>
        /// A trawler's way from the landing place to its ground: the waterway
        /// network's route for a trawler (deep enough water, under the bridges'
        /// clearance or through those that open, <paramref name="gates"/>),
        /// joined within <see cref="NetworkReachMetres"/> of both ends, so it
        /// goes round headlands; a straight line when there is no network or no
        /// route. Starts exactly at the landing place and ends exactly at the spot.
        /// </summary>
        public static Vector2[] Course(WaterwayNetwork network, IBoatGates gates, float landX, float landZ, float spotX, float spotZ)
        {
            var from = new Vector2(landX, landZ);
            var to = new Vector2(spotX, spotZ);
            WaterwayRoute route = null;
            if (network != null)
            {
                BoatType type = BoatTypes.Get(BoatTypeId);
                BoatFit fit = type != null ? type.Fit : new BoatFit(FishingGrounds.DraughtMetres, 7f, 9f, CruiseKmh / 3.6f);
                route = network.FindRoute(from, to, fit, gates, NetworkReachMetres);
            }

            if (route == null || route.Points.Count < 2) return new[] { from, to };
            var points = new List<Vector2>(route.Points.Count + 2);
            if (Vector2.Distance(from, route.Points[0]) > 0.01f) points.Add(from);
            points.AddRange(route.Points);
            if (Vector2.Distance(to, points[points.Count - 1]) > 0.01f) points.Add(to);
            return points.ToArray();
        }

        /// <summary>
        /// The <paramref name="boat"/>-th boat's day along <paramref name="course"/>:
        /// from <paramref name="hours"/>'s opening (on a day it opens; else it
        /// stays in port), out to the ground and back by closing. When the day is
        /// too short to get there and back, it turns for home half way through.
        /// </summary>
        public static FishingTrip Plan(in OpeningHours hours, int dayOfWeek, bool atSea, int boat, Vector2[] course)
        {
            if (course == null || course.Length < 2) throw new ArgumentException("a course needs two points", nameof(course));
            if (!atSea || !hours.IsSet || !hours.OpensOn(dayOfWeek)) return new FishingTrip(course, 0, 0, 0, 0);

            int open = hours.OpenMinute, length = hours.LengthMinutes;
            int sail = open + boat * StaggerMinutes;
            int back = open + length - boat * StaggerMinutes;
            if (back <= sail) return new FishingTrip(course, 0, 0, 0, 0);

            int steam = (int)Math.Ceiling(LengthOf(course) / (CruiseKmh * 1000.0 / 60.0));
            int arrive = sail + steam, haul = back - steam;
            if (haul < arrive) arrive = haul = sail + (back - sail) / 2;
            return new FishingTrip(course, sail, arrive, haul, back);
        }

        /// <summary>The same along a straight line from the landing place to the spot.</summary>
        public static FishingTrip Plan(in OpeningHours hours, int dayOfWeek, bool atSea, int boat, float landX, float landZ, float spotX, float spotZ) =>
            Plan(hours, dayOfWeek, atSea, boat, new[] { new Vector2(landX, landZ), new Vector2(spotX, spotZ) });

        /// <summary>The place <paramref name="along"/> metres along a polyline (clamped to its ends) and the way it runs there.</summary>
        static Vector2 PointAt(Vector2[] points, float along, out Vector2 heading)
        {
            heading = new Vector2(0f, 1f);
            float left = Math.Max(0f, along);
            for (int i = 1; i < points.Length; i++)
            {
                Vector2 d = points[i] - points[i - 1];
                float l = d.Length();
                if (l > 1e-4f) heading = d / l;
                if (left <= l || i == points.Length - 1) return l > 1e-4f ? points[i - 1] + d * Math.Min(1f, left / l) : points[i];
                left -= l;
            }

            return points[points.Length - 1];
        }

        /// <summary>
        /// Where a boat is at <paramref name="minuteOfDay"/> (fractions allowed)
        /// of the day of its trip: moored at the landing place, side by side by
        /// <paramref name="boat"/>, out along its course, trawling round its
        /// ground, or back along the course from where it hauled the net. A trip
        /// past midnight counts its minutes on from the day's (over 1440).
        /// </summary>
        public static BoatPosition At(in FishingTrip trip, int boat, double minuteOfDay)
        {
            Vector2[] c = trip.Course;
            double m = minuteOfDay;
            if (!trip.Sails || m < trip.SailMinute || m >= trip.BackMinute)
            {
                // Moored along the quay, across the way out.
                PointAt(c, 0f, out Vector2 first);
                float side = boat * BerthSpacingMetres;
                return new BoatPosition(TripPhase.InPort, trip.LandX - first.Y * side, trip.LandZ + first.X * side, first.X, first.Y);
            }

            float length = trip.CourseMetres;
            if (m < trip.ArriveMinute)
            {
                float t = (float)((m - trip.SailMinute) / Math.Max(1, trip.ArriveMinute - trip.SailMinute));
                Vector2 p = PointAt(c, length * t, out Vector2 h);
                return new BoatPosition(TripPhase.Out, p.X, p.Y, h.X, h.Y);
            }

            PointAt(c, length, out Vector2 last);
            if (m < trip.HaulMinute) return Trawling(trip, last, m - trip.ArriveMinute);

            // Home from where the net came in: to the ground's end of the course, then back along it.
            BoatPosition hauled = Trawling(trip, last, trip.HaulMinute - trip.ArriveMinute);
            var from = new Vector2(hauled.X, hauled.Z);
            float lead = Vector2.Distance(from, c[c.Length - 1]);
            float back = (float)((m - trip.HaulMinute) / Math.Max(1, trip.BackMinute - trip.HaulMinute)) * (lead + length);
            if (back < lead)
            {
                Vector2 d = c[c.Length - 1] - from;
                Vector2 at = from + d * (back / lead);
                return new BoatPosition(TripPhase.Back, at.X, at.Y, d.X / lead, d.Y / lead);
            }

            Vector2 q = PointAt(c, length - (back - lead), out Vector2 ho);
            return new BoatPosition(TripPhase.Back, q.X, q.Y, -ho.X, -ho.Y);
        }

        /// <summary>Round a circle at trawling speed, beginning at the ground, turning left from the way it came.</summary>
        static BoatPosition Trawling(in FishingTrip trip, Vector2 heading, double minutes)
        {
            // The circle's centre lies to the left of the way out, so it starts at the spot heading on.
            float r = TrawlCircleMetres, ux = heading.X, uz = heading.Y;
            float cx = trip.SpotX - uz * r, cz = trip.SpotZ + ux * r;
            double a0 = Math.Atan2(trip.SpotZ - cz, trip.SpotX - cx);
            double angle = a0 + minutes * (TrawlKmh * 1000.0 / 60.0) / r;
            float co = (float)Math.Cos(angle), s = (float)Math.Sin(angle);
            return new BoatPosition(TripPhase.Fishing, cx + co * r, cz + s * r, -s, co);
        }
    }
}
