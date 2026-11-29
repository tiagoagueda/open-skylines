using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Traffic;
using Unity.Entities;

namespace OpenSkylines.Simulation.Traffic
{
    /// <summary>
    /// Each road's traffic by hour of the day (issue #731,
    /// <see cref="TrafficByHour{TKey}"/>, keyed by segment): after the traffic
    /// takes a measure of its lanes (<see cref="LaneCongestion"/>, every ten
    /// seconds of the movement clock), the vehicles on each road and their speed
    /// go into the calendar hour's mean. Only the cards and the road tool read
    /// it; nothing in the simulation does. Saved by traffic.by-hour.
    /// </summary>
    [UpdateInGroup(typeof(SimulationTickGroup))]
    [UpdateAfter(typeof(TrafficSystem))]
    public partial class TrafficByHourSystem : SystemBase
    {
        public readonly TrafficByHour<Entity> Hours = new TrafficByHour<Entity>();

        /// <summary>The movement tick of the traffic's measure counted last (saved, so a loaded game counts the same ones).</summary>
        public ulong CountedTick { get; set; }

        readonly Dictionary<Entity, TrafficByHour<Entity>.Gathered> m_Now = new Dictionary<Entity, TrafficByHour<Entity>.Gathered>();

        /// <summary>The record of a world's roads, or null when it keeps none.</summary>
        public static TrafficByHour<Entity> Of(World world) =>
            world != null && world.IsCreated ? world.GetExistingSystemManaged<TrafficByHourSystem>()?.Hours : null;

        protected override void OnCreate() => RequireForUpdate<SimClock>();

        protected override void OnUpdate()
        {
            TrafficSystem traffic = World.GetExistingSystemManaged<TrafficSystem>();
            LaneCongestion measure = traffic?.Sim?.Congestion;
            if (measure == null || measure.MeasuredTick == 0 || measure.MeasuredTick == CountedTick)
            {
                return;
            }

            // Only a measure taken now: a loaded or rebuilt traffic keeps the last one's tick but not its counts.
            m_Now.Clear();
            if (!traffic.GatherMeasureBySegment(m_Now))
            {
                return;
            }

            CountedTick = measure.MeasuredTick;
            long hour = SystemAPI.GetSingleton<SimClock>().CalendarMs / GameCalendar.MsPerHour;
            if (hour != Hours.PendingHour)
            {
                EntityManager em = EntityManager;
                Hours.Keep(road => em.Exists(road)); // roads removed since
            }

            Hours.Sample(hour);
            foreach (KeyValuePair<Entity, TrafficByHour<Entity>.Gathered> road in m_Now)
            {
                Hours.Add(road.Key, road.Value.Vehicles, road.Value.ShareSum);
            }
        }
    }
}
