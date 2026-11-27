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
}
