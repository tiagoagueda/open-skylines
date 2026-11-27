using System.Collections.Generic;
using NUnit.Framework;
using OpenSkylines.Core.People;

namespace OpenSkylines.Tests
{
    /// <summary>Migration compared with the neighbouring municipalities (issue #271, <see cref="NeighbourMigration"/>).</summary>
    public class NeighbourMigrationTests
    {
        sealed class Neighbours : INeighbourOutlooks
        {
            readonly List<NeighbourOutlook> m_List = new List<NeighbourOutlook>();

            public Neighbours Add(int population, int unemploymentPermille, int quality)
            {
                m_List.Add(new NeighbourOutlook { Population = population, UnemploymentPermille = unemploymentPermille, QualityOfLife = quality });
                return this;
            }

            public int Count => m_List.Count;
            public NeighbourOutlook Get(int index) => m_List[index];
        }

        [Test]
        public void WithoutNeighboursNewcomersCompareWithOutsideOnly()
        {
            NeighbourMigration.Reference(65, 50, new NoNeighbours(), out int unemployment, out int quality);
            Assert.That(unemployment, Is.EqualTo(65));
            Assert.That(quality, Is.EqualTo(50));
            NeighbourMigration.Reference(65, 50, null, out unemployment, out quality);
            Assert.That(quality, Is.EqualTo(50));
            // Empty towns count as none.
            NeighbourMigration.Reference(65, 50, new Neighbours().Add(0, 300, 0), out unemployment, out quality);
            Assert.That(unemployment, Is.EqualTo(65));
            Assert.That(NeighbourMigration.LeaveChancePercent(new NoNeighbours(), 200, 10), Is.EqualTo(100));
        }

        [Test]
        public void TheAttractionFormulaIsUnchangedAgainstOutside()
        {
            // 40 + (65 - 45) / 4 + (60 - 50) + 30 for open jobs.
            Assert.That(NeighbourMigration.Attraction(65, 50, 45, 60, 10, 5), Is.EqualTo(85));
            Assert.That(NeighbourMigration.Attraction(65, 50, 45, 60, 5, 10), Is.EqualTo(55));
            Assert.That(NeighbourMigration.Attraction(65, 50, 900, 0, 0, 10), Is.EqualTo(0));
            Assert.That(NeighbourMigration.Attraction(65, 50, 0, 100, 10, 0), Is.EqualTo(100));
        }

        [Test]
        public void NeighboursAreWeightedByPopulation()
        {
            var n = new Neighbours().Add(30_000, 100, 40).Add(10_000, 20, 80);
            Assert.That(NeighbourMigration.TryAverage(n, out NeighbourOutlook average), Is.True);
            Assert.That(average.Population, Is.EqualTo(40_000));
            Assert.That(average.UnemploymentPermille, Is.EqualTo(80));
            Assert.That(average.QualityOfLife, Is.EqualTo(50));
        }

        [Test]
        public void BetterNeighboursMakeTheCityLessAttractive()
        {
            int alone = Attraction(new NoNeighbours());
            int better = Attraction(new Neighbours().Add(50_000, 20, 80));
            int worse = Attraction(new Neighbours().Add(50_000, 150, 20));
            Assert.That(better, Is.LessThan(alone));
            Assert.That(worse, Is.GreaterThan(alone));

            // Half outside, half the neighbours: unemployment (65 + 20) / 2, quality (50 + 80) / 2.
            NeighbourMigration.Reference(65, 50, new Neighbours().Add(50_000, 20, 80), out int unemployment, out int quality);
            Assert.That(unemployment, Is.EqualTo(42));
            Assert.That(quality, Is.EqualTo(65));
        }

        static int Attraction(INeighbourOutlooks neighbours)
        {
            NeighbourMigration.Reference(65, 50, neighbours, out int unemployment, out int quality);
            return NeighbourMigration.Attraction(unemployment, quality, 65, 55, 0, 10);
        }

        [Test]
        public void HouseholdsLeaveMoreForBetterNeighbours()
        {
            var better = new Neighbours().Add(20_000, 40, 70);
            var worse = new Neighbours().Add(20_000, 120, 30);
            var same = new Neighbours().Add(20_000, 60, 50);
            // (60 - 40) / 4 + (70 - 50) = 25 points, two percent each.
            Assert.That(NeighbourMigration.LeaveChancePercent(better, 60, 50), Is.EqualTo(150));
            Assert.That(NeighbourMigration.LeaveChancePercent(same, 60, 50), Is.EqualTo(100));
            Assert.That(NeighbourMigration.LeaveChancePercent(worse, 60, 50), Is.EqualTo(NeighbourMigration.MinLeavePercent));
            Assert.That(NeighbourMigration.LeaveChancePercent(new Neighbours().Add(1, 0, 100), 500, 0), Is.EqualTo(NeighbourMigration.MaxLeavePercent));

            Assert.That(NeighbourMigration.ScaleLeaveChance(400, 150), Is.EqualTo(600));
            Assert.That(NeighbourMigration.ScaleLeaveChance(400, 100), Is.EqualTo(400));
            Assert.That(NeighbourMigration.ScaleLeaveChance(8000, 200), Is.EqualTo(10000));
        }
    }
}
