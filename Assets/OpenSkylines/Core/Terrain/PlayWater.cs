using System;
using System.Collections.Generic;
using System.IO;
using OpenSkylines.Core.Terrain.Layers;

namespace OpenSkylines.Core.Terrain
{
    /// <summary>What made a play-time water body (issue #392); kept in saves, so values never change.</summary>
    public enum WaterBodyKind : byte
    {
        /// <summary>The lake behind a dam (#394).</summary>
        Reservoir = 1,

        /// <summary>A basin or pond the player digs (#38).</summary>
        Basin = 2,

        /// <summary>A canal reach between locks or weirs (#38).</summary>
        Canal = 3,

        /// <summary>Standing flood water (the flood simulation, #344).</summary>
        Flood = 4,

        /// <summary>Flood water left behind a flood wall or levee when the flood went down (#571): rain fills it, pumps drain it.</summary>
        Pond = 5,
    }

    /// <summary>
    /// A body's area and volume at each level, worked out from the ground
    /// (issue #392): rows every <see cref="Step"/> metres from the bottom up
    /// to the full level. Turns a volume into a level and back; between rows
    /// both are linear, so <see cref="LevelAt"/> and <see cref="VolumeAt"/>
    /// are exact inverses.
    /// </summary>
    public sealed class LevelVolumeTable
    {
        /// <summary>Metres between rows.</summary>
        public const float Step = 0.25f;

        readonly float[] m_Levels;
        readonly double[] m_Areas;
        readonly double[] m_Volumes;

        internal LevelVolumeTable(float[] levels, double[] areas, double[] volumes)
        {
            m_Levels = levels;
            m_Areas = areas;
            m_Volumes = volumes;
        }

        /// <summary>An empty body (its seed is not below its full level).</summary>
        internal static LevelVolumeTable Empty(float level) =>
            new LevelVolumeTable(new[] { level }, new[] { 0d }, new[] { 0d });

        public int Rows => m_Levels.Length;

        /// <summary>The surface at row k, metres.</summary>
        public float Level(int row) => m_Levels[row];

        /// <summary>Wet area at row k, square metres.</summary>
        public double Area(int row) => m_Areas[row];

        /// <summary>Water held at row k, cubic metres.</summary>
        public double Volume(int row) => m_Volumes[row];

        /// <summary>The lowest ground the body holds water over: at this level it is empty.</summary>
        public float Bottom => m_Levels[0];

        /// <summary>The full level: the last row.</summary>
        public float Top => m_Levels[m_Levels.Length - 1];

        /// <summary>Water held when full, cubic metres.</summary>
        public double FullVolume => m_Volumes[m_Volumes.Length - 1];

        /// <summary>Water held at a level, cubic metres (0 at or below the bottom, the full volume at or above the top).</summary>
        public double VolumeAt(float level) => Lerp(m_Volumes, level);

        /// <summary>Wet area at a level, square metres.</summary>
        public double AreaAt(float level) => Lerp(m_Areas, level);

        /// <summary>The level that holds a volume: the bottom for none, the top when it would overflow.</summary>
        public float LevelAt(double volume)
        {
            if (volume <= 0d || m_Levels.Length == 1) return Bottom;
            if (volume >= FullVolume) return Top;

            int lo = 0, hi = m_Volumes.Length - 1;
            while (hi - lo > 1)
            {
                int mid = (lo + hi) >> 1;
                if (m_Volumes[mid] <= volume) lo = mid;
                else hi = mid;
            }

            double span = m_Volumes[hi] - m_Volumes[lo];
            double t = span > 0d ? (volume - m_Volumes[lo]) / span : 0d;
            return (float)(m_Levels[lo] + t * (m_Levels[hi] - m_Levels[lo]));
        }

        double Lerp(double[] values, float level)
        {
            if (level <= Bottom || m_Levels.Length == 1) return values[0];
            if (level >= Top) return values[values.Length - 1];

            // Rows are evenly spaced except the last, which is the full level.
            int lo = Math.Min((int)((level - Bottom) / Step), m_Levels.Length - 2);
            while (lo > 0 && m_Levels[lo] > level) lo--;
            while (lo < m_Levels.Length - 2 && m_Levels[lo + 1] <= level) lo++;
            float span = m_Levels[lo + 1] - m_Levels[lo];
            double t = span > 0f ? (level - m_Levels[lo]) / (double)span : 0d;
            return values[lo] + t * (values[lo + 1] - values[lo]);
        }
    }

    /// <summary>
    /// One body of play-time water (issue #392): a flat surface at
    /// <see cref="Level"/> over the ground that connects to its seed below
    /// that level, inside its extent and behind its barrier. Changed only
    /// through <see cref="PlayWater"/>.
    /// </summary>
    public sealed class WaterBody
    {
        internal readonly List<long> TileKeys = new List<long>();
        internal readonly List<(int i, int j)> BarrierCells = new List<(int i, int j)>();

        internal WaterBody(int id, WaterBodyKind kind)
        {
            Id = id;
            Kind = kind;
        }

        /// <summary>Persistent id, from 1; never reused in a game.</summary>
        public int Id { get; }

        public WaterBodyKind Kind { get; }

