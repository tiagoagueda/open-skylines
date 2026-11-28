using OpenSkylines.Core;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Terrain.Layers;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Commands
{
    /// <summary>
    /// Adds a kind of protection (heritage, nature, flood plain) to the cells
    /// within a radius, or takes it off (issue #118). Only the scenario editor
    /// may: in a game protection is the law's (politics and permits later).
    /// Zoning the new protection refuses is cleared. Changes save with the
    /// scenario or game as layer overrides, and with the map when the editor saves it.
    /// </summary>
    public sealed class PaintProtectedAreaCommand : ISimCommand, IValidatedCommand
    {
        /// <summary>The limits its constructor keeps to, checked again for a peer's copy, which none made (issue #500).</summary>
        public string Validate() => CommandLimits.Range("Radius", Radius, 1f, MaxRadius);

        public const float MaxRadius = 2_000f;

        public readonly float2 Centre;
        public readonly float Radius;
        public readonly ProtectedKind Kind;

        /// <summary>True to add the kind, false to take it off.</summary>
        public readonly bool Add;

        /// <summary>Whether it was made in the scenario editor, captured when the command was made so replays agree.</summary>
        [Net.RulesOnly] public readonly bool InScenarioEditor;

        /// <summary>Protected-area cells changed; -1 when refused.</summary>
        public int CellsChanged { get; private set; }

        public PaintProtectedAreaCommand(float2 centre, float radius, ProtectedKind kind, bool add)
            : this(centre, radius, kind, add, GameSession.IsScenarioEditor)
        {
        }

        public PaintProtectedAreaCommand(float2 centre, float radius, ProtectedKind kind, bool add, bool inScenarioEditor)
        {
            Centre = centre;
            Radius = math.clamp(radius, 1f, MaxRadius);
            Kind = kind;
            Add = add;
            InScenarioEditor = inScenarioEditor;
        }

        public void Apply(EntityManager entityManager, ulong tick)
        {
            if (!MapSession.HasMap)
            {
                CellsChanged = -1;
                return;
            }

            CellsChanged = ProtectedAreas.Paint(MapSession.Current, Centre, Radius, Kind, Add, InScenarioEditor);
        }
    }
}
