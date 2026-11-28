using System.Collections.Generic;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Presentation.Rendering;
using OpenSkylines.Simulation.Utilities;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;

namespace OpenSkylines.Presentation.Utilities
{
    /// <summary>
    /// Draws the dams (issue #394): each wall as a generated mesh along its
    /// line, standing on the ground with its type's cross-section (an
    /// embankment's long slopes, a gravity dam's upright face, a thin arch),
    /// rising with the works; and the dam tool's preview of the reservoir at
    /// full level (<see cref="Preview"/>). The reservoir itself is play-time
    /// water, drawn with the terrain.
    /// </summary>
    public sealed class DamView : MonoBehaviour
    {
        const int Earth = 0, Concrete = 1, Crest = 2, Buckets = 3;

        /// <summary>Metres between cross-sections along a wall.</summary>
        const float Step = 4f;

        /// <summary>The plan the dam tool shows, or null.</summary>
        public static DamPlan Preview
        {
            get => s_Preview;
            set
            {
                if (s_Preview == value) return;
                s_Preview = value;
                s_PreviewChanged = true;
            }
        }

        static DamPlan s_Preview;
        static bool s_PreviewChanged;

        readonly List<Vector3> m_Vertices = new List<Vector3>();
        readonly List<int>[] m_Triangles = { new List<int>(), new List<int>(), new List<int>() };
        Mesh m_Mesh, m_PreviewMesh;
        Material[] m_Materials;
        Material m_PreviewWall, m_PreviewWater;
        (uint revision, long day, int count) m_Built = (uint.MaxValue, -1, -1);

        void Awake()
        {
            m_Mesh = new Mesh { name = "Dams", indexFormat = UnityEngine.Rendering.IndexFormat.UInt32 };
            m_PreviewMesh = new Mesh { name = "Dam preview", indexFormat = UnityEngine.Rendering.IndexFormat.UInt32 };
            m_Materials = new[]
            {
                CityMaterials.Lit(new Color(0.47f, 0.43f, 0.36f)),   // earth and rockfill
                CityMaterials.Lit(new Color(0.72f, 0.71f, 0.68f)),   // concrete
                CityMaterials.Lit(new Color(0.33f, 0.33f, 0.34f)),   // the crest
            };
            m_PreviewWall = CityMaterials.Unlit(new Color(0.95f, 0.8f, 0.3f));
            m_PreviewWater = CityMaterials.Unlit(new Color(0.25f, 0.55f, 0.95f));
        }

        void OnDestroy()
        {
            Destroy(m_Mesh);
            Destroy(m_PreviewMesh);
        }

        void LateUpdate()
        {
            DamWorks works = DamSession.Current;
            TerrainMap map = MapSession.Current;
            World world = World.DefaultGameObjectInjectionWorld;
            if (works != null && map != null)
            {
                long now = NowMs(world);
                var key = (works.Revision, now / GameCalendar.MsPerDay, works.Dams.Count);
                if (key != m_Built)
                {
                    m_Built = key;
                    Rebuild(works, map, now);
                }

                for (int i = 0; i < Buckets; i++)
                {
                    if (m_Mesh.subMeshCount > i && m_Mesh.GetSubMesh(i).indexCount > 0)
                    {
                        Graphics.RenderMesh(new RenderParams(m_Materials[i]), m_Mesh, i, Matrix4x4.identity);
                    }
                }
            }

            if (s_PreviewChanged)
            {
                s_PreviewChanged = false;
                BuildPreview(s_Preview, map);
            }

            if (s_Preview != null && m_PreviewMesh.subMeshCount == 2)
            {
                var off = UnityEngine.Rendering.ShadowCastingMode.Off;
                if (m_PreviewMesh.GetSubMesh(0).indexCount > 0) Graphics.RenderMesh(new RenderParams(m_PreviewWater) { shadowCastingMode = off }, m_PreviewMesh, 0, Matrix4x4.identity);
                if (m_PreviewMesh.GetSubMesh(1).indexCount > 0) Graphics.RenderMesh(new RenderParams(m_PreviewWall) { shadowCastingMode = off }, m_PreviewMesh, 1, Matrix4x4.identity);
            }
        }

        static long NowMs(World world)
        {
            if (world == null || !world.IsCreated) return 0;
            using EntityQuery q = world.EntityManager.CreateEntityQuery(ComponentType.ReadOnly<OpenSkylines.Core.SimClock>());
            return q.CalculateEntityCount() == 1 ? q.GetSingleton<OpenSkylines.Core.SimClock>().CalendarMs : 0;
        }

        void Rebuild(DamWorks works, TerrainMap map, long now)
        {
            m_Vertices.Clear();
            foreach (List<int> t in m_Triangles) t.Clear();
            foreach (Dam d in works.Dams)
            {
                if (d.StageAt(now) < DamStage.Rising && !d.Built) continue;
                float top = d.BedLevel + (d.CrestLevel - d.BedLevel) * d.WallShare(now);
                AddWall(map, d.Type, d.Xs, d.Zs, new float2(d.UpX, d.UpZ), top, d.Type == DamType.Embankment ? Earth : Concrete);
            }

            m_Mesh.Clear();
            m_Mesh.SetVertices(m_Vertices);
            m_Mesh.subMeshCount = Buckets;
            for (int i = 0; i < Buckets; i++) m_Mesh.SetTriangles(m_Triangles[i], i);
            m_Mesh.RecalculateNormals();
            m_Mesh.RecalculateBounds();
        }