        /// <summary>The level-0 terrain sample the water gathers from (a point on the valley floor; the bottom is found downhill from it).</summary>
        public int SeedI { get; internal set; }

        public int SeedJ { get; internal set; }

        /// <summary>The samples the water may cover (inclusive): the valley the dam holds, the basin dug.</summary>
        public int MinI { get; internal set; }

        public int MinJ { get; internal set; }
        public int MaxI { get; internal set; }
        public int MaxJ { get; internal set; }

        /// <summary>The highest the surface can stand (a dam's full supply level, a basin's rim); metres.</summary>
        public float FullLevel { get; internal set; }

        /// <summary>The surface now, metres; between <see cref="LevelVolumeTable.Bottom"/> and <see cref="FullLevel"/>.</summary>
        public float Level { get; internal set; }

        /// <summary>The samples water cannot pass (the dam's wall, a lock gate), as (i, j).</summary>
        public IReadOnlyList<(int i, int j)> Barrier => BarrierCells;

        /// <summary>Area and volume at each level; rebuilt with the wet area when the ground changes.</summary>
        public LevelVolumeTable Table { get; internal set; }

        /// <summary>Samples under water at the full level.</summary>
        public int FullCells { get; internal set; }

        /// <summary>Water held now, cubic metres.</summary>
        public double Volume => Table.VolumeAt(Level);

        /// <summary>Wet area now, square metres.</summary>
        public double Area => Table.AreaAt(Level);

        /// <summary>The level the water was last drawn at (redraw notices come a <see cref="PlayWater.DrawStep"/> apart).</summary>
        internal float DrawnLevel;
    }

    /// <summary>
    /// Water that changes in play (issue #392): a sparse layer of water
    /// bodies over the map's fixed water (<see cref="IWaterSource"/>). Each
    /// body has one flat level that rises and falls; where it covers the
    /// ground, its level wins over the fixed water. Not a fluid simulation.
    ///
    /// Built once per body, from the ground, by a priority flood from the
    /// seed: every sample gets its <i>fill level</i>, the lowest surface at
    /// which it joins the water (its own ground, or the lowest sill between it
    /// and the seed). At any level the wet area is exactly the samples whose
    /// fill level is below it, so moving the level needs no new flood; it is
    /// worked out again only when the ground, the extent, the barrier or the
    /// full level change. The same fill levels give the level-to-volume table.
    ///
    /// Grid: the terrain's level-0 samples, cell (i, j) at world
    /// (OriginX + i * CellSize, OriginZ + j * CellSize), kept in 64x64 tiles
    /// like the number layers (docs/design/LAYERS.md); tiles exist only where
    /// some body can reach. Where two bodies could reach the same sample, the
    /// lower id has it. Deterministic: fixed visiting orders, no time or
    /// random input; saved by <c>core.play-water</c> as the bodies alone (the
    /// cells and tables are rebuilt on load).
    ///
    /// Readers do not call this directly: <see cref="TerrainMap.WaterSurfaceAt"/>,
    /// <see cref="TerrainMap.WaterSample"/> and <see cref="TerrainMap.IsWater"/>
    /// give the effective water (this layer over the fixed one).
    ///
    /// Flood water cut off behind a flood wall or levee as a flood goes down
    /// stays as a pond (issue #571, PlayWater.Ponds.cs).
    /// </summary>
    public sealed partial class PlayWater
    {
        /// <summary>Tile size in samples (as the number layers).</summary>
        public const int TileShift = 6;
        public const int TileSize = 1 << TileShift;
        const int TileMask = TileSize - 1;

        /// <summary>The level moves this far, metres, before views are told to redraw.</summary>
        public const float DrawStep = 0.25f;

        /// <summary>Most samples one body's extent may hold (a 2048 x 2048 box).</summary>
        public const long MaxExtentSamples = 1L << 22;

        // 2: the ponds left behind flood defences (#571).
        const byte FormatVersion = 2;

        sealed class Tile
        {
            public readonly int[] Owner = new int[TileSize * TileSize];
            public readonly float[] Fill = new float[TileSize * TileSize];
            public int Count;
        }

        readonly Func<int, int, float> m_Ground;
        readonly Dictionary<long, Tile> m_Tiles = new Dictionary<long, Tile>();

        // Crests of walls, levees and quays (issue #38): water crosses such a sample only above its crest.
        readonly Dictionary<long, float> m_Crests = new Dictionary<long, float>();
        readonly List<WaterBody> m_Bodies = new List<WaterBody>();
        int m_NextId = 1;

        public readonly int SamplesX, SamplesZ;
        public readonly float OriginX, OriginZ, CellSize;

        /// <summary>
        /// The layer over a grid of <paramref name="samplesX"/> x <paramref name="samplesZ"/>
        /// samples, reading the ground (layers 0 + 1) at a sample with <paramref name="ground"/>.
        /// </summary>
        public PlayWater(int samplesX, int samplesZ, float originX, float originZ, float cellSize, Func<int, int, float> ground)
        {
            if (samplesX < 1 || samplesZ < 1) throw new ArgumentOutOfRangeException(nameof(samplesX));
            SamplesX = samplesX;
            SamplesZ = samplesZ;
            OriginX = originX;
            OriginZ = originZ;
            CellSize = cellSize;
            m_Ground = ground ?? throw new ArgumentNullException(nameof(ground));
        }

