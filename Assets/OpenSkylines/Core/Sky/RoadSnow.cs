using System;
using OpenSkylines.Core.Roads.Lanes;

namespace OpenSkylines.Core.Sky
{
    /// <summary>
    /// How many ploughs and gritters the municipality keeps for the winter. A
    /// city-wide service: the crews work through the roads by class, motorways
    /// and trunk roads first, then main roads and collectors, then local
    /// streets, as far as the fleet gets in an hour. Append only (saved).
    /// </summary>
    public enum WinterServiceLevel : byte
    {
        /// <summary>No winter service: snow lies until it melts.</summary>
        Off,
        /// <summary>A couple of trucks: enough for the main roads of a town.</summary>
        Basic,
        /// <summary>The usual fleet of a mid-sized city.</summary>
        Standard,
        /// <summary>A large fleet that also reaches the local streets in a heavy fall.</summary>
        Full,
    }

    /// <summary>Snow and salt on one road segment. Part of the save.</summary>
    public struct RoadSnowCell
    {
        /// <summary>Loose snow, mm of water (about 1 cm of fresh snow per mm).</summary>
        public float Snow;

        /// <summary>Snow packed hard (and ice) by the traffic, mm of water. Slipperier than loose snow; a plough only scrapes half of it.</summary>
        public float Packed;

        /// <summary>Hours the salt spread by a gritter still works (0 when there is none).</summary>
        public byte GritHours;

        public readonly bool IsClear => Snow <= 0f && Packed <= 0f && GritHours == 0;
    }

    /// <summary>What the model needs to know about one road segment, besides its snow.</summary>
    public struct RoadSnowRoad
    {
        public RoadClass Class;

        /// <summary>Kilometres of lane to plough or grit (length times lanes).</summary>
        public float LaneKm;

        /// <summary>Lanes across, at least 1.</summary>
        public float Lanes;

        /// <summary>Road users on the segment when the hour was sampled; they pack the snow.</summary>
        public int Users;
    }

    /// <summary>What the winter service did in one hour.</summary>
    public struct WinterWork
    {
        public int Ploughed;
        public int Gritted;
        public float PloughedLaneKm;
        public float GrittedLaneKm;

        /// <summary>Truck hours worked (at most the fleet).</summary>
        public float TruckHours;

        /// <summary>Crews, fuel and salt for the hour, cents (the standing cost of the fleet is monthly, <see cref="RoadSnow.FleetMonthlyCents"/>).</summary>
        public long CostCents;
    }

    /// <summary>
    /// Snow on the roads, one cell per road segment, stepped once per calendar
    /// hour after the weather: falling snow piles up (less on salted roads),
    /// warmth, rain, sun on dark asphalt and salt melt it, and traffic packs
    /// loose snow into hard, slippery snow. Black ice forms on wet roads below
    /// freezing that are not gritted. The winter service (<see cref="Service"/>)
    /// ploughs and grits by road class. <see cref="SpeedFactor"/> is the speed
    /// road users keep on the segment, on top of the city-wide weather factor
    /// (<see cref="WeatherEffects.TrafficSpeedFactor(in WeatherState, bool)"/>).
    ///
    /// Deterministic: plain arithmetic in a fixed order (segment order, which
    /// the caller keeps in persistent-id order). Plain C#, no Unity.
    /// </summary>
    public static class RoadSnow
    {
        /// <summary>Melt per °C above freezing per hour, mm of water (as the ground's snow in <see cref="WeatherModel"/>).</summary>
        public const float MeltPerDegree = 0.15f;

        /// <summary>Melt per W/m² of sunshine per hour on dark asphalt, mm of water; works a little below freezing too.</summary>
        public const float SunMelt = 0.002f;

        /// <summary>Sunshine melts snow on asphalt down to this air temperature, °C.</summary>
        public const float SunMeltBelow = -6f;

        /// <summary>Salt melts snow and stops ice down to about this temperature, °C.</summary>
        public const float SaltWorksDownTo = -10f;

        /// <summary>Snow salt melts per hour, mm of water.</summary>
        public const float SaltMelt = 0.25f;

        /// <summary>Hours a gritting keeps working without rain.</summary>
        public const byte GritLasts = 12;

        /// <summary>Lane-km a plough clears in an hour, with the runs between roads.</summary>
        public const float PloughLaneKmPerTruckHour = 15f;

        /// <summary>Gritting alone goes this many times faster than ploughing (wider spread, higher speed).</summary>
        public const float GritSpeedup = 3f;

