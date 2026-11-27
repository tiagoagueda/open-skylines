using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Roads.Lanes;
using OpenSkylines.Simulation.Roads;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Commands
{
    /// <summary>
    /// The lane connector (issue #160): joins or parts two lanes across the junction
    /// nearest <see cref="Point"/>, overriding the game's connections there. The lane
    /// coming in is lane <see cref="FromLane"/> (its index in the road's cross-section,
    /// left to right looking the way the road was drawn; a turn pocket has its median's)
    /// of the road leaving the junction towards <see cref="FromTowards"/>; the lane going
    /// out is lane <see cref="ToLane"/> of the road towards <see cref="ToTowards"/>.
    /// Points, not entities, so replays do not depend on entity ids. Kept with the
    /// junction (<see cref="Core.Roads.JunctionLaneRule"/>) and saved. Refused, with a
    /// <see cref="Refusal"/>, when the lanes cannot be joined (kinds that do not join, a
    /// U-turn, a banned turn) or the result would leave a lane with no way on or in, or
    /// run two lanes from one road into one lane or across each other
    /// (<see cref="LaneNetworkBuilder.SetLaneConnection"/>).
    /// </summary>
    public sealed class SetLaneConnectionCommand : ISimCommand, IWorldGovernedCommand
    {
        /// <summary>Junctions on the state's roads are the state's to set; others the traffic office's.</summary>
        public string PermissionIn(EntityManager em) => JunctionArms.PermissionAt(em, Point, SetJunctionCommand.Radius);

        public readonly float3 Point;
        public readonly float3 FromTowards;
        public readonly int FromLane;
        public readonly float3 ToTowards;
        public readonly int ToLane;

        /// <summary>True to join the lanes, false to part them.</summary>
        public readonly bool Connected;

        public bool Applied { get; private set; }

        /// <summary>What was wrong when refused; <see cref="LaneConnectionProblem.None"/> when applied.</summary>
        public LaneConnectionProblem Problem { get; private set; }

        /// <summary>Why the command did nothing, in English for the UI to translate; null when applied.</summary>
        public string Refusal { get; private set; }

        public SetLaneConnectionCommand(float3 point, float3 fromTowards, int fromLane, float3 toTowards, int toLane, bool connected)
        {
            Point = point;
            FromTowards = fromTowards;
            FromLane = fromLane;
            ToTowards = toTowards;
            ToLane = toLane;
            Connected = connected;
        }

        public void Apply(EntityManager em, ulong tick)
        {
            Entity node = RoadNetworkEditor.FindNode(em, Point, SetJunctionCommand.Radius);
            if (node == Entity.Null)
            {
                Refusal = Translations.Mark("There is no junction there.");
                return;
            }

            Entity from = JunctionEditor.ArmTowards(em, node, FromTowards);
            Entity to = JunctionEditor.ArmTowards(em, node, ToTowards);
            Applied = LaneConnectionEditor.SetConnection(em, node, from, FromLane, to, ToLane, Connected, out LaneConnectionProblem problem);
            if (!Applied)
            {
                Problem = problem == LaneConnectionProblem.None ? LaneConnectionProblem.NoSuchLane : problem;
                Refusal = RefusalFor(Problem);
            }
        }

        /// <summary>Why the lane connector refuses a change, in English for the UI to translate.</summary>
        public static string RefusalFor(LaneConnectionProblem problem) => problem switch
        {
            LaneConnectionProblem.NoSuchLane => Translations.Mark("That lane is not at this junction."),
            LaneConnectionProblem.CannotConnect => Translations.Mark("Those lanes cannot be joined here."),
            LaneConnectionProblem.LanesMerge => Translations.Mark("Two lanes from one road would run into one lane inside the junction."),
            LaneConnectionProblem.LanesCross => Translations.Mark("Two lanes from one road would cross each other inside the junction."),
            LaneConnectionProblem.LaneStranded => Translations.Mark("A lane coming in would have nowhere to go."),
            LaneConnectionProblem.LaneUnreached => Translations.Mark("A lane going out would be reached from nowhere."),
            _ => null,
        };
    }

    /// <summary>
    /// A turn ban (issue #161): bans, or lifts the ban on, the movement across the junction
    /// nearest <see cref="Point"/> from the road towards <see cref="FromTowards"/> to the road
    /// towards <see cref="ToTowards"/> (the same road for a U-turn), for <see cref="Vehicles"/>
    /// (none: every vehicle; <c>VehicleMask.Lorry</c> for "no left turn for lorries", and
    /// buses stay exempt). The movement's ban is replaced. Kept with the junction's lane rules
    /// (<see cref="Core.Roads.JunctionLaneRule"/>) and saved; the lane connector's reset keeps
    /// it, the junction panel's reset drops it. Refused, with a <see cref="Refusal"/>, when
    /// the junction has no such movement or the ban would leave a lane with no way on or in.
    /// Points, not entities, so replays do not depend on entity ids.
    /// </summary>
    public sealed class SetTurnBanCommand : ISimCommand, IWorldGovernedCommand
    {
        /// <summary>Junctions on the state's roads are the state's to set; others the traffic office's.</summary>
        public string PermissionIn(EntityManager em) => JunctionArms.PermissionAt(em, Point, SetJunctionCommand.Radius);

        public readonly float3 Point;
        public readonly float3 FromTowards;
        public readonly float3 ToTowards;

        /// <summary>Who the ban is for; none for every vehicle.</summary>
        public readonly VehicleMask Vehicles;

        /// <summary>True to ban the movement, false to lift its ban.</summary>
        public readonly bool Banned;

        public bool Applied { get; private set; }

        /// <summary>What was wrong when refused; <see cref="LaneConnectionProblem.None"/> when applied.</summary>
        public LaneConnectionProblem Problem { get; private set; }

        /// <summary>Why the command did nothing, in English for the UI to translate; null when applied.</summary>
        public string Refusal { get; private set; }

        public SetTurnBanCommand(float3 point, float3 fromTowards, float3 toTowards, VehicleMask vehicles, bool banned)
        {
            Point = point;
            FromTowards = fromTowards;
            ToTowards = toTowards;
            Vehicles = vehicles;
            Banned = banned;
        }

        public void Apply(EntityManager em, ulong tick)
        {
            Entity node = RoadNetworkEditor.FindNode(em, Point, SetJunctionCommand.Radius);
            if (node == Entity.Null)
            {
                Refusal = Translations.Mark("There is no junction there.");
                return;
            }

            Entity from = JunctionEditor.ArmTowards(em, node, FromTowards);
            Entity to = JunctionEditor.ArmTowards(em, node, ToTowards);
            Applied = LaneConnectionEditor.SetTurnBan(em, node, from, to, Vehicles, Banned, out LaneConnectionProblem problem);
            if (!Applied)
            {
                Problem = problem == LaneConnectionProblem.None ? LaneConnectionProblem.NoSuchLane : problem;
                Refusal = RefusalFor(Problem);
            }
        }

        /// <summary>Why a turn ban is refused, in English for the UI to translate.</summary>
        public static string RefusalFor(LaneConnectionProblem problem) => problem switch
        {
            LaneConnectionProblem.NoSuchLane or LaneConnectionProblem.CannotConnect => Translations.Mark("There is no such turn at this junction."),
            LaneConnectionProblem.LaneStranded => Translations.Mark("Vehicles on a lane coming in would have nowhere to go: ban fewer turns, or make the road one-way."),
            LaneConnectionProblem.LaneUnreached => Translations.Mark("A road would be reached from nowhere: make it one-way instead."),
            _ => SetLaneConnectionCommand.RefusalFor(problem),
        };
    }

    /// <summary>
    /// Gives the junction nearest a point back the game's lane connections: drops the
    /// lane connector's rules (issue #160), keeps movement rules such as turn bans.
    /// </summary>
    public sealed class ResetLaneConnectionsCommand : ISimCommand, IWorldGovernedCommand
    {
        /// <summary>Junctions on the state's roads are the state's to set.</summary>
        public string PermissionIn(EntityManager em) => JunctionArms.PermissionAt(em, Point, SetJunctionCommand.Radius);

        public readonly float3 Point;

        public bool Applied { get; private set; }

        public ResetLaneConnectionsCommand(float3 point) => Point = point;

        public void Apply(EntityManager em, ulong tick) =>
            Applied = LaneConnectionEditor.ClearConnections(em, RoadNetworkEditor.FindNode(em, Point, SetJunctionCommand.Radius));
    }
}
