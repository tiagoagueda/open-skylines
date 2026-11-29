using System;
using System.Collections.Generic;
using OpenSkylines.Core.Localization;

namespace OpenSkylines.Core.Transit
{
    /// <summary>How hard a ski run is, by the European colours (issue #426).</summary>
    public enum PisteGrade : byte
    {
        /// <summary>Green: nursery slopes, at most 12 % (France's green runs; elsewhere they are blue).</summary>
        Green,
        /// <summary>Blue: easy, at most 25 %.</summary>
        Blue,
        /// <summary>Red: intermediate, at most 40 %.</summary>
        Red,
        /// <summary>Black: difficult, steeper than 40 %.</summary>
        Black,
        /// <summary>Steeper than 100 % (45 degrees): no run, only off-piste couloirs.</summary>
        TooSteep,
    }

    /// <summary>
    /// Ski runs (issue #426): their grade from the steepest stretch of the
    /// ground, and whether there is snow enough to ski. A first version: the
    /// run is the fall line beside a lift, the ground surveyed along it
    /// (<see cref="BesideLift"/>); drawing runs of their own, snowmaking and
    /// skiers as visitors are not done yet (docs/TRANSIT.md, "Ski lifts").
    /// Pure, so tested in .NET.
    /// </summary>
    public static class SkiRuns
    {
        /// <summary>The steepest a run of each grade may be, rise over run (green, blue, red; black up to <see cref="SteepestRun"/>).</summary>
        public const float GreenMax = 0.12f, BlueMax = 0.25f, RedMax = 0.40f, SteepestRun = 1.0f;

        /// <summary>Least snow lying for a run to open, mm of water (about 30 cm of settled snow).</summary>
        public const float SkiableSnowWaterMm = 30f;

        /// <summary>The grade of a run whose steepest stretch has this slope (rise over run).</summary>
        public static PisteGrade Grade(float steepest)
        {
            float s = Math.Abs(steepest);
            return s <= GreenMax ? PisteGrade.Green
                : s <= BlueMax ? PisteGrade.Blue
                : s <= RedMax ? PisteGrade.Red
                : s <= SteepestRun ? PisteGrade.Black
                : PisteGrade.TooSteep;
        }

        /// <summary>
        /// The steepest slope between consecutive points along a run (x, y, z,
        /// y up), and its drop from the highest to the lowest point. Points
        /// closer together than a metre are taken with the next one.
        /// </summary>
        public static (float steepest, float drop) Survey(IReadOnlyList<(float x, float y, float z)> points)
        {
            if (points == null || points.Count < 2)
            {
                return (0f, 0f);
            }

            float steepest = 0f, high = points[0].y, low = points[0].y;
            (float x, float y, float z) from = points[0];
            for (int i = 1; i < points.Count; i++)
            {
                (float x, float y, float z) p = points[i];
                high = Math.Max(high, p.y);
                low = Math.Min(low, p.y);
                float dx = p.x - from.x, dz = p.z - from.z;
                float run = (float)Math.Sqrt(dx * dx + dz * dz);
                if (run < 1f && i < points.Count - 1)
                {
                    continue;
                }

                if (run > 0f)
                {
                    steepest = Math.Max(steepest, Math.Abs(p.y - from.y) / run);
                }

                from = p;
            }

            return (steepest, high - low);
        }

        /// <summary>Metres between the points a run beside a lift is surveyed at.</summary>
        public const float SurveyStep = 20f;

