using System;

namespace OpenSkylines.Core.Terrain.Layers
{
    /// <summary>
    /// Something besides the play-time flood water that floods land (a
    /// tsunami's run-up, rain ponding in a hollow) and writes its depth into
    /// the flood depth raster (issue #123). Most floods need none: anything
    /// standing as a <see cref="WaterBodyKind.Flood"/> body in the play-time
    /// water (river floods, storm surges, dam breaks) is in the raster already.
    /// </summary>
    public interface IFloodDepthSource
    {
        /// <summary>Goes up whenever its water changes, so the raster knows to be worked out again.</summary>
        uint Revision { get; }

        /// <summary>Writes its water into the raster, metres over the ground, with <see cref="FloodDepth.Raise(NumberLayer, float, float, float)"/>.</summary>
        void AddDepths(NumberLayer layer);
    }

    /// <summary>
    /// Flood depth as a raster (issue #123): how deep flood water stands over
    /// the ground, metres, on 8 m cells, for river, coastal, rain and dam
    /// break floods alike. A derived number layer (<see cref="LayerName"/>),
    /// worked out again whenever the flood water changes: from every
    /// <see cref="WaterBodyKind.Flood"/> body in the play-time water
    /// (<see cref="FromWater"/>), the deepest where they meet, leaving out
    /// the map's own rivers, lakes and sea; and from any
    /// <see cref="IFloodDepthSource"/>. Buildings (flood damage) and traffic
    /// (lanes slowed and closed) read it with <see cref="DepthAt"/>.
    ///
    /// Plain C#, deterministic: bodies by id, their cells in a fixed order,
    /// the deepest kept (Max), no time or random input. Never saved: the
    /// water it comes from is.
    /// </summary>
    public static class FloodDepth
    {
        /// <summary>The layer's name in <see cref="NumberLayerSet"/>.</summary>
        public const string LayerName = "flood-depth";

        /// <summary>Cell size asked for, metres (the nearest power of two of the terrain's cell).</summary>
        public const float CellMetres = 8f;

        /// <summary>Deepest water the raster holds, metres.</summary>
        public const float MaxDepthM = 50f;

        /// <summary>Water shallower than this is left out, metres (a film on the ground, not a flood).</summary>
        public const float MinDepthM = 0.01f;

        /// <summary>A sample counts as the map's own water (a river, a lake, the sea) where that stands this far over the ground, metres.</summary>
        public const float FixedWaterM = 0.05f;

        /// <summary>The flood depth layer of a map, made empty on first use; always the same settings.</summary>
        public static NumberLayer Layer(NumberLayerSet layers) =>
            layers?.GetOrCreateMetres(LayerName, NumberLayerKind.Derived, CellMetres, baseline: 0f, min: 0f, max: MaxDepthM, negligible: 0.001f);

        /// <summary>Flood water over the ground at a point, metres (the cell nearest it, unblended); 0 where dry or without a layer.</summary>
        public static float DepthAt(NumberLayer layer, float x, float z)
        {
            if (layer == null || layer.IsEmpty) return 0f;
            float d = layer.Nearest(x, z);
            return d >= MinDepthM ? d : 0f;
        }

        /// <summary>The same, whole millimetres.</summary>
        public static long DepthMmAt(NumberLayer layer, float x, float z) => (long)Math.Round(DepthAt(layer, x, z) * 1000f);

        /// <summary>
        /// Raises the flood depth at a point to <paramref name="depthM"/> where
        /// it is less (the deepest water wins): the cell nearest it. For
        /// <see cref="IFloodDepthSource"/>s; water shallower than
        /// <see cref="MinDepthM"/> is left out.
        /// </summary>
        public static void Raise(NumberLayer layer, float x, float z, float depthM)
        {
            if (layer == null || !(depthM >= MinDepthM)) return;
            layer.CellOf(x, z, out int i, out int j);
            layer.Combine(i, j, Math.Min(MaxDepthM, depthM), NumberCombine.Max);
        }

