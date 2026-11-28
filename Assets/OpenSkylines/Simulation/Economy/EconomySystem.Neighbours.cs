using System.Collections.Generic;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Terrain.Layers;
using OpenSkylines.Core.Territory;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Economy
{
    // Neighbouring municipalities as trade regions (issue #304; docs/design/ECONOMY.md, "Neighbouring municipalities").
    public partial class EconomySystem
    {
        /// <summary>The edge of the map is sampled this often (at least a territory cell), in metres, for where each neighbour lies.</summary>
        const float AnchorStepM = 50f;

        NeighbourSet m_SyncedNeighbours;
        int m_SyncedNeighbourMonths = -1;
        int m_SyncedGovernance = -1;
        EconomyWorld m_NeighbourWorld;
        CategoryLayer m_AnchorLayer;
        uint m_AnchorRevision;
        SortedDictionary<byte, MapPoint> m_Anchors;
        readonly List<NeighbourRegionView> m_NeighbourViews = new List<NeighbourRegionView>();

        /// <summary>
        /// Hands the economy the neighbouring municipalities (issue #334) as
        /// trade regions whenever their figures move on (once a game month),
        /// the territory changes, or a game starts or loads. Everything it
        /// reads is simulation state (the saved neighbours and the territory
        /// layer), so a loaded game trades as the one that was saved. Nothing
        /// until the neighbours are first seeded (<c>NeighbourMonthSystem</c>).
        /// Only summed neighbours are handed over: one a player or AI mayor
        /// came to govern (issue #305) is left out, which retires its region.
        /// </summary>
        void SyncNeighbours(EconomyWorld world)
        {
            TerrainMap map = MapSession.Current;
            NeighbourSet neighbours = map == null ? null : NeighbourSession.Of(map);
            if (neighbours == null)
            {
                return;
            }

            CategoryLayer layer = map.TerritoryCells;
            bool layerChanged = layer != m_AnchorLayer || (layer != null && layer.Revision != m_AnchorRevision);
            if (!layerChanged && world == m_NeighbourWorld && neighbours == m_SyncedNeighbours && neighbours.Months == m_SyncedNeighbourMonths
                && neighbours.GovernanceRevision == m_SyncedGovernance)
            {
                return;
            }

            if (layerChanged || m_Anchors == null)
            {
                m_AnchorLayer = layer;
                m_AnchorRevision = layer?.Revision ?? 0;
                m_Anchors = layer == null
                    ? new SortedDictionary<byte, MapPoint>()
                    : NeighbourAnchors.Find((x, z) => layer.At(new float2((float)x, (float)z)), map.Definition.Width, map.Definition.Length, math.max(AnchorStepM, layer.CellSize));
            }

            m_NeighbourWorld = world;
            m_SyncedNeighbours = neighbours;
            m_SyncedNeighbourMonths = neighbours.Months;
            m_SyncedGovernance = neighbours.GovernanceRevision;

            m_NeighbourViews.Clear();
            foreach (NeighbourMunicipality n in neighbours.Summed)
            {
                bool anchored = m_Anchors.TryGetValue(n.Number, out MapPoint anchor);
                m_NeighbourViews.Add(new NeighbourRegionView
                {
                    Territory = n.Number,
                    Name = n.Name,
                    Population = n.Population,
                    Jobs = n.Jobs,
                    UnemploymentPermille = n.UnemploymentPermille,
                    HasAnchor = anchored,
                    Anchor = anchored ? anchor : default,
                });
            }

            world.SyncNeighbours(m_NeighbourViews);
        }
    }
}
