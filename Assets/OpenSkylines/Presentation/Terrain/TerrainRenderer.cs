using System.Collections.Generic;
using OpenSkylines.Core.Terrain;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;

namespace OpenSkylines.Presentation.Terrain
{
    /// <summary>
    /// Draws the map's ground as a quadtree of chunks around the camera. Every
    /// chunk is 64 by 64 cells of one pyramid level, so near chunks are 8 m
    /// detailed and far ones coarse; a 200 km map costs about the same to draw as
    /// a 5 km one. Chunk meshes are built on demand within a time budget, cached,
    /// and rebuilt where layer 1 changes. Skirts hide cracks between levels.
    ///
    /// Below level 0 (the map's cells) come the detail levels (issue #128,
    /// <see cref="TerrainDetailLevels"/>): -1, -2, -3 are 4, 2 and 1 m on an
    /// 8 m map, 64 cells a chunk like the rest. A chunk splits into them only
    /// where the detail layer has a tile finer than the chunk, so they cost
    /// nothing elsewhere. Every chunk adds the detail residuals at its
    /// vertices, so fine and coarse chunks agree on their shared vertices,
    /// and only chunks overlapping a change (detail included) are rebuilt.
    /// </summary>
    public sealed class TerrainRenderer : MonoBehaviour
    {
        public const int ChunkCells = 64;
        static readonly int TideLevelId = Shader.PropertyToID("_TideLevel");

        [Tooltip("A chunk splits into finer ones when the camera is closer than this many chunk widths.")]
        [SerializeField] float m_SplitDistance = 2.2f;
        [Tooltip("Milliseconds per frame spent building chunk meshes.")]
        [SerializeField] float m_BuildBudgetMs = 6f;
        [SerializeField] int m_MaxCachedMeshes = 2000;

        readonly struct ChunkKey : System.IEquatable<ChunkKey>
        {
            public readonly int Level, X, Z;
            public ChunkKey(int level, int x, int z) { Level = level; X = x; Z = z; }
            public bool Equals(ChunkKey o) => Level == o.Level && X == o.X && Z == o.Z;
            public override bool Equals(object obj) => obj is ChunkKey o && Equals(o);
            public override int GetHashCode() => (int)math.hash(new int3(Level, X, Z));
        }

        sealed class Chunk
        {
            public Mesh Mesh;

            /// <summary>Water surface in this chunk; null when it is all dry.</summary>
            public Mesh Water;

            /// <summary>Overlay colours for this chunk, built while an overlay is shown.</summary>
            public Texture2D Overlay;
            public uint OverlayRevision;

            /// <summary>The layer (category or number) the overlay colours were built from: another layer (even at the same revision) rebuilds them.</summary>
            public object OverlayLayer;
            public MaterialPropertyBlock Properties;
            public ChunkKey Key;
            public Matrix4x4 Matrix;
            public int LastUsedFrame;
        }

        readonly Dictionary<ChunkKey, Chunk> m_Chunks = new Dictionary<ChunkKey, Chunk>();
        readonly List<ChunkKey> m_Wanted = new List<ChunkKey>();
        readonly List<ChunkKey> m_Draw = new List<ChunkKey>();
        readonly HashSet<ChunkKey> m_DrawSet = new HashSet<ChunkKey>();
        readonly List<ChunkKey> m_Evict = new List<ChunkKey>();

        TerrainMap m_Map;
        Material m_TerrainMaterial;
        Material m_WaterMaterial;
        readonly System.Diagnostics.Stopwatch m_Stopwatch = new System.Diagnostics.Stopwatch();

        // Reused build buffers.
        readonly List<Vector3> m_Vertices = new List<Vector3>();
        readonly List<Vector3> m_Normals = new List<Vector3>();
        // Second UV channel of the ground: x is bare bank (issue #392), 0 to 1.
        readonly List<Vector2> m_Bank = new List<Vector2>();
        readonly List<int> m_Indices = new List<int>();
        float[] m_Heights = new float[0];
        float[] m_Coarse = new float[0];

        /// <summary>Levels below 0 down to 1 m, for this map's cell size.</summary>
        int m_FineLevels;