        /// <summary>
        /// Raises the flood depth over a square of ground <paramref name="sideM"/>
        /// wide centred on (x, z): every cell whose centre is in it, or the
        /// nearest one when it is smaller than a cell.
        /// </summary>
        public static void Raise(NumberLayer layer, float x, float z, float sideM, float depthM)
        {
            if (layer == null || !(depthM >= MinDepthM)) return;
            float d = Math.Min(MaxDepthM, depthM);
            float half = sideM * 0.5f;
            if (!(half > layer.CellSize * 0.5f))
            {
                Raise(layer, x, z, d);
                return;
            }

            int i0 = Math.Max(0, (int)Math.Ceiling((x - half - layer.OriginX) / layer.CellSize));
            int i1 = Math.Min(layer.CellsX - 1, (int)Math.Ceiling((x + half - layer.OriginX) / layer.CellSize) - 1);
            int j0 = Math.Max(0, (int)Math.Ceiling((z - half - layer.OriginZ) / layer.CellSize));
            int j1 = Math.Min(layer.CellsZ - 1, (int)Math.Ceiling((z + half - layer.OriginZ) / layer.CellSize) - 1);
            if (i1 < i0 || j1 < j0)
            {
                Raise(layer, x, z, d);
                return;
            }

            for (int j = j0; j <= j1; j++)
            {
                for (int i = i0; i <= i1; i++) layer.Combine(i, j, d, NumberCombine.Max);
            }
        }

        /// <summary>
        /// Writes the depth of every <see cref="WaterBodyKind.Flood"/> body in
        /// <paramref name="water"/> into the layer (Max, so call
        /// <see cref="NumberLayer.Clear"/> first for a rebuild): at each sample
        /// a body covers now, its level over the ground there
        /// (<paramref name="ground"/>, the terrain at a level-0 sample), over a
        /// terrain cell's square. Samples where the map's own water stands
        /// (<paramref name="fixedWater"/>, its surface or NaN where dry; null:
        /// none) are left out: a river in flood is deeper, but the flood is
        /// the water over its banks. Returns the samples written.
        /// </summary>
        public static int FromWater(NumberLayer layer, PlayWater water, Func<int, int, float> ground, Func<int, int, float> fixedWater = null)
        {
            if (layer == null || water == null || ground == null) return 0;
            int written = 0;
            foreach (WaterBody body in water.Bodies)
            {
                // Ponds behind flood defences (#571) are flood water left standing.
                if (body.Kind != WaterBodyKind.Flood && body.Kind != WaterBodyKind.Pond) continue;
                float level = body.Level;
                foreach ((int i, int j, float fill) in water.CellsOf(body.Id))
                {
                    if (!(fill < level)) continue;
                    float g = ground(i, j);
                    float depth = level - g;
                    if (!(depth >= MinDepthM)) continue;
                    if (fixedWater != null)
                    {
                        float own = fixedWater(i, j);
                        if (!float.IsNaN(own) && own > g + FixedWaterM) continue;
                    }

                    Raise(layer, water.OriginX + i * water.CellSize, water.OriginZ + j * water.CellSize, water.CellSize, depth);
                    written++;
                }
            }

            return written;
        }

        /// <summary>
        /// A key that changes when the flood bodies change (made, gone, a level
        /// moved, a body worked out again over other ground): the raster needs
        /// working out again only when it does. 0 with no flood bodies.
        /// </summary>
        public static ulong FloodKey(PlayWater water)
        {
            if (water == null) return 0;
            ulong key = 0;
            foreach (WaterBody body in water.Bodies)
            {
                if (body.Kind != WaterBodyKind.Flood && body.Kind != WaterBodyKind.Pond) continue;
                unchecked
                {
                    ulong h = (ulong)(uint)body.Id * 0x9E3779B97F4A7C15UL;
                    h ^= (ulong)(uint)BitConverter.SingleToInt32Bits(body.Level) * 0xBF58476D1CE4E5B9UL;
                    h ^= (ulong)(uint)body.FullCells * 0x94D049BB133111EBUL;
                    h ^= (ulong)(uint)BitConverter.SingleToInt32Bits(body.Table.Bottom) << 17;
                    key = (key ^ h) * 0x100000001B3UL + 1;
                }
            }

            return key;
        }
    }
}
