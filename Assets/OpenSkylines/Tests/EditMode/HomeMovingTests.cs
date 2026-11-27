using NUnit.Framework;
using OpenSkylines.Core.People;

namespace OpenSkylines.Tests
{
    /// <summary>The rules for households moving within the city (issue #266, <see cref="HomeMoving"/>).</summary>
    public class HomeMovingTests
    {
        [Test]
        public void ReasonsComeInOrder()
        {
            // Crowded wins over everything else.
            Assert.That(HomeMoving.Why(1, 3, 100_000, 0, 0, 90, true), Is.EqualTo(HomeMoving.Reason.Crowded));
            // Rent above 40% of income, and no savings to cover it.
            Assert.That(HomeMoving.Why(2, 2, 75_000, 150_000, 0, 10, true), Is.EqualTo(HomeMoving.Reason.RentTooHigh));
            Assert.That(HomeMoving.Why(2, 2, 75_000, 200_000, 0, 60, true), Is.EqualTo(HomeMoving.Reason.FarFromWork));
            Assert.That(HomeMoving.Why(2, 2, 75_000, 200_000, 0, 60, false), Is.EqualTo(HomeMoving.Reason.None), "no work, no commute to shorten");
            Assert.That(HomeMoving.Why(3, 2, 75_000, 200_000, 0, 20, true), Is.EqualTo(HomeMoving.Reason.None));
        }

        [Test]
        public void SavingsPayTheRentToo()
        {
            Assert.That(HomeMoving.AffordableRent(100_000, 0), Is.EqualTo(40_000));
            Assert.That(HomeMoving.AffordableRent(100_000, 1_200_000), Is.EqualTo(100_000));
            Assert.That(HomeMoving.AffordableRent(-5, -100), Is.Zero);
            Assert.That(HomeMoving.RentTooHigh(75_000, 0, 0), Is.True, "any rent without income or savings is too much");
            Assert.That(HomeMoving.RentTooHigh(75_000, 0, 12 * 75_000), Is.False);
            Assert.That(HomeMoving.RentTooHigh(0, 0, 0), Is.False);
        }

        [Test]
        public void OnlyHouseholdsWithAReasonLook()
        {
            Assert.That(HomeMoving.ChancePer10000(HomeMoving.Reason.None), Is.Zero);
            Assert.That(HomeMoving.ChancePer10000(HomeMoving.Reason.Crowded), Is.GreaterThan(HomeMoving.ChancePer10000(HomeMoving.Reason.RentTooHigh)));
            Assert.That(HomeMoving.ChancePer10000(HomeMoving.Reason.RentTooHigh), Is.GreaterThan(HomeMoving.ChancePer10000(HomeMoving.Reason.FarFromWork)));
            Assert.That(HomeMoving.Settled(100, 100 + HomeMoving.SettleDays - 1), Is.False);
            Assert.That(HomeMoving.Settled(100, 100 + HomeMoving.SettleDays), Is.True);
        }

        [Test]
        public void SearchesAskForLessRentOnlyWhenRentIsTheProblem()
        {
            Assert.That(HomeMoving.MaxRentFor(HomeMoving.Reason.RentTooHigh, 75_000, 100_000, 0), Is.EqualTo(74_999));
            Assert.That(HomeMoving.MaxRentFor(HomeMoving.Reason.Crowded, 75_000, 100_000, 0), Is.EqualTo(75_000), "at least the rent it pays now");
            Assert.That(HomeMoving.MaxRentFor(HomeMoving.Reason.Crowded, 30_000, 100_000, 0), Is.EqualTo(40_000));
        }

        [Test]
        public void OnlyABetterHomeIsWorthMoving()
        {
            // Crowded: more bedrooms, even if still short.
            Assert.That(HomeMoving.IsBetter(HomeMoving.Reason.Crowded, 3, 1, 55_000, 0f, 2, 75_000, 0f), Is.True);
            Assert.That(HomeMoving.IsBetter(HomeMoving.Reason.Crowded, 3, 2, 75_000, 0f, 2, 75_000, 0f), Is.False);
            // Rent: cheaper and still enough bedrooms.
            Assert.That(HomeMoving.IsBetter(HomeMoving.Reason.RentTooHigh, 1, 3, 95_000, 0f, 1, 55_000, 0f), Is.True);
            Assert.That(HomeMoving.IsBetter(HomeMoving.Reason.RentTooHigh, 2, 3, 95_000, 0f, 1, 55_000, 0f), Is.False);
            Assert.That(HomeMoving.IsBetter(HomeMoving.Reason.RentTooHigh, 1, 1, 55_000, 0f, 1, 55_000, 0f), Is.False);
            // Commute: clearly nearer work.
            Assert.That(HomeMoving.IsBetter(HomeMoving.Reason.FarFromWork, 2, 2, 75_000, 4000f, 2, 75_000, 1000f), Is.True);
            Assert.That(HomeMoving.IsBetter(HomeMoving.Reason.FarFromWork, 2, 2, 75_000, 4000f, 2, 75_000, 3500f), Is.False);
            Assert.That(HomeMoving.IsBetter(HomeMoving.Reason.FarFromWork, 2, 2, 75_000, 4000f, 1, 55_000, 500f), Is.False, "not into a home too small");
            Assert.That(HomeMoving.IsBetter(HomeMoving.Reason.None, 1, 1, 55_000, 0f, 4, 10_000, 0f), Is.False);
        }
    }
}
