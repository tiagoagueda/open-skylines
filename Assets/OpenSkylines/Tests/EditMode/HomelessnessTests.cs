using NUnit.Framework;
using OpenSkylines.Core.People;

namespace OpenSkylines.Tests
{
    /// <summary>Homelessness as a lasting state (issue #268, <see cref="Homelessness"/>).</summary>
    public class HomelessnessTests
    {
        [Test]
        public void StateFollowsHomeAndShelter()
        {
            Assert.That(Homelessness.Of(false, false), Is.EqualTo(Homelessness.State.Housed));
            Assert.That(Homelessness.Of(false, true), Is.EqualTo(Homelessness.State.Housed), "a shelter bed means nothing with a home");
            Assert.That(Homelessness.Of(true, false), Is.EqualTo(Homelessness.State.RoughSleeping));
            Assert.That(Homelessness.Of(true, true), Is.EqualTo(Homelessness.State.Sheltered));
        }

        [Test]
        public void HomelessHouseholdsMostlyStay()
        {
            int rough = Homelessness.LeaveChancePer10000(Homelessness.State.RoughSleeping, 1, false);
            int sheltered = Homelessness.LeaveChancePer10000(Homelessness.State.Sheltered, 1, false);
            int longTerm = Homelessness.LeaveChancePer10000(Homelessness.State.RoughSleeping, Homelessness.LongTermMonths, false);
            Assert.That(rough, Is.LessThan(2500), "fewer leave than before #268, when a quarter left every month");
            Assert.That(sheltered, Is.LessThan(rough), "a shelter keeps households in the city");
            Assert.That(longTerm, Is.LessThan(rough), "the long-term homeless rarely leave");
            Assert.That(longTerm, Is.GreaterThan(0));
            Assert.That(Homelessness.LeaveChancePer10000(Homelessness.State.RoughSleeping, 1, true), Is.Zero, "nobody leaves on notice");
            Assert.That(Homelessness.LeaveChancePer10000(Homelessness.State.Housed, 0, false), Is.Zero);
        }

        [Test]
        public void SheltersSoftenTheEffects()
        {
            Assert.That(Homelessness.Satisfaction(Homelessness.State.Sheltered), Is.GreaterThan(Homelessness.Satisfaction(Homelessness.State.RoughSleeping)));
            Assert.That(Homelessness.HealthPenalty(Homelessness.State.RoughSleeping), Is.GreaterThan(Homelessness.HealthPenalty(Homelessness.State.Sheltered)));
            Assert.That(Homelessness.HealthPenalty(Homelessness.State.Sheltered), Is.GreaterThan(0));
            Assert.That(Homelessness.HealthPenalty(Homelessness.State.Housed), Is.Zero);
            Assert.That(Homelessness.ExtraJobLossPer10000(Homelessness.State.RoughSleeping), Is.GreaterThan(0));
            Assert.That(Homelessness.ExtraJobLossPer10000(Homelessness.State.Sheltered), Is.Zero);
            Assert.That(Homelessness.ExtraJobLossPer10000(Homelessness.State.Housed), Is.Zero);
        }

        [Test]
        public void MonthsCountUpAndStop()
        {
            Assert.That(Homelessness.NextMonth(0), Is.EqualTo(1));
            Assert.That(Homelessness.NextMonth(254), Is.EqualTo(255));
            Assert.That(Homelessness.NextMonth(255), Is.EqualTo(255));
        }

        [Test]
        public void BedsGoToWholeHouseholdsInTurn()
        {
            int beds = 5;
            Assert.That(Homelessness.TryShelter(3, ref beds), Is.True);
            Assert.That(beds, Is.EqualTo(2));
            Assert.That(Homelessness.TryShelter(3, ref beds), Is.False, "a household is never split");
            Assert.That(beds, Is.EqualTo(2));
            Assert.That(Homelessness.TryShelter(2, ref beds), Is.True, "a smaller one after it still fits");
            Assert.That(beds, Is.Zero);
            Assert.That(Homelessness.TryShelter(1, ref beds), Is.False);
            Assert.That(Homelessness.TryShelter(0, ref beds), Is.False, "an empty household takes nothing");
        }
    }
}