        /// <summary>Goes up on every change (a level, a body made or rebuilt): readers that cache the water compare it.</summary>
        public uint Revision { get; private set; }

        /// <summary>
        /// Raised when the water should be drawn again over an area (world
        /// X/Z): a body made, removed or rebuilt, or its level moved by
        /// <see cref="DrawStep"/> since it was last drawn.
        /// </summary>
        public event Action<LayerArea> Changed;

        /// <summary>The bodies, by id.</summary>
        public IReadOnlyList<WaterBody> Bodies => m_Bodies;

        public int Count => m_Bodies.Count;

        /// <summary>Tiles holding some body's cells.</summary>
        public int TileCount => m_Tiles.Count;

        public WaterBody Get(int id)
        {
            int k = IndexOf(id);
            return k < 0 ? null : m_Bodies[k];
        }

        // ------------------------------------------------------------------ grid

        /// <summary>The sample nearest a world X (clamped to the map).</summary>
        public int CellX(float x) => Math.Max(0, Math.Min(SamplesX - 1, (int)Math.Round((x - OriginX) / CellSize)));

        /// <summary>The sample nearest a world Z (clamped to the map).</summary>
        public int CellZ(float z) => Math.Max(0, Math.Min(SamplesZ - 1, (int)Math.Round((z - OriginZ) / CellSize)));

        // ------------------------------------------------------------------ reading

        /// <summary>The play-time water surface at sample (i, j), NaN where no body is wet. Clamped to the map.</summary>
        public float SurfaceAt(int i, int j)
        {
            if (!TryCell(i, j, out Tile tile, out int c)) return float.NaN;
            int owner = tile.Owner[c];
            if (owner == 0) return float.NaN;
            WaterBody body = Get(owner);
            return body != null && tile.Fill[c] < body.Level ? body.Level : float.NaN;
        }

        /// <summary>The body wet at sample (i, j) now; 0 where none is.</summary>
        public int BodyAt(int i, int j)
        {
            if (!TryCell(i, j, out Tile tile, out int c) || tile.Owner[c] == 0) return 0;
            WaterBody body = Get(tile.Owner[c]);
            return body != null && tile.Fill[c] < body.Level ? body.Id : 0;
        }

        /// <summary>
        /// Bare bank at sample (i, j): ground a body covers when full but not at
        /// its level now. 0 where there is none; up to 1 a metre or more above the water.
        /// </summary>
        public float BankAt(int i, int j)
        {
            if (!TryCell(i, j, out Tile tile, out int c) || tile.Owner[c] == 0) return 0f;
            WaterBody body = Get(tile.Owner[c]);
            if (body == null || tile.Fill[c] < body.Level) return 0f;
            return Math.Min(1f, 0.25f + (tile.Fill[c] - body.Level));
        }

        /// <summary>The surface at which sample (i, j) joins its body's water, NaN outside every body; with the owner.</summary>
        public float FillLevelAt(int i, int j, out int owner)
        {
            owner = 0;
            if (!TryCell(i, j, out Tile tile, out int c) || tile.Owner[c] == 0) return float.NaN;
            owner = tile.Owner[c];
            return tile.Fill[c];
        }

        /// <summary>
        /// Every sample a body covers when full, with its fill level, tile by
        /// tile in a fixed order: what a reservoir would drown, how far it
        /// reaches (issues #394, #399). Empty for an unknown id.
        /// </summary>
        public IEnumerable<(int i, int j, float fill)> CellsOf(int id)
        {
            WaterBody body = Get(id);
            if (body == null) yield break;
            foreach (long key in body.TileKeys)
            {
                if (!m_Tiles.TryGetValue(key, out Tile tile)) continue;
                int tx = (int)(uint)key, tz = (int)(key >> 32);
                for (int c = 0; c < tile.Owner.Length; c++)
                {
                    if (tile.Owner[c] == id) yield return ((tx << TileShift) + (c & TileMask), (tz << TileShift) + (c >> TileShift), tile.Fill[c]);
                }
            }
        }

        bool TryCell(int i, int j, out Tile tile, out int c)
        {
            tile = null;
            c = 0;
            if (m_Tiles.Count == 0) return false;
            i = Math.Max(0, Math.Min(SamplesX - 1, i));
            j = Math.Max(0, Math.Min(SamplesZ - 1, j));
            if (!m_Tiles.TryGetValue(TileKey(i >> TileShift, j >> TileShift), out tile)) return false;
            c = ((j & TileMask) << TileShift) + (i & TileMask);
            return true;
        }

        static long TileKey(int tx, int tz) => ((long)tz << 32) | (uint)tx;

        // ------------------------------------------------------------------ changing