        public int DrawnChunks => m_Draw.Count;
        public int CachedChunks => m_Chunks.Count;
        public int PendingChunks { get; private set; }

        void Awake()
        {
            m_TerrainMaterial = new Material(Resources.Load<Shader>("Shaders/Terrain")) { name = "Terrain" };
            m_WaterMaterial = new Material(Resources.Load<Shader>("Shaders/Water")) { name = "Water" };
        }

        void OnEnable()
        {
            MapSession.Opened += Bind;
            if (MapSession.HasMap)
            {
                Bind(MapSession.Current);
            }
        }

        void OnDisable()
        {
            MapSession.Opened -= Bind;
            Unbind();
        }

        void Bind(TerrainMap map)
        {
            Unbind();
            m_Map = map;
            m_FineLevels = TerrainDetailLevels.FineLevelCount(map.Definition.CellSize);
            m_Map.Changed += HandleTerrainChanged;
            // Play-time water (issue #392): the surface and the bare bank follow its level.
            m_Map.WaterChanged += HandleTerrainChanged;
            m_TerrainMaterial.SetFloat("_SeaLevel", map.Definition.SeaLevel);
        }

        void Unbind()
        {
            if (m_Map != null)
            {
                m_Map.Changed -= HandleTerrainChanged;
                m_Map.WaterChanged -= HandleTerrainChanged;
            }

            m_Map = null;
            foreach (Chunk chunk in m_Chunks.Values)
            {
                DestroyChunk(chunk);
            }

            m_Chunks.Clear();
        }

        /// <summary>
        /// A category layer to tint the terrain with (the land-use plan, for
        /// example), and how each value is coloured. Null shows plain terrain.
        /// </summary>
        public static OpenSkylines.Core.Terrain.Layers.CategoryLayer Overlay;
        public static System.Func<byte, Color32> OverlayColours;

        /// <summary>
        /// Cells marked over the category <see cref="Overlay"/>, drawn in
        /// diagonal stripes so they read as not yet in force (the land-use plan
        /// changes waiting for politics): wherever this layer holds anything
        /// but its background, every other stripe takes
        /// <see cref="OverlayMarkColours"/> of its value. Same grid as the overlay; null for none.
        /// </summary>
        public static OpenSkylines.Core.Terrain.Layers.CategoryLayer OverlayMarks;
        public static System.Func<byte, Color32> OverlayMarkColours;

        /// <summary>
        /// A number layer to tint the terrain with (noise, pollution, land
        /// value), blended smoothly, coloured by <see cref="NumberOverlayRamp"/>.
        /// Shown only while no category <see cref="Overlay"/> is; set both with
        /// <see cref="ShowNumbers"/> and clear them with <see cref="HideNumbers"/>.
        /// </summary>
        public static OpenSkylines.Core.Terrain.Layers.NumberLayer NumberOverlay;
        public static OpenSkylines.Core.Terrain.Layers.NumberRamp NumberOverlayRamp;

        /// <summary>Tints the terrain with a number layer through a colour ramp, taking the place of any category overlay.</summary>
        public static void ShowNumbers(OpenSkylines.Core.Terrain.Layers.NumberLayer layer, OpenSkylines.Core.Terrain.Layers.NumberRamp ramp)
        {
            Overlay = null;
            NumberOverlay = layer;
            NumberOverlayRamp = ramp;
        }

        /// <summary>Stops tinting with <paramref name="layer"/> (any number layer when null), leaving other overlays alone.</summary>
        public static void HideNumbers(OpenSkylines.Core.Terrain.Layers.NumberLayer layer = null)
        {
            if (layer != null && NumberOverlay != layer) return;
            NumberOverlay = null;
            NumberOverlayRamp = null;
        }

        /// <summary>What the overlay draws this frame: the category layer, else the number layer, else null.</summary>
        static object OverlaySource =>
            Overlay != null && OverlayColours != null ? Overlay :
            NumberOverlay != null && NumberOverlayRamp != null ? NumberOverlay : (object)null;

        static uint OverlaySourceRevision =>
            Overlay != null && OverlayColours != null ? CategoryRevision : NumberOverlay != null ? NumberOverlay.Revision : 0u;