        /// <summary>Crew, fuel and salt for one truck working one hour, cents.</summary>
        public const long CentsPerTruckHour = 15_000;

        /// <summary>Keeping one truck ready (lease, a share of the depot and the salt store), cents a month.</summary>
        public const long FleetCentsPerTruckMonth = 150_000;

        /// <summary>Slowest the snow makes road users on a segment, against a clear road.</summary>
        public const float MinSpeedFactor = 0.35f;

        /// <summary>Speed kept on black ice or icy ruts.</summary>
        public const float IceSpeedFactor = 0.7f;

        /// <summary>Trucks in the fleet at a service level.</summary>
        public static int Trucks(WinterServiceLevel level) => level switch
        {
            WinterServiceLevel.Basic => 2,
            WinterServiceLevel.Standard => 5,
            WinterServiceLevel.Full => 12,
            _ => 0,
        };

        /// <summary>The fleet's standing cost, cents a month.</summary>
        public static long FleetMonthlyCents(WinterServiceLevel level) => Trucks(level) * FleetCentsPerTruckMonth;

        /// <summary>
        /// Which round of the service a road is in: 0 motorways and trunk roads,
        /// 1 main roads, rural roads and collectors, 2 local streets; -1 for
        /// footways, which the trucks leave alone.
        /// </summary>
        public static int PriorityOf(RoadClass roadClass) => roadClass switch
        {
            RoadClass.Motorway or RoadClass.Trunk => 0,
            RoadClass.Arterial or RoadClass.Rural or RoadClass.Collector => 1,
            RoadClass.Local => 2,
            _ => -1,
        };

        /// <summary>Snow (mm of water) at which a road of a priority round gets ploughed: a few cm on motorways, more on local streets.</summary>
        public static float PloughFrom(int priority) => priority switch
        {
            0 => 0.3f,
            1 => 0.8f,
            _ => 1.5f,
        };

        /// <summary>Whether the road is cold and wet enough for black ice (when not gritted).</summary>
        public static bool Icy(in RoadSnowCell c, in WeatherState w) =>
            c.GritHours == 0 && w.Temperature < 0.5f
            && (w.GroundWetness > 0.3f || c.Packed > 0.05f || (w.PrecipitationKind == PrecipitationKind.Sleet && w.PrecipitationRate > 0.05f));

        /// <summary>Whether a road needs salt now: freezing, and snow or wet on it or falling, and no salt left.</summary>
        public static bool NeedsGrit(in RoadSnowCell c, in WeatherState w) =>
            c.GritHours == 0 && w.Temperature < 1f && w.Temperature > SaltWorksDownTo - 5f
            && (w.IsSnowing || w.PrecipitationKind == PrecipitationKind.Sleet || w.GroundWetness > 0.2f || c.Snow + c.Packed > 0.05f);

        /// <summary>
        /// The speed road users keep on a segment against the same road clear
        /// (1): loose snow slows them, packed snow more (half as much when
        /// salted), black ice caps it; never below <see cref="MinSpeedFactor"/>.
        /// </summary>
        public static float SpeedFactor(in RoadSnowCell c, in WeatherState w)
        {
            float packed = c.GritHours > 0 ? 0.5f * c.Packed : c.Packed;
            float f = 1f - 0.12f * c.Snow - 0.15f * packed;
            if (Icy(c, w))
            {
                f = Math.Min(f, IceSpeedFactor);
            }

            return Math.Max(MinSpeedFactor, Math.Min(1f, f));
        }

        /// <summary><see cref="SpeedFactor"/> as the speed lost, thousandths (0 on a clear road), for lanes and quick comparisons.</summary>
        public static int SpeedLossPermille(in RoadSnowCell c, in WeatherState w) =>
            (int)Math.Round((1f - SpeedFactor(c, w)) * 1000f);

        /// <summary>How white the road looks, 0 (bare) to 1 (covered: about 2 cm of snow).</summary>
        public static float Cover(in RoadSnowCell c) => Math.Max(0f, Math.Min(1f, (c.Snow + c.Packed) / 2f));

