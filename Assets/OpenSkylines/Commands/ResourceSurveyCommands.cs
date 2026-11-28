using OpenSkylines.Core;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Geology;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Simulation.Economy;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Commands
{
    /// <summary>
    /// Commissions a survey of the natural resources under a disc of ground
    /// (issue #133, <see cref="ResourceSurveys"/>): geophysics (cheap, quick,
    /// up to 2 km across, ± 35 %) or boreholes (dear, slow, up to 500 m, ± 6 %).
    /// The municipality pays the quote at once (budget line
    /// <c>construction:surveys</c>); the survey then records its cells over
    /// its days. In the scenario editor it is free and done at once; with the
    /// instant construction cheat it is done at once. Refused, with
    /// <see cref="Reason"/>, off the map, without geology, or when the city
    /// cannot afford it. Needs <c>terrain.shape</c>, like other works on the ground.
    /// </summary>
    public sealed class CommissionSurveyCommand : ISimCommand, IValidatedCommand
    {
        /// <summary>The limits its constructor keeps to, checked again for a peer's copy, which none made (issue #500).</summary>
        public string Validate() => Radius == ResourceSurveys.ClampRadius(Method, Radius) ? null : "Radius is out of range";

        public const string BudgetLine = "construction:surveys";

        public readonly SurveyMethod Method;
        public readonly float2 Centre;
        public readonly float Radius;

        /// <summary>Made in the scenario editor (free and at once), captured when made so replays agree.</summary>
        [Net.RulesOnly] public readonly bool Editor;

        /// <summary>Done at once (the editor or the instant construction cheat), captured when made.</summary>
        [Net.RulesOnly] public readonly bool Instant;

        /// <summary>The survey started; null when refused.</summary>
        public SurveyJob Job { get; private set; }

        public long CostCents { get; private set; }

        /// <summary>Why it was refused (translatable, <see cref="Translations.Mark"/>), or null.</summary>
        public string Reason { get; private set; }

        public CommissionSurveyCommand(SurveyMethod method, float2 centre, float radius)
            : this(method, centre, radius, GameSession.IsScenarioEditor,
                GameSession.IsScenarioEditor || (GameSetup.Current?.Has(Cheats.InstantConstruction) ?? false))
        {
        }

        public CommissionSurveyCommand(SurveyMethod method, float2 centre, float radius, bool editor, bool instant)
        {
            Method = method;
            Centre = math.round(centre * 100f) / 100f;
            Radius = ResourceSurveys.ClampRadius(method, radius);
            Editor = editor;
            Instant = instant;
        }

        public void Apply(EntityManager entityManager, ulong tick)
        {
            ResourceDeposits deposits = ResourceSurveySession.Deposits;
            if (!MapSession.HasMap || deposits == null)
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

            ResourceSurveys.Quote(deposits, Method, Centre.x, Centre.y, Radius, out long cost, out _);
            if (Editor) cost = 0;
            MunicipalBudget budget = EconomySession.Current?.Budget;
            if (budget != null && cost > 0 && !budget.CanAfford(cost))
            {
                Reason = Translations.Mark("The city cannot afford it.");
                return;
            }

            Job = ResourceSurveySession.Current.Commission(deposits, Method, Centre.x, Centre.y, Radius, Today(entityManager),
                Instant || (GameSetup.Current?.Has(Cheats.InstantConstruction) ?? false), free: Editor); // a peer's copy: the game's cheat, not the sender's word (issue #499)
            CostCents = Job.CostCents;
            if (budget != null && CostCents > 0) budget.Pay(BudgetLine, CostCents);
        }

        static long Today(EntityManager entityManager)
        {
            using EntityQuery query = entityManager.CreateEntityQuery(ComponentType.ReadOnly<SimClock>());
            return query.TryGetSingleton(out SimClock clock) ? clock.DayNumber : 0;
        }
    }
}