        // The category overlay and its marks: both only ever count up, so any change to either changes this.
        static uint CategoryRevision =>
            unchecked(Overlay.Revision + (OverlayMarks != null && OverlayMarkColours != null ? (OverlayMarks.Revision + 1u) * 65_599u : 0u));

        /// <summary>
        /// The underground view's slice: when <see cref="CutMaterial"/> is set and
        /// <see cref="CutDepth"/> is above zero, the ground is drawn that many
        /// metres lower with that material instead of its surface (and no water),
        /// as if cut away down to there. Set by the underground view.
        /// </summary>
        public static float CutDepth;
        public static Material CutMaterial;
        const int OverlayTexels = 64;

        static void DestroyChunk(Chunk chunk)
        {
            if (chunk.Overlay != null) Destroy(chunk.Overlay);
            Destroy(chunk.Mesh);
            if (chunk.Water != null)
            {
                Destroy(chunk.Water);
            }
        }

        void OnDestroy()
        {
            Unbind();
            Destroy(m_TerrainMaterial);
            Destroy(m_WaterMaterial);
        }

        void HandleTerrainChanged(float4 area)
        {
            // Throw away every chunk, at any level, that overlaps the change.
            m_Evict.Clear();
            foreach (KeyValuePair<ChunkKey, Chunk> pair in m_Chunks)
            {
                float4 b = ChunkBounds(pair.Key);
                if (b.x <= area.z && b.z >= area.x && b.y <= area.w && b.w >= area.y)
                {
                    m_Evict.Add(pair.Key);
                }
            }

            foreach (ChunkKey key in m_Evict)
            {
                DestroyChunk(m_Chunks[key]);
                m_Chunks.Remove(key);
            }
        }

        void LateUpdate()
        {
            Camera camera = Camera.main;
            if (m_Map == null || camera == null)
            {
                return;
            }

            Shader.SetGlobalFloat(TideLevelId, TideClock.SeaLevelNow(m_Map.Definition));
            SelectChunks(camera.transform.position);
            BuildMissing();
            CollectDrawList();
            Draw(camera);
            EvictOld();
        }

        // ------------------------------------------------------------------ selection

        int ChunksX(int level) => (LevelSamplesX(level) - 1 + ChunkCells - 1) / ChunkCells;
        int ChunksZ(int level) => (LevelSamplesZ(level) - 1 + ChunkCells - 1) / ChunkCells;

        // Levels below 0 are the detail levels: the map's grid split 2^-level times.
        float LevelSpacing(int level) => TerrainDetailLevels.Spacing(m_Map.Definition.CellSize, level);
        int LevelSamplesX(int level) => level >= 0 ? m_Map.SamplesX(level) : TerrainDetailLevels.FineSamples(m_Map.Definition.SamplesX, level);
        int LevelSamplesZ(int level) => level >= 0 ? m_Map.SamplesZ(level) : TerrainDetailLevels.FineSamples(m_Map.Definition.SamplesZ, level);

        float2 LevelPosition(int level, int i, int j) => level >= 0
            ? m_Map.SamplePosition(level, i, j)
            : m_Map.Definition.Clamp(m_Map.Definition.Min + new float2(i, j) * LevelSpacing(level));

        /// <summary>World XZ bounds of a chunk: (min.x, min.z, max.x, max.z).</summary>
        float4 ChunkBounds(ChunkKey key)
        {
            float size = ChunkCells * LevelSpacing(key.Level);
            float2 min = m_Map.Definition.Min + new float2(key.X, key.Z) * size;
            float2 max = math.min(min + size, m_Map.Definition.Max);
            return new float4(min, max);
        }

        void SelectChunks(float3 cameraPosition)
        {
            m_Wanted.Clear();
            int top = m_Map.LevelCount - 1;
            for (int z = 0; z < ChunksZ(top); z++)
            {
                for (int x = 0; x < ChunksX(top); x++)
                {
                    Select(new ChunkKey(top, x, z), cameraPosition);
                }
            }
        }