        /// <summary>
        /// Makes a body: water gathering at the seed (or the low point downhill
        /// from it), held inside the extent (samples, inclusive) and behind
        /// the barrier, up to <paramref name="fullLevel"/>; its surface starts
        /// at <paramref name="level"/> (clamped). Returns it, with its table built.
        /// </summary>
        public WaterBody Add(WaterBodyKind kind, int seedI, int seedJ, int minI, int minJ, int maxI, int maxJ,
            float fullLevel, float level, IEnumerable<(int i, int j)> barrier = null)
        {
            var body = new WaterBody(m_NextId++, kind);
            Place(body, seedI, seedJ, minI, minJ, maxI, maxJ, fullLevel, level, barrier);
            m_Bodies.Add(body);
            Rebuild(new List<WaterBody> { body });
            body.Level = Clamp(body, level);
            body.DrawnLevel = body.Level;
            Touch(body);
            return body;
        }

        /// <summary>Takes a body away; others it was holding back may spread into its cells.</summary>
        public bool Remove(int id)
        {
            int k = IndexOf(id);
            if (k < 0) return false;
            WaterBody body = m_Bodies[k];
            List<PendingPond> left = CutOffAtRemoval(body);
            List<WaterBody> after = Overlapping(body);
            ClearCells(body);
            m_Bodies.RemoveAt(k);
            Rebuild(after);
            Touch(body);
            foreach (WaterBody b in after) Touch(b);
            BodyGone(id);
            AddPonds(left, 0);
            return true;
        }

        /// <summary>
        /// Takes several bodies away at once (a flood going down along a whole
        /// river, #344): the bodies they were holding back are worked out
        /// again once, not after each. Unknown ids are skipped; returns how
        /// many went.
        /// </summary>
        public int RemoveMany(IEnumerable<int> ids)
        {
            var gone = new List<WaterBody>();
            if (ids != null)
            {
                foreach (int id in ids)
                {
                    WaterBody body = Get(id);
                    if (body != null && !gone.Contains(body)) gone.Add(body);
                }
            }

            if (gone.Count == 0) return 0;
            List<PendingPond> left = null;
            foreach (WaterBody b in gone)
            {
                List<PendingPond> cut = CutOffAtRemoval(b);
                if (cut == null) continue;
                left ??= new List<PendingPond>();
                left.AddRange(cut);
            }

            List<WaterBody> set = Closure(gone);
            foreach (WaterBody b in set) ClearCells(b);
            foreach (WaterBody b in gone) m_Bodies.Remove(b);
            var after = new List<WaterBody>();
            foreach (WaterBody b in set)
            {
                if (!gone.Contains(b)) after.Add(b);
            }

            Rebuild(after);
            foreach (WaterBody b in gone) Touch(b);
            foreach (WaterBody b in after)
            {
                b.Level = Clamp(b, b.Level);
                Touch(b);
            }

            foreach (WaterBody b in gone) BodyGone(b.Id);
            AddPonds(left, 0);
            return gone.Count;
        }

        /// <summary>
        /// Sets a body's surface (clamped between its bottom and its full
        /// level). A flood going down leaves what it cannot drain behind a
        /// flood defence as a pond; rising over a pond's sill, it takes the
        /// pond back (issue #571).
        /// </summary>
        public void SetLevel(int id, float level)
        {
            WaterBody body = Get(id) ?? throw new ArgumentException("No water body " + id, nameof(id));
            float clamped = Clamp(body, level);
            if (clamped == body.Level) return;
            bool rising = clamped > body.Level;
            if (!rising && CutOffFalling(body, clamped)) clamped = Clamp(body, level);
            body.Level = clamped;
            Revision++;
            if (Math.Abs(clamped - body.DrawnLevel) >= DrawStep || clamped == body.Table.Bottom || clamped == body.FullLevel)
            {
                body.DrawnLevel = clamped;
                Changed?.Invoke(Bounds(body));
            }

            if (rising) TakeBackPonds(body);
        }

        /// <summary>Sets a body's surface to the level that holds a volume (cubic metres), by its table.</summary>
        public void SetVolume(int id, double volume)
        {
            WaterBody body = Get(id) ?? throw new ArgumentException("No water body " + id, nameof(id));
            SetLevel(id, body.Table.LevelAt(volume));
        }

        /// <summary>A new full level (a dam raised); the wet area and table are worked out again.</summary>
        public void SetFullLevel(int id, float fullLevel)
        {
            WaterBody body = Get(id) ?? throw new ArgumentException("No water body " + id, nameof(id));
            body.FullLevel = fullLevel;
            Reshape(body);
        }

        /// <summary>A new barrier (a dam's wall drawn again, a lock opened); the wet area and table are worked out again.</summary>
        public void SetBarrier(int id, IEnumerable<(int i, int j)> barrier)
        {
            WaterBody body = Get(id) ?? throw new ArgumentException("No water body " + id, nameof(id));
            body.BarrierCells.Clear();
            if (barrier != null) body.BarrierCells.AddRange(barrier);
            body.BarrierCells.Sort();
            Reshape(body);
        }

