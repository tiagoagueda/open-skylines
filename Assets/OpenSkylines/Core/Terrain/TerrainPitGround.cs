using OpenSkylines.Core.Geology;
using Unity.Mathematics;

namespace OpenSkylines.Core.Terrain
{
    /// <summary>
    /// The map's ground as open pits dig it (issue #135, <see cref="OpenPits"/>):
    /// layer 1 of a <see cref="TerrainMap"/> over its original ground, written
    /// like any terraforming, so the pit is saved with the terrain's deltas and
    /// <see cref="TerrainMap.CommitDeltas"/> tells views and the play-time water.
    /// </summary>
    public sealed class TerrainPitGround : IWaterworksDetailGround
    {
        readonly TerrainMap m_Map;

        public TerrainPitGround(TerrainMap map) => m_Map = map;

        public TerrainMap Map => m_Map;
        public TerrainDetail Detail => m_Map.Detail;
        public int SamplesX => m_Map.Definition.SamplesX;
        public int SamplesZ => m_Map.Definition.SamplesZ;
        public float MinX => m_Map.Definition.Min.x;
        public float MinZ => m_Map.Definition.Min.y;
        public float CellSize => m_Map.Definition.CellSize;
        public float OriginalY(int i, int j) => m_Map.BaseSample(0, i, j);
        public float Delta(int i, int j) => m_Map.Delta(i, j);
        public void SetDelta(int i, int j, float value) => m_Map.SetDelta(i, j, value);
        public void Commit(float minX, float minZ, float maxX, float maxZ) => m_Map.CommitDeltas(new float4(minX, minZ, maxX, maxZ));
        public PlayWater Water => m_Map.PlayWater;
    }
}