        void Select(ChunkKey key, float3 cameraPosition)
        {
            float4 b = ChunkBounds(key);
            float2 closest = math.clamp(cameraPosition.xz, b.xy, b.zw);
            // Near chunks measure from the ground itself, so a hill town's detail is not judged from sea level.
            float ground = key.Level <= 0 ? m_Map.CoarseHeightAt(closest) : m_Map.Definition.SeaLevel;
            float distance = math.length(new float3(closest.x - cameraPosition.x, math.max(0f, cameraPosition.y - ground), closest.y - cameraPosition.z));
            float size = ChunkCells * LevelSpacing(key.Level);

            // Down to the map's cells by distance; below them only where there is finer detail.
            bool split = distance < size * m_SplitDistance
                && (key.Level > 0
                    || (key.Level > -m_FineLevels && TerrainDetailLevels.HasFinerDetail(m_Map.Detail, LevelSpacing(key.Level), b.x, b.y, b.z, b.w)));
            if (split)
            {
                int level = key.Level - 1;
                for (int dz = 0; dz < 2; dz++)
                {
                    for (int dx = 0; dx < 2; dx++)
                    {
                        int cx = key.X * 2 + dx, cz = key.Z * 2 + dz;
                        if (cx < ChunksX(level) && cz < ChunksZ(level))
                        {
                            Select(new ChunkKey(level, cx, cz), cameraPosition);
                        }
                    }
                }

                return;
            }

            m_Wanted.Add(key);
        }

        void BuildMissing()
        {
            // Coarse chunks first, so there is always something on screen.
            m_Wanted.Sort((a, b) => b.Level.CompareTo(a.Level));
            m_Stopwatch.Restart();
            int pending = 0;
            foreach (ChunkKey key in m_Wanted)
            {
                if (m_Chunks.ContainsKey(key))
                {
                    continue;
                }

                if (m_Stopwatch.Elapsed.TotalMilliseconds > m_BuildBudgetMs)
                {
                    pending++;
                    continue;
                }

                m_Chunks[key] = BuildChunk(key);
            }

            PendingChunks = pending;
        }

        void CollectDrawList()
        {
            m_Draw.Clear();
            m_DrawSet.Clear();
            foreach (ChunkKey wanted in m_Wanted)
            {
                // Until a chunk is built, its nearest built ancestor stands in.
                ChunkKey key = wanted;
                while (!m_Chunks.ContainsKey(key) && key.Level < m_Map.LevelCount - 1)
                {
                    key = new ChunkKey(key.Level + 1, key.X >> 1, key.Z >> 1);
                }

                if (m_Chunks.ContainsKey(key) && m_DrawSet.Add(key))
                {
                    m_Draw.Add(key);
                }
            }

            // A stand-in ancestor covers its built children too; drop those to avoid z-fighting.
            m_Draw.RemoveAll(k => HasAncestorIn(k, m_DrawSet));
        }

        bool HasAncestorIn(ChunkKey key, HashSet<ChunkKey> set)
        {
            for (int level = key.Level + 1; level < m_Map.LevelCount; level++)
            {
                int shift = level - key.Level;
                if (set.Contains(new ChunkKey(level, key.X >> shift, key.Z >> shift)))
                {
                    return true;
                }
            }

            return false;
        }

        void Draw(Camera camera)
        {
            var terrainParams = new RenderParams(m_TerrainMaterial)
            {
                shadowCastingMode = ShadowCastingMode.On,
                receiveShadows = true,
                layer = gameObject.layer,
            };

            if (CutMaterial != null && CutDepth > 0f)
            {
                var cutParams = new RenderParams(CutMaterial) { shadowCastingMode = ShadowCastingMode.Off, receiveShadows = false, layer = gameObject.layer };
                Matrix4x4 down = Matrix4x4.Translate(new Vector3(0f, -CutDepth, 0f));
                int cutFrame = Time.frameCount;
                foreach (ChunkKey key in m_Draw)
                {
                    Chunk chunk = m_Chunks[key];
                    chunk.LastUsedFrame = cutFrame;
                    Graphics.RenderMesh(cutParams, chunk.Mesh, 0, down * chunk.Matrix);
                }

                return;
            }

            object overlaySource = OverlaySource;
            uint overlayRevision = OverlaySourceRevision + 1;
            bool overlay = overlaySource != null;
            m_TerrainMaterial.SetFloat("_OverlayStrength", overlay ? 0.75f : 0f);
            int overlayBuilds = 0;

            int frame = Time.frameCount;
            foreach (ChunkKey key in m_Draw)
            {
                Chunk chunk = m_Chunks[key];
                chunk.LastUsedFrame = frame;
                if (overlay && (chunk.Overlay == null || chunk.OverlayLayer != overlaySource || chunk.OverlayRevision != overlayRevision) && overlayBuilds++ < 16)
                {
                    BuildOverlay(chunk);
                }

                terrainParams.matProps = overlay && chunk.Properties != null ? chunk.Properties : null;
                Graphics.RenderMesh(terrainParams, chunk.Mesh, 0, chunk.Matrix);
            }

            var waterParams = new RenderParams(m_WaterMaterial) { shadowCastingMode = ShadowCastingMode.Off, receiveShadows = false };
            foreach (ChunkKey key in m_Draw)
            {
                Chunk chunk = m_Chunks[key];
                if (chunk.Water != null)
                {
                    Graphics.RenderMesh(waterParams, chunk.Water, 0, chunk.Matrix);
                }
            }
        }

