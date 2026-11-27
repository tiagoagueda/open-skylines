using System;
using System.Collections.Generic;
using OpenSkylines.Core.Localization;

namespace OpenSkylines.Core.Transit
{
    /// <summary>A kind of funicular the player builds (<see cref="Funiculars"/>).</summary>
    public sealed class FunicularType
    {
        public string Id;

        /// <summary>English, translated when shown.</summary>
        public string Name;

        /// <summary>
        /// True: the track is laid in the street and follows the ground, as
        /// Lisbon's ascensores do; false: it runs on its own formation on one
        /// steady grade from station to station, over embankments and short
        /// viaducts or through cuttings.
        /// </summary>
        public bool Street;

        public int GaugeMm;

        /// <summary>Places in each of the two cars, seated and standing.</summary>
        public int CarPlaces;

        /// <summary>Length of a car, metres (drawn, and kept clear at the stations).</summary>
        public float CarLengthM;

        /// <summary>Top speed on the cable, m/s, and how fast it gets there, m/s².</summary>
        public float SpeedMs;
        public float AccelerationMs2;

        /// <summary>Seconds both cars stand at their stations between trips (doors, boarding, the signal to go).</summary>
        public int DwellSeconds;

        /// <summary>Average gradient the line may have, percent: gentler lines are for trams; steeper ones the cars cannot take.</summary>
        public float MinGradientPct;
        public float MaxGradientPct;

        /// <summary>Length along the slope the haulage takes, metres.</summary>
        public float MinLengthM;
        public float MaxLengthM;

        /// <summary>Furthest the track of an own-formation line may stand above or below the ground, metres.</summary>
        public float MaxEarthworksM;

        /// <summary>Building: track (cable pulleys, conduit or formation) per metre along the slope, each station, each car, cents.</summary>
        public long TrackCentsPerMetre;
        public long StationCents;
        public long CarCents;

        /// <summary>Crew aboard each car (the brakeman of a Lisbon ascensor), and the haulage's electricity per kilometre the cable moves, kWh.</summary>
        public int CrewPerCar = 1;
        public float EnergyKwhPerKm;
    }

    /// <summary>
    /// The shape of a funicular as surveyed: along the slope, across the map,
    /// how far up, and how steep. Bottom station first.
    /// </summary>
    public struct FunicularProfile
    {
        /// <summary>Length of track along the slope, metres.</summary>
        public float LengthM;

        /// <summary>Distance between the stations across the map, metres.</summary>
        public float HorizontalM;

        /// <summary>Height from the bottom station to the top one, metres.</summary>
        public float RiseM;

        /// <summary>Rise over horizontal distance, percent.</summary>
        public float AverageGradientPct;

        /// <summary>The steepest stretch, percent (the average for an own-formation line).</summary>
        public float SteepestGradientPct;

        /// <summary>The steepest fall on the way up, percent (0 when it climbs all the way; street lines only).</summary>
        public float DipPct;

        /// <summary>Own formation: the furthest and the average height of the track above (or below) the ground, metres.</summary>
        public float MaxEarthworksM;
        public float MeanEarthworksM;
    }

    /// <summary>Where the two cars are at a moment (<see cref="Funiculars.StateAt"/>).</summary>
    public struct FunicularState
    {
        /// <summary>Distance of each car from the bottom station along the track, metres; they always add up to the length.</summary>
        public float CarA;
        public float CarB;

        /// <summary>True while the cable runs; false while both cars stand at the stations.</summary>
        public bool Moving;

        /// <summary>True when car A is going up on this trip (or, standing, about to).</summary>
        public bool CarAUp;

        /// <summary>Trips completed since the line opened.</summary>
        public long Trips;
    }

