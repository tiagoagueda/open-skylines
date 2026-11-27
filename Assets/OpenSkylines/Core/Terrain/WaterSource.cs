using System;
using System.IO;

namespace OpenSkylines.Core.Terrain
{
    /// <summary>
    /// Where the map's water is: the height of the water surface at every
    /// sample, NaN where it is dry. Same tile pyramid as layer 0, and part of
    /// the original map (it does not change in play: water that does is
    /// <see cref="PlayWater"/>, over this; readers ask <see cref="TerrainMap.WaterSurfaceAt"/>).
    ///
    /// Water need not be at sea level: a river's surface falls as it runs
    /// downhill and a reservoir sits behind its dam.
    /// </summary>
    public interface IWaterSource : IDisposable
    {
        /// <summary>Fills a tile of water surface heights; NaN marks dry samples.</summary>
        void FillTile(TerrainMap map, TileKey key, float[] surface);
    }

    /// <summary>The sea and nothing else: water at sea level wherever layer 0 is below it. For invented maps.</summary>
    public sealed class SeaWaterSource : IWaterSource
    {
        public void FillTile(TerrainMap map, TileKey key, float[] surface)
        {
            HeightTile ground = map.GetBaseTile(key.Level, key.X, key.Z);
            float sea = map.Definition.SeaLevel;
            for (int i = 0; i < surface.Length; i++)
            {
                surface[i] = ground.Heights[i] < sea ? sea : float.NaN;
            }
        }

        public void Dispose()
        {
        }
    }

    /// <summary>Water read from a map folder's water tiles (written by the importer).</summary>
    public sealed class TileFileWaterSource : IWaterSource
    {
        readonly string m_Folder;

        public TileFileWaterSource(string folder) => m_Folder = folder;

        public void FillTile(TerrainMap map, TileKey key, float[] surface)
        {
            string path = Path.Combine(m_Folder, MapStorage.WaterFolder, "L" + key.Level, $"{key.X}_{key.Z}.bin");
            if (!MapStorage.ReadWaterTile(path, map.Definition, surface))
            {
                // Tiles with no water at all are not written.
                Array.Fill(surface, float.NaN);
            }
        }

        public void Dispose()
        {
        }
    }
}