        void EvictOld()
        {
            if (m_Chunks.Count <= m_MaxCachedMeshes)
            {
                return;
            }

            m_Evict.Clear();
            foreach (KeyValuePair<ChunkKey, Chunk> pair in m_Chunks)
            {
                if (pair.Value.LastUsedFrame < Time.frameCount - 2)
                {
                    m_Evict.Add(pair.Key);
                }
            }

            m_Evict.Sort((a, b) => m_Chunks[a].LastUsedFrame.CompareTo(m_Chunks[b].LastUsedFrame));
            for (int i = 0; i < m_Evict.Count && m_Chunks.Count > m_MaxCachedMeshes * 3 / 4; i++)
            {
                DestroyChunk(m_Chunks[m_Evict[i]]);
                m_Chunks.Remove(m_Evict[i]);
            }
        }

        // ------------------------------------------------------------------ meshes

        Chunk BuildChunk(ChunkKey key)
        {
            int level = key.Level;
            int i0 = key.X * ChunkCells;
            int j0 = key.Z * ChunkCells;
            int cellsX = math.min(ChunkCells, LevelSamplesX(level) - 1 - i0);
            int cellsZ = math.min(ChunkCells, LevelSamplesZ(level) - 1 - j0);
            float spacing = LevelSpacing(level);
            float2 origin = LevelPosition(level, i0, j0);

            // Heights with a one-sample border for normals.
            int w = cellsX + 3, h = cellsZ + 3;
            if (m_Heights.Length < w * h)
            {
                m_Heights = new float[w * h];
            }

            if (level >= 0)
            {
                for (int j = 0; j < h; j++)
                {
                    for (int i = 0; i < w; i++)
                    {
                        m_Heights[j * w + i] = m_Map.Sample(level, i0 + i - 1, j0 + j - 1);
                    }
                }
            }
            else
            {
                FillFineHeights(-level, i0 - 1, j0 - 1, w, h);
            }

            // The detail layer on top, at every level, so shared vertices agree across levels.
            float2 corner = m_Map.Definition.Min + new float2(i0 - 1, j0 - 1) * spacing;
            float residual = TerrainDetailLevels.AddResiduals(m_Map.Detail, corner.x, corner.y, spacing, w, h, m_Heights);

            m_Vertices.Clear();
            m_Normals.Clear();
            m_Indices.Clear();
            m_Bank.Clear();
            bool banks = m_Map.PlayWater.Count > 0;

            for (int j = 0; j <= cellsZ; j++)
            {
                for (int i = 0; i <= cellsX; i++)
                {
                    float2 p = LevelPosition(level, i0 + i, j0 + j) - origin;
                    float height = m_Heights[(j + 1) * w + i + 1];
                    m_Vertices.Add(new Vector3(p.x, height, p.y));
                    m_Bank.Add(new Vector2(banks ? BankAt(level, i0 + i, j0 + j) : 0f, 0f));

                    float hx = m_Heights[(j + 1) * w + i + 2] - m_Heights[(j + 1) * w + i];
                    float hz = m_Heights[(j + 2) * w + i + 1] - m_Heights[j * w + i + 1];
                    m_Normals.Add(math.normalize(new float3(-hx, 2f * spacing, -hz)));
                }
            }

            int row = cellsX + 1;
            for (int j = 0; j < cellsZ; j++)
            {
                for (int i = 0; i < cellsX; i++)
                {
                    int a = j * row + i;
                    // Clockwise seen from above.
                    m_Indices.Add(a); m_Indices.Add(a + row); m_Indices.Add(a + 1);
                    m_Indices.Add(a + 1); m_Indices.Add(a + row); m_Indices.Add(a + row + 1);
                }
            }

            AddSkirts(cellsX, cellsZ, spacing, residual);
            while (m_Bank.Count < m_Vertices.Count) m_Bank.Add(Vector2.zero);

            var mesh = new Mesh { name = $"Terrain L{level} {key.X},{key.Z}" };
            mesh.SetVertices(m_Vertices);
            mesh.SetNormals(m_Normals);
            mesh.SetUVs(1, m_Bank);
            mesh.SetTriangles(m_Indices, 0, calculateBounds: true);

            Vector3 position = new Vector3(origin.x, 0f, origin.y);
            Mesh water = BuildWater(level, i0, j0, cellsX, cellsZ, origin);
            return new Chunk { Mesh = mesh, Water = water, Matrix = Matrix4x4.Translate(position), Key = key };
        }

