using System;

namespace OpenSkylines.Core.Transit
{
    /// <summary>
    /// How much comfort weighs on the choice of mode and route (issue #178):
    /// crowding aboard (seated, standing, packed), climbing on foot or on a
    /// bike, and waiting at an open stop in bad weather. Every term is in
    /// generalised seconds, time as people feel it, never a bonus: comfort
    /// only adds. Defaults follow the crowding multipliers of transport
    /// appraisal (UK WebTAG A5.3, Wardman and Whelan 2011) and the hill rule
    /// of walkers (Naismith: an hour per 600 m climbed, so 6 s a metre).
    /// </summary>
    public sealed class ComfortParams
    {
        /// <summary>Load, as a share of the seats, at which a seated ride starts to feel crowded.</summary>
        public float CrowdingStartsAtSeatShare = 0.8f;

        /// <summary>How much longer a ride feels with every seat taken (the last people in sit next to someone).</summary>
        public float AllSeatsTakenMultiplier = 1.1f;

        /// <summary>At comfort capacity (every seat taken, about 4 people a m² standing): on average over those seated and standing.</summary>
        public float ComfortLoadMultiplier = 1.4f;

        /// <summary>At crush load (the vehicle's full capacity).</summary>
        public float CrushLoadMultiplier = 2.0f;

        /// <summary>Felt seconds per metre climbed: walking (Naismith's 6 s, a little more for the effort) and cycling.</summary>
        public float WalkClimbSecondsPerMetre = 8f;
        public float BikeClimbSecondsPerMetre = 12f;

        /// <summary>Share of a wait spent in the open (stops without a shelter, platforms without a roof): that part feels the weather as walking does.</summary>
        public float ExposedWaitShare = 0.5f;
    }

    /// <summary>The comfort terms themselves: pure functions, deterministic, never negative.</summary>
    public static class TripComfort
    {
        /// <summary>
        /// How much longer a ride feels at this load (1: no crowding), the
        /// average over the riders aboard, seated or standing: 1 up to
        /// <see cref="ComfortParams.CrowdingStartsAtSeatShare"/> of the seats,
        /// then rising in straight lines through every seat taken, comfort
        /// capacity and crush load, and no further. Vehicles without seat
        /// counts take the comfort capacity as their seats.
        /// </summary>
        public static float CrowdingMultiplier(float load, int seats, int comfortCapacity, int capacity, ComfortParams p = null)
        {
            p ??= Default;
            if (float.IsNaN(load) || load <= 0f)
            {
                return 1f;
            }

            capacity = Math.Max(capacity, Math.Max(comfortCapacity, seats));
            comfortCapacity = comfortCapacity > 0 ? comfortCapacity : capacity;
            seats = seats > 0 ? Math.Min(seats, comfortCapacity) : comfortCapacity;
            if (seats <= 0)
            {
                return 1f;
            }

            float start = seats * Clamp01(p.CrowdingStartsAtSeatShare);
            float m;
            if (load <= start) m = 1f;
            else if (load <= seats) m = Lerp(1f, p.AllSeatsTakenMultiplier, start, seats, load);
            else if (load <= comfortCapacity) m = Lerp(p.AllSeatsTakenMultiplier, p.ComfortLoadMultiplier, seats, comfortCapacity, load);
            else if (load <= capacity) m = Lerp(p.ComfortLoadMultiplier, p.CrushLoadMultiplier, comfortCapacity, capacity, load);
            else m = p.CrushLoadMultiplier;
            return float.IsNaN(m) || m < 1f ? 1f : m;
        }

        /// <summary>Felt seconds of climbing <paramref name="climbMetres"/> on foot, in weather that makes walking feel <paramref name="weather"/> times as long (0 counts as 1).</summary>
        public static float WalkClimbSeconds(float climbMetres, float weather = 1f, ComfortParams p = null) =>
            Climb(climbMetres, (p ?? Default).WalkClimbSecondsPerMetre, weather);

        /// <summary>Felt seconds of climbing <paramref name="climbMetres"/> on a bike, in weather that makes cycling feel <paramref name="weather"/> times as long (0 counts as 1).</summary>
        public static float BikeClimbSeconds(float climbMetres, float weather = 1f, ComfortParams p = null) =>
            Climb(climbMetres, (p ?? Default).BikeClimbSecondsPerMetre, weather);

        /// <summary>Extra felt seconds of waiting <paramref name="waitSeconds"/> partly in the open, in weather that makes walking feel <paramref name="walkWeather"/> times as long.</summary>
        public static float ExposedWaitSeconds(float waitSeconds, float walkWeather, ComfortParams p = null)
        {
            if (!(waitSeconds > 0f) || !(walkWeather > 1f))
            {
                return 0f;
            }

            return waitSeconds * (walkWeather - 1f) * Clamp01((p ?? Default).ExposedWaitShare);
        }

        /// <summary>Metres to climb going from height <paramref name="fromY"/> to <paramref name="toY"/>: the rise, nothing going down.</summary>
        public static float Climb(float fromY, float toY)
        {
            float d = toY - fromY;
            return float.IsNaN(d) || d < 0f ? 0f : d;
        }

        static float Climb(float metres, float secondsPerMetre, float weather)
        {
            if (!(metres > 0f) || !(secondsPerMetre > 0f))
            {
                return 0f;
            }

            return metres * secondsPerMetre * (weather > 0f ? weather : 1f);
        }

        static readonly ComfortParams Default = new ComfortParams();

        static float Clamp01(float x) => float.IsNaN(x) ? 0f : Math.Max(0f, Math.Min(1f, x));

        static float Lerp(float a, float b, float x0, float x1, float x) => x1 <= x0 ? b : a + (b - a) * (x - x0) / (x1 - x0);
    }
}
