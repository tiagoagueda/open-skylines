using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Terrain.Layers;
using OpenSkylines.Core.Territory;
using Unity.Mathematics;

namespace OpenSkylines.Simulation.Traffic
{
    // Traffic beyond the governed municipality (issue #158; docs/design/TRAFFIC.md, "Beyond the municipality").
    public sealed partial class TrafficSystem
    {
        TrafficSim m_TerritorySim;
        CategoryLayer m_TerritoryLayer;
        uint m_TerritoryRevision;
        NeighbourSet m_NeighbourSet;
        int m_NeighbourMonths = -1;
        int m_NeighbourGovernance = -1;

        /// <summary>
        /// Tells the traffic which lanes lie outside the governed municipality (the open
        /// map's territory layer), whenever the network, the map or the territory changed,
        /// and puts the neighbouring municipalities' own traffic on their lanes as a
        /// background flow when their figures change (each game month; none until they are
        /// seeded). A neighbour a player or AI mayor governs (issue #305) counts as governed:
        /// its lanes carry agents and get no background. Everything it reads is simulation
        /// state, so every machine hands over at the same ticks. The demo grid has no territory.
        /// </summary>
        void ApplyTerritory()
        {
            if (Sim == null || DemoActive)
            {
                return;
            }

            TerrainMap map = MapSession.Current;
            CategoryLayer layer = map?.TerritoryCells;
            NeighbourSet neighbours = map == null ? null : NeighbourSession.Of(map);
            int governance = neighbours == null ? -1 : neighbours.GovernanceRevision;
            bool territoryChanged = Sim != m_TerritorySim || layer != m_TerritoryLayer || (layer != null && layer.Revision != m_TerritoryRevision)
                || neighbours != m_NeighbourSet || governance != m_NeighbourGovernance;
            if (territoryChanged)
            {
                m_TerritorySim = Sim;
                m_TerritoryLayer = layer;
                m_TerritoryRevision = layer?.Revision ?? 0;
                m_NeighbourGovernance = governance;
                Sim.SetTerritory(layer == null ? null : (x, z) => GovernedAs(neighbours, layer.At(new float2(x, z))));
            }

            int months = neighbours?.Months ?? -1;
            if (!territoryChanged && neighbours == m_NeighbourSet && months == m_NeighbourMonths)
            {
                return;
            }

            m_NeighbourSet = neighbours;
            m_NeighbourMonths = months;
            Sim.Outside.ClearBackground();
            if (neighbours == null || !Sim.Outside.AnyOutside)
            {
                return;
            }

            foreach (NeighbourMunicipality n in neighbours.Summed)
            {
                Sim.Outside.SetNeighbourBackground(n.Number, n.Population, n.Jobs);
            }
        }

        /// <summary>A territory value as the traffic sees it: a governed neighbour's land is the governed municipality's (issue #305).</summary>
        static byte GovernedAs(NeighbourSet neighbours, byte territory) =>
            neighbours != null && territory != TerritorySet.Governed && neighbours.IsGoverned(territory) ? TerritorySet.Governed : territory;
    }
}