        /// <summary>
        /// Heights at a detail level (2^shift samples a cell) into
        /// <see cref="m_Heights"/>: layers 0 + 1 bilinear between level-0
        /// samples, as <see cref="TerrainMap.CoarseHeightAt"/>, but reading
        /// each level-0 sample once. (fi0, fj0) is the first fine sample.
        /// </summary>
        void FillFineHeights(int shift, int fi0, int fj0, int w, int h)
        {
            int n = 1 << shift;
            float inv = 1f / n;
            // Arithmetic shifts floor, so the border sample at -1 reads the clamped edge.
            int ci0 = fi0 >> shift, cj0 = fj0 >> shift;
            int cw = ((fi0 + w - 1) >> shift) - ci0 + 2;
            int ch = ((fj0 + h - 1) >> shift) - cj0 + 2;
            if (m_Coarse.Length < cw * ch)
            {
                m_Coarse = new float[cw * ch];
            }

            for (int b = 0; b < ch; b++)
            {
                for (int a = 0; a < cw; a++)
                {
                    m_Coarse[b * cw + a] = m_Map.Sample(0, ci0 + a, cj0 + b);
                }
            }

            for (int j = 0; j < h; j++)
            {
                int fj = fj0 + j;
                int cb = (fj >> shift) - cj0;
                float fz = (fj & (n - 1)) * inv;
                for (int i = 0; i < w; i++)
                {
                    int fi = fi0 + i;
                    int ca = (fi >> shift) - ci0;
                    float fx = (fi & (n - 1)) * inv;
                    int c = cb * cw + ca;
                    float south = math.lerp(m_Coarse[c], m_Coarse[c + 1], fx);
                    float north = math.lerp(m_Coarse[c + cw], m_Coarse[c + cw + 1], fx);
                    m_Heights[j * w + i] = math.lerp(south, north, fz);
                }
            }
        }

        /// <summary>
        /// Hangs a strip below each edge so gaps to a coarser neighbour show
        /// ground, not sky; deeper by the largest detail residual in the chunk,
        /// which a coarser neighbour only partly follows.
        /// </summary>
        void AddSkirts(int cellsX, int cellsZ, float spacing, float residual)
        {
            float depth = spacing * 1.5f + 2f + residual;
            int row = cellsX + 1;
            AddSkirt(cellsX, i => i, depth, flip: false);                             // south edge, j = 0
            AddSkirt(cellsX, i => cellsZ * row + i, depth, flip: true);              // north edge
            AddSkirt(cellsZ, j => j * row, depth, flip: true);                        // west edge, i = 0
            AddSkirt(cellsZ, j => j * row + cellsX, depth, flip: false);              // east edge
        }

