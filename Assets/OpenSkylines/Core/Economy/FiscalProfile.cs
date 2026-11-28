using System;
using System.Collections.Generic;

namespace OpenSkylines.Core.Economy
{
    /// <summary>
    /// The money matters a ruleset leaves to the economy, for one ruleset:
    /// fees, transfers, grants, bank terms, minimum wage, starting money and
    /// the state's effective income tax. Loaded from the <c>fiscal</c> files of
    /// packages (see <c>core.economy/economy/fiscal.lua</c>).
    /// </summary>
    public sealed class FiscalProfile
    {
        public const string AnyRuleset = "*";

        /// <summary>Full id of the ruleset it is for, or "*" for any.</summary>
        public string Ruleset { get; internal set; } = AnyRuleset;

        public List<FeeRule> Fees { get; } = new List<FeeRule>();
        public List<TransferRule> Transfers { get; } = new List<TransferRule>();
        public List<GrantRule> Grants { get; } = new List<GrantRule>();
        public DebtRule Bank { get; internal set; } = new DebtRule { BaseInterestBp = 300, RiskPremiumBp = 400, MaxYears = 30, OverdraftInterestBp = 1_200 };
        public long MinimumWageMonthCents { get; internal set; }
        public long StartingCashCents { get; internal set; } = 5_000_000_00;
        public int StateIncomeTaxBp { get; internal set; }

        /// <summary>The state's help after a calamity (issue #360, the profile's <c>recovery</c> table).</summary>
        public Disasters.RecoveryRule Recovery { get; internal set; } = Disasters.RecoveryRule.Default;

        /// <summary>The profile for a ruleset: the last one naming it, else the last "*", else plain defaults.</summary>
        public static FiscalProfile For(IReadOnlyList<FiscalProfile> profiles, string rulesetFullId)
        {
            FiscalProfile any = null;
            for (int i = profiles.Count - 1; i >= 0; i--)
            {
                if (string.Equals(profiles[i].Ruleset, rulesetFullId, StringComparison.Ordinal)) return profiles[i];
                if (any == null && profiles[i].Ruleset == AnyRuleset) any = profiles[i];
            }

            return any ?? new FiscalProfile();
        }
    }
}
