using System.Collections.Generic;
using OpenSkylines.Core.Traffic;
using Unity.Entities;

namespace OpenSkylines.Simulation.Traffic
{
    public partial class TrafficSystem
    {
        /// <summary>
        /// Adds the lane measure just taken to <paramref name="roads"/> by segment:
        /// its vehicles and their shares of free speed added up (issue #731). False
        /// when there is no traffic on real roads to read.
        /// </summary>
        public bool GatherMeasureBySegment(Dictionary<Entity, TrafficByHour<Entity>.Gathered> roads)
        {
            if (Sim == null || DemoActive || m_LaneSegment == null)
            {
                return false;
            }

            LaneCongestion measure = Sim.Congestion;
            int lanes = System.Math.Min(m_LaneSegment.Length, Sim.Network.Lanes.Count);
            for (int lane = 0; lane < lanes; lane++)
            {
                Entity segment = m_LaneSegment[lane];
                int vehicles = measure.MeasuredVehicles(lane);
                if (segment == Entity.Null || vehicles <= 0)
                {
                    continue;
                }

                roads.TryGetValue(segment, out TrafficByHour<Entity>.Gathered g);
                g.Vehicles += vehicles;
                // A lane's share is blended over its last measures: near enough to what these vehicles kept.
                g.ShareSum += measure.ShareOf(lane) * vehicles;
                roads[segment] = g;
            }

            return true;
        }
    }
}
