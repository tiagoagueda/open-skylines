using System;
using System.Collections.Generic;
using OpenSkylines.Core.Terrain.Layers;
using Unity.Mathematics;
using PlanInfo = OpenSkylines.Core.Terrain.Layers.LandUsePlan;
using ZoningInfo = OpenSkylines.Core.Zoning.ZoningMap;
using GeologyGen = OpenSkylines.Core.Geology.GeologyGenerator;
using GeologyOverrides = OpenSkylines.Core.Geology.GeologyOverrides;
using DistrictInfo = OpenSkylines.Core.Districts.DistrictSet;
using TerritoryInfo = OpenSkylines.Core.Territory.TerritorySet;

namespace OpenSkylines.Core.Terrain
{
    /// <summary>
    /// The ground of a city. Two layers:
    ///
    /// - Layer 0, the original terrain (from real elevation data or a generator).
    ///   Never changes once a game starts; read in tiles from its source on demand
    ///   and kept in a bounded cache, so a 200 km map never sits in memory whole.
    /// - Layer 1, the terraforming delta added on top. Sparse: only tiles someone
    ///   has edited exist. Saved with the game.
    ///
    /// Over them, the detail layer (<see cref="Detail"/>, issue #127) adds
    /// finer residuals (4, 2 or 1 m) only where something was built finer
    /// than the map's cells. The ground anywhere is layer 0 + layer 1 + detail
    /// (<see cref="HeightAt"/>). Main thread only.
    /// </summary>
    public sealed class TerrainMap : IDisposable
    {
        public readonly MapDefinition Definition;
        readonly IHeightSource m_Source;
        readonly IWaterSource m_Water;

        // Water tile cache, same policy as layer 0.
        readonly Dictionary<TileKey, LinkedListNode<HeightTile>> m_WaterCache = new Dictionary<TileKey, LinkedListNode<HeightTile>>();
        readonly LinkedList<HeightTile> m_WaterLru = new LinkedList<HeightTile>();

        // Layer 0 tile cache, least recently used first.
        readonly Dictionary<TileKey, LinkedListNode<HeightTile>> m_Cache = new Dictionary<TileKey, LinkedListNode<HeightTile>>();
        readonly LinkedList<HeightTile> m_Lru = new LinkedList<HeightTile>();

        // Layer 1: level-0 tiles of deltas in metres, keyed by tile coordinate.
        readonly Dictionary<int2, float[]> m_Delta = new Dictionary<int2, float[]>();

        /// <summary>Most layer-0 tiles kept in memory (256 KB each).</summary>
        public int MaxCachedTiles = 768;

        /// <summary>Raised after layer 1 or the detail layer changes, with the changed area in world X/Z (min.xy, max.xy).</summary>
        public event Action<float4> Changed;

        /// <summary>Counts layer-1 and detail edits; views compare it to know they are stale.</summary>
        public uint DeltaRevision { get; private set; }

        /// <summary>
        /// The detail layer (issue #127): sparse 64 m tiles at 4, 2 or 1 m,
        /// residuals on top of layers 0 + 1, only where something was built
        /// finer than the map's cells. <see cref="HeightAt"/> includes it.
        /// Written only through <see cref="Terraformer"/>; saved with the game.
        /// </summary>
        public TerrainDetail Detail { get; }

        public TerrainMap(MapDefinition definition, IHeightSource source, IWaterSource water = null)
        {
            Definition = definition;
            m_Source = source ?? throw new ArgumentNullException(nameof(source));
            m_Water = water ?? new SeaWaterSource();
            Detail = new TerrainDetail(definition.Min.x, definition.Min.y, definition.Width, definition.Length, definition.CellSize);
            LevelCount = 1;
            while (TilesX(LevelCount - 1) > 1 || TilesZ(LevelCount - 1) > 1)
            {
                LevelCount++;
            }
        }

        public IHeightSource Source => m_Source;

        /// <summary>The place's IANA time zone from map.json ("Europe/Lisbon"); null when the map does not say (older maps).</summary>
        public string TimeZoneId;

        /// <summary>The station climate a generated map was made with, from map.json ("Porto"); null for the default.</summary>
        public string ClimateName;

