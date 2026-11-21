using OpenSkylines.Core;
using OpenSkylines.Core.Geology;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Simulation.Utilities;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Commands
{
    /// <summary>
    /// Repaints the geology unit within a radius. Only the scenario editor may:
    /// in a game the ground is what it is. Changes save with the scenario or
    /// game as layer overrides, like the land-use plan.
    /// </summary>
    public sealed class PaintGeologyCommand : ISimCommand
    {
        public const float MaxRadius = 2_000f;

        public readonly float2 Centre;
        public readonly float Radius;
        public readonly GeologyUnit Unit;

        /// <summary>Whether it was made in the scenario editor, captured when the command was made so replays agree.</summary>
        public readonly bool InScenarioEditor;

        /// <summary>Geology cells changed; -1 when refused.</summary>
        public int CellsChanged { get; private set; }

        public PaintGeologyCommand(float2 centre, float radius, GeologyUnit unit)
            : this(centre, radius, unit, GameSession.IsScenarioEditor)
        {
        }

        public PaintGeologyCommand(float2 centre, float radius, GeologyUnit unit, bool inScenarioEditor)
        {
            Centre = centre;
            Radius = math.clamp(radius, 1f, MaxRadius);
            Unit = unit;
            InScenarioEditor = inScenarioEditor;
        }

        public void Apply(EntityManager entityManager, ulong tick)
        {
            if (!MapSession.HasMap || !InScenarioEditor || !GeologyUnits.IsKnown((byte)Unit))
            {
                CellsChanged = -1;
                return;
            }

            CellsChanged = MapSession.Current.Geology.Paint(Centre, Radius, (byte)Unit);
            if (CellsChanged > 0)
            {
                // The natural water table follows the ground; keep what play changed.
                GroundwaterSession.GeologyChanged();
            }
        }
    }
}