        /// <summary>
        /// The ground changed over an area (world X/Z, as
        /// <see cref="TerrainMap.Changed"/>): bodies whose extent meets it are
        /// worked out again (and those after them that meet those).
        /// </summary>
        public void GroundChanged(float minX, float minZ, float maxX, float maxZ)
        {
            if (m_Bodies.Count == 0) return;
            int i0 = (int)Math.Floor((minX - OriginX) / CellSize) - 1, i1 = (int)Math.Ceiling((maxX - OriginX) / CellSize) + 1;
            int j0 = (int)Math.Floor((minZ - OriginZ) / CellSize) - 1, j1 = (int)Math.Ceiling((maxZ - OriginZ) / CellSize) + 1;
            RebuildMeeting(i0, j0, i1, j1);
        }

        /// <summary>Crests held now (samples with a wall, levee or quay).</summary>
        public int CrestCount => m_Crests.Count;

        /// <summary>The crest of a wall, levee or quay at sample (i, j), metres; NaN where there is none.</summary>
        public float CrestAt(int i, int j) => m_Crests.TryGetValue(CellKey(i, j), out float c) ? c : float.NaN;

        /// <summary>
        /// The crests of the walls, levees and quays (issue #38), replacing
        /// those held before: at such a sample water stands as if the ground
        /// were at least at the crest, so it crosses only above it (the
        /// overtopping depth is the level less the crest). Bodies whose extent
        /// meets a sample that changed are worked out again. Not cleared by
        /// <see cref="Clear"/>: the crests belong to the structures, saved with them.
        /// </summary>
        public void SetCrests(IEnumerable<(int i, int j, float crest)> crests)
        {
            var next = new Dictionary<long, float>();
            if (crests != null)
            {
                foreach ((int i, int j, float crest) in crests)
                {
                    if (i < 0 || j < 0 || i >= SamplesX || j >= SamplesZ || float.IsNaN(crest)) continue;
                    long key = CellKey(i, j);
                    if (!next.TryGetValue(key, out float had) || crest > had) next[key] = crest;
                }
            }

            int i0 = int.MaxValue, j0 = int.MaxValue, i1 = int.MinValue, j1 = int.MinValue;
            void Grow(long key)
            {
                int i = (int)(uint)key, j = (int)(key >> 32);
                i0 = Math.Min(i0, i);
                j0 = Math.Min(j0, j);
                i1 = Math.Max(i1, i);
                j1 = Math.Max(j1, j);
            }

            foreach (KeyValuePair<long, float> kv in m_Crests)
            {
                if (!next.TryGetValue(kv.Key, out float now) || now != kv.Value) Grow(kv.Key);
            }

            foreach (KeyValuePair<long, float> kv in next)
            {
                if (!m_Crests.TryGetValue(kv.Key, out float was) || was != kv.Value) Grow(kv.Key);
            }

            if (i0 == int.MaxValue) return;

            // What floods stand there now: water a closed gate, a mended breach or a new wall cuts off stays as a pond (#571).
            List<(WaterBody flood, Dictionary<long, float> wet)> before = WetFloodsMeeting(i0 - 1, j0 - 1, i1 + 1, j1 + 1);
            m_Crests.Clear();
            foreach (KeyValuePair<long, float> kv in next) m_Crests.Add(kv.Key, kv.Value);
            Revision++;
            RebuildMeeting(i0 - 1, j0 - 1, i1 + 1, j1 + 1);
            CutOffByCrests(before);
        }

        static long CellKey(int i, int j) => ((long)j << 32) | (uint)i;

        /// <summary>Works out again the bodies whose extent meets samples i0..i1, j0..j1 (and those after them that meet those).</summary>
        void RebuildMeeting(int i0, int j0, int i1, int j1)
        {
            if (m_Bodies.Count == 0) return;
            var hit = new List<WaterBody>();
            foreach (WaterBody b in m_Bodies)
            {
                if (b.MinI <= i1 && b.MaxI >= i0 && b.MinJ <= j1 && b.MaxJ >= j0) hit.Add(b);
            }

            if (hit.Count == 0) return;
            List<WaterBody> set = Closure(hit);
            foreach (WaterBody b in set) ClearCells(b);
            Rebuild(set);
            foreach (WaterBody b in set)
            {
                b.Level = Clamp(b, b.Level);
                Touch(b);
            }
        }

        /// <summary>No bodies (a new game, or a save without play-time water). The crests stay (<see cref="SetCrests"/>).</summary>
        public void Clear()
        {
            var was = new List<WaterBody>(m_Bodies);
            m_Bodies.Clear();
            m_Tiles.Clear();
            m_Ponds.Clear();
            m_NextId = 1;
            foreach (WaterBody b in was) Touch(b);
            Revision++;
        }

        void Reshape(WaterBody body)
        {
            List<WaterBody> set = Closure(new List<WaterBody> { body });
            foreach (WaterBody b in set) ClearCells(b);
            Rebuild(set);
            foreach (WaterBody b in set)
            {
                b.Level = Clamp(b, b.Level);
                Touch(b);
            }
        }

