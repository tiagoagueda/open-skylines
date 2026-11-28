using System.Collections.Generic;
using OpenSkylines.Core;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Terrain;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Commands
{
    /// <summary>
    /// One application of a terraforming brush to layer 1. Carries its context
    /// (scenario editor or game) so a replay prices it the same way. In a game
    /// the city must afford it like any other build (issue #547): the stroke's
    /// price, on top of earthworks done this tick and not charged yet, within
    /// what <see cref="MunicipalBudget.CanAfford"/> allows, or nothing moves.
    /// It acts where the brush is (<see cref="IPlacedCommand"/>), so a
    /// territorial office may terraform only inside its district.
    /// </summary>
    public sealed class TerraformCommand : ISimCommand, IPlacedCommand
    {
        public readonly TerraformBrush Brush;
        /// <summary>
        /// Scenario editor or game, from the sender's <see cref="GameSession.TerraformContext"/>.
        /// The rules' only (issue #499): a peer's copy is <see cref="TerraformContext.Game"/>,
        /// so nobody terraforms for free by claiming the editor.
        /// </summary>
        [Net.RulesOnly(TerraformContext.Game)] public readonly TerraformContext Context;

        /// <summary>Most the player will pay for this application, in currency units; unlimited by default (the city budget still has to afford it). Infinity travels (issue #500).</summary>
        [Net.AllowNonFinite] public readonly double Budget;

        public TerraformResult Result { get; private set; }

        /// <summary>Why nothing moved, in English, or null.</summary>
        public string Reason { get; private set; }

        public TerraformCommand(TerraformBrush brush, TerraformContext context, double budget = double.PositiveInfinity)
        {
            Brush = brush;
            Context = context;
            Budget = budget;
        }

        public IEnumerable<float2> PlacesIn(EntityManager em) => CommandPermissions.Circle(Brush.Centre, Brush.Radius);

        public void Apply(EntityManager entityManager, ulong tick)
        {
            if (!MapSession.HasMap)
            {
                return;
            }

            MunicipalBudget budget = Context == TerraformContext.Game ? EconomySession.Current?.Budget : null;
            if (budget != null)
            {
                TerraformResult quote = Terraformer.Estimate(MapSession.Current, Brush, Context);
                long cents = (long)math.round(quote.Cost * 100.0);
                long pending = entityManager.World?.GetExistingSystemManaged<OpenSkylines.Simulation.Economy.EconomySystem>()?.UnchargedConstructionCents ?? 0;
                if (cents > 0 && !budget.CanAfford(cents + pending))
                {
                    Result = quote;
                    Reason = Translations.Mark("The city cannot afford it.");
                    return;
                }
            }

            Result = Terraformer.Apply(MapSession.Current, Brush, Context, Budget);
            if (Result.Applied)
            {
                GameSession.TerraformSpent += Result.Cost;
            }
        }
    }
}
