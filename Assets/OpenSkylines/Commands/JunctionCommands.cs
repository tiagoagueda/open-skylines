using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Politics;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Roads.Lanes;
using OpenSkylines.Core.Terrain;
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

    /// <summary>
    /// One movement of a signal stage as <see cref="SetSignalStagesCommand"/> names it: from
    /// the road leaving the junction towards <see cref="FromTowards"/> to the one towards
    /// <see cref="ToTowards"/>, or (<see cref="Crossing"/>) the pedestrian crossing over the
    /// first. Points, not entities, so replays do not depend on entity ids.
    /// </summary>
    public struct SignalMovementEdit
    {
        public float3 FromTowards;
        public float3 ToTowards;
        public bool Crossing;

        /// <summary>Allowed but giving way to the stage's protected movements (a left turn on a plain green).</summary>
        public bool Yield;
    }

    /// <summary>One stage of a signal plan the player edits: its green (0 for the junction's) and its movements.</summary>
    public sealed class SignalStageEdit
    {
        public int GreenMs;
        public readonly List<SignalMovementEdit> Movements = new List<SignalMovementEdit>();
    }

    /// <summary>
    /// Sets the signal stages of the junction nearest a point (issue #162): which
    /// movements go in each stage, protected or giving way, and each stage's green, in
    /// order. No stages gives the junction back the game's. The stages are kept with the
    /// junction and used whenever it has traffic lights; movements whose roads are gone
    /// are dropped, and a protected movement that conflicts with one already protected in
    /// its stage gives way instead (<c>LaneNetworkBuilder.MakePlayerStages</c>).
    /// </summary>
    public sealed class SetSignalStagesCommand : ISimCommand, IWorldGovernedCommand
    {
        /// <summary>Junctions on the state's roads are the state's to set.</summary>
        public string PermissionIn(EntityManager em) => JunctionArms.PermissionAt(em, Point, SetJunctionCommand.Radius);

        public readonly float3 Point;
        public readonly IReadOnlyList<SignalStageEdit> Stages;

        public bool Applied { get; private set; }

        /// <summary>Why the command did nothing, in English for the UI to translate; null when applied.</summary>
        public string Refusal { get; private set; }

        public SetSignalStagesCommand(float3 point, IReadOnlyList<SignalStageEdit> stages)
        {
            Point = point;
            Stages = stages;
        }

        public void Apply(EntityManager em, ulong tick)
        {
            Entity node = RoadNetworkEditor.FindNode(em, Point, SetJunctionCommand.Radius);
            if (node == Entity.Null)
            {
                Refusal = Translations.Mark("There is no junction there.");
                return;
            }

            int count = Stages?.Count ?? 0;
            if (count > JunctionEditor.MaxStages)
            {
                Refusal = Translations.Mark("Too many stages.");
                return;
            }

            var stages = new List<JunctionSignalStage>(count);
            var movements = new List<JunctionStageMovement>();
            for (int i = 0; i < count; i++)
            {
                SignalStageEdit stage = Stages[i];
                stages.Add(new JunctionSignalStage { GreenMs = stage?.GreenMs ?? 0 });
                if (stage == null)
                {
                    continue;
                }

                foreach (SignalMovementEdit m in stage.Movements)
                {
                    Entity from = JunctionEditor.ArmTowards(em, node, m.FromTowards);
                    Entity to = m.Crossing ? from : JunctionEditor.ArmTowards(em, node, m.ToTowards);
                    movements.Add(new JunctionStageMovement { Stage = (byte)i, From = from, To = to, Crossing = m.Crossing, Yield = m.Yield });
                }
            }

            Applied = JunctionEditor.SetStages(em, node, stages, movements);
            if (!Applied)
            {
                Refusal = Translations.Mark("Those stages do not fit this junction.");
            }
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

    /// <summary>
    /// Turns the junction nearest a point into a roundabout of the given size,
    /// from the junction panel. The ring is built by <see cref="BuildRoundaboutCommand"/>
    /// (the roundabout tool's command) centred on the junction, priced and paid the
    /// same way; this command only adds the junction's checks and permission. It
    /// refuses, with a <see cref="Reason"/>, when there is no junction of three or
    /// more roads there, when the junction is already on a ring, or when the ring
    /// does not fit (<see cref="RoundaboutPlan.Problem"/>). Addressed by position
    /// so replays do not depend on entity ids.
    /// </summary>
    public sealed class SetJunctionRoundaboutCommand : ISimCommand, IWorldGovernedCommand, IMultiGovernedCommand, IIssuedCommand
    {
        /// <summary>Done as the state (<see cref="BuildRoundaboutCommand.AsState"/>): needs <c>state.grid</c> when a line of the state's would go.</summary>
        public bool AsState { get; set; }

        public System.Collections.Generic.IEnumerable<string> PermissionsIn(EntityManager em)
        {
            yield return PermissionIn(em);
            if (!AsState || Context == TerraformContext.ScenarioEditor) yield break;
            Entity node = RoadNetworkEditor.FindNode(em, Point, SetJunctionCommand.Radius);
            if (node != Entity.Null && RoadNetworkEditor.PlanRoundabout(em, em.GetComponentData<RoadNode>(node).Position, Size).StateLineRefusal != null)
            {
                yield return Permissions.StateGrid;
            }
        }

        public readonly float3 Point;
        public readonly RoundaboutSize Size;
        [Net.RulesOnly(TerraformContext.Game)] public readonly TerraformContext Context;

        public bool Built { get; private set; }

        /// <summary>What was planned, and why it was refused if it was; null when there was no junction to plan on.</summary>
        public RoundaboutPlan Plan { get; private set; }

        /// <summary>What the ring cost its owner, in cents.</summary>
        public long CostCents { get; private set; }

        /// <summary>Why it was not built, in English for the UI to translate; null when built.</summary>
        public string Reason { get; private set; }

        [Net.NotSent] public int Issuer { get; set; } = GovernanceActors.LocalPlayer;

        /// <summary>
        /// The junction's permission (<see cref="JunctionArms.PermissionAt"/>): the
        /// state's when any of its roads is, or when the ring would take in or become
        /// a state road; otherwise the municipality's traffic office's.
        /// </summary>
        public string PermissionIn(EntityManager em)
        {
            string junction = JunctionArms.PermissionAt(em, Point, SetJunctionCommand.Radius);
            if (junction == Permissions.StateRoads)
            {
                return junction;
            }

            Entity node = RoadNetworkEditor.FindNode(em, Point, SetJunctionCommand.Radius);
            return node != Entity.Null && RoadNetworkEditor.PlanRoundabout(em, em.GetComponentData<RoadNode>(node).Position, Size).StateRoad
                ? Permissions.StateRoads
                : junction;
        }

        public SetJunctionRoundaboutCommand(float3 point, RoundaboutSize size) : this(point, size, GameSession.TerraformContext)
        {
        }

        public SetJunctionRoundaboutCommand(float3 point, RoundaboutSize size, TerraformContext context)
        {
            Point = point;
            Size = size;
            Context = context;
        }

        public void Apply(EntityManager em, ulong tick)
        {
            Entity node = RoadNetworkEditor.FindNode(em, Point, SetJunctionCommand.Radius);
            Reason = JunctionArms.RoundaboutRefusal(em, node);
            if (Reason != null)
            {
                return;
            }

            // Centred on the junction itself, so the ring replaces this junction and no other.
            var build = new BuildRoundaboutCommand(em.GetComponentData<RoadNode>(node).Position, Size, Context) { Issuer = Issuer, AsState = AsState };
            build.Apply(em, tick);
            Built = build.Built;
            Plan = build.Plan;
            CostCents = build.CostCents;
            if (!Built)
            {
                Reason = build.Reason ?? JunctionArms.RoundaboutProblem(Plan != null ? Plan.Issue : RoundaboutPlan.Problem.None);
            }
        }
    }

    /// <summary>Counts at a node, for which controls fit.</summary>
    public static class JunctionArms
    {
        /// <summary>
        /// Why the node can't be made a roundabout from the junction panel, in English,
        /// before the ring itself is planned; null when it can be.
        /// </summary>
        public static string RoundaboutRefusal(EntityManager em, Entity node)
        {
            if (node == Entity.Null || !em.Exists(node) || !em.HasComponent<RoadNode>(node))
            {
                return Translations.Mark("There is no junction there.");
            }

            if (OnRing(em, node))
            {
                return Translations.Mark("This junction is already on a roundabout.");
            }

            if (!JunctionSettings.Allowed(IntersectionControl.Roundabout, VehicleArms(em, node)))
            {
                return Translations.Mark("A roundabout needs a junction of three or more roads.");
            }

            return null;
        }

        /// <summary>Why a planned ring does not fit, in English (the roundabout tool says the same); null when it does.</summary>
        public static string RoundaboutProblem(RoundaboutPlan.Problem problem) => problem switch
        {
            RoundaboutPlan.Problem.OutsideMap => Translations.Mark("Leaves the map."),
            RoundaboutPlan.Problem.Water => Translations.Mark("Cannot be built in water."),
            RoundaboutPlan.Problem.OnStructure => Translations.Mark("A bridge or tunnel passes here."),
            RoundaboutPlan.Problem.RoadTooClose => Translations.Mark("A road passes too close to the ring."),
            RoundaboutPlan.Problem.ArmsTooClose => Translations.Mark("Two roads would join the ring too close together. Try a bigger size."),
            RoundaboutPlan.Problem.TramTrack => Translations.Mark("Tram track cannot run through a roundabout yet."),
            RoundaboutPlan.Problem.JunctionTooClose => Translations.Mark("A junction is too close to the ring."),
            _ => null,
        };

        /// <summary>True when one of the node's roads is a roundabout's ring.</summary>
        public static bool OnRing(EntityManager em, Entity node)
        {
            foreach (NodeSegment s in em.GetBuffer<NodeSegment>(node, isReadOnly: true))
            {
                if (RoundaboutDesign.IsRing(SegmentCrossSection.Read(em, s.Segment)))
                {
                    return true;
                }
            }

            return false;
        }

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
        /// What changing the junction nearest a point needs (<see cref="NodePermission"/>):
        /// <see cref="Permissions.StateRoads"/> when any of its roads is the state's,
        /// <see cref="Permissions.StateRail"/> at a level crossing of a state railway,
        /// otherwise <see cref="Permissions.RoadsTraffic"/>.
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

            return NodePermission(em, node);
        }

        /// <summary>
        /// What changing the junction at <paramref name="node"/> needs:
        /// <see cref="Permissions.StateRoads"/> when any of its roads is the
        /// state's, <see cref="Permissions.StateRail"/> when only a state
        /// railway crosses there (a level crossing, issue #329), otherwise
        /// <see cref="Permissions.RoadsTraffic"/>.
        /// </summary>
        public static string NodePermission(EntityManager em, Entity node)
        {
            bool rail = false;
            foreach (NodeSegment s in em.GetBuffer<NodeSegment>(node, isReadOnly: true))
            {
                CrossSection section = SegmentCrossSection.Read(em, s.Segment);
                if (!RoadCosts.IsState(section)) continue;
                if (!RoadCosts.IsRail(section)) return Permissions.StateRoads;
                rail = true;
            }

            return rail ? Permissions.StateRail : Permissions.RoadsTraffic;
        }
    }
}
