using System.IO;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Terrain.Layers;

namespace OpenSkylines.Core.Saving
{
    /// <summary>
    /// The map's height limits (issue #119, <see cref="HeightLimitSet.Write"/>):
    /// the airports' runway cones and the protected views. The layer of
    /// limits is not written: it is worked out from them on reading. Read
    /// after the map and its number layers. A save without it opens with no
    /// height limits (an airport's code sets its cones again when it runs).
    /// </summary>
    [SaveSection]
    public sealed class HeightLimitSaveSection : SaveSection
    {
        public override string Id => "core.height-limits";
        public override int Version => 1;
        public override int Order => 11;

        public override void Write(SaveWriter w)
        {
            if (MapSession.HasMap)
            {
                MapSession.Current.HeightLimits.Write(w.Out);
            }
            else
            {
                new HeightLimitSet(null).Write(w.Out);
            }
        }

        public override void Read(SaveReader r)
        {
            if (MapSession.HasMap)
            {
                MapSession.Current.HeightLimits.Read(r.In);
            }
            else
            {
                Stream s = r.In.BaseStream;
                s.Position = s.Length;
            }
        }

        public override void ReadMissing(SaveReader reader)
        {
            if (MapSession.HasMap) MapSession.Current.HeightLimits.Clear();
        }
    }
}
