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
    /// An even slope graded between two points of the ground (issue #699,
    /// <see cref="Terraformer.GradeSlope"/>). Priced and refused like
    /// <see cref="TerraformCommand"/>: all of it or nothing. It carries the two
    /// places only; their heights are the ground's when it is applied, the
    /// same on every peer.
    /// </summary>
    public sealed class TerraformSlopeCommand : ISimCommand, IPlacedCommand, IValidatedCommand
    {
        public readonly float2 From, To;

        /// <summary>The flat strip reaches this far either side of the line, metres.</summary>
        public readonly float HalfWidth;

        /// <summary>As <see cref="TerraformCommand.Context"/>: the rules' only.</summary>
        [Net.RulesOnly(TerraformContext.Game)] public readonly TerraformContext Context;

        /// <summary>Most the player will pay, in currency units; unlimited by default (the city budget still has to afford it).</summary>
        [Net.AllowNonFinite] public readonly double Budget;

        public TerraformResult Result { get; private set; }

        /// <summary>Why nothing moved, in English, or null.</summary>
        public string Reason { get; private set; }

        public TerraformSlopeCommand(float2 from, float2 to, float halfWidth, TerraformContext context, double budget = double.PositiveInfinity)
        {
            From = from;
            To = to;
            HalfWidth = halfWidth;
            Context = context;
            Budget = budget;
        }

        public string Validate() =>
            CommandLimits.Range("half width", HalfWidth, SlopeRun.MinHalfWidth, SlopeRun.MaxHalfWidth)
            ?? CommandLimits.Range("slope length", math.distance(From, To), SlopeRun.MinLength, SlopeRun.MaxLength);

        public IEnumerable<float2> PlacesIn(EntityManager em)
        {
            // Both ends' circles, and along the line its middle and both edges.
            foreach (float2 p in CommandPermissions.Circle(From, HalfWidth)) yield return p;
            foreach (float2 p in CommandPermissions.Circle(To, HalfWidth)) yield return p;
            float length = math.distance(From, To);
            if (!(length > 0f) || !(length <= SlopeRun.MaxLength)) yield break;
            float2 side = math.normalize(To - From).yx * new float2(-HalfWidth, HalfWidth);
            int pieces = SlopeRun.Pieces(length);
            for (int k = 1; k < pieces; k++)
            {
                float2 p = math.lerp(From, To, k / (float)pieces);
                yield return p;
                yield return p + side;
                yield return p - side;
            }
        }

        public void Apply(EntityManager entityManager, ulong tick)
        {
            if (!MapSession.HasMap || Validate() != null)
            {
                return;
            }

            MunicipalBudget budget = Context == TerraformContext.Game ? EconomySession.Current?.Budget : null;
            if (budget != null)
            {
                TerraformResult quote = Terraformer.GradeSlope(MapSession.Current, From, To, HalfWidth, Context, apply: false);
                long cents = (long)math.round(quote.Cost * 100.0);
                long pending = entityManager.World?.GetExistingSystemManaged<OpenSkylines.Simulation.Economy.EconomySystem>()?.UnchargedConstructionCents ?? 0;
                if (cents > 0 && !budget.CanAfford(cents + pending))
                {
                    Result = quote;
                    Reason = Translations.Mark("The city cannot afford it.");
                    return;
                }
            }

            Result = Terraformer.GradeSlope(MapSession.Current, From, To, HalfWidth, Context, Budget);
            if (Result.Applied)
            {
                GameSession.TerraformSpent += Result.Cost;
            }
        }
    }
}