        /// <summary>The wall's cross-section along its line up to <paramref name="top"/>: upstream face, crest, downstream face.</summary>
        void AddWall(TerrainMap map, DamType type, float[] xs, float[] zs, float2 up, float top, int bucket)
        {
            float c = (float)DamDesign.CrestWidthM(type) * 0.5f;
            // How much of the base's spread lies upstream, per metre of height.
            float upSlope = type switch { DamType.Embankment => 2.5f, DamType.Arch => 0.05f, _ => 0f };
            var rows = new List<(Vector3 toeUp, Vector3 crestUp, Vector3 crestDown, Vector3 toeDown, bool stands)>();
            for (int k = 1; k < xs.Length; k++)
            {
                float2 a = new float2(xs[k - 1], zs[k - 1]), b = new float2(xs[k], zs[k]);
                int steps = math.max(1, (int)math.ceil(math.distance(a, b) / Step));
                for (int s = k == 1 ? 0 : 1; s <= steps; s++)
                {
                    float2 p = math.lerp(a, b, s / (float)steps);
                    float g = map.HeightAt(p);
                    float h = math.max(0f, top - g);
                    float spread = h > 0f ? (float)(DamDesign.BaseWidthM(type, h) - DamDesign.CrestWidthM(type)) / h : 0f;
                    float2 pu = p + up * (c + upSlope * h), pd = p - up * (c + (spread - upSlope) * h);
                    float2 cu = p + up * c, cd = p - up * c;
                    float y = math.max(top, g);
                    rows.Add((new Vector3(pu.x, map.HeightAt(pu) - 0.5f, pu.y), new Vector3(cu.x, y, cu.y), new Vector3(cd.x, y, cd.y),
                        new Vector3(pd.x, map.HeightAt(pd) - 0.5f, pd.y), h > 0.05f));
                }
            }

            for (int r = 1; r < rows.Count; r++)
            {
                if (!rows[r].stands && !rows[r - 1].stands) continue;
                var p = rows[r - 1];
                var q = rows[r];
                Quad(bucket, p.toeUp, q.toeUp, q.crestUp, p.crestUp);
                Quad(Crest, p.crestUp, q.crestUp, q.crestDown, p.crestDown);
                Quad(bucket, p.crestDown, q.crestDown, q.toeDown, p.toeDown);
            }
        }

        void Quad(int bucket, Vector3 a, Vector3 b, Vector3 c, Vector3 d)
        {
            // Both sides, each with its own vertices (and so its own normals): the faces
            // show from either side whichever way the wall was drawn.
            List<int> t = m_Triangles[bucket];
            int i = m_Vertices.Count;
            m_Vertices.Add(a);
            m_Vertices.Add(b);
            m_Vertices.Add(c);
            m_Vertices.Add(d);
            t.Add(i); t.Add(i + 1); t.Add(i + 2);
            t.Add(i); t.Add(i + 2); t.Add(i + 3);
            i = m_Vertices.Count;
            m_Vertices.Add(a);
            m_Vertices.Add(b);
            m_Vertices.Add(c);
            m_Vertices.Add(d);
            t.Add(i); t.Add(i + 2); t.Add(i + 1);
            t.Add(i); t.Add(i + 3); t.Add(i + 2);
        }

        /// <summary>The reservoir at full level as runs of samples, and the wall's line on the ground.</summary>
        void BuildPreview(DamPlan plan, TerrainMap map)
        {
            m_PreviewMesh.Clear();
            if (plan?.Preview == null || map == null) return;
            var vertices = new List<Vector3>();
            var water = new List<int>();
            var wall = new List<int>();
            float cell = plan.Preview.CellSize, ox = plan.Preview.OriginX, oz = plan.Preview.OriginZ;
            float y = plan.FullLevel + 0.15f;
            if (plan.PreviewBody != 0)
            {
                var rows = new SortedDictionary<int, List<int>>();
                foreach ((int i, int j, float _) in plan.Preview.CellsOf(plan.PreviewBody))
                {
                    if (!rows.TryGetValue(j, out List<int> row)) rows[j] = row = new List<int>();
                    row.Add(i);
                }

                foreach (KeyValuePair<int, List<int>> pair in rows)
                {
                    List<int> row = pair.Value;
                    row.Sort();
                    int start = 0;
                    for (int k = 1; k <= row.Count; k++)
                    {
                        if (k < row.Count && row[k] == row[k - 1] + 1) continue;
                        float x0 = ox + (row[start] - 0.5f) * cell, x1 = ox + (row[k - 1] + 0.5f) * cell;
                        float z0 = oz + (pair.Key - 0.5f) * cell, z1 = z0 + cell;
                        AddFlat(vertices, water, x0, z0, x1, z1, y);
                        start = k;
                    }
                }
            }

            foreach ((int i, int j) in plan.Wall)
            {
                float x = ox + i * cell, z = oz + j * cell;
                AddFlat(vertices, wall, x - cell * 0.5f, z - cell * 0.5f, x + cell * 0.5f, z + cell * 0.5f, math.max(plan.CrestLevel, map.HeightAt(new float2(x, z))) + 0.3f);
            }

            m_PreviewMesh.SetVertices(vertices);
            m_PreviewMesh.subMeshCount = 2;
            m_PreviewMesh.SetTriangles(water, 0);
            m_PreviewMesh.SetTriangles(wall, 1);
            m_PreviewMesh.RecalculateBounds();
        }

        static void AddFlat(List<Vector3> vertices, List<int> triangles, float x0, float z0, float x1, float z1, float y)
        {
            int i = vertices.Count;
            vertices.Add(new Vector3(x0, y, z0));
            vertices.Add(new Vector3(x0, y, z1));
            vertices.Add(new Vector3(x1, y, z1));
            vertices.Add(new Vector3(x1, y, z0));
            triangles.Add(i); triangles.Add(i + 1); triangles.Add(i + 2);
            triangles.Add(i); triangles.Add(i + 2); triangles.Add(i + 3);
        }
    }
}
