using OpenSkylines.Core.Politics;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Roads.Lanes;
using OpenSkylines.Simulation.Roads;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Commands
{
    /// <summary>
    /// Sets how the junction nearest a point is controlled: traffic lights, a
    /// priority road, an all-way stop, no signs, a roundabout rule, a toll barrier
    /// or an electronic toll gantry, with signal timings and the toll. With
    /// <see cref="AlongRoad"/> a point along a road makes a node there first (for
    /// a toll or a light-controlled crossing). Addressed by position so replays do
    /// not depend on entity ids.
    /// </summary>
    public sealed class SetJunctionCommand : ISimCommand, IWorldGovernedCommand
    {
        /// <summary>Junctions on the state's roads, and tolls on them, are the state's to set.</summary>
        public string PermissionIn(EntityManager em) => JunctionArms.PermissionAt(em, Point, AlongRoad ? RoadSpec.SnapRadius : Radius);

        /// <summary>How close to a node the point must be, in metres.</summary>
        public const float Radius = 16f;

        public readonly float3 Point;
        public readonly JunctionSettings Settings;
        public readonly bool AlongRoad;

        public bool Applied { get; private set; }

        /// <summary>Why the command did nothing, in English for the UI to translate; null when applied.</summary>
        public string Refusal { get; private set; }

        public SetJunctionCommand(float3 point, JunctionSettings settings, bool alongRoad = false)
        {
            Point = point;
            Settings = settings;
            AlongRoad = alongRoad;
        }

        public void Apply(EntityManager em, ulong tick)
        {
            Entity node = RoadNetworkEditor.FindNode(em, Point, Radius);
            if (node == Entity.Null && AlongRoad)
            {
                node = RoadNetworkEditor.NodeAt(em, Point, RoadSpec.SnapRadius);
            }

            if (node == Entity.Null)
            {
                Refusal = "There is no junction there.";
                return;
            }

            int arms = JunctionArms.VehicleArms(em, node);
            if (Settings.Override && !JunctionSettings.Allowed(Settings.Control, arms))
            {
                Refusal = Settings.IsToll
                    ? "A toll goes on a road between two others, not at a junction."
                    : "That needs a junction of three or more roads.";
                return;
            }

            Applied = JunctionEditor.Set(em, node, Settings);
        }
    }

    /// <summary>
    /// Sets one road's rule where it meets the junction nearest a point: priority,
    /// yield, stop, or the game's choice, and its pedestrian crossing. The road is
    /// the one leaving the junction towards <see cref="Towards"/>.
    /// </summary>
    public sealed class SetJunctionArmCommand : ISimCommand, IWorldGovernedCommand
    {
        /// <summary>Junctions on the state's roads are the state's to set.</summary>
        public string PermissionIn(EntityManager em) => JunctionArms.PermissionAt(em, Point, SetJunctionCommand.Radius);

        public readonly float3 Point;
        public readonly float3 Towards;
        public readonly ArmSettings Arm;

        public bool Applied { get; private set; }

        public SetJunctionArmCommand(float3 point, float3 towards, ArmSettings arm)
        {
            Point = point;
            Towards = towards;
            Arm = arm;
        }

        public void Apply(EntityManager em, ulong tick)
        {
            Entity node = RoadNetworkEditor.FindNode(em, Point, SetJunctionCommand.Radius);
            if (node == Entity.Null)
            {
                return;
            }

            Entity segment = JunctionEditor.ArmTowards(em, node, Towards);
            Applied = JunctionEditor.SetArm(em, node, segment, Arm);
        }
    }

    /// <summary>Gives the junction nearest a point back to the game: its own control, rules and crossings.</summary>
    public sealed class ResetJunctionCommand : ISimCommand, IWorldGovernedCommand
    {
        /// <summary>Junctions on the state's roads are the state's to set.</summary>
        public string PermissionIn(EntityManager em) => JunctionArms.PermissionAt(em, Point, SetJunctionCommand.Radius);

        public readonly float3 Point;

        public bool Applied { get; private set; }

        public ResetJunctionCommand(float3 point) => Point = point;

        public void Apply(EntityManager em, ulong tick) =>
            Applied = JunctionEditor.Reset(em, RoadNetworkEditor.FindNode(em, Point, SetJunctionCommand.Radius));
    }

    /// <summary>Counts at a node, for which controls fit.</summary>
    public static class JunctionArms
    {
        /// <summary>Roads at the node with lanes for vehicles.</summary>
        public static int VehicleArms(EntityManager em, Entity node)
        {
            int count = 0;
            foreach (NodeSegment s in em.GetBuffer<NodeSegment>(node, isReadOnly: true))
            {
                CrossSection section = SegmentCrossSection.Read(em, s.Segment);
                if (section.Has(LaneType.Driving) || section.Has(LaneType.Bus))
                {
                    count++;
                }
            }

            return count;
        }

        /// <summary>True when any road at the node is the state's (a trunk road or a motorway, per the ruleset).</summary>
        public static bool AnyStateRoad(EntityManager em, Entity node)
        {
            foreach (NodeSegment s in em.GetBuffer<NodeSegment>(node, isReadOnly: true))
            {
                if (RoadCosts.IsState(SegmentCrossSection.Read(em, s.Segment)))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// What changing the junction nearest a point needs: <see cref="Permissions.StateRoads"/>
        /// when any of its roads is the state's, otherwise <see cref="Permissions.RoadsTraffic"/>.
        /// With no junction there yet (a toll or a crossing along a road), the road
        /// within <paramref name="roadRadius"/> decides.
        /// </summary>
        public static string PermissionAt(EntityManager em, float3 point, float roadRadius)
        {
            Entity node = RoadNetworkEditor.FindNode(em, point, SetJunctionCommand.Radius);
            if (node == Entity.Null)
            {
                return RoadCharges.PermissionAt(em, point, roadRadius, Permissions.RoadsTraffic);
            }

            return AnyStateRoad(em, node) ? Permissions.StateRoads : Permissions.RoadsTraffic;
        }
    }
}
