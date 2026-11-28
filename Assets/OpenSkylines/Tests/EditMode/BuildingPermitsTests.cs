using System;
using NUnit.Framework;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Zoning;

namespace OpenSkylines.Tests
{
    /// <summary>The building permit a private site waits for before work starts (issue #323).</summary>
    public class BuildingPermitsTests
    {
        /// <summary>Portugal's RJUE: 120, 150 or 200 days by floor area; 8 € a m², at least 150 €.</summary>
        static BuildingPermitRules Rjue() => new BuildingPermitRules(new[]
        {
            new PermitTier(300, 120), new PermitTier(2_200, 150), new PermitTier(int.MaxValue, 200),
        }, 8_0000, 150_00);

        [Test]
        public void TheWaitGoesByFloorAreaInBands()
        {
            BuildingPermitRules rules = Rjue();
            Assert.That(rules.Days(150), Is.EqualTo(120), "a house");
            Assert.That(rules.Days(300), Is.EqualTo(120), "up to the band's limit itself");
            Assert.That(rules.Days(301), Is.EqualTo(150));
            Assert.That(rules.Days(2_000), Is.EqualTo(150), "a six-storey block");
            Assert.That(rules.Days(20_000), Is.EqualTo(200), "a tower");
            Assert.That(rules.Days(-5), Is.EqualTo(120), "no floor area counts as none");
        }

        [Test]
        public void TheFeeIsPerSquareMetreWithAMinimum()
        {
            BuildingPermitRules rules = Rjue();
            Assert.That(rules.FeeCents(1_000), Is.EqualTo(8_000_00L), "1 000 m² at 8 €");
            Assert.That(rules.FeeCents(10), Is.EqualTo(150_00L), "never below the minimum");
            Assert.That(BuildingPermitRules.Flat(30, 2_5000).FeeCents(3), Is.EqualTo(7_50L), "2.50 € a m², in hundredths of a cent");
        }

        [Test]
        public void TheSiteStartsWhenThePermitComes()
        {
            BuildingPermitRules rules = Rjue();
            long applied = GameCalendar.ToMilliseconds(2026, 3, 1);
            long start = rules.StartMs(applied, 150);
            Assert.That(start - applied, Is.EqualTo(120 * GameCalendar.MsPerDay));
            Assert.That(BuildingPermitRules.AwaitingPermit(start, applied), Is.True);
            Assert.That(BuildingPermitRules.AwaitingPermit(start, start - 1), Is.True);
            Assert.That(BuildingPermitRules.AwaitingPermit(start, start), Is.False, "work starts on the permit's day");
            Assert.That(rules.StartMs(applied, 150, instant: true), Is.EqualTo(applied), "the instant-construction cheat skips the wait");
        }

        [Test]
        public void WithoutTheTableThereIsNoPermitStep()
        {
            BuildingPermitRules none = BuildingPermitRules.None;
            Assert.That(none.Required, Is.False);
            Assert.That(none.Days(5_000), Is.EqualTo(0));
            Assert.That(none.FeeCents(5_000), Is.EqualTo(0));
            long now = GameCalendar.ToMilliseconds(2026, 3, 1);
            Assert.That(none.StartMs(now, 5_000), Is.EqualTo(now), "sites start at once, as before permits");
        }

        [Test]
        public void BandsMustRiseAndEndOpen()
        {
            Assert.Throws<ArgumentException>(() => new BuildingPermitRules(new[] { new PermitTier(500, 30), new PermitTier(300, 60), new PermitTier(int.MaxValue, 90) }, 0, 0));
            Assert.Throws<ArgumentException>(() => new BuildingPermitRules(new[] { new PermitTier(500, 30) }, 0, 0));
            Assert.Throws<ArgumentException>(() => new BuildingPermitRules(new[] { new PermitTier(int.MaxValue, 30), new PermitTier(int.MaxValue, 60) }, 0, 0));
            Assert.Throws<ArgumentException>(() => BuildingPermitRules.Flat(-1));
        }
    }
}
