using System.Collections.Generic;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Traffic;
using OpenSkylines.Presentation.Rendering;
using OpenSkylines.Presentation.Utilities;
using Unity.Mathematics;
using UnityEngine;

namespace OpenSkylines.UI
{
    /// <summary>Draws the discs of the accident blackspots map mode (<see cref="AccidentOverlay"/>) while it is shown.</summary>
    public sealed class AccidentSpotsView : MonoBehaviour
    {
        readonly UtilityMeshBuilder m_Builder = new UtilityMeshBuilder(4);
        Mesh m_Mesh;
        Material[] m_Materials;
        List<AccidentSpot> m_Built;

        void Awake()
        {
            m_Mesh = new Mesh { name = "Accident blackspots" };
            m_Mesh.MarkDynamic();
            m_Materials = new Material[AccidentOverlay.Colours.Length];
            for (int i = 0; i < m_Materials.Length; i++) m_Materials[i] = CityMaterials.Unlit(AccidentOverlay.Colours[i]);
        }

        void OnDestroy() => Destroy(m_Mesh);

        void LateUpdate()
        {
            if (!AccidentOverlay.Shown || !MapSession.HasMap) return;
            List<AccidentSpot> spots = AccidentOverlay.Spots();
            if (!ReferenceEquals(spots, m_Built))
            {
                m_Built = spots;
                Build(spots);
            }

            for (int i = 0; i < m_Materials.Length; i++)
            {
                if (i >= m_Mesh.subMeshCount || m_Mesh.GetSubMesh(i).indexCount == 0) continue;
                var rp = new RenderParams(m_Materials[i]) { shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off };
                Graphics.RenderMesh(rp, m_Mesh, i, Matrix4x4.identity);
            }
        }

        void Build(List<AccidentSpot> spots)
        {
            m_Builder.Clear();
            // Least first, each a little higher, so the worst lie on top.
            for (int i = spots.Count - 1; i >= 0; i--)
            {
                AccidentSpot s = spots[i];
                AccidentSpotLevel level = AccidentHistory.LevelOf(s.Count);
                float radius = level == AccidentSpotLevel.Blackspot ? 22f : level == AccidentSpotLevel.Repeated ? 15f : 9f;
                float lift = 2f + 0.4f * (int)level;
                var centre = new float3(s.X, 0f, s.Z);
                m_Builder.AddDisc((int)level, centre, radius, lift);
                if (s.Fatal > 0) m_Builder.AddDisc(AccidentOverlay.DeathBucket, centre, radius * 0.4f, lift + 0.2f);
            }

            m_Builder.ToMesh(m_Mesh);
        }
    }
}
