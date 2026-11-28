using System;
using OpenSkylines.Core.Calendar;

namespace OpenSkylines.Core.Utilities
{
    /// <summary>
    /// The terms a ruleset offers a concessionaire taking over a municipal
    /// utility layer (issue #243), from its <c>concessions</c> table (see
    /// docs/RULESETS.md). A contract signed under them keeps them for its
    /// whole term, whatever the ruleset says later.
    /// </summary>
    public sealed class ConcessionTerms
    {
        /// <summary>How long a contract runs, years.</summary>
        public int TermYears = 25;

        /// <summary>Rent: the share of what the concessionaire bills its customers that it pays the municipality each month, basis points.</summary>
        public int RentBp = 500;

        /// <summary>Service standard: the least share of its connected customers it must keep served at the month's end, basis points.</summary>
        public int ServiceTargetBp = 9_500;

        /// <summary>Penalty for a month below the standard: a share of that month's billing, basis points.</summary>
        public int PenaltyBp = 1_000;

        /// <summary>
        /// What the municipality pays to take the layer back before the term
        /// ends: this share of the last month's billing for each month left,
        /// basis points (the operator's lost margin).
        /// </summary>
        public int CompensationBp = 1_000;

        /// <summary>Months in a row below the standard after which the concessionaire is in default: the city may end the contract without compensation, and it is not renewed. 0: never.</summary>
        public int DefaultMonths = 6;

        /// <summary>At the end of the term the contract is renewed for another on the same terms (unless in default); otherwise the layer returns to the municipality.</summary>
        public bool Renew = true;

        public ConcessionTerms Clone() => (ConcessionTerms)MemberwiseClone();
    }

    /// <summary>One concession contract in force: which layer, its term and terms, and how it has gone. Saved.</summary>
    public struct ConcessionContract
    {
        public UtilityLayer Layer;

        /// <summary>Month the contract was signed (or last renewed), as <see cref="GameCalendar.MonthNumber"/>.</summary>
        public long SignedMonth;

        /// <summary>First month after the term (<see cref="GameCalendar.MonthNumber"/>): the contract ends when this month begins.</summary>
        public long EndsMonth;

        /// <summary>The month to settle next: rent and the service standard are settled when it is over.</summary>
        public long NextMonth;

        public int TermYears, RentBp, ServiceTargetBp, PenaltyBp, CompensationBp, DefaultMonths;
        public bool Renew;

        /// <summary>Times renewed.</summary>
        public int Renewals;

        /// <summary>Months in a row it was below the service standard.</summary>
        public int BreachMonths;

        /// <summary>What it billed its customers in the last month settled, cents.</summary>
        public long LastBillingCents;

        /// <summary>Its customers served at the last month settled, basis points.</summary>
        public int LastServedBp;

        /// <summary>Rent and penalties paid to the municipality since signed, cents.</summary>
        public long RentPaidCents, PenaltiesPaidCents;

        /// <summary>Below the standard long enough that the city may end it without compensation.</summary>
        public readonly bool InDefault => DefaultMonths > 0 && BreachMonths >= DefaultMonths;
    }

    /// <summary>What settling a month of a contract gave.</summary>
    public struct ConcessionMonth
    {
        public long BillingCents;
        public long RentCents;
        public long PenaltyCents;

        /// <summary>It missed the service standard this month.</summary>
        public bool Breach;

        /// <summary>The term ended this month and the contract was renewed.</summary>
        public bool Renewed;

        /// <summary>The term ended this month and the layer goes back to the municipality.</summary>
        public bool Expired;
    }

    /// <summary>
    /// Concession contracts (issue #243): signing under a ruleset's terms,
    /// settling a month (rent, the service standard and its penalty),
    /// renewal or return at the end of the term, and the compensation for
    /// taking a layer back early. Integer arithmetic only, so every machine
    /// books the same.
    /// </summary>
    public static class UtilityConcessions
    {
        const int BasisPoints = 10_000;

