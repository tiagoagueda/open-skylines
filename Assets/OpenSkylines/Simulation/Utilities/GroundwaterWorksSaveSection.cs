using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Utilities;

namespace OpenSkylines.Simulation.Utilities
{
    /// <summary>
    /// Digging below the water table (issue #234): how far the ground has
    /// sunk in each cell of the groundwater layer, and the state of the works
    /// below the table (pumps, standing water, digs still being dewatered),
    /// as <see cref="GroundwaterWorks.Write"/> writes them. Read after the
    /// groundwater, onto its grid; a save made before this existed starts
    /// with nothing sunk and the city's works taken as built.
    /// </summary>
    [SaveSection]
    public sealed class GroundwaterWorksSaveSection : SaveSection
    {
        public override string Id => "utilities.groundwater-works";
        /// <summary>2 (issue #572): the settlement damage each work and building has been assessed at.</summary>
        public override int Version => GroundwaterWorks.Layout;

        /// <summary>After the groundwater (155).</summary>
        public override int Order => 156;

        public override void Write(SaveWriter w) => GroundwaterWorksSession.Works.Write(w.Out);

        public override void Read(SaveReader r)
        {
            GroundwaterWorksSession.Reset();
            if (!GroundwaterWorksSession.Works.Read(r.In, GroundwaterSession.Field, r.Version))
            {
                r.Warnings?.Add("The sunken ground was saved for a map of another size; it is forgotten.");
            }
        }

        public override void ReadMissing(SaveReader r) => GroundwaterWorksSession.Reset();
    }
}
