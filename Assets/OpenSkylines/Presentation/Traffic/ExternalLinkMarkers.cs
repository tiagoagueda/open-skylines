using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Traffic;
using OpenSkylines.Presentation.Rendering;
using OpenSkylines.Simulation.Traffic;
using Unity.Entities;
using UnityEngine;

namespace OpenSkylines.Presentation.Traffic
{
    /// <summary>
    /// Part of the traffic map mode (<see cref="TrafficFlowView.Shown"/>): a post
    /// at each road leaving the map (<see cref="RoadExternalConnections"/>), as
    /// tall as what the road can carry and coloured, as the lanes are, by how
    /// full it is today (<see cref="RoadLinkCapacity.UseShare"/>): grey unused,
    /// green under half, yellow under four fifths, orange under full, red full.
    /// The legend lists each link's capacity and use. Reads the simulation only.
    /// </summary>
    public sealed class ExternalLinkMarkers : MonoBehaviour
    {
        const float Width = 5f, MinHeight = 12f, MaxHeight = 60f;

        Mesh m_Box;
        Material[] m_Materials;

        void Awake()
        {
            m_Box = BoxMesh();
            m_Materials = new Material[5];
            for (int i = 0; i < m_Materials.Length; i++)
            {
                m_Materials[i] = CityMaterials.Unlit(TrafficFlowView.ColourOf((TrafficFlowLevel)i));
            }
        }

        void OnDestroy() => Destroy(m_Box);

        /// <summary>The colour level of a share of a link's capacity in use.</summary>
        public static TrafficFlowLevel LevelOf(float share) =>
            share <= 0f ? TrafficFlowLevel.Empty
            : share < 0.5f ? TrafficFlowLevel.Free
            : share < 0.8f ? TrafficFlowLevel.Busy
            : share < 1f ? TrafficFlowLevel.Slow
            : TrafficFlowLevel.Jammed;

        /// <summary>The road links of the default world, or null when traffic does not supply the economy's links.</summary>
        public static RoadExternalConnections Connections()
        {
            RoadExternalConnections connections = World.DefaultGameObjectInjectionWorld?.GetExistingSystemManaged<TrafficSystem>()?.ExternalConnections;
            return connections != null && EconomySession.Services.Connections == connections ? connections : null;
        }

        /// <summary>The economy's link with the id, for what it carried today; null when the economy has none.</summary>
        public static ExternalLink EconomyLink(int id)
        {
            EconomyWorld economy = EconomySession.Current;
            if (economy == null)
            {
                return null;
            }

            foreach (ExternalLink l in economy.Links)
            {
                if (l.Id == id)
                {
                    return l;
                }
            }

            return null;
        }

