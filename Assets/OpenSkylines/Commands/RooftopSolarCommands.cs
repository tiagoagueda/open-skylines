using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Utilities;
using OpenSkylines.Simulation.Utilities;
using Unity.Entities;

namespace OpenSkylines.Commands
{
    /// <summary>
    /// Sets the city's rooftop solar subsidy (issue #36): the share of a
    /// medium- or low-income household's install cost the city pays, and the
    /// most it pays out a year (0 for no cap). A share of 0 ends the
    /// subsidy. What was paid this year so far is kept. Refused, with
    /// <see cref="Reason"/>, outside 0 to 100 % or with a negative cap.
    /// </summary>
    public sealed class SetRooftopSolarSubsidyCommand : ISimCommand
    {
        public readonly int ShareBp;
        public readonly long YearlyCapCents;

        /// <summary>Why it was refused (marked, not yet translated), or null.</summary>
        public string Reason { get; private set; }

        public SetRooftopSolarSubsidyCommand(int shareBp, long yearlyCapCents)
        {
            ShareBp = shareBp;
            YearlyCapCents = yearlyCapCents;
        }

        public void Apply(EntityManager entityManager, ulong tick)
        {
            if (ShareBp < 0 || ShareBp > 10_000 || YearlyCapCents < 0)
            {
                Reason = Translations.Mark("The subsidy runs from 0 to 100 % of the cost, with a cap of 0 (none) or more.");
                return;
            }

            RooftopSolarSubsidy s = RooftopSolarOps.Subsidy(entityManager);
            s.ShareBp = ShareBp;
            s.YearlyCapCents = YearlyCapCents;
            RooftopSolarOps.SetSubsidy(entityManager, s);
        }
    }
}
