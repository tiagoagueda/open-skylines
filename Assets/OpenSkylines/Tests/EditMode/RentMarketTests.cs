using System.IO;
using NUnit.Framework;
using OpenSkylines.Core.Economy;

namespace OpenSkylines.Tests
{
    /// <summary>Rents and prices from demand, land value and quality (Core.Economy.RentMarket, issue #273), Unity-free.</summary>
    public class RentMarketTests
    {
        [Test]
        public void StartsAtBaseRents()
        {
            var m = new RentMarket();
            for (int s = 0; s < RentMarket.SegmentCount; s++)
            {
                Assert.AreEqual(RentMarket.Neutral, m.IndexPermille(s));
                Assert.AreEqual(-1, m.VacancyPermille(s));
            }

            Assert.AreEqual(110_000, m.Rent(RentMarket.Housing, 110_000, 1000, 1000));
        }

        [Test]
        public void ScarcityRaisesRentsAndGlutLowersThem()
        {
            var m = new RentMarket();
            Assert.AreEqual(RentMarket.MaxStepPermille, m.Step(RentMarket.Housing, 1000, 0));
            Assert.AreEqual(1020, m.IndexPermille(RentMarket.Housing));
            Assert.AreEqual(0, m.VacancyPermille(RentMarket.Housing));

            Assert.AreEqual(-RentMarket.MaxStepPermille, m.Step(RentMarket.Offices, 10_000, 5_000));
            Assert.AreEqual(980, m.IndexPermille(RentMarket.Offices));
            Assert.AreEqual(500, m.VacancyPermille(RentMarket.Offices));
        }

        [Test]
        public void RentsAreStickyNearTheNaturalVacancy()
        {
            var m = new RentMarket();
            int natural = RentMarket.NaturalVacancyPermille[RentMarket.Housing];
            Assert.AreEqual(0, m.Step(RentMarket.Housing, 1000, natural + RentMarket.DeadBandPermille));
            Assert.AreEqual(0, m.Step(RentMarket.Housing, 1000, natural - RentMarket.DeadBandPermille));
            Assert.AreEqual(RentMarket.Neutral, m.IndexPermille(RentMarket.Housing));

            // A little outside the band, a small step: half the gap.
            Assert.AreEqual(-8, RentMarket.StepPermille(natural + 16, natural));
            Assert.AreEqual(8, RentMarket.StepPermille(natural - 16, natural));
        }

        [Test]
        public void NothingToLetLeavesTheIndex()
        {
            var m = new RentMarket();
            m.Step(RentMarket.Shops, 100, 0);
            int before = m.IndexPermille(RentMarket.Shops);
            Assert.AreEqual(0, m.Step(RentMarket.Shops, 0, 0));
            Assert.AreEqual(before, m.IndexPermille(RentMarket.Shops));
            Assert.AreEqual(-1, m.VacancyPermille(RentMarket.Shops));
        }

        [Test]
        public void IndexStaysWithinBounds()
        {
            var m = new RentMarket();
            for (int month = 0; month < 600; month++) m.Step(RentMarket.Housing, 100, 0);
            Assert.AreEqual(RentMarket.MaxIndex, m.IndexPermille(RentMarket.Housing));
            for (int month = 0; month < 600; month++) m.Step(RentMarket.Housing, 100, 100);
            Assert.AreEqual(RentMarket.MinIndex, m.IndexPermille(RentMarket.Housing));
        }

        [Test]
        public void RentFollowsLandValueQualityAndDemand()
        {
            var m = new RentMarket();
            long ordinary = m.Rent(RentMarket.Housing, 100_000, 1000, 1000);
            Assert.Greater(m.Rent(RentMarket.Housing, 100_000, 1500, 1000), ordinary);
            Assert.Less(m.Rent(RentMarket.Housing, 100_000, 1000, RentMarket.QualityPermille(30)), ordinary);
            m.SetIndex(RentMarket.Housing, 1200);
            Assert.AreEqual(120_000, m.Rent(RentMarket.Housing, 100_000, 1000, 1000));
            // Other segments keep their own index.
            Assert.AreEqual(100_000, m.Rent(RentMarket.Shops, 100_000, 1000, 1000));
        }

        [Test]
        public void QualityFromNewToDerelict()
        {
            Assert.AreEqual(1000, RentMarket.QualityPermille(70));
            Assert.AreEqual(800, RentMarket.QualityPermille(30));
            Assert.AreEqual(1000, RentMarket.QualityPermille(90));
            Assert.AreEqual(700, RentMarket.QualityPermille(0));
        }

        [Test]
        public void PricesAreMonthsOfRent()
        {
            Assert.AreEqual(100_000L * RentMarket.PriceMonths[RentMarket.Housing], RentMarket.Price(RentMarket.Housing, 100_000));
            // Premises prices give the old assessed values per m² (FirmSites): shops 1 200 a month, 150 000 a m².
            Assert.AreEqual(150_000, RentMarket.Price(RentMarket.Shops, 1_200));
            Assert.AreEqual(150_000, RentMarket.Price(RentMarket.Offices, 1_000));
            Assert.AreEqual(60_000, RentMarket.Price(RentMarket.Industry, 400));
            Assert.AreEqual(20_000, RentMarket.Price(RentMarket.Farming, 100));
        }

        [Test]
        public void SameStepsGiveTheSameIndices()
        {
            var a = new RentMarket();
            var b = new RentMarket();
            long[] vacant = { 3, 90, 7, 0, 40, 55, 12 };
            foreach (long v in vacant)
            {
                a.Step(RentMarket.Housing, 100, v);
                b.Step(RentMarket.Housing, 100, v);
            }

            Assert.AreEqual(a.IndexPermille(RentMarket.Housing), b.IndexPermille(RentMarket.Housing));
        }

        [Test]
        public void SavesAndReadsBack()
        {
            var m = new RentMarket();
            m.Step(RentMarket.Housing, 100, 0);
            m.Step(RentMarket.Industry, 1000, 900);
            var stream = new MemoryStream();
            using (var w = new BinaryWriter(stream, System.Text.Encoding.UTF8, true)) m.Write(w);
            stream.Position = 0;
            var back = new RentMarket();
            uint revision = back.Revision;
            using (var r = new BinaryReader(stream)) back.Read(r);
            Assert.AreNotEqual(revision, back.Revision);
            for (int s = 0; s < RentMarket.SegmentCount; s++)
            {
                Assert.AreEqual(m.IndexPermille(s), back.IndexPermille(s));
                Assert.AreEqual(m.VacancyPermille(s), back.VacancyPermille(s));
            }
        }
    }
}
