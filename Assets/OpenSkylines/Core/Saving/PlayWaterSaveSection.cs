using System.IO;
using OpenSkylines.Core.Terrain;

namespace OpenSkylines.Core.Saving
{
    /// <summary>
    /// Water that changes in play (issue #392, <see cref="PlayWater"/>): each
    /// body's id, kind, seed, extent, full level, level and barrier. Their wet
    /// cells and level-to-volume tables are not written: they are worked out
    /// again from the ground on reading, so this comes after the map (layer 1
    /// and the detail are in <c>core.map</c>). A save without it opens with
    /// none (only the map's fixed water).
    /// </summary>
    [SaveSection]
    public sealed class PlayWaterSaveSection : SaveSection
    {
        public override string Id => "core.play-water";
        // 2: the ponds behind flood defences (#571); version 1 reads with none.
        public override int Version => 2;
        public override int Order => 8;

        public override void Write(SaveWriter w)
        {
            if (MapSession.HasMap)
            {
                MapSession.Current.PlayWater.Write(w.Out);
            }
            else
            {
                // No map: an empty layer of one sample.
                new PlayWater(1, 1, 0f, 0f, 1f, (i, j) => 0f).Write(w.Out);
            }
        }

        public override void Read(SaveReader r)
        {
            if (MapSession.HasMap)
            {
                MapSession.Current.PlayWater.Read(r.In);
            }
            else
            {
                Stream s = r.In.BaseStream;
                s.Position = s.Length;
            }
        }

        public override void ReadMissing(SaveReader reader)
        {
            if (MapSession.HasMap) MapSession.Current.PlayWater.Clear();
        }
    }
}
