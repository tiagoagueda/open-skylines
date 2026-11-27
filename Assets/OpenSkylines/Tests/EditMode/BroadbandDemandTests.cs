using NUnit.Framework;
using OpenSkylines.Core.Utilities;

namespace OpenSkylines.Tests
{
    /// <summary>Broadband drawing offices and shops: quality, sensitivity by use, and broadband by area.</summary>
    public class BroadbandDemandTests
    {
        const int Housing = 0, Shops = 1, Offices = 2;

        static long[] Only(int use)
        {
            var w = new long[5];
            w[use] = 1000;
            return w;
        }

        [Test]
        public void QualityRisesWithSpeedAgainstWhatIsExpected()
        {
            Assert.That(BroadbandDemand.QualityPermille(0, 100_000), Is.EqualTo(0));
            Assert.That(BroadbandDemand.QualityPermille(50_000, 100_000), Is.EqualTo(500));
            Assert.That(BroadbandDemand.QualityPermille(100_000, 100_000), Is.EqualTo(1000));
            Assert.That(BroadbandDemand.QualityPermille(1_000_000, 100_000), Is.EqualTo(BroadbandDemand.BestQualityPermille));
            Assert.That(BroadbandDemand.QualityPermille(10_000_000, 100_000), Is.EqualTo(BroadbandDemand.BestQualityPermille), "never beyond the best");
            Assert.That(BroadbandDemand.QualityPermille(0, 0), Is.EqualTo(1000), "before the web nobody misses it");
        }

        [Test]
        public void OfficesCareMostShopsLessHomesBarely()
        {
            int office = BroadbandDemand.MixSensitivityPermille(Only(Offices));
            int shop = BroadbandDemand.MixSensitivityPermille(Only(Shops));
            int home = BroadbandDemand.MixSensitivityPermille(Only(Housing));
            Assert.That(office, Is.GreaterThan(shop));
            Assert.That(shop, Is.GreaterThan(home));
            Assert.That(home, Is.LessThanOrEqualTo(100));

            // Without broadband an office loses far more than a shop, and a home almost nothing.
            Assert.That(BroadbandDemand.FactorPermille(office, 0), Is.LessThan(BroadbandDemand.FactorPermille(shop, 0)));
            Assert.That(BroadbandDemand.FactorPermille(home, 0), Is.GreaterThanOrEqualTo(900));
            Assert.That(BroadbandDemand.FactorPermille(office, 1000), Is.EqualTo(1000), "enough is neutral");
            Assert.That(BroadbandDemand.FactorPermille(office, BroadbandDemand.BestQualityPermille), Is.GreaterThan(1000), "fibre draws offices");
            Assert.That(BroadbandDemand.FactorPermille(1000, 0), Is.EqualTo(BroadbandDemand.MinFactorPermille));
        }

        [Test]
        public void MixIsWeighedByShare()
        {
            var half = new long[5];
            half[Shops] = 500;
            half[Offices] = 500;
            int mix = BroadbandDemand.MixSensitivityPermille(half);
            Assert.That(mix, Is.EqualTo((BroadbandDemand.SensitivityPermille[Shops] + BroadbandDemand.SensitivityPermille[Offices]) / 2));
            Assert.That(BroadbandDemand.MixSensitivityPermille(new long[5]), Is.EqualTo(0));
        }

        [Test]
        public void AFirmGoesALittleFurtherForBetterBroadband()
        {
            int office = BroadbandDemand.MixSensitivityPermille(Only(Offices));
            long nearNone = BroadbandDemand.WeighedDistance(100, BroadbandDemand.FactorPermille(office, 0));
            long farFibre = BroadbandDemand.WeighedDistance(1_500, BroadbandDemand.FactorPermille(office, BroadbandDemand.BestQualityPermille));
            Assert.That(farFibre, Is.LessThan(nearNone));
            Assert.That(BroadbandDemand.WeighedDistance(100, 1000), Is.LessThan(BroadbandDemand.WeighedDistance(200, 1000)), "equal broadband: nearest first");
        }

        [Test]
        public void MapAveragesTheBuildingsAroundAPoint()
        {
            var map = new BroadbandMap();
            Assert.That(map.TryFeltKbps(0, 0, out _), Is.False);
            Assert.That(map.FactorPermille(0, 0, 800, 100_000), Is.EqualTo(1000), "nothing known: neutral");

            map.Add(50, 50, TelecomTechnology.Fibre, 1_000_000);
            map.Add(250, 50, TelecomTechnology.Adsl, 0);
            Assert.That(map.TryFeltKbps(100, 100, out long kbps), Is.True);
            Assert.That(kbps, Is.EqualTo(500_000));
            Assert.That(map.TryFeltKbps(5_000, 5_000, out _), Is.False, "far away nothing is known");

            // A geostationary dish feels slower than it is.
            var dish = new BroadbandMap();
            dish.Add(0, 0, TelecomTechnology.SatelliteBroadband, 20_000);
            dish.TryFeltKbps(0, 0, out long felt);
            Assert.That(felt, Is.EqualTo(20_000L * Telecom.SatelliteLagPermille / 1000));
        }

        [Test]
        public void OfficesGrowWhereTheFibreIs()
        {
            var map = new BroadbandMap();
            map.Add(0, 0, TelecomTechnology.Fibre, 1_000_000);
            map.Add(10_000, 0, TelecomTechnology.Adsl, 2_000);
            int office = BroadbandDemand.MixSensitivityPermille(Only(Offices));
            int home = BroadbandDemand.MixSensitivityPermille(Only(Housing));
            int officeGap = map.FactorPermille(0, 0, office, 100_000) - map.FactorPermille(10_000, 0, office, 100_000);
            int homeGap = map.FactorPermille(0, 0, home, 100_000) - map.FactorPermille(10_000, 0, home, 100_000);
            Assert.That(officeGap, Is.GreaterThan(homeGap * 4));
        }
    }
}
