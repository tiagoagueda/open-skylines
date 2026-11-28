using OpenSkylines.Core.Saving;

namespace OpenSkylines.Simulation.Utilities
{
    /// <summary>
    /// The rivers' water account (issue #393, <see cref="RiverFlowSession"/>):
    /// whether the rivers have started, the weather gathered since the last
    /// step, the month the land cover was read, the exchanges for the next
    /// step, then each stretch's soil, groundwater, quick and channel stores,
    /// flows and yearly figures (<see cref="Core.Terrain.RiverFlow.Write"/>).
    /// The network itself is worked out again from the map's river lines; a
    /// save made for other rivers (the map changed) starts them afresh. A
    /// save without it starts the rivers warm on the next solve.
    /// </summary>
    [SaveSection]
    public sealed class RiverFlowSaveSection : SaveSection
    {
        public override string Id => "utilities.river-flow";
        public override int Version => 1;

        /// <summary>After the map, the utility networks and the groundwater.</summary>
        public override int Order => 157;

        public override void Write(SaveWriter w) => RiverFlowSession.Write(w.Out);

        public override void Read(SaveReader r)
        {
            if (!RiverFlowSession.Read(r.In))
            {
                r.Warnings?.Add("The rivers were saved for other river lines; their flow starts again from the season.");
            }
        }

        public override void ReadMissing(SaveReader r) => RiverFlowSession.Reset();
    }
}