        void Place(WaterBody body, int seedI, int seedJ, int minI, int minJ, int maxI, int maxJ, float fullLevel, float level,
            IEnumerable<(int i, int j)> barrier)
        {
            minI = Math.Max(0, Math.Min(minI, maxI));
            minJ = Math.Max(0, Math.Min(minJ, maxJ));
            maxI = Math.Min(SamplesX - 1, Math.Max(maxI, minI));
            maxJ = Math.Min(SamplesZ - 1, Math.Max(maxJ, minJ));
            if ((long)(maxI - minI + 1) * (maxJ - minJ + 1) > MaxExtentSamples)
            {
                throw new ArgumentException("A water body's extent is too large: " + (maxI - minI + 1) + " x " + (maxJ - minJ + 1) + " samples");
            }

            body.SeedI = Math.Max(minI, Math.Min(maxI, seedI));
            body.SeedJ = Math.Max(minJ, Math.Min(maxJ, seedJ));
            body.MinI = minI;
            body.MinJ = minJ;
            body.MaxI = maxI;
            body.MaxJ = maxJ;
            body.FullLevel = fullLevel;
            body.Level = level;
            body.BarrierCells.Clear();
            if (barrier != null) body.BarrierCells.AddRange(barrier);
            body.BarrierCells.Sort();
        }

        static float Clamp(WaterBody body, float level)
        {
            if (float.IsNaN(level)) level = body.Table.Bottom;
            return Math.Max(body.Table.Bottom, Math.Min(body.FullLevel, level));
        }

        int IndexOf(int id)
        {
            int lo = 0, hi = m_Bodies.Count - 1;
            while (lo <= hi)
            {
                int mid = (lo + hi) >> 1;
                int v = m_Bodies[mid].Id;
                if (v == id) return mid;
                if (v < id) lo = mid + 1;
                else hi = mid - 1;
            }

            return -1;
        }

        static bool Meets(WaterBody a, WaterBody b) =>
            a.MinI <= b.MaxI + 1 && a.MaxI + 1 >= b.MinI && a.MinJ <= b.MaxJ + 1 && a.MaxJ + 1 >= b.MinJ;

        /// <summary>The bodies after <paramref name="body"/> (by id) whose extents meet it, and so on.</summary>
        List<WaterBody> Overlapping(WaterBody body)
        {
            List<WaterBody> set = Closure(new List<WaterBody> { body });
            set.Remove(body);
            return set;
        }

        /// <summary>The given bodies and every later one whose extent meets one of them, by id.</summary>
        List<WaterBody> Closure(List<WaterBody> start)
        {
            var set = new List<WaterBody>(start);
            bool grew = true;
            while (grew)
            {
                grew = false;
                foreach (WaterBody b in m_Bodies)
                {
                    if (set.Contains(b)) continue;
                    foreach (WaterBody s in set)
                    {
                        if (b.Id > s.Id && Meets(b, s))
                        {
                            set.Add(b);
                            grew = true;
                            break;
                        }
                    }
                }
            }

            set.Sort((a, b) => a.Id.CompareTo(b.Id));
            return set;
        }

        void ClearCells(WaterBody body)
        {
            foreach (long key in body.TileKeys)
            {
                if (!m_Tiles.TryGetValue(key, out Tile tile)) continue;
                for (int c = 0; c < tile.Owner.Length; c++)
                {
                    if (tile.Owner[c] == body.Id)
                    {
                        tile.Owner[c] = 0;
                        tile.Fill[c] = 0f;
                        tile.Count--;
                    }
                }

                if (tile.Count <= 0) m_Tiles.Remove(key);
            }

            body.TileKeys.Clear();
            body.FullCells = 0;
        }

        void Touch(WaterBody body)
        {
            Revision++;
            body.DrawnLevel = body.Level;
            Changed?.Invoke(Bounds(body));
        }

        /// <summary>A body's extent in world X/Z, a sample's width beyond its edge samples.</summary>
        public LayerArea Bounds(WaterBody body) => new LayerArea(
            OriginX + (body.MinI - 1) * CellSize, OriginZ + (body.MinJ - 1) * CellSize,
            OriginX + (body.MaxI + 1) * CellSize, OriginZ + (body.MaxJ + 1) * CellSize);

        // ------------------------------------------------------------------ building

        /// <summary>Works out the cells and tables of these bodies, in id order; their old cells must be cleared.</summary>
        void Rebuild(List<WaterBody> bodies)
        {
            foreach (WaterBody b in bodies) Build(b);
        }

