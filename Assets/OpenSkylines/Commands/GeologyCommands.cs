using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Geology;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Terrain.Layers;
using OpenSkylines.Simulation.Utilities;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Commands
{
    /// <summary>
    /// Repaints the geology unit within a radius. Only the scenario editor may:
    /// in a game the ground is what it is. Changes save with the scenario or
    /// game as layer overrides, like the land-use plan. What the changed cells
    /// were is kept in <see cref="Before"/>, for the geology tool's undo
    /// (<see cref="RestoreGeologyCommand"/>).
    /// </summary>
    public sealed class PaintGeologyCommand : ISimCommand, IValidatedCommand
    {
        /// <summary>The limits its constructor keeps to, checked again for a peer's copy, which none made (issue #500).</summary>
        public string Validate() => CommandLimits.Range("Radius", Radius, 1f, MaxRadius);

        public const float MaxRadius = GeologyBrush.MaxRadius;

        public readonly float2 Centre;
        public readonly float Radius;
        public readonly GeologyUnit Unit;

        /// <summary>Whether it was made in the scenario editor, captured when the command was made so replays agree.</summary>
        [Net.RulesOnly] public readonly bool InScenarioEditor;

        /// <summary>Geology cells changed; -1 when refused.</summary>
        public int CellsChanged { get; private set; }

        /// <summary>It has been applied (whatever came of it).</summary>
        public bool Applied { get; private set; }

        /// <summary>What each changed cell was before, once applied.</summary>
        public GeologyStroke Before { get; } = new GeologyStroke();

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
            Applied = true;
            if (!MapSession.HasMap || !InScenarioEditor || !GeologyUnits.IsKnown((byte)Unit))
            {
                CellsChanged = -1;
                return;
            }

            CellsChanged = GeologyPainting.Paint(MapSession.Current.Geology, Centre, Radius, Unit, Before);
            if (CellsChanged > 0)
            {
                // The natural water table follows the ground; keep what play changed.
                GroundwaterSession.GeologyChanged();
            }
        }
    }

    /// <summary>
    /// Puts geology cells back to the units given: the geology tool's undo
    /// (a stroke's <see cref="GeologyStroke.Before"/>). Scenario editor only,
    /// like <see cref="PaintGeologyCommand"/>.
    /// </summary>
    public sealed class RestoreGeologyCommand : ISimCommand
    {
        public readonly GeologyCell[] Cells;

        /// <summary>Whether it was made in the scenario editor, captured when the command was made so replays agree.</summary>
        [Net.RulesOnly] public readonly bool InScenarioEditor;

        /// <summary>Geology cells changed; -1 when refused.</summary>
        public int CellsChanged { get; private set; }

        /// <summary>It has been applied (whatever came of it).</summary>
        public bool Applied { get; private set; }

        public RestoreGeologyCommand(IEnumerable<GeologyCell> cells)
            : this(cells, GameSession.IsScenarioEditor)
        {
        }

        public RestoreGeologyCommand(IEnumerable<GeologyCell> cells, bool inScenarioEditor)
            : this(GeologyEdit.Unit, cells, inScenarioEditor)
        {
        }

        /// <summary>Puts back cells of the layer an edit changes: units, or strata depth or water table codes.</summary>
        public RestoreGeologyCommand(GeologyEdit edit, IEnumerable<GeologyCell> cells, bool inScenarioEditor)
        {
            Edit = edit;
            Cells = new List<GeologyCell>(cells).ToArray();
            InScenarioEditor = inScenarioEditor;
        }

        /// <summary>Which layer the cells are of.</summary>
        public readonly GeologyEdit Edit;

        public void Apply(EntityManager entityManager, ulong tick)
        {
            Applied = true;
            if (!MapSession.HasMap || !InScenarioEditor)
            {
                CellsChanged = -1;
                return;
            }

            CellsChanged = Edit == GeologyEdit.Unit
                ? GeologyPainting.Set(MapSession.Current.Geology, Cells)
                : GeologyPainting.SetCodes(GeologyLayer.OverridesFor(MapSession.Current, Edit), Cells);
            if (CellsChanged > 0)
            {
                GroundwaterSession.GeologyChanged();
            }
        }
    }

    /// <summary>
    /// Sets the strata depths or the natural water table of the geology cells
    /// within a radius (a <see cref="GeologyOverrides"/> code; 0 puts back what
    /// the unit has). Scenario editor only, like <see cref="PaintGeologyCommand"/>;
    /// saved the same way, and undone through <see cref="RestoreGeologyCommand"/>
    /// with the same <see cref="Edit"/>. The groundwater follows.
    /// </summary>
    public sealed class PaintGeologyOverrideCommand : ISimCommand, IValidatedCommand
    {
        /// <summary>The limits its constructor keeps to, checked again for a peer's copy, which none made (issue #500).</summary>
        public string Validate() => CommandLimits.Range("Radius", Radius, 1f, PaintGeologyCommand.MaxRadius);

        public readonly GeologyEdit Edit;
        public readonly float2 Centre;
        public readonly float Radius;
        public readonly byte Code;

        /// <summary>Whether it was made in the scenario editor, captured when the command was made so replays agree.</summary>
        [Net.RulesOnly] public readonly bool InScenarioEditor;

        /// <summary>Geology cells changed; -1 when refused.</summary>
        public int CellsChanged { get; private set; }

        /// <summary>It has been applied (whatever came of it).</summary>
        public bool Applied { get; private set; }

        /// <summary>What each changed cell's code was before, once applied.</summary>
        public GeologyStroke Before { get; } = new GeologyStroke();

        public PaintGeologyOverrideCommand(GeologyEdit edit, float2 centre, float radius, byte code)
            : this(edit, centre, radius, code, GameSession.IsScenarioEditor)
        {
        }

        public PaintGeologyOverrideCommand(GeologyEdit edit, float2 centre, float radius, byte code, bool inScenarioEditor)
        {
            Edit = edit;
            Centre = centre;
            Radius = math.clamp(radius, 1f, PaintGeologyCommand.MaxRadius);
            Code = code;
            InScenarioEditor = inScenarioEditor;
        }

        public void Apply(EntityManager entityManager, ulong tick)
        {
            Applied = true;
            if (!MapSession.HasMap || !InScenarioEditor || Edit == GeologyEdit.Unit || Code > GeologyOverrides.MaxCode)
            {
                CellsChanged = -1;
                return;
            }

            CellsChanged = GeologyPainting.PaintCode(GeologyLayer.OverridesFor(MapSession.Current, Edit), Centre, Radius, Code, Before);
            if (CellsChanged > 0)
            {
                // The model reads the layers live; the groundwater field resamples its natural table.
                GroundwaterSession.GeologyChanged();
            }
        }
    }
}
