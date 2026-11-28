using OpenSkylines.Core.Terrain;
using OpenSkylines.Presentation.Rendering;
using OpenSkylines.Presentation.Utilities;
using OpenSkylines.Simulation.Utilities;
using Unity.Mathematics;
using UnityEngine;

namespace OpenSkylines.UI
{
    /// <summary>
    /// Draws the river flow map mode (<see cref="RiverFlowOverlay"/>, issue
    /// #581) while it is shown: each stretch a band as wide as its flow and
    /// coloured by its band, narrower and pale where a reservoir drowns it,
    /// each dam a disc. Built again when the flows move on or the water
    /// changes, at most once a second.
    /// </summary>
    public sealed class RiverFlowView : MonoBehaviour
    {
        readonly UtilityMeshBuilder m_Builder = new UtilityMeshBuilder(RiverFlowOverlay.Colours.Length);
        Mesh m_Mesh;
        Material[] m_Materials;
        uint m_FlowRevision = uint.MaxValue, m_WaterRevision = uint.MaxValue;
        object m_FlowShown;
        float m_NextBuild;

        void Awake()
        {
            m_Mesh = new Mesh { name = "River flow" };
            m_Mesh.MarkDynamic();
            m_Materials = new Material[RiverFlowOverlay.Colours.Length];
            for (int i = 0; i < m_Materials.Length; i++) m_Materials[i] = CityMaterials.Unlit(RiverFlowOverlay.Colours[i]);
        }

        void OnDestroy() => Destroy(m_Mesh);

        /// <summary>Builds again on the next frame.</summary>
        public void Dirty() => m_NextBuild = 0f;

        void LateUpdate()
        {
            if (!RiverFlowOverlay.Shown || !MapSession.HasMap) return;
            RiverFlow flow = RiverFlowSession.Current;
            if (flow == null) return;
            TerrainMap map = MapSession.Current;
            bool changed = flow.Revision != m_FlowRevision || map.WaterRevision != m_WaterRevision || !ReferenceEquals(flow, m_FlowShown) || m_NextBuild == 0f;
            if (changed && Time.unscaledTime >= m_NextBuild)
            {
                m_NextBuild = Time.unscaledTime + 1f;
                m_FlowRevision = flow.Revision;
                m_WaterRevision = map.WaterRevision;
                m_FlowShown = flow;
                Build(flow, map);
            }

            for (int i = 0; i < m_Materials.Length; i++)
            {
                if (i >= m_Mesh.subMeshCount || m_Mesh.GetSubMesh(i).indexCount == 0) continue;
                var rp = new RenderParams(m_Materials[i]) { shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off };
                Graphics.RenderMesh(rp, m_Mesh, i, Matrix4x4.identity);
            }
        }

        void Build(RiverFlow flow, TerrainMap map)
        {
            m_Builder.Clear();
            foreach (RiverReach reach in flow.Reaches)
            {
                int n = reach.PointCount;
                if (n < 2) continue;
                var xs = new float[n];
                var zs = new float[n];
                for (int k = 0; k < n; k++)
                {
                    xs[k] = reach.PointX(k);
                    zs[k] = reach.PointZ(k);
                }

                int[] drowned = RiverMap.Drowned(xs, zs, map.PlayWaterBodyAt);
                int band = (int)RiverMap.Band(reach.FlowM3s, reach.YearlyMeanM3s);
                float half = RiverMap.HalfWidthM(reach.FlowM3s);
                for (int k = 1; k < n; k++)
                {
                    bool through = drowned[k - 1] != 0 && drowned[k] != 0;
                    float3 a = At(map, xs[k - 1], zs[k - 1]), b = At(map, xs[k], zs[k]);
                    // Over a reservoir: a narrower pale band on the water, so the river is seen to carry on across it.
                    m_Builder.AddSpan(through ? RiverFlowOverlay.ThroughBucket : band, a, b, through ? half * 0.5f : half, false);
                }
            }

            DamWorks dams = DamSession.Current;
            if (dams != null)
            {
                foreach (Dam d in dams.Dams)
                {
                    float lift = math.max(2f, d.CrestLevel - MapSession.GroundHeight(d.BedX, d.BedZ) + 2f);
                    m_Builder.AddDisc(RiverFlowOverlay.DamBucket, new float3(d.BedX, 0f, d.BedZ), math.max(20f, d.LengthM * 0.15f), lift);
                }
            }

            m_Builder.ToMesh(m_Mesh);
        }

        /// <summary>A point of the band: over the water where there is any (a lake, the river's own), else over the ground.</summary>
        static float3 At(TerrainMap map, float x, float z)
        {
            float ground = map.HeightAt(new float2(x, z));
            float water = map.WaterSurfaceAt(new float2(x, z));
            float y = float.IsNaN(water) ? ground : math.max(ground, water);
            return new float3(x, y + 1.5f, z);
        }
    }
}
