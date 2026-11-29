using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Districts;

namespace OpenSkylines.Tests
{
    /// <summary>#671: districts side by side.</summary>
    public class DistrictComparisonTests
    {
        static DistrictComparison City()
        {
            var c = new DistrictComparison(3);
            c.AddHousehold(1, 3, 80, 10f);
            c.AddHousehold(1, 1, 60, 50f);
            c.AddHousehold(2, 2, 40, 60f);
            c.AddHousehold(DistrictSet.None, 4, 20, 0f);
            c.AddLandValue(1, 100f);
            c.AddLandValue(1, 300f);
            c.AddLandValue(1, 0f); // no building land: not counted
            c.AddLandValue(2, 50f);
            // Service 0 reaches all of district 1 and half of 2; service 1 only district 2; service 2 nobody.
            c.AddService(1, 0, 2, true);
            c.AddService(2, 0, 1, true);
            c.AddService(2, 0, 1, false);
            c.AddService(1, 1, 2, false);
            c.AddService(2, 1, 2, true);
            c.AddService(1, 2, 2, false);
            c.AddService(2, 2, 2, false);
            return c;
        }

        [Test]
        public void ARowAveragesWhatStandsAndLivesInItsDistrict()
        {
            DistrictRow one = City().Row(1, "One");
            Assert.That(one.Residents, Is.EqualTo(4));
            Assert.That(one.Happiness, Is.EqualTo(70).Within(1e-9), "a household each");
            Assert.That(one.Crime, Is.EqualTo(20).Within(1e-9), "a resident each");
            Assert.That(one.LandValue, Is.EqualTo(200).Within(1e-9));
            Assert.That(one.Coverage, Is.EqualTo(0.5).Within(1e-9), "the service nobody gets is left out");
            Assert.That(one.ByService[0], Is.EqualTo(1).Within(1e-9));
            Assert.That(double.IsNaN(one.ByService[2]), Is.True);
            Assert.That(City().Row(2, "Two").Coverage, Is.EqualTo(0.75).Within(1e-9));
        }

        [Test]
        public void TheTotalHasTheLandInNoDistrictToo()
        {
            DistrictRow all = City().Total("All");
            Assert.That(all.Residents, Is.EqualTo(10));
            Assert.That(all.Happiness, Is.EqualTo(50).Within(1e-9));
        }

        [Test]
        public void AnEmptyDistrictHasNoFiguresButItsResidents()
        {
            DistrictRow empty = City().Row(7, "Empty");
            Assert.That(empty.Residents, Is.EqualTo(0));
            foreach (DistrictMeasure m in new[] { DistrictMeasure.Happiness, DistrictMeasure.Crime, DistrictMeasure.LandValue, DistrictMeasure.Coverage })
            {
                Assert.That(double.IsNaN(empty[m]), Is.True, m.ToString());
            }
        }

        [Test]
        public void RowsSortBestFirstWithTheUnmeasuredLast()
        {
            DistrictComparison c = City();
            var rows = new List<DistrictRow> { c.Row(7, "Empty"), c.Row(2, "Two"), c.Row(1, "One") };
            DistrictComparison.Sort(rows, DistrictMeasure.Happiness);
            Assert.That(rows.Select(r => r.Name), Is.EqualTo(new[] { "One", "Two", "Empty" }));
            DistrictComparison.Sort(rows, DistrictMeasure.Coverage);
            Assert.That(rows.Select(r => r.Name), Is.EqualTo(new[] { "Two", "One", "Empty" }));
            DistrictComparison.Sort(rows, DistrictMeasure.Crime);
            Assert.That(rows.Select(r => r.Name), Is.EqualTo(new[] { "One", "Two", "Empty" }), "least crime first");

            Assert.That(DistrictComparison.Extremes(rows, DistrictMeasure.Crime), Is.EqualTo(((byte)1, (byte)2)));
            Assert.That(DistrictComparison.Extremes(rows, DistrictMeasure.LandValue), Is.EqualTo(((byte)1, (byte)2)));
            Assert.That(DistrictComparison.Extremes(rows, DistrictMeasure.Residents), Is.EqualTo((DistrictSet.None, DistrictSet.None)));
            Assert.That(DistrictComparison.Extremes(new[] { rows[0] }, DistrictMeasure.Happiness), Is.EqualTo((DistrictSet.None, DistrictSet.None)));
        }
    }
}
