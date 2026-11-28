using System.Collections.Generic;
using OpenSkylines.Core.Farming;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Presentation.Rendering;
using OpenSkylines.Simulation.Zoning;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;

namespace OpenSkylines.Presentation.Buildings
{
    /// <summary>
    /// The farm fields on the ground (issue #310, <see cref="FarmFields"/>):
    /// each field a sheet following the terrain just above it, in rows along
    /// its depth, coloured by its crop and stage: fallow grass, stubble,
    /// brown sown earth, green crops darkening as they grow, gold ripe grain.
    /// Display only; rebuilt when a field's crop or stage changes or the
    /// ground does.
    /// </summary>
    public sealed class FieldPresenter : MonoBehaviour
    {
        /// <summary>Row spacing along a field's depth, and the cell across it, metres; how far above the ground the sheet lies.</summary>
        public const float RowSpacing = 6f, CellAcross = 10f, Lift = 0.12f;

        readonly Dictionary<Color, Bucket> m_Buckets = new Dictionary<Color, Bucket>();
        readonly List<Vector3> m_Vertices = new List<Vector3>();
        readonly List<Vector3> m_Normals = new List<Vector3>();
        Mesh m_Mesh;
        Material[] m_Materials = new Material[0];
        FarmFields m_BuiltFor;
        uint m_BuiltRevision = uint.MaxValue;
        uint m_BuiltTerrain = uint.MaxValue;
        int m_BuiltCount = -1;

        sealed class Bucket
        {
            public readonly List<int> Triangles = new List<int>();
        }

        void Awake()
        {
            m_Mesh = new Mesh { name = "Farm fields", indexFormat = IndexFormat.UInt32 };
            m_Mesh.MarkDynamic();
        }

        void OnDestroy() => Destroy(m_Mesh);

        void LateUpdate()
        {
            if (!MapSession.HasMap) return;
            FarmFields fields = FarmingSession.Current;
            uint terrain = MapSession.Current.DeltaRevision;
            if (fields != m_BuiltFor || fields.Revision != m_BuiltRevision || fields.Count != m_BuiltCount || terrain != m_BuiltTerrain)
            {
                m_BuiltFor = fields;
                m_BuiltRevision = fields.Revision;
                m_BuiltCount = fields.Count;
                m_BuiltTerrain = terrain;
                Rebuild(fields);
            }

            for (int i = 0; i < m_Materials.Length && i < m_Mesh.subMeshCount; i++)
            {
                if (m_Mesh.GetSubMesh(i).indexCount > 0) Graphics.RenderMesh(new RenderParams(m_Materials[i]), m_Mesh, i, Matrix4x4.identity);
            }
        }

        void Rebuild(FarmFields fields)
        {
            m_Vertices.Clear();
            m_Normals.Clear();
            foreach (Bucket b in m_Buckets.Values) b.Triangles.Clear();
            foreach (FarmField f in fields.Fields) AddField(f);

            m_Mesh.Clear();
            m_Mesh.SetVertices(m_Vertices);
            m_Mesh.SetNormals(m_Normals);
            var used = new List<KeyValuePair<Color, Bucket>>();
            foreach (KeyValuePair<Color, Bucket> kv in m_Buckets)
            {
                if (kv.Value.Triangles.Count > 0) used.Add(kv);
            }

            m_Mesh.subMeshCount = used.Count;
            m_Materials = new Material[used.Count];
            for (int i = 0; i < used.Count; i++)
            {
                m_Mesh.SetTriangles(used[i].Value.Triangles, i, false);
                m_Materials[i] = CityMaterials.Lit(used[i].Key, 0.05f);
            }

            m_Mesh.RecalculateBounds();
        }

