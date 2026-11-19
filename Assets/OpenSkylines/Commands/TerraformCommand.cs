using OpenSkylines.Core;
using OpenSkylines.Core.Terrain;
using Unity.Entities;

namespace OpenSkylines.Commands
{
    /// <summary>
    /// One application of a terraforming brush to layer 1. Carries its context
    /// (scenario editor or game) so a replay prices it the same way.
    /// </summary>
    public sealed class TerraformCommand : ISimCommand
    {
        public readonly TerraformBrush Brush;
        public readonly TerraformContext Context;

        /// <summary>Most the player will pay for this application; until there is a city budget, unlimited.</summary>
        public readonly double Budget;

        public TerraformResult Result { get; private set; }

        public TerraformCommand(TerraformBrush brush, TerraformContext context, double budget = double.PositiveInfinity)
        {
            Brush = brush;
            Context = context;
            Budget = budget;
        }

        public void Apply(EntityManager entityManager, ulong tick)
        {
            if (!MapSession.HasMap)
            {
                return;
            }

            Result = Terraformer.Apply(MapSession.Current, Brush, Context, Budget);
            if (Result.Applied)
            {
                GameSession.TerraformSpent += Result.Cost;
            }
        }
    }
}
