using NUnit.Framework;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Utilities;

namespace OpenSkylines.Tests
{
    /// <summary>Concession contracts (issue #243): rent, the service standard, renewal and buying one out.</summary>
    public class UtilityConcessionsTests
    {
        static readonly long Signed = GameCalendar.ToMilliseconds(2026, 3, 10, 12);

        static long MonthsAfter(int months)
        {
            CalendarDate d = GameCalendar.ToDate(Signed);
            int m = d.Month - 1 + months;
            return GameCalendar.ToMilliseconds(d.Year + m / 12, m % 12 + 1, 1, 6);
        }

        [Test]
        public void AContractKeepsTheTermsItWasSignedUnder()
        {
            var terms = new ConcessionTerms { TermYears = 20, RentBp = 700, ServiceTargetBp = 9_000 };
            ConcessionContract c = UtilityConcessions.Sign(UtilityLayer.WaterDistribution, terms, Signed);
            terms.RentBp = 0;
            Assert.That(c.RentBp, Is.EqualTo(700));
            Assert.That(c.ServiceTargetBp, Is.EqualTo(9_000));
            Assert.That(c.EndsMonth - c.SignedMonth, Is.EqualTo(20 * 12));
            Assert.That(UtilityConcessions.MonthsLeft(c, Signed), Is.EqualTo(240));

            ConcessionContract own = UtilityConcessions.Sign(UtilityLayer.WaterDistribution, terms, Signed, rentBp: 250);
            Assert.That(own.RentBp, Is.EqualTo(250), "a layer's own rent wins over the ruleset's");
        }

        [Test]
        public void TheRentIsAShareOfTheMonthsBilling()
        {
            ConcessionContract c = UtilityConcessions.Sign(UtilityLayer.PowerLowVoltage, new ConcessionTerms { RentBp = 500 }, Signed);
            Assert.That(UtilityConcessions.Due(c, Signed), Is.False, "nothing to settle in the month it was signed");
            Assert.That(UtilityConcessions.Due(c, MonthsAfter(1)), Is.True);

            ConcessionMonth m = UtilityConcessions.Settle(ref c, 1_000_000_00, 10_000, MonthsAfter(1));
            Assert.That(m.RentCents, Is.EqualTo(50_000_00));
            Assert.That(m.PenaltyCents, Is.Zero);
            Assert.That(m.Breach, Is.False);
            Assert.That(c.RentPaidCents, Is.EqualTo(50_000_00));
            Assert.That(UtilityConcessions.Due(c, MonthsAfter(1)), Is.False, "a month is settled once");
            Assert.That(UtilityConcessions.Due(c, MonthsAfter(2)), Is.True);
        }

        [Test]
        public void AMonthBelowTheStandardIsPenalisedAndLongBreachesAreDefault()
        {
            var terms = new ConcessionTerms { RentBp = 0, ServiceTargetBp = 9_500, PenaltyBp = 1_000, DefaultMonths = 3, CompensationBp = 1_000 };
            ConcessionContract c = UtilityConcessions.Sign(UtilityLayer.WaterDistribution, terms, Signed);

            ConcessionMonth m = UtilityConcessions.Settle(ref c, 200_000_00, UtilityConcessions.ServedBp(90, 100), MonthsAfter(1));
            Assert.That(m.Breach, Is.True);
            Assert.That(m.PenaltyCents, Is.EqualTo(20_000_00));
            Assert.That(m.RentCents, Is.Zero);
            Assert.That(UtilityConcessions.Compensation(c, MonthsAfter(1)), Is.GreaterThan(0), "one bad month is not default");

            UtilityConcessions.Settle(ref c, 200_000_00, 9_000, MonthsAfter(2));
            UtilityConcessions.Settle(ref c, 200_000_00, 9_000, MonthsAfter(3));
            Assert.That(c.InDefault, Is.True);
            Assert.That(UtilityConcessions.Compensation(c, MonthsAfter(3)), Is.Zero, "the city ends a contract in default for nothing");

            UtilityConcessions.Settle(ref c, 200_000_00, 9_900, MonthsAfter(4));
            Assert.That(c.BreachMonths, Is.Zero, "a good month clears the run");
            Assert.That(c.PenaltiesPaidCents, Is.EqualTo(3 * 20_000_00));
        }