        /// <summary>The map folder's own climate (climate.json); null when it has none, and the stations are used.</summary>
        public Sky.Climate Climate;

        readonly Dictionary<string, CategoryLayer> m_Layers = new Dictionary<string, CategoryLayer>();

        /// <summary>
        /// Per-map category layers by name, such as the land-use plan. Every map
        /// has a land-use plan; on maps made without one it starts unplanned.
        /// </summary>
        public CategoryLayer Layer(string name)
        {
            if (!m_Layers.TryGetValue(name, out CategoryLayer layer))
            {
                if (name == GeologyLayer.LayerName)
                {
                    layer = new CategoryLayer(name, Definition, GeologyLayer.CellFactor, new GeneratedGeologySource(GeologyGenerator));
                    m_Layers[name] = layer;
                }
                else if (name == GeologyOverrides.StrataLayerName || name == GeologyOverrides.WaterTableLayerName)
                {
                    // The scenario editor's strata depths and water table: natural (0) until set.
                    layer = new CategoryLayer(name, Definition, GeologyLayer.CellFactor, new UniformCategorySource(GeologyOverrides.Natural));
                    m_Layers[name] = layer;
                }
                else if (name == PlanInfo.LayerName || name == ZoningInfo.LayerName || name == DistrictInfo.LayerName)
                {
                    int factor = name == PlanInfo.LayerName ? PlanInfo.CellFactor
                        : name == ZoningInfo.LayerName ? ZoningInfo.CellFactor : DistrictInfo.CellFactor;
                    layer = new CategoryLayer(name, Definition, factor, new UniformCategorySource());
                    m_Layers[name] = layer;
                }
                else if (name == TerritoryInfo.LayerName)
                {
                    // Not stored with the map: worked out from the outlines, or governed everywhere.
                    ICategorySource source = Territory.HasShapes
                        ? new TerritorySource(Territory)
                        : new UniformCategorySource(TerritoryInfo.Governed);
                    layer = new CategoryLayer(name, Definition, TerritoryInfo.CellFactor, source);
                    m_Layers[name] = layer;
                }
                else if (name == ProtectedAreaRules.LayerName)
                {
                    // Maps made without protected areas have none (a sparse, empty layer).
                    layer = new CategoryLayer(name, Definition, ProtectedAreaRules.CellFactor, new UniformCategorySource());
                    m_Layers[name] = layer;
                }
            }

            return layer;
        }

        TerritoryInfo m_Territory = TerritoryInfo.Whole();

        /// <summary>
        /// The municipalities on the map: the governed one and its neighbours
        /// (names, and for invented maps the outlines the territory layer is
        /// worked out from). Set when the map is made or opened, before the
        /// layer is first read; maps made before boundaries existed are governed everywhere.
        /// </summary>
        public TerritoryInfo Territory
        {
            get => m_Territory;
            set
            {
                m_Territory = value ?? TerritoryInfo.Whole();
                // A layer worked out from the old outlines goes; one read from the map's files stays.
                if (m_Layers.TryGetValue(TerritoryInfo.LayerName, out CategoryLayer old) && !m_TerritoryFromFiles)
                {
                    old.Dispose();
                    m_Layers.Remove(TerritoryInfo.LayerName);
                }
            }
        }

        bool m_TerritoryFromFiles;

        /// <summary>
        /// Which municipality each place is in (see <see cref="TerritoryLayer"/>):
        /// players plan only inside the governed one. Every map has it.
        /// </summary>
        public CategoryLayer TerritoryCells => Layer(TerritoryInfo.LayerName);

        public CategoryLayer LandUsePlan => Layer(PlanInfo.LayerName);

        /// <summary>
        /// Protected areas (heritage, nature, flood plain; <see cref="ProtectedKind"/>
        /// bits, see <see cref="ProtectedAreas"/>). Every map has it; maps
        /// made without one have none.
        /// </summary>
        public CategoryLayer ProtectedCells => Layer(ProtectedAreaRules.LayerName);

        /// <summary>The player's zoning (see <see cref="ZoningInfo"/>). Every map has one; it starts empty.</summary>
        public CategoryLayer Zoning => Layer(ZoningInfo.LayerName);

