using OpenSkylines.Core;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Utilities;
using OpenSkylines.Simulation.Utilities;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Commands
{
    /// <summary>
    /// Builds a solar power plant from a drawn outline (issue #42), or redraws
    /// the site of the plant whose site holds <see cref="Existing"/>, which
    /// lays its panels out again. The game lays the panels out
    /// (<see cref="SolarFarm"/>) and puts the service building with the
    /// transformer at the edge nearest a road. Refused, with <see cref="Reason"/>,
    /// where the ruleset or scenario does not let the municipality build
    /// power plants, on a protected area, with no road near, with no room for
    /// panels, or when the city cannot pay: the plant and its panels, or the
    /// panels a redrawn site adds.
    /// </summary>
    public sealed class BuildSolarPlantCommand : ISimCommand
    {
        /// <summary>The site's corners, metres east and north, in drawing order.</summary>
        public readonly float2[] Outline;

        /// <summary>A point inside the site of the plant to redraw, or null for a new plant.</summary>
        public readonly float2? Existing;

        [Net.RulesOnly] public readonly bool Editor;

        public Entity Built { get; private set; }
        public string Reason { get; private set; }
        public long CostCents { get; private set; }

        /// <summary>Panels laid out, once built.</summary>
        public int Panels { get; private set; }

        public BuildSolarPlantCommand(float2[] outline, float2? existing = null) : this(outline, existing, GameSession.IsScenarioEditor)
        {
        }

        public BuildSolarPlantCommand(float2[] outline, float2? existing, bool editor)
        {
            Outline = outline != null ? (float2[])outline.Clone() : null;
            Existing = existing;
            Editor = editor;
        }

        public void Apply(EntityManager entityManager, ulong tick)
        {
            Entity plant = Entity.Null;
            if (Existing.HasValue && (plant = SolarPlants.FindAt(entityManager, Existing.Value)) == Entity.Null)
            {
                Reason = Translations.Mark("No solar plant there.");
                return;
            }

            SolarPlan plan = SolarPlants.Plan(entityManager, Outline, plant, Editor);
            if ((Reason = plan.Reason) != null)
            {
                return;
            }

            UtilityLayer layer = SolarPlants.Type.Layer;
            if ((Reason = PlaceUtilityFacilityCommand.CannotAfford(entityManager, layer, plan.CostCents, Editor)) != null)
            {
                return;
            }

            Built = SolarPlants.Apply(entityManager, plant, plan, Editor, out string reason, out long cost);
            Reason = reason;
            if (Built != Entity.Null)
            {
                Panels = plan.Layout.Panels;
                CostCents = PlaceUtilityFacilityCommand.Charge(entityManager, layer, cost, Editor);
            }
        }
    }
}