        [Test]
        public void BuyingOutPaysTheLostMarginForEveryMonthLeft()
        {
            ConcessionContract c = UtilityConcessions.Sign(UtilityLayer.SewageCollection, new ConcessionTerms { TermYears = 10, CompensationBp = 1_000 }, Signed);
            UtilityConcessions.Settle(ref c, 100_000_00, 10_000, MonthsAfter(1));
            long left = UtilityConcessions.MonthsLeft(c, MonthsAfter(1));
            Assert.That(left, Is.EqualTo(119));
            Assert.That(UtilityConcessions.Compensation(c, MonthsAfter(1)), Is.EqualTo(left * 10_000_00));
            Assert.That(UtilityConcessions.Compensation(c, MonthsAfter(200)), Is.Zero, "nothing once the term is over");
        }

        [Test]
        public void AtTheEndOfTheTermItIsRenewedOrReturns()
        {
            ConcessionContract renewing = UtilityConcessions.Sign(UtilityLayer.PowerLowVoltage, new ConcessionTerms { TermYears = 1, Renew = true }, Signed);
            ConcessionContract returning = UtilityConcessions.Sign(UtilityLayer.PowerLowVoltage, new ConcessionTerms { TermYears = 1, Renew = false }, Signed);
            ConcessionMonth last = default, lastBack = default;
            for (int month = 1; month <= 12; month++)
            {
                last = UtilityConcessions.Settle(ref renewing, 1_000_00, 10_000, MonthsAfter(month));
                lastBack = UtilityConcessions.Settle(ref returning, 1_000_00, 10_000, MonthsAfter(month));
                if (month < 12)
                {
                    Assert.That(last.Renewed || last.Expired || lastBack.Expired, Is.False, $"month {month} is within the term");
                }
            }

            Assert.That(last.Renewed, Is.True);
            Assert.That(renewing.Renewals, Is.EqualTo(1));
            Assert.That(renewing.EndsMonth - renewing.SignedMonth, Is.EqualTo(12));
            Assert.That(lastBack.Expired, Is.True);

            ConcessionContract failing = UtilityConcessions.Sign(UtilityLayer.PowerLowVoltage, new ConcessionTerms { TermYears = 1, Renew = true, DefaultMonths = 2 }, Signed);
            ConcessionMonth end = default;
            for (int month = 1; month <= 12; month++) end = UtilityConcessions.Settle(ref failing, 1_000_00, 0, MonthsAfter(month));
            Assert.That(end.Expired, Is.True, "a concessionaire in default is not renewed");
        }

        [Test]
        public void ServedSharesAndRulesetRents()
        {
            Assert.That(UtilityConcessions.ServedBp(0, 0), Is.EqualTo(10_000), "no customers, nobody let down");
            Assert.That(UtilityConcessions.ServedBp(1, 3), Is.EqualTo(3_333));

            UtilityRules rules = UtilityRules.Default();
            rules.Concessions.RentBp = 300;
            Assert.That(rules.ConcessionRentFor(UtilityLayer.WaterDistribution), Is.EqualTo(300));
            rules.Layer(UtilityLayer.WaterDistribution).ConcessionRentBp = 0;
            Assert.That(rules.ConcessionRentFor(UtilityLayer.WaterDistribution), Is.Zero, "a layer may waive the rent");
        }

        [Test]
        public void TheSameMonthsSettleTheSame()
        {
            ConcessionContract a = UtilityConcessions.Sign(UtilityLayer.GasDistribution, new ConcessionTerms(), Signed);
            ConcessionContract b = a;
            for (int month = 1; month <= 30; month++)
            {
                long billing = 12_345_67 * month;
                int served = 9_000 + month * 37 % 1_000;
                UtilityConcessions.Settle(ref a, billing, served, MonthsAfter(month));
                UtilityConcessions.Settle(ref b, billing, served, MonthsAfter(month));
            }

            Assert.That(a.RentPaidCents, Is.EqualTo(b.RentPaidCents));
            Assert.That(a.PenaltiesPaidCents, Is.EqualTo(b.PenaltiesPaidCents));
            Assert.That(a.NextMonth, Is.EqualTo(b.NextMonth));
        }
    }
}