        /// <summary>
        /// The grade of the run down beside a lift: the ground (<paramref name="ground"/>:
        /// height at x, z) surveyed every <see cref="SurveyStep"/> along the
        /// lift's line, from its valley station to its top.
        /// </summary>
        public static PisteGrade BesideLift(RopewayLayout layout, Func<float, float, float> ground)
        {
            if (layout == null || layout.Supports.Count < 2 || ground == null)
            {
                return PisteGrade.Green;
            }

            var points = new List<(float, float, float)>();
            for (int i = 0; i + 1 < layout.Supports.Count; i++)
            {
                RopewaySupport a = layout.Supports[i], b = layout.Supports[i + 1];
                float dx = b.X - a.X, dz = b.Z - a.Z;
                int n = Math.Max(1, (int)Math.Ceiling(Math.Sqrt(dx * dx + dz * dz) / SurveyStep));
                for (int k = 0; k < n; k++)
                {
                    float x = a.X + dx * k / n, z = a.Z + dz * k / n;
                    points.Add((x, ground(x, z), z));
                }
            }

            RopewaySupport last = layout.Supports[layout.Supports.Count - 1];
            points.Add((last.X, ground(last.X, last.Z), last.Z));
            return Grade(Survey(points).steepest);
        }

        /// <summary>Whether a run can open: enough snow lying, or snowmaking while it is cold enough to make it (-2 °C or colder).</summary>
        public static bool Skiable(float snowWaterMm, bool snowmaking = false, float temperatureC = 0f) =>
            snowWaterMm >= SkiableSnowWaterMm || (snowmaking && temperatureC <= -2f);

        // ------------------------------------------------------------ runs drawn on the map

        /// <summary>A run's width on the map, metres (a groomed piste).</summary>
        public const float RunWidth = 30f;

        /// <summary>Points a run may have, ends included.</summary>
        public const int MaxPoints = 16;

        /// <summary>Shortest and longest run, metres along the ground.</summary>
        public const float MinLength = 100f, MaxLength = 6000f;

        /// <summary>The least a run must drop from its top to its foot, metres.</summary>
        public const float MinDrop = 20f;

        /// <summary>The steepest a stretch may climb on the way down (a skier pushes over a 5 % rise), rise over run.</summary>
        public const float MaxClimb = 0.05f;

        /// <summary>Building a run, cents a metre: clearing, levelling and grooming a 30 m piste (EUR 150).</summary>
        public const long CentsPerMetre = 15_000;

        /// <summary>Snowmaking along it, cents a metre (pipes, hydrants and fan guns: EUR 1 200), and its pump house (EUR 2 M).</summary>
        public const long SnowmakingCentsPerMetre = 120_000, PumpHouseCents = 200_000_000;

        /// <summary>Running costs a year, cents a metre: grooming (EUR 8), and snowmaking's maintenance (EUR 40).</summary>
        public const long UpkeepCentsPerMetreYear = 800, SnowmakingUpkeepCentsPerMetreYear = 4_000;

        /// <summary>What snowmaking draws while it makes snow, watts a metre of run (fan guns and pumps: 0.8 MW a km).</summary>
        public const long SnowmakingWattsPerMetre = 800;

        /// <summary>Snowmaking works at this temperature or colder, °C (wet-bulb, simplified to the air's).</summary>
        public const float SnowmakingMaxTemperature = -2f;

        /// <summary>Snow guns run while less than this lies, mm of water (a deep base).</summary>
        public const float SnowmakingTargetMm = 60f;

        /// <summary>Whether a run's snow guns make snow now: cold enough and the base still thin.</summary>
        public static bool MakingSnow(float temperatureC, float snowWaterMm) =>
            temperatureC <= SnowmakingMaxTemperature && snowWaterMm < SnowmakingTargetMm;

        /// <summary>
        /// A run drawn through points from its top to its foot over the ground
        /// (<paramref name="ground"/>: height at x, z): its length, drop, grade
        /// and price, or why it cannot be laid. Deterministic.
        /// </summary>
        public sealed class Plan
        {
            public string Problem;
            public float LengthMetres;
            public float DropMetres;
            public float Steepest;
            public PisteGrade Grade;
            public bool Snowmaking;
            public readonly List<(float x, float y, float z)> Points = new List<(float, float, float)>();

            public bool Ok => Problem == null;