    /// <summary>
    /// Funiculars (issue #197; docs/TRANSIT.md, "Funiculars"): two cars on
    /// one cable over a pulley at the top, so one goes up as the other comes
    /// down and each balances the other. They meet half way, at the passing
    /// loop, and stand at the stations together. The model is Lisbon's
    /// ascensores (Glória, Bica, Lavra: street track at 11 to 23 %) and hill
    /// funiculars on their own formation. Pure arithmetic: where the cars are
    /// at any second (so nothing about them needs saving), capacity, the
    /// line in the journey planner's network, and running costs. The simulation places and runs them
    /// (Simulation/Transport/FunicularLines.cs).
    /// </summary>
    public static class Funiculars
    {
        /// <summary>Survey step along the line, metres.</summary>
        public const float SampleStepM = 10f;

        /// <summary>A street line may fall this much between survey points before it counts as a dip, metres.</summary>
        public const float DipToleranceM = 0.25f;

        /// <summary>Service hours: from 07:00 to 23:00.</summary>
        public const int FirstHour = 7;
        public const int LastHour = 23;

        /// <summary>Electricity for the haulage, cents per kWh (as the trams and trolleybuses pay).</summary>
        public const long EnergyCentsPerKwh = 15;

        /// <summary>The crew, cents an hour with overheads (as a bus driver).</summary>
        public const long CrewCentsPerHour = 2_800;

        /// <summary>Yearly upkeep of the track, stations, cable and cars, basis points of what they cost to build.</summary>
        public const int UpkeepBpPerYear = 200;

        static readonly List<FunicularType> s_Types = new List<FunicularType>
        {
            new FunicularType
            {
                Id = "funicular.street",
                Name = Translations.Mark("Street funicular"),
                Street = true,
                GaugeMm = 900,
                CarPlaces = 42,
                CarLengthM = 8.5f,
                SpeedMs = 3f,
                AccelerationMs2 = 0.4f,
                DwellSeconds = 90,
                MinGradientPct = 6f,
                MaxGradientPct = 25f,
                MinLengthM = 60f,
                MaxLengthM = 600f,
                MaxEarthworksM = 0f,
                TrackCentsPerMetre = 800_000,
                StationCents = 40_000_000,
                CarCents = 90_000_000,
                EnergyKwhPerKm = 3f,
            },
            new FunicularType
            {
                Id = "funicular.hill",
                Name = Translations.Mark("Hill funicular"),
                Street = false,
                GaugeMm = 1000,
                CarPlaces = 120,
                CarLengthM = 14f,
                SpeedMs = 6f,
                AccelerationMs2 = 0.8f,
                DwellSeconds = 60,
                MinGradientPct = 8f,
                MaxGradientPct = 60f,
                MinLengthM = 100f,
                MaxLengthM = 2_500f,
                MaxEarthworksM = 20f,
                TrackCentsPerMetre = 1_500_000,
                StationCents = 250_000_000,
                CarCents = 180_000_000,
                EnergyKwhPerKm = 6f,
            },
        };

        public static IReadOnlyList<FunicularType> Types => s_Types;

        public static FunicularType Type(string id)
        {
            foreach (FunicularType t in s_Types)
            {
                if (string.Equals(t.Id, id, StringComparison.Ordinal))
                {
                    return t;
                }
            }

            return null;
        }

        // ------------------------------------------------------------ survey