        /// <summary>
        /// Which named district each place is in (0: none; see
        /// <see cref="DistrictLayer"/>). Every map has one; it starts empty and
        /// its cells are saved with the map's other layer changes.
        /// </summary>
        public CategoryLayer DistrictCells => Layer(DistrictInfo.LayerName);

        /// <summary>The names and colours of the districts on <see cref="DistrictCells"/>, saved in their own section.</summary>
        public DistrictInfo Districts { get; } = new DistrictInfo();

        /// <summary>Heavy-traffic bans on roads and districts (issue #167), saved in their own section; a new map has none.</summary>
        public OpenSkylines.Core.Traffic.LorryBans LorryBans { get; } = new OpenSkylines.Core.Traffic.LorryBans();

        /// <summary>
        /// Geology units under the map (see <see cref="GeologyLayer"/>). Every
        /// map has it: imported from real data, or generated from the seed and terrain.
        /// </summary>
        public CategoryLayer Geology => Layer(GeologyLayer.LayerName);

        GeologyGen m_GeologyGenerator;

        /// <summary>Invents geology for this map where it has none from real data.</summary>
        public GeologyGen GeologyGenerator =>
            m_GeologyGenerator ??= new GeologyGen(GeologyLayer.SeedFor(this), Definition.SeaLevel, (x, z) => BaseHeightAt(new float2(x, z)));

        CategoryLayer m_Resources;

        /// <summary>
        /// The most valuable deposit under each geology cell, for the resources
        /// map mode. Derived from the geology, never saved; rebuilt when the geology is repainted.
        /// </summary>
        public CategoryLayer Resources
        {
            get
            {
                if (m_Resources == null)
                {
                    m_Resources = GeologyLayer.ResourcesFor(this);
                    Geology.Changed += _ => m_ResourcesStale = true;
                }
                else if (m_ResourcesStale)
                {
                    m_ResourcesStale = false;
                    m_Resources.Dispose();
                    m_Resources = GeologyLayer.ResourcesFor(this);
                }

                return m_Resources;
            }
        }

        bool m_ResourcesStale;

        public IEnumerable<CategoryLayer> AllLayers => m_Layers.Values;

        NumberLayerSet m_NumberLayers;

        /// <summary>
        /// The map's number layers (noise, pollution, land value...): floats
        /// blended between cells, beside the byte category layers above. Not
        /// part of the map's files; saved ones go in <c>core.number-layers</c>.
        /// See docs/design/LAYERS.md.
        /// </summary>
        public NumberLayerSet NumberLayers => m_NumberLayers ??= new NumberLayerSet(
            Definition.Min.x, Definition.Min.y, Definition.Width, Definition.Length, Definition.CellSize);

        HeightLimitSet m_HeightLimits;

        /// <summary>
        /// The height limits (issue #119): airport cones and protected views,
        /// saved in <c>core.height-limits</c>; their layer is worked out into
        /// <see cref="NumberLayers"/>. A new map has none.
        /// </summary>
        public HeightLimitSet HeightLimits => m_HeightLimits ??= new HeightLimitSet(NumberLayers);

        internal void AddLayer(CategoryLayer layer)
        {
            m_Layers[layer.Name] = layer;
            if (layer.Name == TerritoryInfo.LayerName) m_TerritoryFromFiles = true;
        }

        /// <summary>Rivers, canals and streams as centre lines with true widths and water levels (imported maps only).</summary>
        public IReadOnlyList<Import.WaterLine> WaterLines { get; internal set; } = Array.Empty<Import.WaterLine>();

        /// <summary>Real mean flows of the map's rivers (issue #581, <c>water/river-means.json</c>); empty when the map gives none.</summary>
        public IReadOnlyList<RiverMeanFlow> RiverMeans { get; internal set; } = Array.Empty<RiverMeanFlow>();
        public IWaterSource WaterSource => m_Water;

        /// <summary>Pyramid levels; the top level covers the whole map in one tile.</summary>
        public int LevelCount { get; }

        public int CachedTileCount => m_Cache.Count;
        public int DeltaTileCount => m_Delta.Count;
        public int DetailTileCount => Detail.TileCount;

        // ------------------------------------------------------------------ grid

