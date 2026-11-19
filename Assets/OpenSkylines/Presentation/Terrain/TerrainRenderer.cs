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
    /// </summary>
    public sealed class TerrainRenderer : MonoBehaviour
    {
        public const int ChunkCells = 64;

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
        Mesh m_WaterMesh;
        readonly System.Diagnostics.Stopwatch m_Stopwatch = new System.Diagnostics.Stopwatch();

        // Reused build buffers.
        readonly List<Vector3> m_Vertices = new List<Vector3>();
        readonly List<Vector3> m_Normals = new List<Vector3>();
        readonly List<int> m_Indices = new List<int>();
        float[] m_Heights = new float[0];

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
            m_Map.Changed += HandleTerrainChanged;
            m_TerrainMaterial.SetFloat("_SeaLevel", map.Definition.SeaLevel);
            m_WaterMesh = BuildWaterMesh(map.Definition);
        }

        void Unbind()
        {
            if (m_Map != null)
            {
                m_Map.Changed -= HandleTerrainChanged;
            }

            m_Map = null;
            foreach (Chunk chunk in m_Chunks.Values)
            {
                Destroy(chunk.Mesh);
            }

            m_Chunks.Clear();
            if (m_WaterMesh != null)
            {
                Destroy(m_WaterMesh);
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
                Destroy(m_Chunks[key].Mesh);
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

            SelectChunks(camera.transform.position);
            BuildMissing();
            CollectDrawList();
            Draw(camera);
            EvictOld();
        }

        // ------------------------------------------------------------------ selection

        int ChunksX(int level) => (m_Map.SamplesX(level) - 1 + ChunkCells - 1) / ChunkCells;
        int ChunksZ(int level) => (m_Map.SamplesZ(level) - 1 + ChunkCells - 1) / ChunkCells;

        /// <summary>World XZ bounds of a chunk: (min.x, min.z, max.x, max.z).</summary>
        float4 ChunkBounds(ChunkKey key)
        {
            float size = ChunkCells * m_Map.Spacing(key.Level);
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
            float ground = m_Map.Definition.SeaLevel;
            float distance = math.length(new float3(closest.x - cameraPosition.x, math.max(0f, cameraPosition.y - ground), closest.y - cameraPosition.z));
            float size = ChunkCells * m_Map.Spacing(key.Level);

            if (key.Level > 0 && distance < size * m_SplitDistance)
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

            int frame = Time.frameCount;
            foreach (ChunkKey key in m_Draw)
            {
                Chunk chunk = m_Chunks[key];
                chunk.LastUsedFrame = frame;
                Graphics.RenderMesh(terrainParams, chunk.Mesh, 0, chunk.Matrix);
            }

            if (m_WaterMesh != null)
            {
                var waterParams = new RenderParams(m_WaterMaterial) { shadowCastingMode = ShadowCastingMode.Off, receiveShadows = false };
                Graphics.RenderMesh(waterParams, m_WaterMesh, 0, Matrix4x4.identity);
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
                Destroy(m_Chunks[m_Evict[i]].Mesh);
                m_Chunks.Remove(m_Evict[i]);
            }
        }

        // ------------------------------------------------------------------ meshes

        Chunk BuildChunk(ChunkKey key)
        {
            int level = key.Level;
            int i0 = key.X * ChunkCells;
            int j0 = key.Z * ChunkCells;
            int cellsX = math.min(ChunkCells, m_Map.SamplesX(level) - 1 - i0);
            int cellsZ = math.min(ChunkCells, m_Map.SamplesZ(level) - 1 - j0);
            float spacing = m_Map.Spacing(level);
            float2 origin = m_Map.SamplePosition(level, i0, j0);

            // Heights with a one-sample border for normals.
            int w = cellsX + 3, h = cellsZ + 3;
            if (m_Heights.Length < w * h)
            {
                m_Heights = new float[w * h];
            }

            for (int j = 0; j < h; j++)
            {
                for (int i = 0; i < w; i++)
                {
                    m_Heights[j * w + i] = m_Map.Sample(level, i0 + i - 1, j0 + j - 1);
                }
            }

            m_Vertices.Clear();
            m_Normals.Clear();
            m_Indices.Clear();

            for (int j = 0; j <= cellsZ; j++)
            {
                for (int i = 0; i <= cellsX; i++)
                {
                    float2 p = m_Map.SamplePosition(level, i0 + i, j0 + j) - origin;
                    float height = m_Heights[(j + 1) * w + i + 1];
                    m_Vertices.Add(new Vector3(p.x, height, p.y));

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

            AddSkirts(cellsX, cellsZ, spacing);

            var mesh = new Mesh { name = $"Terrain L{level} {key.X},{key.Z}" };
            mesh.SetVertices(m_Vertices);
            mesh.SetNormals(m_Normals);
            mesh.SetTriangles(m_Indices, 0, calculateBounds: true);

            Vector3 position = new Vector3(origin.x, 0f, origin.y);
            return new Chunk { Mesh = mesh, Matrix = Matrix4x4.Translate(position) };
        }

        /// <summary>Hangs a strip below each edge so gaps to a coarser neighbour show ground, not sky.</summary>
        void AddSkirts(int cellsX, int cellsZ, float spacing)
        {
            float depth = spacing * 1.5f + 2f;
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

        static Mesh BuildWaterMesh(MapDefinition d)
        {
            var mesh = new Mesh { name = "Sea" };
            float y = d.SeaLevel;
            mesh.SetVertices(new List<Vector3>
            {
                new Vector3(d.Min.x, y, d.Min.y), new Vector3(d.Min.x, y, d.Max.y),
                new Vector3(d.Max.x, y, d.Max.y), new Vector3(d.Max.x, y, d.Min.y),
            });
            mesh.SetNormals(new List<Vector3> { Vector3.up, Vector3.up, Vector3.up, Vector3.up });
            mesh.SetTriangles(new[] { 0, 1, 2, 0, 2, 3 }, 0);
            return mesh;
        }
    }
}