        /// <summary>
        /// The profile of a line whose ground was surveyed at evenly spaced
        /// points from the bottom station (first) to the top one (last),
        /// <paramref name="horizontalM"/> apart end to end. A street line
        /// follows the ground; an own-formation line runs on one grade between
        /// the stations' ground.
        /// </summary>
        public static FunicularProfile Profile(FunicularType type, IReadOnlyList<float> ground, float horizontalM)
        {
            var p = new FunicularProfile { HorizontalM = Math.Max(0f, horizontalM) };
            if (type == null || ground == null || ground.Count < 2)
            {
                return p;
            }

            int n = ground.Count;
            float step = p.HorizontalM / (n - 1);
            p.RiseM = ground[n - 1] - ground[0];
            p.AverageGradientPct = p.HorizontalM > 0f ? p.RiseM / p.HorizontalM * 100f : 0f;
            if (type.Street)
            {
                double length = 0;
                for (int i = 1; i < n; i++)
                {
                    float dh = ground[i] - ground[i - 1];
                    length += Math.Sqrt((double)step * step + (double)dh * dh);
                    if (step > 0f)
                    {
                        float g = dh / step * 100f;
                        p.SteepestGradientPct = Math.Max(p.SteepestGradientPct, g);
                        if (dh < -DipToleranceM)
                        {
                            p.DipPct = Math.Max(p.DipPct, -g);
                        }
                    }
                }

                p.LengthM = (float)length;
                return p;
            }

            p.LengthM = (float)Math.Sqrt((double)p.HorizontalM * p.HorizontalM + (double)p.RiseM * p.RiseM);
            p.SteepestGradientPct = p.AverageGradientPct;
            double sum = 0;
            for (int i = 0; i < n; i++)
            {
                float grade = ground[0] + p.RiseM * i / (n - 1);
                float off = Math.Abs(grade - ground[i]);
                p.MaxEarthworksM = Math.Max(p.MaxEarthworksM, off);
                sum += off;
            }

            p.MeanEarthworksM = (float)(sum / n);
            return p;
        }

        /// <summary>Why a line of this type cannot have this profile (untranslated), or null when it can.</summary>
        public static string Check(FunicularType type, in FunicularProfile p)
        {
            if (type == null)
            {
                return Translations.Mark("Unknown funicular type.");
            }

            if (p.LengthM < type.MinLengthM)
            {
                return Translations.Mark("Too short for a funicular.");
            }

            if (p.LengthM > type.MaxLengthM)
            {
                return Translations.Mark("Too long for this funicular.");
            }

            if (p.AverageGradientPct < type.MinGradientPct)
            {
                return Translations.Mark("Not steep enough for a funicular: a tram would do.");
            }

            if (p.DipPct > 0f)
            {
                return Translations.Mark("The street must climb all the way up.");
            }

            if (p.SteepestGradientPct > type.MaxGradientPct)
            {
                return Translations.Mark("Too steep for this funicular.");
            }

            if (!type.Street && p.MaxEarthworksM > type.MaxEarthworksM)
            {
                return Translations.Mark("The ground is too uneven for one steady grade.");
            }

            return null;
        }

        /// <summary>What building the line costs, cents: the track (dearer the more it is raised or cut into the ground), two stations and two cars.</summary>
        public static long BuildCostCents(FunicularType type, in FunicularProfile p)
        {
            if (type == null)
            {
                return 0;
            }

            double earthworks = type.Street ? 1.0 : 1.0 + 0.15 * p.MeanEarthworksM;
            long track = (long)Math.Round(type.TrackCentsPerMetre * (double)p.LengthM * earthworks);
            return track + 2 * type.StationCents + 2 * type.CarCents;
        }

        // ------------------------------------------------------------ motion

        /// <summary>Seconds a trip takes from one station to the other: speeding up, at speed, slowing down (or never reaching speed on a short line).</summary>
        public static double TripSeconds(FunicularType type, float lengthM)
        {
            if (type == null || lengthM <= 0f)
            {
                return 0;
            }

            double v = type.SpeedMs, a = type.AccelerationMs2;
            return lengthM >= v * v / a ? lengthM / v + v / a : 2 * Math.Sqrt(lengthM / a);
        }

        /// <summary>How far a car has gone <paramref name="seconds"/> into a trip, metres.</summary>
        public static double DistanceAt(FunicularType type, float lengthM, double seconds)
        {
            double total = TripSeconds(type, lengthM);
            if (seconds <= 0 || total <= 0)
            {
                return 0;
            }

            if (seconds >= total)
            {
                return lengthM;
            }

            double v = type.SpeedMs, a = type.AccelerationMs2;
            double ramp = Math.Min(v / a, total / 2);
            double top = a * ramp;
            if (seconds <= ramp)
            {
                return 0.5 * a * seconds * seconds;
            }

            if (seconds <= total - ramp)
            {
                return 0.5 * a * ramp * ramp + top * (seconds - ramp);
            }

            double left = total - seconds;
            return lengthM - 0.5 * a * left * left;
        }

