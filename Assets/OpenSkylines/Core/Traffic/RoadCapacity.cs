using System;
using System.Collections.Generic;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Roads.Lanes;

namespace OpenSkylines.Core.Traffic
{
    /// <summary>How full a road is at its busiest hour.</summary>
    public enum RoadLoad : byte
    {
        Fine,

        /// <summary>Close to what it can carry.</summary>
        Near,

        /// <summary>More than it can carry: queues.</summary>
        Over,
    }

    /// <summary>What of a road's cross-section an upgrade is chosen by.</summary>
    public readonly struct RoadShapeFacts
    {
        public readonly string Id;
        public readonly RoadClass Class;

        /// <summary>Lanes of general traffic and bus lanes each way.</summary>
        public readonly int Forward, Backward;

        public readonly bool Walkways, Tram, BusLanes, Paved;

        /// <summary>Total width, metres.</summary>
        public readonly float Width;

        public RoadShapeFacts(string id, RoadClass roadClass, int forward, int backward, bool walkways, bool tram, bool busLanes, bool paved, float width)
        {
            Id = id;
            Class = roadClass;
            Forward = forward;
            Backward = backward;
            Walkways = walkways;
            Tram = tram;
            BusLanes = busLanes;
            Paved = paved;
            Width = width;
        }

        public bool OneWay => (Forward == 0) != (Backward == 0);

        /// <summary>
        /// Vehicles an hour its weaker direction carries: its lanes that way at
        /// its class's flow a lane (<see cref="RoadLinkCapacity.VehiclesPerHourPerLane"/>).
        /// </summary>
        public int PerDirection
        {
            get
            {
                int lanes = Forward == 0 ? Backward : Backward == 0 ? Forward : Math.Min(Forward, Backward);
                return lanes * RoadLinkCapacity.VehiclesPerHourPerLane(Class);
            }
        }
    }

    /// <summary>
    /// Which roads are close to their capacity, and what to rebuild them as
    /// (issue #729). Read from the road's busiest hour
    /// (<see cref="TrafficByHour{TKey}"/>): how many vehicles are on it for each
    /// kilometre of lane, and how fast they go against the speed they could.
    /// A lane carries most near 30 vehicles a kilometre; a queue at a standstill
    /// holds about 140.
    /// </summary>
    public static class RoadCapacity
    {
        /// <summary>Slower than this share of free speed, with traffic enough, a road is near capacity; and over it.</summary>
        public const float NearShare = 0.6f, OverShare = 0.35f;

        /// <summary>The vehicles a lane-kilometre a slow road needs to count as near, and over, capacity (below, it only waits at a junction).</summary>
        public const float NearSlowDensity = 15f, OverSlowDensity = 25f;

        /// <summary>This full, a road is near, and over, capacity at any speed.</summary>
        public const float NearDensity = 35f, OverDensity = 60f;

        /// <summary>Fewer vehicles than this on it at a time never count: a car or two do not fill a short street.</summary>
        public const float MinVehicles = 3f;

        /// <summary>A shorter road counts as this long, metres.</summary>
        public const float MinLengthMetres = 50f;

        /// <summary>An upgrade must carry at least this many times what the road does.</summary>
        public const float WorthwhileGain = 1.2f;

        public static RoadLoad LoadOf(in RoadPeak peak, int lanes, float lengthMetres)
        {
            if (!peak.Seen || lanes <= 0 || peak.Vehicles < MinVehicles)
            {
                return RoadLoad.Fine;
            }

            float density = peak.Vehicles / (lanes * Math.Max(MinLengthMetres, lengthMetres) / 1000f);
            if (density >= OverDensity || (peak.Share < OverShare && density >= OverSlowDensity))
            {
                return RoadLoad.Over;
            }

            return density >= NearDensity || (peak.Share < NearShare && density >= NearSlowDensity) ? RoadLoad.Near : RoadLoad.Fine;
        }

        /// <summary>
        /// The road to rebuild <paramref name="road"/> as: of those like it (one-way
        /// or not, motorway or not, keeping its pavements, tram track and bus
        /// lanes, and paved) that carry clearly more each way, the one that adds
        /// least, then the narrowest. Null when none does: another road or public
        /// transport beside it is what helps.
        /// </summary>
        public static string SuggestUpgrade(in RoadShapeFacts road, IEnumerable<RoadShapeFacts> candidates)
        {
            string best = null;
            int bestCapacity = int.MaxValue;
            float bestWidth = float.MaxValue;
            foreach (RoadShapeFacts c in candidates)
            {
                if (c.Id == road.Id || c.Class == RoadClass.Footway || !c.Paved || c.OneWay != road.OneWay
                    || (c.Class == RoadClass.Motorway) != (road.Class == RoadClass.Motorway)
                    || (road.Walkways && !c.Walkways) || c.Tram != road.Tram || (road.BusLanes && !c.BusLanes))
                {
                    continue;
                }

                int capacity = c.PerDirection;
                if (capacity < road.PerDirection * WorthwhileGain)
                {
                    continue;
                }

                if (capacity < bestCapacity || (capacity == bestCapacity && c.Width < bestWidth))
                {
                    best = c.Id;
                    bestCapacity = capacity;
                    bestWidth = c.Width;
                }
            }

            return best;
        }
    }
}