        void Build(WaterBody body)
        {
            int w = body.MaxI - body.MinI + 1, h = body.MaxJ - body.MinJ + 1;
            int n = w * h;
            var ground = new float[n];
            var state = new byte[n]; // 0 open, 1 wall, 2 done
            for (int k = 0; k < n; k++) ground[k] = float.NaN;

            foreach ((int i, int j) in body.BarrierCells)
            {
                if (i >= body.MinI && i <= body.MaxI && j >= body.MinJ && j <= body.MaxJ) state[(j - body.MinJ) * w + (i - body.MinI)] = 1;
            }

            // Samples another body already holds are walls too (the lower id keeps them).
            for (int tz = body.MinJ >> TileShift; tz <= body.MaxJ >> TileShift; tz++)
            {
                for (int tx = body.MinI >> TileShift; tx <= body.MaxI >> TileShift; tx++)
                {
                    if (!m_Tiles.TryGetValue(TileKey(tx, tz), out Tile tile)) continue;
                    for (int c = 0; c < tile.Owner.Length; c++)
                    {
                        if (tile.Owner[c] == 0 || tile.Owner[c] == body.Id) continue;
                        int i = (tx << TileShift) + (c & TileMask), j = (tz << TileShift) + (c >> TileShift);
                        if (i >= body.MinI && i <= body.MaxI && j >= body.MinJ && j <= body.MaxJ) state[(j - body.MinJ) * w + (i - body.MinI)] = 1;
                    }
                }
            }

            float GroundAt(int k)
            {
                float g = ground[k];
                if (float.IsNaN(g))
                {
                    int gi = body.MinI + k % w, gj = body.MinJ + k / w;
                    g = m_Ground(gi, gj);

                    // A wall's crest stands for the ground there: water crosses it only above the crest.
                    if (m_Crests.Count > 0 && m_Crests.TryGetValue(CellKey(gi, gj), out float crest) && crest > g) g = crest;
                    ground[k] = g;
                }

                return g;
            }

            // The seed runs downhill (eight neighbours, the first lowest in a fixed order) to the valley floor.
            int seed = (body.SeedJ - body.MinJ) * w + (body.SeedI - body.MinI);
            for (int guard = 0; guard < n; guard++)
            {
                int si = seed % w, sj = seed / w, best = seed;
                float lowest = GroundAt(seed);
                for (int dj = -1; dj <= 1; dj++)
                {
                    for (int di = -1; di <= 1; di++)
                    {
                        int ni = si + di, nj = sj + dj;
                        if ((di == 0 && dj == 0) || ni < 0 || nj < 0 || ni >= w || nj >= h) continue;
                        int nk = nj * w + ni;
                        if (state[nk] == 1) continue;
                        float g = GroundAt(nk);
                        if (g < lowest)
                        {
                            lowest = g;
                            best = nk;
                        }
                    }
                }

                if (best == seed) break;
                seed = best;
            }

            var cells = new List<int>();
            var fills = new List<float>();
            Flood(seed);

            // Water gathers at the lowest ground the full body holds (the seed may sit on a
            // ledge above it): flood again from there, so every level's wet area includes it.
            int lowestCell = seed;
            foreach (int k in cells)
            {
                if (GroundAt(k) < GroundAt(lowestCell) || (GroundAt(k) == GroundAt(lowestCell) && k < lowestCell)) lowestCell = k;
            }

            if (lowestCell != seed && GroundAt(lowestCell) < GroundAt(seed))
            {
                foreach (int k in cells) state[k] = 0;
                cells.Clear();
                fills.Clear();
                Flood(lowestCell);
            }

            void Flood(int start)
            {
                if (state[start] == 1 || !(GroundAt(start) < body.FullLevel)) return;

                // Priority flood: cells leave the heap in order of fill level (then index), each once.
                var heap = new FillHeap();
                heap.Push(GroundAt(start), start);
                while (heap.Count > 0)
                {
                    heap.Pop(out float fill, out int k);
                    if (state[k] != 0) continue;
                    state[k] = 2;
                    cells.Add(k);
                    fills.Add(fill);
                    int ci = k % w, cj = k / w;
                    Visit(ci + 1, cj, fill);
                    Visit(ci - 1, cj, fill);
                    Visit(ci, cj + 1, fill);
                    Visit(ci, cj - 1, fill);
                }

                void Visit(int ni, int nj, float from)
                {
                    if (ni < 0 || nj < 0 || ni >= w || nj >= h) return;
                    int nk = nj * w + ni;
                    if (state[nk] != 0) return;
                    float f = Math.Max(from, GroundAt(nk));
                    if (f < body.FullLevel) heap.Push(f, nk);
                }
            }

            // Into the tiles.
            var keys = new SortedSet<long>();
            for (int m = 0; m < cells.Count; m++)
            {
                int k = cells[m];
                int i = body.MinI + k % w, j = body.MinJ + k / w;
                long key = TileKey(i >> TileShift, j >> TileShift);
                if (!m_Tiles.TryGetValue(key, out Tile tile))
                {
                    tile = new Tile();
                    m_Tiles.Add(key, tile);
                }

                int c = ((j & TileMask) << TileShift) + (i & TileMask);
                tile.Owner[c] = body.Id;
                tile.Fill[c] = fills[m];
                tile.Count++;
                keys.Add(key);
            }

            body.TileKeys.Clear();
            body.TileKeys.AddRange(keys);
            body.FullCells = cells.Count;
            body.Table = BuildTable(body, cells, fills, ground);
        }

        LevelVolumeTable BuildTable(WaterBody body, List<int> cells, List<float> fills, float[] ground)
        {
            if (cells.Count == 0) return LevelVolumeTable.Empty(body.FullLevel);

            // Fill levels come out of the flood in rising order, so one pass adds cells as each row's level passes them.
            float bottom = fills[0];
            int rows = (int)Math.Ceiling((body.FullLevel - bottom) / LevelVolumeTable.Step) + 1;
            rows = Math.Max(2, rows);
            var levels = new float[rows];
            var areas = new double[rows];
            var volumes = new double[rows];
            double cellArea = (double)CellSize * CellSize;
            int next = 0;
            long count = 0;
            double sumGround = 0d;
            for (int r = 0; r < rows; r++)
            {
                float level = r == rows - 1 ? body.FullLevel : bottom + r * LevelVolumeTable.Step;
                if (r > 0 && level <= levels[r - 1]) level = levels[r - 1];
                while (next < cells.Count && fills[next] < level)
                {
                    sumGround += ground[cells[next]];
                    count++;
                    next++;
                }

                levels[r] = level;
                areas[r] = count * cellArea;
                volumes[r] = Math.Max(0d, (count * (double)level - sumGround) * cellArea);
            }

            return new LevelVolumeTable(levels, areas, volumes);
        }