        /// <summary>Seconds from one departure to the next: a dwell at the stations and a trip.</summary>
        public static double HalfCycleSeconds(FunicularType type, float lengthM) => type == null ? 0 : type.DwellSeconds + TripSeconds(type, lengthM);

        /// <summary>
        /// Where the cars are <paramref name="seconds"/> after the line opened.
        /// Car A starts at the bottom, car B at the top; both stand for the
        /// dwell, then the cable runs and they swap ends, meeting at the
        /// passing loop half way. Then again the other way.
        /// </summary>
        public static FunicularState StateAt(FunicularType type, float lengthM, double seconds)
        {
            double half = HalfCycleSeconds(type, lengthM);
            if (half <= 0 || seconds < 0)
            {
                return new FunicularState { CarA = 0f, CarB = Math.Max(0f, lengthM), CarAUp = true };
            }

            long k = (long)Math.Floor(seconds / half);
            double into = seconds - k * half;
            bool up = (k & 1) == 0;
            bool moving = into >= type.DwellSeconds;
            double s = moving ? DistanceAt(type, lengthM, into - type.DwellSeconds) : 0;
            float a = (float)(up ? s : lengthM - s);
            return new FunicularState { CarA = a, CarB = lengthM - a, Moving = moving, CarAUp = up, Trips = k };
        }

        /// <summary>Riders the line can carry an hour, both directions together (one car up, one down each trip).</summary>
        public static int CapacityPerHour(FunicularType type, float lengthM)
        {
            double half = HalfCycleSeconds(type, lengthM);
            return half <= 0 ? 0 : (int)Math.Floor(2.0 * type.CarPlaces * 3600.0 / half);
        }

        // ------------------------------------------------------------ journeys and money

        /// <summary>Whether the line runs in this hour of the day (07:00 to 23:00).</summary>
        public static bool InService(int hour) => hour >= FirstHour && hour < LastHour;

        /// <summary>
        /// Seconds between departures from each station in this hour of the
        /// day: a car leaves each end every trip (one up, one down), so a dwell
        /// and a trip; 0 outside service hours.
        /// </summary>
        public static int HeadwaySeconds(FunicularType type, float lengthM, int hour) =>
            type == null || !InService(hour) ? 0 : Math.Max(1, (int)Math.Ceiling(HalfCycleSeconds(type, lengthM)));

        /// <summary>
        /// The line in the journey planner's network (<see cref="IPeopleMover"/>):
        /// there and back between its two stations, a trip each way.
        /// </summary>
        public static TransitGraph.Line GraphLine(int lineId, FunicularType type, float lengthM, long bottomKey, long topKey, int headwaySeconds)
        {
            var def = new TransitLine { Id = lineId, Mode = TransitMode.Funicular, Shape = LineShape.TwoWay, VehicleType = type?.Id };
            def.Outbound.Add(bottomKey);
            def.Outbound.Add(topKey);
            float ride = (float)TripSeconds(type, lengthM);
            return TransitGraph.Line.Of(def, new[] { ride, ride }, new[] { lengthM, lengthM }, headwaySeconds);
        }

        /// <summary>What an hour of service costs, cents: the crew of both cars, the haulage's electricity, and the hour's share of the yearly upkeep.</summary>
        public static long HourCostCents(FunicularType type, float lengthM, long buildCostCents)
        {
            if (type == null)
            {
                return 0;
            }

            double half = HalfCycleSeconds(type, lengthM);
            double trips = half > 0 ? 3600.0 / half : 0;
            double energy = trips * lengthM / 1000.0 * type.EnergyKwhPerKm * EnergyCentsPerKwh;
            long crew = 2L * type.CrewPerCar * CrewCentsPerHour;
            double upkeep = buildCostCents * (UpkeepBpPerYear / 10_000.0) / (365.0 * (LastHour - FirstHour));
            return crew + (long)Math.Round(energy + upkeep);
        }
    }
}
