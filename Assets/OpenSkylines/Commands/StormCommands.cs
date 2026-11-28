using OpenSkylines.Core.Disasters;
using OpenSkylines.Simulation.Disasters;
using Unity.Entities;

namespace OpenSkylines.Commands
{
    /// <summary>
    /// Sets the city's storm readiness (issue #348, <see cref="StormReadiness"/>):
    /// keep the trees trimmed back from the overhead pole lines (fewer lines
    /// brought down, paid by the kilometre a year), and call in extra line
    /// crews when an orange or red warning is out or many lines are down
    /// (lines mended sooner, paid by the hour they work). Unset fields keep
    /// what the city has. The grid's operator decides
    /// (<see cref="Core.Politics.Permissions.UtilitiesOperator"/>).
    /// </summary>
    public sealed class SetStormReadinessCommand : ISimCommand
    {
        public bool? TrimmedLines;
        public bool? StandbyCrews;

        public bool Done { get; private set; }

        public void Apply(EntityManager entityManager, ulong tick)
        {
            Done = true;
            StormReadiness r = StormSession.Lines.Readiness;
            if (TrimmedLines is bool trimmed) r.TrimmedLines = trimmed;
            if (StandbyCrews is bool standby) r.StandbyCrews = standby;
            StormSession.Lines.Readiness = r;
        }
    }
}
