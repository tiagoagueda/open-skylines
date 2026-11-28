using OpenSkylines.Core;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Geology;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Utilities;
using OpenSkylines.Simulation.Utilities;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Commands
{
    /// <summary>
    /// Restores a worked-out open pit inside a disc (issue #135,
    /// <see cref="OpenPits.PlanRestoration"/>): backfills it to the original
    /// ground, landscapes its walls to a gentle hollow, or lets it flood to the
    /// water table as a lake (a play-time <see cref="WaterBodyKind.Basin"/>).
    /// The municipality pays the quote at once (budget line
    /// <c>construction:ground</c>; nothing in the scenario editor). Refused,
    /// with <see cref="Reason"/>, off the map, where nothing was dug, while a
    /// quarry or clay pit still works there, when a lake would not hold, or
    /// when the city cannot afford it. Needs <c>terrain.shape</c>.
    /// </summary>
    public sealed class RestorePitCommand : ISimCommand, IValidatedCommand
    {
        /// <summary>The limits its constructor keeps to, checked again for a peer's copy, which none made (issue #500).</summary>
        public string Validate() => CommandLimits.Range("Radius", Radius, 0f, MaxRadius);

        /// <summary>Largest disc restored at once, metres.</summary>
        public const float MaxRadius = 1_000f;

        public readonly PitRestoration Method;
        public readonly float2 Centre;
        public readonly float Radius;
        [Net.RulesOnly] public readonly bool Editor;

        public long CostCents { get; private set; }

        /// <summary>The plan carried out; null when refused before planning.</summary>
        public PitRestorationPlan Plan { get; private set; }

        /// <summary>The lake's play-time water body, or 0.</summary>
        public int LakeId { get; private set; }

        /// <summary>Why it was refused (translatable, <see cref="Translations.Mark"/>), or null.</summary>
        public string Reason { get; private set; }

        public RestorePitCommand(PitRestoration method, float2 centre, float radius)
            : this(method, centre, radius, GameSession.IsScenarioEditor)
        {
        }

        public RestorePitCommand(PitRestoration method, float2 centre, float radius, bool editor)
        {
            Method = method;
            Centre = math.round(centre * 100f) / 100f;
            Radius = math.clamp(radius, 0f, MaxRadius);
            Editor = editor;
        }

        /// <summary>The water table at a point of the open map, metres; NaN with no groundwater layer.</summary>
        public static float WaterTableAt(float2 at)
        {
            GroundwaterField field = GroundwaterSession.Field;
            return field == null ? float.NaN : field.TableMm(field.CellOf(at.x, at.y)) / 1000f;
        }

        public void Apply(EntityManager entityManager, ulong tick)
        {
            if (!MapSession.HasMap)
            {
                Reason = Translations.Mark("That is off the map.");
                return;
            }

            TerrainMap map = MapSession.Current;
            float2 min = map.Definition.Min, max = map.Definition.Max;
            if (Centre.x < min.x || Centre.y < min.y || Centre.x > max.x || Centre.y > max.y)
            {
                Reason = Translations.Mark("That is off the map.");
                return;
            }

            if (OpenPits.WorkingSiteWithin(EconomySession.Current?.Firms, Centre.x, Centre.y, Radius))
            {
                Reason = Translations.Mark("A quarry still works this pit: it can be restored once it closes.");
                return;
            }

            var ground = new TerrainPitGround(map);
            float table = Method == PitRestoration.Lake ? WaterTableAt(Centre) : float.NaN;
            PitRestorationPlan plan = OpenPits.PlanRestoration(ground, Centre.x, Centre.y, Radius, Method, table, free: Editor);
            if (plan.Refusal != null)
            {
                Reason = plan.Refusal;
                return;
            }

            MunicipalBudget budget = EconomySession.Current?.Budget;
            if (budget != null && plan.CostCents > 0 && !budget.CanAfford(plan.CostCents))
            {
                Reason = Translations.Mark("The city cannot afford it.");
                return;
            }

            Plan = plan;
            LakeId = OpenPits.ApplyRestoration(ground, plan);
            if (budget != null && plan.CostCents > 0)
            {
                CostCents = plan.CostCents;
                budget.Pay("construction:ground", plan.CostCents);
            }
        }
    }
}