        void LateUpdate()
        {
            if (!TrafficFlowView.Shown)
            {
                return;
            }

            RoadExternalConnections connections = Connections();
            if (connections == null)
            {
                return;
            }

            foreach (RoadLinkInfo link in connections.Links)
            {
                ExternalLink used = EconomyLink(link.Id);
                TrafficFlowLevel level = LevelOf(used == null ? 0f : RoadLinkCapacity.UseShare(used));

                // Taller for roads that carry more: 8 m more each time the freight capacity doubles, from 1 000 t a day.
                float tonnes = link.CapacityKgPerDay / 1000f;
                float height = Mathf.Clamp(MinHeight + 8f * Mathf.Log(Mathf.Max(1f, tonnes / 1000f), 2f), MinHeight, MaxHeight);
                float ground = MapSession.GroundHeight(link.Position.X, link.Position.Z);
                Matrix4x4 at = Matrix4x4.TRS(new Vector3(link.Position.X, ground + height * 0.5f, link.Position.Z), Quaternion.identity, new Vector3(Width, height, Width));
                Graphics.RenderMesh(new RenderParams(m_Materials[(int)level]), m_Box, 0, at);
            }

            // Railways leaving the map (#211): the same posts, by their freight capacity (the shortest for passenger-only track).
            foreach (RailLinkInfo link in connections.RailLinks)
            {
                ExternalLink used = EconomyLink(link.Id);
                TrafficFlowLevel level = LevelOf(used == null ? 0f : RoadLinkCapacity.UseShare(used));
                float tonnes = Mathf.Max(0f, link.CapacityKgPerDay / 1000f);
                float height = Mathf.Clamp(MinHeight + 8f * Mathf.Log(Mathf.Max(1f, tonnes / 1000f), 2f), MinHeight, MaxHeight);
                float ground = MapSession.GroundHeight(link.Position.X, link.Position.Z);
                Matrix4x4 at = Matrix4x4.TRS(new Vector3(link.Position.X, ground + height * 0.5f, link.Position.Z), Quaternion.identity, new Vector3(Width, height, Width));
                Graphics.RenderMesh(new RenderParams(m_Materials[(int)level]), m_Box, 0, at);
            }

            // Ports (#223): a post at the port and one where its sea lane leaves the map; airports: one at the terminal.
            foreach (SeaLinkInfo link in connections.SeaLinks)
            {
                TrafficFlowLevel level = LevelOf(EconomyLink(link.Id) is ExternalLink used ? RoadLinkCapacity.UseShare(used) : 0f);
                Post(link.Position, link.CapacityKgPerDay, level);
                Post(link.Exit, link.CapacityKgPerDay, level);
            }

            foreach (AirLinkInfo link in connections.AirLinks)
            {
                TrafficFlowLevel level = LevelOf(EconomyLink(link.Id) is ExternalLink used ? RoadLinkCapacity.UseShare(used) : 0f);
                Post(link.Position, link.CapacityKgPerDay, level);
            }
        }

        /// <summary>A post at a link, as tall as its freight capacity, in the colour of how full it is.</summary>
        void Post(MapPoint position, long capacityKgPerDay, TrafficFlowLevel level)
        {
            float tonnes = Mathf.Max(0f, capacityKgPerDay / 1000f);
            float height = Mathf.Clamp(MinHeight + 8f * Mathf.Log(Mathf.Max(1f, tonnes / 1000f), 2f), MinHeight, MaxHeight);
            float ground = Mathf.Max(MapSession.GroundHeight(position.X, position.Z), MapSession.HasMap ? MapSession.Current.Definition.SeaLevel : 0f);
            Matrix4x4 at = Matrix4x4.TRS(new Vector3(position.X, ground + height * 0.5f, position.Z), Quaternion.identity, new Vector3(Width, height, Width));
            Graphics.RenderMesh(new RenderParams(m_Materials[(int)level]), m_Box, 0, at);
        }

        /// <summary>A unit cube centred on the origin (unlit, so its faces share corners).</summary>
        static Mesh BoxMesh()
        {
            var mesh = new Mesh { name = "External link post" };
            mesh.SetVertices(new[]
            {
                new Vector3(-0.5f, -0.5f, -0.5f), new Vector3(0.5f, -0.5f, -0.5f), new Vector3(0.5f, 0.5f, -0.5f), new Vector3(-0.5f, 0.5f, -0.5f),
                new Vector3(-0.5f, -0.5f, 0.5f), new Vector3(0.5f, -0.5f, 0.5f), new Vector3(0.5f, 0.5f, 0.5f), new Vector3(-0.5f, 0.5f, 0.5f),
            });
            mesh.SetTriangles(new[]
            {
                0, 2, 1, 0, 3, 2, // front (-z)
                4, 5, 6, 4, 6, 7, // back (+z)
                0, 4, 7, 0, 7, 3, // left (-x)
                1, 2, 6, 1, 6, 5, // right (+x)
                3, 7, 6, 3, 6, 2, // top
                0, 1, 5, 0, 5, 4, // bottom
            }, 0);
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }
    }
}
