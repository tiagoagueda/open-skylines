using System.IO;
using OpenSkylines.Core.Terrain;

namespace OpenSkylines.Core.Saving
{
    /// <summary>
    /// The map's saved number layers (<see cref="Terrain.Layers.NumberLayerKind.Saved"/>:
    /// ground contamination and the like), each with its settings and only its
    /// tiles that hold something (<see cref="Terrain.Layers.NumberLayerSet.Write"/>).
    /// Derived layers are not written: their owners rebuild them. Read right
    /// after the map and its districts, before any system that adds to the
    /// layers. A save without it opens with every saved layer empty.
    /// </summary>
    [SaveSection]
    public sealed class NumberLayerSaveSection : SaveSection
    {
        public override string Id => "core.number-layers";
        public override int Version => 1;
        public override int Order => 7;

        public override void Write(SaveWriter w)
        {
            if (MapSession.HasMap)
            {
                MapSession.Current.NumberLayers.Write(w.Out);
            }
            else
            {
                w.Out.Write(0);
            }
        }

        public override void Read(SaveReader r)
        {
            if (MapSession.HasMap)
            {
                MapSession.Current.NumberLayers.Read(r.In);
            }
            else
            {
                // No map to hold the layers (a test world, or a save made without one):
                // skip them, so the section is read to its end.
                Stream s = r.In.BaseStream;
                s.Position = s.Length;
            }
        }

        public override void ReadMissing(SaveReader reader)
        {
            if (MapSession.HasMap) MapSession.Current.NumberLayers.ClearSaved();
        }
    }
}