        public int SamplesX(int level) => ((Definition.SamplesX - 1) >> level) + 1 + (((Definition.SamplesX - 1) & ((1 << level) - 1)) != 0 ? 1 : 0);
        public int SamplesZ(int level) => ((Definition.SamplesZ - 1) >> level) + 1 + (((Definition.SamplesZ - 1) & ((1 << level) - 1)) != 0 ? 1 : 0);
        public int TilesX(int level) => (SamplesX(level) + HeightTile.Mask) >> HeightTile.Shift;
        public int TilesZ(int level) => (SamplesZ(level) + HeightTile.Mask) >> HeightTile.Shift;

        /// <summary>Distance between samples at a level, in metres.</summary>
        public float Spacing(int level) => Definition.CellSize * (1 << level);

        /// <summary>World X/Z of sample (i, j) at a level, clamped to the map.</summary>
        public float2 SamplePosition(int level, int i, int j) =>
            Definition.Clamp(Definition.Min + new float2(i, j) * Spacing(level));

        // ------------------------------------------------------------------ layer 0

        public HeightTile GetBaseTile(int level, int tx, int tz)
        {
            var key = new TileKey(level, tx, tz);
            if (m_Cache.TryGetValue(key, out LinkedListNode<HeightTile> node))
            {
                m_Lru.Remove(node);
                m_Lru.AddLast(node);
                return node.Value;
            }

            var heights = new float[HeightTile.Size * HeightTile.Size];
            m_Source.FillTile(Definition, key, heights);
            var tile = new HeightTile(key, heights);
            m_Cache[key] = m_Lru.AddLast(tile);

            while (m_Cache.Count > MaxCachedTiles)
            {
                HeightTile oldest = m_Lru.First.Value;
                m_Lru.RemoveFirst();
                m_Cache.Remove(oldest.Key);
            }

            return tile;
        }

        /// <summary>Original height at sample (i, j) of a level, clamped to the map.</summary>
        public float BaseSample(int level, int i, int j)
        {
            i = math.clamp(i, 0, SamplesX(level) - 1);
            j = math.clamp(j, 0, SamplesZ(level) - 1);
            HeightTile tile = GetBaseTile(level, i >> HeightTile.Shift, j >> HeightTile.Shift);
            return tile[i & HeightTile.Mask, j & HeightTile.Mask];
        }

        // ------------------------------------------------------------------ water

        /// <summary>Water surface heights for a tile; NaN where dry.</summary>
        public HeightTile GetWaterTile(int level, int tx, int tz)
        {
            var key = new TileKey(level, tx, tz);
            if (m_WaterCache.TryGetValue(key, out LinkedListNode<HeightTile> node))
            {
                m_WaterLru.Remove(node);
                m_WaterLru.AddLast(node);
                return node.Value;
            }

            var surface = new float[HeightTile.Size * HeightTile.Size];
            m_Water.FillTile(this, key, surface);
            var tile = new HeightTile(key, surface);
            m_WaterCache[key] = m_WaterLru.AddLast(tile);
            while (m_WaterCache.Count > MaxCachedTiles / 2)
            {
                HeightTile oldest = m_WaterLru.First.Value;
                m_WaterLru.RemoveFirst();
                m_WaterCache.Remove(oldest.Key);
            }

            return tile;
        }

        PlayWater m_PlayWater;

        /// <summary>
        /// Water that changes in play (issue #392): reservoirs, dug basins and
        /// canals, standing flood water, each a flat level that rises and
        /// falls, over the map's fixed water. Made on first use; saved by
        /// <c>core.play-water</c>. Change it here; read the effective water
        /// with <see cref="WaterSample"/>, <see cref="WaterSurfaceAt"/>,
        /// <see cref="WaterDepthAt"/> and <see cref="IsWater"/>.
        /// </summary>
        public PlayWater PlayWater
        {
            get
            {
                if (m_PlayWater == null)
                {
                    m_PlayWater = new PlayWater(Definition.SamplesX, Definition.SamplesZ, Definition.Min.x, Definition.Min.y,
                        Definition.CellSize, (i, j) => HeightAt(Definition.Min + new float2(i, j) * Definition.CellSize));
                    m_PlayWater.Changed += a => WaterChanged?.Invoke(new float4(a.MinX, a.MinZ, a.MaxX, a.MaxZ));
                }

                return m_PlayWater;
            }
        }