            public long BuildCents => (long)Math.Round(LengthMetres) * (CentsPerMetre + (Snowmaking ? SnowmakingCentsPerMetre : 0)) + (Snowmaking ? PumpHouseCents : 0);

            public long UpkeepYearCents => (long)Math.Round(LengthMetres) * (UpkeepCentsPerMetreYear + (Snowmaking ? SnowmakingUpkeepCentsPerMetreYear : 0));

            /// <summary>What its snowmaking draws while it runs, watts (0 without).</summary>
            public long SnowmakingWatts => Snowmaking ? (long)Math.Round(LengthMetres) * SnowmakingWattsPerMetre : 0;
        }

        public static Plan Lay(IReadOnlyList<(float x, float z)> points, Func<float, float, float> ground, bool snowmaking)
        {
            var plan = new Plan { Snowmaking = snowmaking };
            if (points == null || points.Count < 2)
            {
                plan.Problem = Translations.Mark("A ski run needs a top and a foot.");
                return plan;
            }

            if (points.Count > MaxPoints)
            {
                plan.Problem = Translations.Mark("Too many bends for one ski run.");
                return plan;
            }

            // Surveyed every SurveyStep along each leg.
            var surveyed = new List<(float, float, float)>();
            for (int i = 0; i + 1 < points.Count; i++)
            {
                (float ax, float az) = points[i];
                (float bx, float bz) = points[i + 1];
                float dx = bx - ax, dz = bz - az;
                float leg = (float)Math.Sqrt(dx * dx + dz * dz);
                if (leg < 10f)
                {
                    plan.Problem = Translations.Mark("Two points of the run are too close together.");
                    return plan;
                }

                int n = Math.Max(1, (int)Math.Ceiling(leg / SurveyStep));
                for (int k = 0; k < n; k++)
                {
                    float x = ax + dx * k / n, z = az + dz * k / n;
                    surveyed.Add((x, ground(x, z), z));
                }

                plan.LengthMetres += leg;
            }

            (float lx, float lz) = points[points.Count - 1];
            surveyed.Add((lx, ground(lx, lz), lz));
            foreach ((float x, float z) p in points) plan.Points.Add((p.x, ground(p.x, p.z), p.z));

            if (plan.LengthMetres < MinLength)
            {
                plan.Problem = Translations.T("A ski run must be at least {0} long.", Setup.DisplayUnits.Length(MinLength));
                return plan;
            }

            if (plan.LengthMetres > MaxLength)
            {
                plan.Problem = Translations.T("A ski run can be at most {0} long.", Setup.DisplayUnits.Length(MaxLength));
                return plan;
            }

            plan.DropMetres = surveyed[0].Item2 - surveyed[surveyed.Count - 1].Item2;
            if (plan.DropMetres < MinDrop)
            {
                plan.Problem = Translations.Mark("A ski run must go downhill from its first point: it drops too little.");
                return plan;
            }

            for (int i = 1; i < surveyed.Count; i++)
            {
                float dx = surveyed[i].Item1 - surveyed[i - 1].Item1, dz = surveyed[i].Item3 - surveyed[i - 1].Item3;
                float run = (float)Math.Sqrt(dx * dx + dz * dz);
                if (run > 0f && (surveyed[i].Item2 - surveyed[i - 1].Item2) / run > MaxClimb)
                {
                    plan.Problem = Translations.Mark("The run climbs on the way down.");
                    return plan;
                }
            }

            plan.Steepest = Survey(surveyed).steepest;
            plan.Grade = Grade(plan.Steepest);
            if (plan.Grade == PisteGrade.TooSteep)
            {
                plan.Problem = Translations.Mark("Too steep for a ski run.");
            }

            return plan;
        }

        // ------------------------------------------------------------ the resort as an attraction

        /// <summary>A run counts towards a lift's resort when one of its ends is this near one of the lift's stations, metres.</summary>
        public const float ResortReach = 400f;

