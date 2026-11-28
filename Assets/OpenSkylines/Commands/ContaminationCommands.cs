using OpenSkylines.Core;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Terrain.Layers;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Commands
{
    /// <summary>
    /// Cleans up contaminated ground within a radius (issue #113;
    /// <see cref="GroundContamination.CleanUp"/>): the soil above the target
    /// value is dug out and replaced, all at once. The municipality pays
    /// <see cref="GroundContamination.Quote"/> (set-up plus a price per square
    /// metre and unit of the index removed; nothing in the scenario editor).
    /// Refused, with <see cref="Reason"/>, off the map, where the ground is
    /// already clean, or when the city cannot afford it.
    /// </summary>
    public sealed class CleanUpContaminationCommand : ISimCommand, IValidatedCommand
    {
        /// <summary>The limits its constructor keeps to, checked again for a peer's copy, which none made (issue #500).</summary>
        public string Validate() => CommandLimits.Range("Radius", Radius, 0f, GroundContamination.MaxCleanUpRadius);

        public readonly float2 Centre;
        public readonly float Radius;
        [Net.RulesOnly] public readonly bool Editor;

        /// <summary>Cells cleaned; 0 when refused.</summary>
        public int Cleaned { get; private set; }

        public long CostCents { get; private set; }

        /// <summary>Why it was refused (translatable, <see cref="Translations.Mark"/>), or null.</summary>
        public string Reason { get; private set; }

        public CleanUpContaminationCommand(float2 centre, float radius)
            : this(centre, radius, GameSession.IsScenarioEditor)
        {
        }

        public CleanUpContaminationCommand(float2 centre, float radius, bool editor)
        {
            Centre = math.round(centre * 100f) / 100f;
            Radius = math.clamp(radius, 0f, GroundContamination.MaxCleanUpRadius);
            Editor = editor;
        }

        public void Apply(EntityManager entityManager, ulong tick)
        {
            if (!MapSession.HasMap)
            {
                Reason = Translations.Mark("That is off the map.");
                return;
            }

            float2 min = MapSession.Current.Definition.Min, max = MapSession.Current.Definition.Max;
            if (Centre.x < min.x || Centre.y < min.y || Centre.x > max.x || Centre.y > max.y)
            {
                Reason = Translations.Mark("That is off the map.");
                return;
            }

            NumberLayer layer = GroundContamination.Existing(MapSession.Current.NumberLayers);
            long cost = GroundContamination.Quote(layer, Centre.x, Centre.y, Radius, out _, out int cells);
            if (cells == 0)
            {
                Reason = Translations.Mark("The ground here is clean.");
                return;
            }

            MunicipalBudget budget = EconomySession.Current?.Budget;
            if (Editor) cost = 0;
            if (budget != null && cost > 0 && !budget.CanAfford(cost))
            {
                Reason = Translations.Mark("The city cannot afford it.");
                return;
            }

            Cleaned = GroundContamination.CleanUp(layer, Centre.x, Centre.y, Radius);
            if (budget != null && cost > 0)
            {
                CostCents = cost;
                budget.Pay("construction:ground", cost);
            }
        }
    }

    /// <summary>
    /// Lays old contamination under the land-use plan's industry within a
    /// radius (<see cref="GroundContamination.Seed"/>, <see cref="GroundContamination.OldIndustry"/>):
    /// brownfields for a scenario to start with. Scenario editor only.
    /// </summary>
    public sealed class SeedContaminationCommand : ISimCommand, IValidatedCommand
    {
        /// <summary>The limits its constructor keeps to, checked again for a peer's copy, which none made (issue #500).</summary>
        public string Validate() => CommandLimits.Range("Radius", Radius, 0f, MaxRadius);

        /// <summary>Largest radius seeded at once, metres.</summary>
        public const float MaxRadius = 5000f;

        public readonly float2 Centre;
        public readonly float Radius;
        [Net.RulesOnly] public readonly bool InScenarioEditor;

        /// <summary>Cells raised; -1 when refused.</summary>
        public int Raised { get; private set; }

        public SeedContaminationCommand(float2 centre, float radius)
            : this(centre, radius, GameSession.IsScenarioEditor)
        {
        }

        public SeedContaminationCommand(float2 centre, float radius, bool inScenarioEditor)
        {
            Centre = centre;
            Radius = math.clamp(radius, 0f, MaxRadius);
            InScenarioEditor = inScenarioEditor;
        }

        public void Apply(EntityManager entityManager, ulong tick)
        {
            if (!MapSession.HasMap || !InScenarioEditor)
            {
                Raised = -1;
                return;
            }

            TerrainMap map = MapSession.Current;
            CategoryLayer plan = map.Layer(LandUsePlan.LayerName);
            if (plan == null)
            {
                Raised = 0;
                return;
            }

            NumberLayer layer = GroundContamination.Layer(map.NumberLayers);
            var area = new LayerArea(Centre.x - Radius, Centre.y - Radius, Centre.x + Radius, Centre.y + Radius);
            Raised = GroundContamination.Seed(layer, area, (x, z) => GroundContamination.OldIndustry(plan.At(new float2(x, z))));
        }
    }
}