        /// <summary>Raised when the effective water changed enough to draw again, with the area in world X/Z (min.xy, max.xy).</summary>
        public event Action<float4> WaterChanged;

        /// <summary>
        /// Counts changes to the effective water (play-time levels; the fixed
        /// water never changes): readers that cache where the water is compare it.
        /// </summary>
        public uint WaterRevision => m_PlayWater?.Revision ?? 0u;

        /// <summary>
        /// The play-time body wet at the level-0 sample nearest a point (a
        /// reservoir, a flood), and its level; (0, NaN) where none is. Rivers
        /// drowned by a reservoir read it (issue #581, <see cref="RiverMap.Drowned"/>).
        /// </summary>
        public (int body, float level) PlayWaterBodyAt(float x, float z)
        {
            if (m_PlayWater == null || m_PlayWater.Count == 0) return (0, float.NaN);
            float2 g = (Definition.Clamp(new float2(x, z)) - Definition.Min) / Definition.CellSize;
            int body = m_PlayWater.BodyAt((int)math.round(g.x), (int)math.round(g.y));
            WaterBody b = body != 0 ? m_PlayWater.Get(body) : null;
            return b == null ? (0, float.NaN) : (body, b.Level);
        }

        /// <summary>Play-time water at sample (i, j) of a level, NaN where there is none.</summary>
        float PlayWaterSample(int level, int i, int j) =>
            m_PlayWater == null || m_PlayWater.Count == 0 ? float.NaN : m_PlayWater.SurfaceAt(i << level, j << level);

        /// <summary>
        /// The effective water surface at sample (i, j) of a level, NaN where
        /// dry: the play-time water where it is wet (it wins), else the map's
        /// fixed water. Clamped to the map.
        /// </summary>
        public float WaterSample(int level, int i, int j)
        {
            i = math.clamp(i, 0, SamplesX(level) - 1);
            j = math.clamp(j, 0, SamplesZ(level) - 1);
            float play = PlayWaterSample(level, i, j);
            return float.IsNaN(play) ? FixedWaterSample(level, i, j) : play;
        }

        /// <summary>The map's own water at sample (i, j) of a level, NaN where dry, leaving out play-time water.</summary>
        public float FixedWaterSample(int level, int i, int j)
        {
            i = math.clamp(i, 0, SamplesX(level) - 1);
            j = math.clamp(j, 0, SamplesZ(level) - 1);
            HeightTile tile = GetWaterTile(level, i >> HeightTile.Shift, j >> HeightTile.Shift);
            return tile[i & HeightTile.Mask, j & HeightTile.Mask];
        }

        /// <summary>
        /// Bare bank at sample (i, j) of a level, 0 to 1: ground a play-time
        /// body covers when full but not now, where the map has no water of its own.
        /// </summary>
        public float BankSample(int level, int i, int j)
        {
            if (m_PlayWater == null || m_PlayWater.Count == 0) return 0f;
            float bank = m_PlayWater.BankAt(i << level, j << level);
            return bank > 0f && float.IsNaN(FixedWaterSample(level, i, j)) ? bank : 0f;
        }

        /// <summary>
        /// The effective water surface at the level-0 sample nearest a world
        /// position, NaN where dry. The one place to ask "how high is the water
        /// here": tools, intakes, pollution, bridges and flooding all read this
        /// (or <see cref="WaterSample"/>, <see cref="IsWater"/> on top of it).
        /// </summary>
        public float WaterSurfaceAt(float2 xz)
        {
            float2 g = (Definition.Clamp(xz) - Definition.Min) / Definition.CellSize;
            return WaterSample(0, (int)math.round(g.x), (int)math.round(g.y));
        }

        /// <summary>Depth of the effective water over the ground at a world position, metres; 0 where dry.</summary>
        public float WaterDepthAt(float2 xz)
        {
            float surface = WaterSurfaceAt(xz);
            return float.IsNaN(surface) ? 0f : math.max(0f, surface - HeightAt(xz));
        }

