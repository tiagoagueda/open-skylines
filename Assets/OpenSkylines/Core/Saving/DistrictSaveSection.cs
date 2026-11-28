using OpenSkylines.Core.Districts;
using OpenSkylines.Core.Terrain;

namespace OpenSkylines.Core.Saving
{
    /// <summary>
    /// The districts' names and colours (<see cref="DistrictSet"/>), and since
    /// version 2 their delivery windows (issue #182; version 1 saves have none). Where
    /// they are is the map's district layer, saved with the other layer
    /// changes in <c>core.map</c>; this is read right after it. A save made
    /// before districts existed opens with none.
    /// </summary>
    [SaveSection]
    public sealed class DistrictSaveSection : SaveSection
    {
        public override string Id => "core.districts";
        public override int Version => 2;
        public override int Order => 5;

        public override void Write(SaveWriter w)
        {
            if (MapSession.HasMap)
            {
                MapSession.Current.Districts.Write(w.Out);
            }
            else
            {
                new DistrictSet().Write(w.Out);
            }
        }

        public override void Read(SaveReader r)
        {
            DistrictSet districts = MapSession.HasMap ? MapSession.Current.Districts : new DistrictSet();
            districts.Read(r.In, r.Version);
            if (MapSession.HasMap) MapSession.Current.DistrictCells.Touch();
        }

        public override void ReadMissing(SaveReader reader)
        {
            if (MapSession.HasMap) MapSession.Current.Districts.Clear();
        }
    }
}