        void AddSkirt(int count, System.Func<int, int> edgeVertex, float depth, bool flip)
        {
            int start = m_Vertices.Count;
            for (int k = 0; k <= count; k++)
            {
                Vector3 top = m_Vertices[edgeVertex(k)];
                m_Vertices.Add(top - new Vector3(0f, depth, 0f));
                m_Normals.Add(m_Normals[edgeVertex(k)]);
            }

            for (int k = 0; k < count; k++)
            {
                int a = edgeVertex(k), b = edgeVertex(k + 1);
                int c = start + k, d = start + k + 1;
                if (flip)
                {
                    m_Indices.Add(a); m_Indices.Add(b); m_Indices.Add(c);
                    m_Indices.Add(b); m_Indices.Add(d); m_Indices.Add(c);
                }
                else
                {
                    m_Indices.Add(a); m_Indices.Add(c); m_Indices.Add(b);
                    m_Indices.Add(b); m_Indices.Add(c); m_Indices.Add(d);
                }
            }
        }

        void BuildOverlay(Chunk chunk)
        {
            float4 bounds = ChunkBounds(chunk.Key);
            float extent = ChunkCells * LevelSpacing(chunk.Key.Level);
            if (chunk.Overlay == null)
            {
                chunk.Overlay = new Texture2D(OverlayTexels, OverlayTexels, TextureFormat.RGBA32, false)
                {
                    filterMode = FilterMode.Point,
                    wrapMode = TextureWrapMode.Clamp,
                    name = "Overlay",
                };
                chunk.Properties = new MaterialPropertyBlock();
            }

            var pixels = new Color32[OverlayTexels * OverlayTexels];
            object source = OverlaySource;
            if (source is OpenSkylines.Core.Terrain.Layers.NumberLayer numbers)
            {
                // A number layer is blended: sampled bilinearly and the texture filtered, so the tint has no steps.
                OpenSkylines.Core.Terrain.Layers.NumberRamp ramp = NumberOverlayRamp;
                chunk.Overlay.filterMode = FilterMode.Bilinear;

                // Hidden texels keep the lowest colour (at no opacity), so filtering does not darken the edge of the tint.
                uint hidden = (uint)ramp.Rgb(ramp.Low) << 8;
                for (int j = 0; j < OverlayTexels; j++)
                {
                    for (int i = 0; i < OverlayTexels; i++)
                    {
                        float2 p = bounds.xy + (new float2(i, j) + 0.5f) * (extent / OverlayTexels);
                        uint c = ramp.Colour(numbers.Sample(p.x, p.y));
                        if ((c & 0xFFu) == 0) c = hidden;
                        pixels[j * OverlayTexels + i] = new Color32((byte)(c >> 24), (byte)(c >> 16), (byte)(c >> 8), (byte)c);
                    }
                }

                chunk.OverlayRevision = numbers.Revision + 1;
            }
            else
            {
                // Read the layer at about the resolution this chunk shows.
                chunk.Overlay.filterMode = FilterMode.Point;
                int level = (int)math.floor(math.log2(math.max(1f, extent / OverlayTexels / Overlay.CellSize)));
                OpenSkylines.Core.Terrain.Layers.CategoryLayer marks = OverlayMarkColours != null ? OverlayMarks : null;
                for (int j = 0; j < OverlayTexels; j++)
                {
                    for (int i = 0; i < OverlayTexels; i++)
                    {
                        float2 p = bounds.xy + (new float2(i, j) + 0.5f) * (extent / OverlayTexels);
                        byte mark;
                        pixels[j * OverlayTexels + i] = marks != null && ((i + j) & 3) < 2 && (mark = marks.At(p, level)) != marks.Background
                            ? OverlayMarkColours(mark)
                            : OverlayColours(Overlay.At(p, level));
                    }
                }

                chunk.OverlayRevision = CategoryRevision + 1;
            }

            chunk.Overlay.SetPixels32(pixels);
            chunk.Overlay.Apply(false);
            chunk.Properties.SetTexture("_OverlayTex", chunk.Overlay);
            chunk.Properties.SetVector("_OverlayRect", new Vector4(bounds.x, bounds.y, 1f / extent, 1f / extent));
            chunk.OverlayLayer = source;
        }

