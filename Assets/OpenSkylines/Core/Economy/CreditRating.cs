using System;

namespace OpenSkylines.Core.Economy
{
    /// <summary>The municipality's credit grade (issue #747), best first.</summary>
    public enum CreditGrade : byte
    {
        Aaa,
        Aa,
        A,
        Bbb,
        Bb,
        B,
        Ccc,
    }

    /// <summary>A rating and what it is made of: points against the city, 1000 being debt at the legal limit and nothing else.</summary>
    public struct CreditAssessment
    {
        public CreditGrade Grade;

        /// <summary>The points together, at least 0.</summary>
        public int Points;

        /// <summary>For the debt against its legal limit, growing with the square of the share used.</summary>
        public int DebtPoints;

        /// <summary>For an overdraft, deeper ones more; below 0 for a reserve in the bank.</summary>
        public int BalancePoints;

        /// <summary>For running spending above running revenue over the last year of closed months.</summary>
        public int DeficitPoints;

        /// <summary>The debt as a share of the legal limit, thousandths.</summary>
        public int DebtSharePermille;

        /// <summary>Whether insolvency or the state's recovery programme holds the grade down, whatever the points.</summary>
        public bool HeldDown;
    }

    /// <summary>
    /// The municipality's credit rating (issue #747, docs/ECONOMY.md "Credit
    /// rating"): worked out from its debt against the legal limit, its balance
    /// and its running result, and what a bank adds to its base rate for it.
    /// Whole numbers from saved budget state only, so deterministic, and
    /// nothing of its own to save. Loans already running keep their rate.
    /// </summary>
    public static class CreditRating
    {
        /// <summary>A balance of this many months of the operating budget is a reserve that helps the rating.</summary>
        public const int ReserveMonths = 3;

        public const int ReservePoints = 100;

        /// <summary>An overdraft counts this much, plus up to <see cref="DeepOverdraftPoints"/> as it nears a year's revenue.</summary>
        public const int OverdraftPoints = 400, DeepOverdraftPoints = 400;

        public const int MaxDeficitPoints = 300;

        /// <summary>Closed months needed before the running result counts (a new town builds before it earns).</summary>
        public const int MonthsBeforeDeficitCounts = 3;

        /// <summary>The most points of each grade but the last.</summary>
        static readonly int[] s_UpTo = { 50, 150, 300, 500, 700, 950 };

        /// <summary>Each grade's share of the bank's risk premium, thousandths.</summary>
        static readonly int[] s_PremiumPermille = { 0, 80, 200, 350, 600, 900, 1500 };

        static readonly string[] s_Letters = { "AAA", "AA", "A", "BBB", "BB", "B", "CCC" };

        /// <summary>The grade as rating agencies write it, the same in every language.</summary>
        public static string Letters(CreditGrade grade) => s_Letters[(int)grade];

        public static CreditGrade GradeFor(int points)
        {
            for (int i = 0; i < s_UpTo.Length; i++)
            {
                if (points <= s_UpTo[i]) return (CreditGrade)i;
            }

            return CreditGrade.Ccc;
        }

        /// <summary>What a bank adds to its base rate for the grade, of the rules' <see cref="DebtRule.RiskPremiumBp"/>.</summary>
        public static int PremiumBp(CreditGrade grade, int riskPremiumBp) =>
            (int)EconomyMath.MulDiv(riskPremiumBp, s_PremiumPermille[(int)grade], 1000);

        /// <summary>
        /// Rates a municipality owing <paramref name="debtCents"/>.
        /// <paramref name="overdraftCents"/> is how far below zero the balance
        /// is (0 when it is not); <paramref name="runningRevenueCents"/> and
        /// <paramref name="runningSpendingCents"/> are the sums over
        /// <paramref name="months"/> closed months, without borrowing,
        /// repayments and building.
        /// </summary>
        public static CreditAssessment Assess(long debtCents, long limitCents, long balanceCents, long overdraftCents, long monthlyBudgetCents,
            long runningRevenueCents, long runningSpendingCents, int months, bool insolvent, bool underOversight)
        {
            var a = new CreditAssessment();
            // Twice the limit is as bad as debt gets.
            long shareBp = debtCents <= 0 ? 0 : Math.Min(20_000, EconomyMath.MulDiv(debtCents, EconomyMath.BasisPoints, Math.Max(1, limitCents)));
            a.DebtSharePermille = (int)(shareBp / 10);
            a.DebtPoints = (int)(shareBp * shareBp / EconomyMath.BasisPoints / 10);

            if (overdraftCents > 0)
            {
                long year = monthlyBudgetCents * 12;
                long depth = year <= 0 ? 0 : Math.Min(1000, EconomyMath.MulDiv(overdraftCents, 1000, year));
                a.BalancePoints = OverdraftPoints + (int)(depth * DeepOverdraftPoints / 1000);
            }
            else if (monthlyBudgetCents > 0 && balanceCents >= monthlyBudgetCents * ReserveMonths)
            {
                a.BalancePoints = -ReservePoints;
            }

            long deficit = runningSpendingCents - runningRevenueCents;
            if (months >= MonthsBeforeDeficitCounts && deficit > 0)
            {
                // A tenth of the revenue short is 100 points.
                a.DeficitPoints = runningRevenueCents <= 0
                    ? MaxDeficitPoints
                    : (int)Math.Min(MaxDeficitPoints, EconomyMath.MulDiv(deficit, 1000, runningRevenueCents));
            }

            a.Points = Math.Max(0, a.DebtPoints + a.BalancePoints + a.DeficitPoints);
            a.Grade = GradeFor(a.Points);
            CreditGrade floor = underOversight ? CreditGrade.Ccc : insolvent ? CreditGrade.B : CreditGrade.Aaa;
            if (a.Grade < floor)
            {
                a.Grade = floor;
                a.HeldDown = true;
            }

            return a;
        }
    }

    public sealed partial class MunicipalBudget
    {
        /// <summary>The rating now.</summary>
        public CreditAssessment Rating => RatingWithDebt(DebtCents);

        /// <summary>The rating the municipality would have owing <paramref name="debtCents"/>, the rest as it is now.</summary>
        public CreditAssessment RatingWithDebt(long debtCents)
        {
            long revenue = 0, spending = 0;
            int months = 0;
            for (int i = m_History.Count - 1; i >= 0 && months < 12; i--, months++)
            {
                BudgetMonth m = m_History[i];
                foreach (System.Collections.Generic.KeyValuePair<string, long> line in m.Income)
                {
                    // Money that comes or goes once (borrowing, grants, building) is not the running result, as in the forecast.
                    if (!IsOneOff(line.Key)) revenue += line.Value;
                }

                foreach (System.Collections.Generic.KeyValuePair<string, long> line in m.Expenses)
                {
                    if (!IsOneOff(line.Key) && !line.Key.StartsWith("principal:", StringComparison.Ordinal)) spending += line.Value;
                }
            }

            return CreditRating.Assess(debtCents, DebtLimitCents, BalanceCents, Overdrawn ? -BalanceCents : 0, OperatingBudgetCents,
                revenue, spending, months, Insolvent, UnderOversight);
        }

    }
}