        /// <summary>
        /// One hour of weather on one road: snow falls, melts and is packed;
        /// salt wears off. <paramref name="sunWm2"/> is the sunshine on the
        /// ground (<see cref="WeatherEffects.SolarIrradiance"/>).
        /// </summary>
        public static void Weather(ref RoadSnowCell c, in WeatherState w, float sunWm2, in RoadSnowRoad road)
        {
            bool salted = c.GritHours > 0 && w.Temperature > SaltWorksDownTo;
            float rate = Math.Max(0f, w.PrecipitationRate);
            float fresh = w.PrecipitationKind == PrecipitationKind.Snow ? rate
                : w.PrecipitationKind == PrecipitationKind.Sleet ? rate * 0.3f
                : 0f;
            if (salted)
            {
                fresh *= 0.4f; // the salt melts the first of it
            }

            c.Snow += fresh;

            float melt = 0f;
            if (w.Temperature > 0f)
            {
                melt += MeltPerDegree * w.Temperature
                    + (w.PrecipitationKind == PrecipitationKind.Rain ? 0.0125f * rate * w.Temperature : 0f);
            }

            if (w.Temperature > SunMeltBelow)
            {
                melt += SunMelt * Math.Max(0f, sunWm2);
            }

            if (salted)
            {
                melt += SaltMelt;
            }

            float fromLoose = Math.Min(c.Snow, melt);
            c.Snow -= fromLoose;
            c.Packed = Math.Max(0f, c.Packed - (melt - fromLoose));

            // Wheels pack the loose snow: a few cars a lane pack a few per cent of it an hour, a busy road half.
            if (c.Snow > 0f && road.Users > 0)
            {
                float k = Math.Min(0.5f, 0.04f * road.Users / Math.Max(1f, road.Lanes));
                float packed = c.Snow * k;
                c.Snow -= packed;
                c.Packed += packed;
            }

            if (c.GritHours > 0)
            {
                int wash = w.PrecipitationKind == PrecipitationKind.Rain && rate > 1f ? 3 : 1;
                c.GritHours = (byte)Math.Max(0, c.GritHours - wash);
            }

            if (c.Snow < 0.01f)
            {
                c.Snow = 0f;
            }

            if (c.Packed < 0.01f)
            {
                c.Packed = 0f;
            }
        }

        /// <summary>
        /// One hour of the winter service: the fleet ploughs roads with snow
        /// over the round's threshold and grits freezing ones, round by round
        /// (<see cref="PriorityOf"/>), in segment order within a round, until
        /// the hour's work is used up. A road started is finished.
        /// </summary>
        public static WinterWork Service(RoadSnowCell[] cells, RoadSnowRoad[] roads, int count, in WeatherState w, WinterServiceLevel level)
        {
            var work = new WinterWork();
            int trucks = Trucks(level);
            if (trucks == 0 || count == 0)
            {
                return work;
            }

            float capacity = trucks * PloughLaneKmPerTruckHour;
            float left = capacity;
            for (int round = 0; round <= 2 && left > 0f; round++)
            {
                for (int i = 0; i < count && left > 0f; i++)
                {
                    if (PriorityOf(roads[i].Class) != round)
                    {
                        continue;
                    }

                    ref RoadSnowCell c = ref cells[i];
                    bool plough = c.Snow + c.Packed >= PloughFrom(round);
                    bool grit = NeedsGrit(c, w);
                    if (!plough && !grit)
                    {
                        continue;
                    }

                    float km = Math.Max(0f, roads[i].LaneKm);
                    if (plough)
                    {
                        c.Snow = Math.Min(c.Snow, 0.1f);
                        c.Packed *= 0.5f;
                        left -= km;
                        work.Ploughed++;
                        work.PloughedLaneKm += km;
                    }

                    if (grit)
                    {
                        c.GritHours = GritLasts;
                        left -= km / GritSpeedup;
                        work.Gritted++;
                        work.GrittedLaneKm += km;
                    }
                }
            }

            work.TruckHours = Math.Min(trucks, (capacity - Math.Max(0f, left)) / PloughLaneKmPerTruckHour);
            work.CostCents = (long)Math.Round(work.TruckHours * CentsPerTruckHour);
            return work;
        }

        /// <summary>One hour on every road: the weather (<see cref="Weather"/>), then the service (<see cref="Service"/>).</summary>
        public static WinterWork Step(RoadSnowCell[] cells, RoadSnowRoad[] roads, int count, in WeatherState w, float sunWm2, WinterServiceLevel level)
        {
            for (int i = 0; i < count; i++)
            {
                Weather(ref cells[i], w, sunWm2, roads[i]);
            }

            return Service(cells, roads, count, w, level);
        }

        /// <summary>Whether an hour could change any road: snow or salt lying, or snow, sleet or frost on wet ground now.</summary>
        public static bool Matters(in WeatherState w, bool anyLying) =>
            anyLying || w.PrecipitationKind == PrecipitationKind.Snow || w.PrecipitationKind == PrecipitationKind.Sleet
            || (w.Temperature < 1f && w.GroundWetness > 0.2f);
    }
}