        /// <summary>A contract for a layer, signed in the month of <paramref name="nowMs"/>. <paramref name="rentBp"/> overrides the terms' rent when 0 or more.</summary>
        public static ConcessionContract Sign(UtilityLayer layer, ConcessionTerms terms, long nowMs, int rentBp = -1)
        {
            terms ??= new ConcessionTerms();
            long month = GameCalendar.MonthNumber(nowMs);
            int years = Math.Max(1, terms.TermYears);
            return new ConcessionContract
            {
                Layer = layer,
                SignedMonth = month,
                EndsMonth = month + years * 12L,
                NextMonth = month,
                TermYears = years,
                RentBp = Clamp(rentBp >= 0 ? rentBp : terms.RentBp),
                ServiceTargetBp = Clamp(terms.ServiceTargetBp),
                PenaltyBp = Clamp(terms.PenaltyBp),
                CompensationBp = Clamp(terms.CompensationBp),
                DefaultMonths = Math.Max(0, terms.DefaultMonths),
                Renew = terms.Renew,
                LastServedBp = BasisPoints,
            };
        }

        static int Clamp(int bp) => Math.Max(0, Math.Min(BasisPoints, bp));

        /// <summary>Whole months left of the term at <paramref name="nowMs"/>, the current one included.</summary>
        public static long MonthsLeft(in ConcessionContract c, long nowMs) => Math.Max(0, c.EndsMonth - GameCalendar.MonthNumber(nowMs));

        /// <summary>What the municipality owes to end the contract at <paramref name="nowMs"/>: nothing when the concessionaire is in default.</summary>
        public static long Compensation(in ConcessionContract c, long nowMs) =>
            c.InDefault ? 0 : MonthsLeft(c, nowMs) * Share(c.LastBillingCents, c.CompensationBp);

        /// <summary>Whether the month of <paramref name="nowMs"/> is past the next one to settle.</summary>
        public static bool Due(in ConcessionContract c, long nowMs) => GameCalendar.MonthNumber(nowMs) > c.NextMonth;

        /// <summary>
        /// Settles the month that ended (or the months, when the clock jumped):
        /// rent on <paramref name="billingCents"/>, what the concessionaire
        /// billed in it; the service standard against <paramref name="servedBp"/>
        /// of its customers served; then the end of the term. Call when
        /// <see cref="Due"/>.
        /// </summary>
        public static ConcessionMonth Settle(ref ConcessionContract c, long billingCents, int servedBp, long nowMs)
        {
            var m = new ConcessionMonth { BillingCents = Math.Max(0, billingCents) };
            m.RentCents = Share(m.BillingCents, c.RentBp);
            m.Breach = servedBp < c.ServiceTargetBp;
            m.PenaltyCents = m.Breach ? Share(m.BillingCents, c.PenaltyBp) : 0;
            c.BreachMonths = m.Breach ? c.BreachMonths + 1 : 0;
            c.LastBillingCents = m.BillingCents;
            c.LastServedBp = servedBp;
            c.RentPaidCents += m.RentCents;
            c.PenaltiesPaidCents += m.PenaltyCents;
            c.NextMonth = Math.Max(c.NextMonth + 1, GameCalendar.MonthNumber(nowMs));

            if (c.NextMonth >= c.EndsMonth)
            {
                if (c.Renew && !c.InDefault)
                {
                    c.SignedMonth = c.EndsMonth;
                    c.EndsMonth += c.TermYears * 12L;
                    c.Renewals++;
                    m.Renewed = true;
                }
                else
                {
                    m.Expired = true;
                }
            }

            return m;
        }

        /// <summary>Share of customers served, basis points; all of them when it has none.</summary>
        public static int ServedBp(long served, long customers) =>
            customers <= 0 ? BasisPoints : (int)Math.Max(0, Math.Min(BasisPoints, served * BasisPoints / customers));

        static long Share(long cents, int bp) => cents <= 0 || bp <= 0 ? 0 : cents * bp / BasisPoints;
    }
}
