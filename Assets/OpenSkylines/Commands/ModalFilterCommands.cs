using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Roads.Lanes;
using OpenSkylines.Simulation.Roads;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Commands
{
    /// <summary>
    /// A modal filter (issue #168): puts bollards, a bus gate or a closure where the road
    /// towards <see cref="Towards"/> meets the junction nearest <see cref="Point"/>, or takes
    /// it away (<see cref="Stopped"/> none). The filter stops <see cref="Stopped"/>
    /// (<see cref="ModalFilters.Stops"/> gives each kind's) between that road and the rest of
    /// the junction; they turn back at it, so the road is still reached from its other end.
    /// Kept on the road (<see cref="Core.Roads.RoadModalFilter"/>) and saved. Refused, with a
    /// <see cref="Refusal"/>, on a one-way road. Points, not entities, so replays do not
    /// depend on entity ids.
    /// </summary>
    public sealed class SetModalFilterCommand : ISimCommand, IWorldGovernedCommand
    {
        /// <summary>Junctions on the state's roads are the state's to set; others the traffic office's.</summary>
        public string PermissionIn(EntityManager em) => JunctionArms.PermissionAt(em, Point, SetJunctionCommand.Radius);

        public readonly float3 Point;
        public readonly float3 Towards;

        /// <summary>The vehicles the filter stops; none to take it away.</summary>
        public readonly VehicleMask Stopped;

        public bool Applied { get; private set; }

        /// <summary>Why the command did nothing, in English for the UI to translate; null when applied.</summary>
        public string Refusal { get; private set; }

        public SetModalFilterCommand(float3 point, float3 towards, VehicleMask stopped)
        {
            Point = point;
            Towards = towards;
            Stopped = stopped;
        }

        public SetModalFilterCommand(float3 point, float3 towards, ModalFilterKind kind)
            : this(point, towards, ModalFilters.Stops(kind))
        {
        }

        public void Apply(EntityManager em, ulong tick)
        {
            Entity node = RoadNetworkEditor.FindNode(em, Point, SetJunctionCommand.Radius);
            if (node == Entity.Null)
            {
                Refusal = Translations.Mark("There is no junction there.");
                return;
            }

            Entity road = JunctionEditor.ArmTowards(em, node, Towards);
            Applied = ModalFilterEditor.Set(em, node, road, Stopped, out ModalFilterProblem problem);
            if (!Applied)
            {
                Refusal = RefusalFor(problem);
            }
        }

        /// <summary>Why a filter is refused, in English for the UI to translate.</summary>
        public static string RefusalFor(ModalFilterProblem problem) => problem switch
        {
            ModalFilterProblem.OneWay => Translations.Mark("A filter needs a road with traffic both ways, so vehicles can turn back at it."),
            ModalFilterProblem.NoSuchRoad => Translations.Mark("That road does not meet this junction."),
            _ => null,
        };
    }
}