        /// <summary>Bare bank of play-time water at sample (i, j) of a level, 0 to 1 (level-0 samples, as <see cref="WaterAt"/>).</summary>
        float BankAt(int level, int i, int j)
        {
            if (level >= 0)
            {
                return m_Map.BankSample(level, i, j);
            }

            int shift = -level, half = 1 << (shift - 1);
            return m_Map.BankSample(0, (i + half) >> shift, (j + half) >> shift);
        }

        /// <summary>
        /// Water surface at sample (i, j) of a level, NaN where dry. The water
        /// model has no levels below 0, so detail levels read the nearest
        /// level-0 sample.
        /// </summary>
        float WaterAt(int level, int i, int j)
        {
            if (level >= 0)
            {
                return m_Map.WaterSample(level, i, j);
            }

            int shift = -level, half = 1 << (shift - 1);
            return m_Map.WaterSample(0, (i + half) >> shift, (j + half) >> shift);
        }

        /// <summary>
        /// The water surface over a chunk. Wet samples sit at their water level;
        /// dry samples beside them borrow the highest neighbouring level so the
        /// surface runs a little under the shore instead of stopping short of it.
        /// </summary>
        Mesh BuildWater(int level, int i0, int j0, int cellsX, int cellsZ, float2 origin)
        {
            int w = cellsX + 3, h = cellsZ + 3;
            var wet = new float[w * h];
            bool any = false;
            for (int j = 0; j < h; j++)
            {
                for (int i = 0; i < w; i++)
                {
                    float v = WaterAt(level, i0 + i - 1, j0 + j - 1);
                    wet[j * w + i] = v;
                    any |= !float.IsNaN(v);
                }
            }

            if (!any)
            {
                return null;
            }

            int row = cellsX + 1;
            var heights = new float[row * (cellsZ + 1)];
            var isWet = new bool[heights.Length];
            for (int j = 0; j <= cellsZ; j++)
            {
                for (int i = 0; i <= cellsX; i++)
                {
                    float v = wet[(j + 1) * w + i + 1];
                    isWet[j * row + i] = !float.IsNaN(v);
                    if (float.IsNaN(v))
                    {
                        for (int dz = 0; dz <= 2; dz++)
                        for (int dx = 0; dx <= 2; dx++)
                        {
                            float n = wet[(j + dz) * w + i + dx];
                            if (!float.IsNaN(n) && (float.IsNaN(v) || n > v)) v = n;
                        }
                    }

                    heights[j * row + i] = v;
                }
            }

            m_Vertices.Clear();
            m_Normals.Clear();
            m_Indices.Clear();
            var tidal = new List<Vector2>(heights.Length);
            for (int j = 0; j <= cellsZ; j++)
            {
                for (int i = 0; i <= cellsX; i++)
                {
                    float2 p = LevelPosition(level, i0 + i, j0 + j) - origin;
                    float y = heights[j * row + i];
                    m_Vertices.Add(new Vector3(p.x, float.IsNaN(y) ? 0f : y, p.y));
                    m_Normals.Add(Vector3.up);
                    tidal.Add(new Vector2(m_Map.Definition.IsTidal(y) ? 1f : 0f, 0f));
                }
            }

            for (int j = 0; j < cellsZ; j++)
            {
                for (int i = 0; i < cellsX; i++)
                {
                    int a = j * row + i, b = a + 1, c = a + row, d = c + 1;
                    if (float.IsNaN(heights[a]) || float.IsNaN(heights[b]) || float.IsNaN(heights[c]) || float.IsNaN(heights[d]))
                    {
                        continue;
                    }

                    if (!(isWet[a] || isWet[b] || isWet[c] || isWet[d]))
                    {
                        continue;
                    }

                    m_Indices.Add(a); m_Indices.Add(c); m_Indices.Add(b);
                    m_Indices.Add(b); m_Indices.Add(c); m_Indices.Add(d);
                }
            }

            if (m_Indices.Count == 0)
            {
                return null;
            }

            var mesh = new Mesh { name = $"Water L{level} {i0},{j0}" };
            mesh.SetVertices(m_Vertices);
            mesh.SetNormals(m_Normals);
            mesh.SetUVs(0, tidal);
            mesh.SetTriangles(m_Indices, 0, calculateBounds: true);
            return mesh;
        }
    }
}
