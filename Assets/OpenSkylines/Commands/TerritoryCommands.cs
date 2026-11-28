using OpenSkylines.Core;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Terrain.Layers;
using OpenSkylines.Core.Territory;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Commands
{
    /// <summary>
    /// Redraws the municipal boundary within a radius: the cells become the
    /// governed municipality (<see cref="TerritorySet.Governed"/>), a
    /// neighbour's (2 to 254) or no municipality's (0). Only the scenario
    /// editor may: in a game the boundary is the law's. Changes save with the
    /// scenario or game as layer overrides, like the land-use plan.
    /// </summary>
    public sealed class PaintTerritoryCommand : ISimCommand
    {
        public const float MaxRadius = 2_000f;

        public readonly float2 Centre;
        public readonly float Radius;
        public readonly byte Value;

        /// <summary>Whether it was made in the scenario editor, captured when the command was made so replays agree.</summary>
        public readonly bool InScenarioEditor;

        /// <summary>Territory cells changed; -1 when refused.</summary>
        public int CellsChanged { get; private set; }

        public PaintTerritoryCommand(float2 centre, float radius, byte value)
            : this(centre, radius, value, GameSession.IsScenarioEditor)
        {
        }

        public PaintTerritoryCommand(float2 centre, float radius, byte value, bool inScenarioEditor)
        {
            Centre = centre;
            Radius = math.clamp(radius, 1f, MaxRadius);
            Value = value;
            InScenarioEditor = inScenarioEditor;
        }

        public void Apply(EntityManager entityManager, ulong tick)
        {
            if (!MapSession.HasMap)
            {
                CellsChanged = -1;
                return;
            }

            CellsChanged = TerritoryLayer.Paint(MapSession.Current, Centre, Radius, Value, InScenarioEditor);
        }
    }

    /// <summary>
    /// A neighbouring municipality comes to be governed, or goes back to a
    /// mayor the game does not simulate (issue #305,
    /// <see cref="NeighbourSet.Govern"/>, <see cref="NeighbourSet.Release"/>):
    /// governed, its land is simulated in full (its roads carry agents, it can
    /// be planned and zoned) and its trade region is retired; released, it is
    /// summed again from <see cref="Population"/> and <see cref="Jobs"/> when
    /// given (else the figures it had when taken over). Until annexation and
    /// mergers (M7) and multiplayer bring the ways to take one over, the
    /// scenario editor and the console issue it.
    /// </summary>
    public sealed class GovernNeighbourCommand : ISimCommand
    {
        public readonly byte Neighbour;
        public readonly bool Govern;
        public readonly int Population;
        public readonly int Jobs;

        /// <summary>Whether it changed anything: false without a map, for an unknown neighbour, or one already so.</summary>
        public bool Changed { get; private set; }

        public GovernNeighbourCommand(byte neighbour, bool govern, int population = -1, int jobs = -1)
        {
            Neighbour = neighbour;
            Govern = govern;
            Population = population;
            Jobs = jobs;
        }

        public void Apply(EntityManager entityManager, ulong tick)
        {
            TerrainMap map = MapSession.Current;
            Changed = false;
            if (map == null || !TerritorySet.IsNeighbour(Neighbour))
            {
                return;
            }

            SimClock clock;
            using (EntityQuery q = entityManager.CreateEntityQuery(ComponentType.ReadOnly<SimClock>()))
            {
                if (q.CalculateEntityCount() != 1)
                {
                    return;
                }

                clock = q.GetSingleton<SimClock>();
            }

            NeighbourSet neighbours = NeighbourSession.For(map, map.Territory, clock.WorldSeed);
            Changed = Govern ? neighbours.Govern(Neighbour) : neighbours.Release(Neighbour, Population, Jobs);
            if (Changed)
            {
                Core.People.CityMarkets.Neighbours = neighbours; // what migration compares with: summed neighbours only
            }
        }
    }
}