        /// <summary>A binary min-heap of (fill level, cell), ties by cell, so the flood visits in one fixed order.</summary>
        sealed class FillHeap
        {
            float[] m_Keys = new float[256];
            int[] m_Cells = new int[256];

            public int Count { get; private set; }

            bool Less(int a, int b) => m_Keys[a] < m_Keys[b] || (m_Keys[a] == m_Keys[b] && m_Cells[a] < m_Cells[b]);

            void Swap(int a, int b)
            {
                (m_Keys[a], m_Keys[b]) = (m_Keys[b], m_Keys[a]);
                (m_Cells[a], m_Cells[b]) = (m_Cells[b], m_Cells[a]);
            }

            public void Push(float key, int cell)
            {
                if (Count == m_Keys.Length)
                {
                    Array.Resize(ref m_Keys, Count * 2);
                    Array.Resize(ref m_Cells, Count * 2);
                }

                int k = Count++;
                m_Keys[k] = key;
                m_Cells[k] = cell;
                while (k > 0)
                {
                    int parent = (k - 1) >> 1;
                    if (!Less(k, parent)) break;
                    Swap(k, parent);
                    k = parent;
                }
            }

            public void Pop(out float key, out int cell)
            {
                key = m_Keys[0];
                cell = m_Cells[0];
                Count--;
                m_Keys[0] = m_Keys[Count];
                m_Cells[0] = m_Cells[Count];
                int k = 0;
                while (true)
                {
                    int l = 2 * k + 1, r = l + 1, m = k;
                    if (l < Count && Less(l, m)) m = l;
                    if (r < Count && Less(r, m)) m = r;
                    if (m == k) break;
                    Swap(k, m);
                    k = m;
                }
            }
        }

        // ------------------------------------------------------------------ saving

        /// <summary>The bodies (not their cells, which are rebuilt from the ground): for <c>core.play-water</c>.</summary>
        public void Write(BinaryWriter writer)
        {
            writer.Write(FormatVersion);
            writer.Write(m_NextId);
            writer.Write(m_Bodies.Count);
            foreach (WaterBody b in m_Bodies)
            {
                writer.Write(b.Id);
                writer.Write((byte)b.Kind);
                writer.Write(b.SeedI);
                writer.Write(b.SeedJ);
                writer.Write(b.MinI);
                writer.Write(b.MinJ);
                writer.Write(b.MaxI);
                writer.Write(b.MaxJ);
                writer.Write(b.FullLevel);
                writer.Write(b.Level);
                writer.Write(b.BarrierCells.Count);
                foreach ((int i, int j) in b.BarrierCells)
                {
                    writer.Write(i);
                    writer.Write(j);
                }
            }

            WritePonds(writer);
        }

        /// <summary>Reads what <see cref="Write"/> wrote, replacing every body, and works out their cells again (in id order).</summary>
        public void Read(BinaryReader reader)
        {
            byte version = reader.ReadByte();
            if (version > FormatVersion) throw new InvalidDataException("Play-time water format " + version + " is newer than this game reads");
            Clear();
            m_NextId = reader.ReadInt32();
            int count = reader.ReadInt32();
            for (int k = 0; k < count; k++)
            {
                int id = reader.ReadInt32();
                var body = new WaterBody(id, (WaterBodyKind)reader.ReadByte());
                int seedI = reader.ReadInt32(), seedJ = reader.ReadInt32();
                int minI = reader.ReadInt32(), minJ = reader.ReadInt32(), maxI = reader.ReadInt32(), maxJ = reader.ReadInt32();
                float full = reader.ReadSingle(), level = reader.ReadSingle();
                int barrier = global::OpenSkylines.Core.Saving.BoundedRead.Count(reader, 8, what: "a water body's barrier");
                var cells = new List<(int i, int j)>(barrier);
                for (int m = 0; m < barrier; m++) cells.Add((reader.ReadInt32(), reader.ReadInt32()));
                Place(body, seedI, seedJ, minI, minJ, maxI, maxJ, full, level, cells);
                m_Bodies.Add(body);
                m_NextId = Math.Max(m_NextId, id + 1);
            }

            if (version >= 2) ReadPonds(reader);
            m_Bodies.Sort((a, b) => a.Id.CompareTo(b.Id));
            Rebuild(new List<WaterBody>(m_Bodies));
            foreach (WaterBody b in m_Bodies)
            {
                // The saved level stands as it was, unless the ground under the body changed since.
                b.Level = Clamp(b, b.Level);
                Touch(b);
            }
        }
    }
}