        /// <summary>
        /// A ski lift as a tourist attraction (issue #426, #308): what it draws
        /// grows with what it lifts and the runs it serves (each run near one of
        /// its stations, more for longer ones), up to 400 points; open its hours
        /// on days it runs; the lift pass is the ticket. In summer a lift with
        /// summer service draws hikers and bikers: half the points, half the
        /// ticket, as a park. Null for a lift that is not a ski lift, or one that
        /// is shut (no snow, no summer service).
        /// </summary>
        public static Services.AttractionSpec Attraction(RopewayType type, IReadOnlyList<float> runLengths, bool snow)
        {
            if (type == null || !type.IsSkiLift || (!snow && !type.SummerService))
            {
                return null;
            }

            long points = 10 + type.CapacityPerHour / 100;
            if (snow && runLengths != null)
            {
                foreach (float length in runLengths) points += 10 + (long)(length / 200f);
            }

            points = Math.Max(1, Math.Min(400, snow ? points : points / 2));
            return new Services.AttractionSpec
            {
                Kind = snow ? Services.AttractionKind.Other : Services.AttractionKind.Park,
                Points = (int)points,
                CapacityPerDay = Math.Max(1, type.CapacityPerHour * Math.Max(1, (type.CloseMinute - type.OpenMinute) / 60) / 4),
                Hours = new Economy.OpeningHours(type.OpenMinute, type.CloseMinute, Economy.OpeningHours.EveryDay),
                TicketCents = snow ? type.LiftPassCents : type.LiftPassCents / 2,
                StayMinutes = Math.Min(12 * 60, Math.Max(15, snow ? 300 : 180)),
                Outdoor = true,
                ClosesInStorms = true,
            };
        }

        /// <summary>Rides a skier takes on the lift in a day there, and a summer visitor (up and down).</summary>
        public const int SkierRidesPerDay = 8, SummerRidesPerDay = 2;

        /// <summary>
        /// The rides tourists' visits to a ski lift's resort make on the lift
        /// (issue #426): a skier rides it again and again, a hiker or biker up and
        /// down; <paramref name="spec"/> is the attraction it was that day (a park in summer).
        /// </summary>
        public static int LiftRides(Services.AttractionSpec spec, int visitors) =>
            spec == null || visitors <= 0 ? 0 : (int)Math.Min(int.MaxValue, (long)visitors * (spec.Kind == Services.AttractionKind.Park ? SummerRidesPerDay : SkierRidesPerDay));

        /// <summary>
        /// A mountain line (a rack railway's, issue #427) as an attraction: the
        /// view from its top, more the higher it climbs (20 points and one for
        /// every 5 m, up to 300), a return excursion ticket, three hours. Null
        /// for a line that climbs less than 50 m.
        /// </summary>
        public static Services.AttractionSpec MountainLine(float climbMetres, long ticketCents = MountainTicketCents)
        {
            if (!(climbMetres >= 50f))
            {
                return null;
            }

            return new Services.AttractionSpec
            {
                Kind = Services.AttractionKind.Landmark,
                Points = (int)Math.Max(1, Math.Min(300, 20 + (long)(climbMetres / 5f))),
                CapacityPerDay = 3000,
                Hours = new Economy.OpeningHours(8 * 60, 19 * 60, Economy.OpeningHours.EveryDay),
                TicketCents = ticketCents,
                StayMinutes = 180,
                Outdoor = true,
            };
        }

        /// <summary>A mountain line's return excursion ticket, cents (EUR 25).</summary>
        public const long MountainTicketCents = 2_500;

        /// <summary>The grade's name, untranslated.</summary>
        public static string Name(PisteGrade grade) => grade switch
        {
            PisteGrade.Green => Translations.Mark("green run"),
            PisteGrade.Blue => Translations.Mark("blue run"),
            PisteGrade.Red => Translations.Mark("red run"),
            PisteGrade.Black => Translations.Mark("black run"),
            _ => Translations.Mark("too steep for a run"),
        };
    }
}