        /// <summary>Whether there is water standing over the ground at a world position.</summary>
        public bool IsWater(float2 xz)
        {
            float2 g = (Definition.Clamp(xz) - Definition.Min) / Definition.CellSize;
            float play = PlayWaterSample(0, (int)math.round(g.x), (int)math.round(g.y));
            if (!float.IsNaN(play))
            {
                // Play-time water has no tide.
                return play > HeightAt(xz) + 0.05f;
            }

            float surface = WaterSurfaceAt(xz);
            if (Definition.IsTidal(surface))
            {
                // Land the sea covers at high water is not land to build on.
                surface += Definition.Tide.MaxRise;
            }

            return !float.IsNaN(surface) && surface > HeightAt(xz) + 0.05f;
        }

        // ------------------------------------------------------------------ layer 1

        /// <summary>Terraforming delta at level-0 sample (i, j); 0 where nobody has terraformed.</summary>
        public float Delta(int i, int j)
        {
            if (m_Delta.Count == 0)
            {
                return 0f;
            }

            i = math.clamp(i, 0, Definition.SamplesX - 1);
            j = math.clamp(j, 0, Definition.SamplesZ - 1);
            return m_Delta.TryGetValue(new int2(i >> HeightTile.Shift, j >> HeightTile.Shift), out float[] tile)
                ? tile[((j & HeightTile.Mask) << HeightTile.Shift) + (i & HeightTile.Mask)]
                : 0f;
        }

        /// <summary>
        /// Sets the delta at a level-0 sample. Only <see cref="Terraformer"/> and
        /// loading a save call this, so costs are always accounted for.
        /// </summary>
        internal void SetDelta(int i, int j, float value)
        {
            if (i < 0 || j < 0 || i >= Definition.SamplesX || j >= Definition.SamplesZ)
            {
                return;
            }

            var key = new int2(i >> HeightTile.Shift, j >> HeightTile.Shift);
            if (!m_Delta.TryGetValue(key, out float[] tile))
            {
                if (value == 0f)
                {
                    return;
                }

                tile = new float[HeightTile.Size * HeightTile.Size];
                m_Delta.Add(key, tile);
            }

            tile[((j & HeightTile.Mask) << HeightTile.Shift) + (i & HeightTile.Mask)] = value;
        }

        /// <summary>Drops delta tiles that went back to all zeros, and tells views what changed.</summary>
        internal void CommitDeltas(float4 changedArea)
        {
            var empty = new List<int2>();
            foreach (KeyValuePair<int2, float[]> pair in m_Delta)
            {
                if (Array.TrueForAll(pair.Value, v => v == 0f))
                {
                    empty.Add(pair.Key);
                }
            }

            foreach (int2 key in empty)
            {
                m_Delta.Remove(key);
            }

            Detail.Commit();
            DeltaRevision++;
            // Play-time water over changed ground is worked out again (its own notice redraws it).
            m_PlayWater?.GroundChanged(changedArea.x, changedArea.y, changedArea.z, changedArea.w);
            Changed?.Invoke(changedArea);
        }

        /// <summary>The non-empty layer-1 tiles, for saving.</summary>
        public IEnumerable<KeyValuePair<int2, float[]>> DeltaTiles => m_Delta;

        internal void ClearDeltas() => m_Delta.Clear();

        internal void SetDeltaTile(int2 key, float[] values) => m_Delta[key] = values;

        // ------------------------------------------------------------------ combined

        /// <summary>Ground height at sample (i, j) of a level: layer 0 + layer 1.</summary>
        public float Sample(int level, int i, int j) => BaseSample(level, i, j) + Delta(i << level, j << level);

        /// <summary>
        /// Ground height at a world position: the detail layer where there is
        /// one, on top of layers 0 + 1 bilinear between level-0 samples.
        /// </summary>
        public float HeightAt(float2 xz)
        {
            float2 p = Definition.Clamp(xz);
            float coarse = Interpolate(p, includeDelta: true);
            return Detail.TileCount == 0 ? coarse : coarse + Detail.ResidualAt(p.x, p.y);
        }

        /// <summary>
        /// Layers 0 + 1 alone at a world position (the map's own cells, no
        /// detail): what the detail layer's residuals are added to.
        /// </summary>
        public float CoarseHeightAt(float2 xz) => Interpolate(xz, includeDelta: true);