        void AddField(in FarmField f)
        {
            var forward = math.normalizesafe(new float2(f.ForwardX, f.ForwardZ), new float2(0f, 1f));
            var right = new float2(forward.y, -forward.x);
            var centre = new float2(f.X, f.Z);
            int rows = math.max(1, (int)math.ceil(f.HalfDepth * 2f / RowSpacing));
            int cells = math.max(1, (int)math.ceil(f.HalfWidth * 2f / CellAcross));
            Color colour = ColourOf(f);
            Color furrow = colour * 0.88f;
            furrow.a = 1f;
            for (int row = 0; row < rows; row++)
            {
                float d0 = -f.HalfDepth + f.HalfDepth * 2f * row / rows;
                float d1 = -f.HalfDepth + f.HalfDepth * 2f * (row + 1) / rows;
                List<int> triangles = BucketOf(Quantise((row & 1) == 0 ? colour : furrow)).Triangles;
                int start = m_Vertices.Count;
                for (int c = 0; c <= cells; c++)
                {
                    float across = -f.HalfWidth + f.HalfWidth * 2f * c / cells;
                    AddVertex(centre + right * across + forward * d0);
                    AddVertex(centre + right * across + forward * d1);
                }

                for (int c = 0; c < cells; c++)
                {
                    int a = start + c * 2;
                    // Facing up whichever way the field's axes turn.
                    triangles.Add(a);
                    triangles.Add(a + 1);
                    triangles.Add(a + 2);
                    triangles.Add(a + 2);
                    triangles.Add(a + 1);
                    triangles.Add(a + 3);
                }
            }
        }

        void AddVertex(float2 p)
        {
            TerrainMap map = MapSession.Current;
            float h = map.HeightAt(p);
            m_Vertices.Add(new Vector3(p.x, h + Lift, p.y));
            const float d = 2f;
            float hx = map.HeightAt(p + new float2(d, 0f)) - map.HeightAt(p - new float2(d, 0f));
            float hz = map.HeightAt(p + new float2(0f, d)) - map.HeightAt(p - new float2(0f, d));
            m_Normals.Add(new Vector3(-hx, 2f * d, -hz).normalized);
        }

        Bucket BucketOf(Color c)
        {
            if (!m_Buckets.TryGetValue(c, out Bucket b))
            {
                b = new Bucket();
                m_Buckets[c] = b;
            }

            return b;
        }

        // A few dozen shades at most, so the fields share materials.
        static Color Quantise(Color c) => new Color(Mathf.Round(c.r * 20f) / 20f, Mathf.Round(c.g * 20f) / 20f, Mathf.Round(c.b * 20f) / 20f, 1f);

        static readonly Color Grass = new Color(0.40f, 0.55f, 0.26f);
        static readonly Color Fallow = new Color(0.52f, 0.52f, 0.32f);
        static readonly Color Stubble = new Color(0.74f, 0.64f, 0.42f);
        static readonly Color Earth = new Color(0.42f, 0.32f, 0.22f);
        static readonly Color Young = new Color(0.50f, 0.60f, 0.30f);
        static readonly Color Watered = new Color(0.20f, 0.50f, 0.16f);

        /// <summary>The field's colour now, from its crop, stage and how far it has grown.</summary>
        public static Color ColourOf(in FarmField f)
        {
            CropDef crop = f.CropDef;
            float grown = crop.DegreeDays > 0f ? Mathf.Clamp01(f.DegreeDays / crop.DegreeDays) : 0f;
            switch (f.Stage)
            {
                case FieldStage.Bare:
                    return f.Crop == CropKind.Fallow || f.Harvests == 0 ? Fallow : Stubble;
                case FieldStage.Sown:
                    return Color.Lerp(Earth, Young, grown * 6f);
                case FieldStage.Growing:
                    // Irrigated (#398): a deeper green that holds through a dry summer.
                    Color growing = Color.Lerp(Young, Mature(f.Crop), grown);
                    return f.Irrigated ? Color.Lerp(growing, Watered, 0.35f) : growing;
                default:
                    return Ripe(f.Crop);
            }
        }

        static Color Mature(CropKind crop) => crop switch
        {
            CropKind.Potatoes => new Color(0.22f, 0.40f, 0.18f),
            CropKind.Vegetables => new Color(0.30f, 0.52f, 0.22f),
            CropKind.Maize or CropKind.Sorghum => new Color(0.30f, 0.46f, 0.16f),
            CropKind.Grass => Grass,
            CropKind.Clover => new Color(0.36f, 0.52f, 0.28f),
            _ => new Color(0.34f, 0.50f, 0.18f),
        };

        static Color Ripe(CropKind crop) => crop switch
        {
            CropKind.WinterWheat or CropKind.SpringBarley => new Color(0.86f, 0.74f, 0.38f),
            CropKind.Maize or CropKind.Sorghum => new Color(0.70f, 0.60f, 0.32f),
            CropKind.Potatoes => new Color(0.46f, 0.44f, 0.26f),
            CropKind.Clover => new Color(0.48f, 0.50f, 0.34f),
            CropKind.Grass => new Color(0.52f, 0.60f, 0.30f),
            _ => new Color(0.32f, 0.55f, 0.24f),
        };
    }
}
