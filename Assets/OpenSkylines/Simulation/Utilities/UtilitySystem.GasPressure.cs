using System.Collections.Generic;
using OpenSkylines.Core.Networks;
using OpenSkylines.Core.Utilities;
using Unity.Collections;
using Unity.Entities;

namespace OpenSkylines.Simulation.Utilities
{
    /// <summary>
    /// Gas pressure tiers in the utility solve (issue #254, <see cref="GasPressure"/>):
    /// every gas point and road junction has a node at the pipeline's pressure
    /// and one at the mains'; lines join the nodes of their own tier, sources
    /// feed both at their site, and regulating stations join the two up to
    /// their capacity. Power plants take gas from the pipeline only; industry
    /// from a main, else straight off the pipeline.
    /// </summary>
    public partial class UtilitySystem
    {
        /// <summary>
        /// The node a flow source feeds. A gas source feeds the pipeline's node
        /// at its point, and through its own regulators, up to what it supplies,
        /// the mains' node there: a city gate or a well serves mains laid from its site.
        /// </summary>
        static int FlowSourceNode(Builder b, in FacilityRef f, in UtilityPoint point, long capacity)
        {
            if (f.Type.Kind != UtilityKind.Gas)
            {
                return b.NodeOf(f.Data.PointA, point);
            }

            int high = b.NodeOf(f.Data.PointA, point, GasPressureTier.Transmission);
            int low = b.NodeOf(f.Data.PointA, point, GasPressureTier.Distribution);
            GasPressure.AddRegulator(b.Graph, high, low, capacity, f.Entity.Index);
            return high;
        }

        /// <summary>
        /// Pressure regulating stations: the pipeline's node at either of its
        /// points joins the mains' node there up to its capacity; the station's
        /// two points are one site (a regulator a save migrated has one point for both).
        /// </summary>
        static void AddGasRegulators(List<FacilityRef> facilities, Dictionary<Entity, int> pointIndex, NativeArray<UtilityPoint> points, Builder gas)
        {
            foreach (FacilityRef f in facilities)
            {
                if (!GasPressure.IsRegulator(f.Type) || !Point(f.Data.PointA, pointIndex, out int pa))
                {
                    continue;
                }

                int highA = gas.NodeOf(f.Data.PointA, points[pa], GasPressureTier.Transmission);
                int lowA = gas.NodeOf(f.Data.PointA, points[pa], GasPressureTier.Distribution);
                if (f.Data.PointB != f.Data.PointA && Point(f.Data.PointB, pointIndex, out int pb))
                {
                    int highB = gas.NodeOf(f.Data.PointB, points[pb], GasPressureTier.Transmission);
                    int lowB = gas.NodeOf(f.Data.PointB, points[pb], GasPressureTier.Distribution);
                    // The station's own pipework between its inlet and outlet ends, at each pressure.
                    if (highB != highA) gas.Graph.AddLine(highA, highB, long.MaxValue / 4, 1, tag: f.Entity.Index);
                    if (lowB != lowA) gas.Graph.AddLine(lowA, lowB, long.MaxValue / 4, 1, tag: f.Entity.Index);
                }

                long capacity = f.Data.CapacityOverride > 0 ? f.Data.CapacityOverride : f.Type.Capacity;
                GasPressure.AddRegulator(gas.Graph, highA, lowA, capacity, f.Entity.Index);
            }
        }

        /// <summary>
        /// A building's gas connection: to a main within reach; for industry
        /// with none, straight off the pipeline through its own metering
        /// station (issue #254). -1 where neither reaches it.
        /// </summary>
        static int AttachGasUser(Builder gas, in UtilityConsumer c)
        {
            int node = gas.Attach(c.ServicePoint, ServiceReach, e => e.Taps && !e.HighPressure);
            if (node < 0 && GasPressure.MayTapTransmission(c.Category))
            {
                node = gas.Attach(c.ServicePoint, ServiceReach, e => e.HighPressure && !e.Enclosed);
            }

            return node;
        }
    }
}