        /// <summary>World X/Z of detail sample (sx, sz) at a spacing of 4, 2 or 1 m (see <see cref="TerrainDetail.SamplePosition"/>).</summary>
        public float2 DetailSamplePosition(int spacing, int sx, int sz)
        {
            Detail.SamplePosition(spacing, sx, sz, out float x, out float z);
            return new float2(x, z);
        }

        /// <summary>
        /// Sets the ground at detail sample (sx, sz) of a spacing to a height,
        /// as a residual over layers 0 + 1. Only <see cref="Terraformer"/>
        /// calls this, so costs are accounted for; follow with <see cref="CommitDeltas"/>.
        /// </summary>
        internal void SetDetailHeight(int spacing, int sx, int sz, float height) =>
            Detail.SetResidual(spacing, sx, sz, height - CoarseHeightAt(DetailSamplePosition(spacing, sx, sz)));

        /// <summary>Original (layer 0) height at a world position.</summary>
        public float BaseHeightAt(float2 xz) => Interpolate(xz, includeDelta: false);

        float Interpolate(float2 xz, bool includeDelta)
        {
            float2 g = (Definition.Clamp(xz) - Definition.Min) / Definition.CellSize;
            int i = (int)math.floor(g.x);
            int j = (int)math.floor(g.y);
            float fx = g.x - i;
            float fz = g.y - j;

            float h00 = Height(i, j), h10 = Height(i + 1, j), h01 = Height(i, j + 1), h11 = Height(i + 1, j + 1);
            return math.lerp(math.lerp(h00, h10, fx), math.lerp(h01, h11, fx), fz);

            float Height(int x, int z) => includeDelta ? Sample(0, x, z) : BaseSample(0, x, z);
        }

        /// <summary>Surface normal at a world position.</summary>
        public float3 NormalAt(float2 xz)
        {
            // Finer differences where there is detail, so pads and kerbs tilt what stands on them.
            int detail = Detail.TileCount == 0 ? 0 : Detail.SpacingAt(xz.x, xz.y);
            float d = detail > 0 ? detail : Definition.CellSize;
            float hx = HeightAt(xz + new float2(d, 0f)) - HeightAt(xz - new float2(d, 0f));
            float hz = HeightAt(xz + new float2(0f, d)) - HeightAt(xz - new float2(0f, d));
            return math.normalize(new float3(-hx, 2f * d, -hz));
        }

        /// <summary>
        /// Where a ray first meets the ground, for picking with the mouse. Marches
        /// with steps that grow with distance, then refines by bisection.
        /// </summary>
        public bool Raycast(float3 origin, float3 direction, float maxDistance, out float3 hit)
        {
            hit = default;
            direction = math.normalize(direction);
            float t = 0f;
            float previousT = 0f;
            float previousGap = origin.y - HeightAt(origin.xz);
            if (previousGap < 0f)
            {
                return false;
            }

            while (t < maxDistance)
            {
                t += math.max(Definition.CellSize * 0.5f, t * 0.005f);
                float3 p = origin + direction * t;
                float gap = p.y - HeightAt(p.xz);
                if (gap <= 0f)
                {
                    float lo = previousT, hi = t;
                    for (int k = 0; k < 20; k++)
                    {
                        float mid = (lo + hi) * 0.5f;
                        float3 m = origin + direction * mid;
                        if (m.y - HeightAt(m.xz) > 0f) lo = mid;
                        else hi = mid;
                    }

                    hit = origin + direction * hi;
                    return Definition.Contains(hit.xz);
                }

                previousT = t;
                previousGap = gap;
            }

            return false;
        }

        public void Dispose()
        {
            m_Source.Dispose();
            m_Water.Dispose();
            foreach (CategoryLayer layer in m_Layers.Values) layer.Dispose();
            m_Resources?.Dispose();
            m_Resources = null;
            m_Layers.Clear();
            m_NumberLayers?.Clear();
            m_Cache.Clear();
            m_WaterCache.Clear();
            m_WaterLru.Clear();
            m_Lru.Clear();
            m_Delta.Clear();
            Detail.Clear();
            m_PlayWater = null;
        }
    }
}
