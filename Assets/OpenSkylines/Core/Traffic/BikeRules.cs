using System;
using OpenSkylines.Core.Roads.Lanes;

namespace OpenSkylines.Core.Traffic
{
    /// <summary>
    /// Where cyclists may ride and which way they prefer (issue #174; see
    /// docs/design/TRAFFIC.md, "Cyclists"). Kept apart from the traffic engine so
    /// every router (the lane pathfinder, the multi-modal route graph, bike sharing)
    /// applies the same rules:
    /// <list type="bullet">
    /// <item><b>Where.</b> Cycle lanes and tracks, and the carriageway of any road
    /// but a motorway (in Portugal, as in most of Europe, bicycles may not use
    /// motorways). Motorway lanes lose <see cref="VehicleMask.Bike"/> in the lane
    /// graph (<see cref="AllowedOn"/>), so no turn leads a cyclist onto one.</item>
    /// <item><b>Which way.</b> A cyclist weighs a metre ridden in mixed traffic as
    /// more than a metre on a cycle lane, the more so the faster the cars go
    /// (<see cref="MixedTrafficFactor"/>): routes take a cycle lane or a quiet street
    /// over a busy avenue when the detour is modest.</item>
    /// </list>
    /// Pure arithmetic, the same on every machine.
    /// </summary>
    public static class BikeRules
    {
        /// <summary>Speed limit at and below which mixed traffic costs a cyclist nothing extra, km/h (a 20 zone, a shared street).</summary>
        public const float CalmKmh = 20f;

        /// <summary>Extra weight per km/h of speed limit above <see cref="CalmKmh"/> on a lane shared with cars.</summary>
        public const float PerKmh = 0.015f;

        /// <summary>Heaviest weight a metre in mixed traffic may get.</summary>
        public const float MaxMixedFactor = 2.2f;

        /// <summary>Who may use a lane of <paramref name="type"/> on a road of class <paramref name="roadClass"/>: the lane type's users, without bicycles on a motorway except on a cycle lane of its own.</summary>
        public static VehicleMask AllowedOn(LaneType type, RoadClass roadClass)
        {
            VehicleMask allowed = type.Allowed();
            return BikesBarred(roadClass) && type != LaneType.Biking ? allowed & ~VehicleMask.Bike : allowed;
        }

        /// <summary>Whether bicycles are kept off the carriageway and shoulders of a road of this class.</summary>
        public static bool BikesBarred(RoadClass roadClass) => roadClass == RoadClass.Motorway;

        /// <summary>
        /// How much a metre counts for a cyclist on a lane, as a factor on its riding time:
        /// 1 on a cycle lane or track (<paramref name="cycleLane"/>), and on a lane shared
        /// with cars 1 plus <see cref="PerKmh"/> per km/h of limit above <see cref="CalmKmh"/>,
        /// at most <see cref="MaxMixedFactor"/> (1.15 at 30 km/h, 1.45 at 50, 2.05 at 90).
        /// </summary>
        public static float MixedTrafficFactor(bool cycleLane, float speedLimitMetresPerSecond)
        {
            if (cycleLane)
            {
                return 1f;
            }

            float kmh = speedLimitMetresPerSecond * 3.6f;
            return Math.Min(MaxMixedFactor, 1f + Math.Max(0f, kmh - CalmKmh) * PerKmh);
        }

        /// <summary>Share of the metres cyclists rode that were on cycle lanes and tracks, 0 to 1 (0 when nobody rode).</summary>
        public static double CycleLaneShare(double cycleLaneMetres, double mixedMetres)
        {
            double total = cycleLaneMetres + mixedMetres;
            return total > 0 ? cycleLaneMetres / total : 0;
        }
    }
}
