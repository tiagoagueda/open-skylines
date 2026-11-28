using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.People;
using OpenSkylines.Core.Territory;

namespace OpenSkylines.Tests
{
    /// <summary>The neighbouring municipalities' coarse model (issue #334; Unity-free, also run in .NET).</summary>
    public class NeighbourSetTests
    {
        static TerritorySet RealTerritory()
        {
            var t = new TerritorySet { Kind = TerritoryKind.Imported, Country = "PT" };
            t.Add(new Municipality { Number = TerritorySet.Governed, Name = "Amadora" });
            t.Add(new Municipality { Number = 2, Name = "Lisboa", OsmId = 5400890 });
            t.Add(new Municipality { Number = 3, Name = "Odivelas" });
            t.Add(new Municipality { Number = 4, Name = "Somewhere Small" });
            return t;
        }

        [Test]
        public void SeedsOneNeighbourPerMunicipalityButTheGoverned()
        {
            NeighbourSet set = NeighbourSet.Seed(TerritorySet.Default(8000, 8000), 7);
            Assert.That(set.Count, Is.EqualTo(4));
            Assert.That(set.Find(TerritorySet.Governed), Is.Null);
            foreach (NeighbourMunicipality n in set.All)
            {
                Assert.That(n.Seed, Is.EqualTo(NeighbourSeed.Estimated));
                Assert.That(n.Population, Is.InRange(NeighbourSet.EstimatedMinPopulation, NeighbourSet.EstimatedMaxPopulation));
                Assert.That(n.Jobs, Is.GreaterThan(0));
                Assert.That(n.Attractiveness, Is.InRange(0, 100));
            }

            Assert.That(NeighbourSet.Seed(TerritorySet.Whole(), 7).Count, Is.EqualTo(0));
        }

        [Test]
        public void SeedsFromCensusWhereShipped()
        {
            NeighbourSet set = NeighbourSet.Seed(RealTerritory(), 1);
            NeighbourMunicipality lisboa = set.Find(2);
            Assert.That(lisboa.Seed, Is.EqualTo(NeighbourSeed.Census));
            Assert.That(lisboa.Population, Is.EqualTo(545_800));
            Assert.That(lisboa.Name, Is.EqualTo("Lisboa"));
            Assert.That(lisboa.OsmId, Is.EqualTo(5400890));
            Assert.That(set.Find(3).Population, Is.EqualTo(148_000), "Odivelas, INE Censos 2021: 148 034");
            Assert.That(set.Find(4).Seed, Is.EqualTo(NeighbourSeed.Estimated));
            Assert.That(set.TotalPopulation, Is.EqualTo(545_800 + 148_000 + set.Find(4).Population));
        }

        [Test]
        public void SameSeedSameRegion()
        {
            NeighbourSet a = NeighbourSet.Seed(RealTerritory(), 42), b = NeighbourSet.Seed(RealTerritory(), 42);
            for (int m = 0; m < 30; m++)
            {
                a.AdvanceMonth(42, m, 60, 100_000);
                b.AdvanceMonth(42, m, 60, 100_000);
            }

            Assert.That(Bytes(a), Is.EqualTo(Bytes(b)));
            Assert.That(Bytes(NeighbourSet.Seed(RealTerritory(), 43)), Is.Not.EqualTo(Bytes(NeighbourSet.Seed(RealTerritory(), 42))));
        }

        [Test]
        public void StaysPlausibleOverDecades()
        {
            NeighbourSet set = NeighbourSet.Seed(RealTerritory(), 3);
            int lisboa = set.Find(2).Population;
            for (int m = 0; m < 12 * 30; m++) set.AdvanceMonth(3, m);
            Assert.That(set.Months, Is.EqualTo(360));
            foreach (NeighbourMunicipality n in set.All)
            {
                Assert.That(n.QualityOfLife, Is.InRange(NeighbourSet.ReferenceQualityOfLife - 16, NeighbourSet.ReferenceQualityOfLife + 16));
                Assert.That(n.UnemploymentPermille, Is.InRange(20, 300));
                Assert.That(n.Attractiveness, Is.InRange(0, 100));
                Assert.That(n.GrowthPermillePerYear, Is.InRange(-NeighbourSet.MaxMigrationPermillePerYear - 2, NeighbourSet.MaxMigrationPermillePerYear));
                Assert.That(n.Jobs, Is.InRange(n.Population / 4, n.Population));
            }

            // At most 3 % a year for 30 years either way.
            Assert.That(set.Find(2).Population, Is.InRange(lisboa * 4 / 10, lisboa * 25 / 10));
        }

        [Test]
        public void AnAttractiveCityDrawsPeopleFromItsNeighbours()
        {
            NeighbourSet dull = NeighbourSet.Seed(RealTerritory(), 5), bright = NeighbourSet.Seed(RealTerritory(), 5);
            for (int m = 0; m < 24; m++)
            {
                dull.AdvanceMonth(5, m, 0, 500_000);
                bright.AdvanceMonth(5, m, 100, 500_000);
            }

            Assert.That(bright.TotalPopulation, Is.LessThan(dull.TotalPopulation));
            Assert.That(bright.Find(2).GrowthPermillePerYear, Is.LessThan(dull.Find(2).GrowthPermillePerYear));
        }

        [Test]
        public void GrowthOverAYearComesFromHistory()
        {
            NeighbourSet set = NeighbourSet.Seed(RealTerritory(), 9);
            NeighbourMunicipality n = set.Find(2);
            int start = n.Population;
            for (int m = 0; m < 13; m++) set.AdvanceMonth(9, m);
            int expected = (int)((n.Population - (long)n.History[0]) * 1000 / n.History[0]);
            Assert.That(n.History.Count, Is.EqualTo(NeighbourMunicipality.HistoryMonths));
            Assert.That(n.GrowthOverLastYearPermille, Is.EqualTo(expected));
            Assert.That(start, Is.GreaterThan(0));
        }

        [Test]
        public void MigrationIsRecorded()
        {
            NeighbourSet set = NeighbourSet.Seed(RealTerritory(), 2);
            int before = set.Find(3).Population;
            set.RecordMigration(3, 120);
            set.RecordMigration(3, -20);
            set.RecordMigration(200, 50); // no such neighbour
            Assert.That(set.Find(3).Population, Is.EqualTo(before + 100));
            Assert.That(set.Find(3).MigrationThisMonth, Is.EqualTo(100));
            set.RecordMigration(4, -10_000_000);
            Assert.That(set.Find(4).Population, Is.EqualTo(0));
        }

        [Test]
        public void SavesAndReadsBack()
        {
            NeighbourSet set = NeighbourSet.Seed(RealTerritory(), 11);
            for (int m = 0; m < 15; m++) set.AdvanceMonth(11, m, 55, 80_000);
            byte[] saved = Bytes(set);
            NeighbourSet read;
            using (var r = new BinaryReader(new MemoryStream(saved))) read = NeighbourSet.Read(r);
            Assert.That(Bytes(read), Is.EqualTo(saved));
            Assert.That(read.All.Select(n => n.Name).ToArray(), Is.EqualTo(set.All.Select(n => n.Name).ToArray()));

            // Carrying on from the read copy gives the same as carrying on from the original.
            set.AdvanceMonth(11, 15);
            read.AdvanceMonth(11, 15);
            Assert.That(Bytes(read), Is.EqualTo(Bytes(set)));
        }

        [Test]
        public void MigrationSeesTheNeighbours()
        {
            NeighbourSet set = NeighbourSet.Seed(RealTerritory(), 4);
            set.AdvanceMonth(4, 0);
            INeighbourOutlooks outlooks = set;
            Assert.That(outlooks.Count, Is.EqualTo(3));
            for (int i = 0; i < outlooks.Count; i++)
            {
                NeighbourMunicipality n = set.At(i);
                NeighbourOutlook o = outlooks.Get(i);
                Assert.That(o.Population, Is.EqualTo(n.Population));
                Assert.That(o.UnemploymentPermille, Is.EqualTo(n.UnemploymentPermille));
                Assert.That(o.QualityOfLife, Is.EqualTo(n.QualityOfLife));
            }

            Assert.That(set.At(0).Number, Is.EqualTo(2), "fixed order: by number");
            Assert.That(NeighbourMigration.TryAverage(set, out NeighbourOutlook average), Is.True);
            Assert.That(average.Population, Is.EqualTo((int)set.TotalPopulation));
            Assert.That(average.QualityOfLife, Is.EqualTo(set.AverageQualityOfLife));
            Assert.That(average.UnemploymentPermille, Is.EqualTo(set.AverageUnemploymentPermille));

            // A city far better off than its neighbours keeps its households more than one far worse off.
            int better = NeighbourMigration.LeaveChancePercent(set, 20, 90);
            int worse = NeighbourMigration.LeaveChancePercent(set, 250, 10);
            Assert.That(better, Is.LessThan(100));
            Assert.That(worse, Is.GreaterThan(100));

            // Read back from a save, the same order and figures.
            NeighbourSet read;
            using (var r = new BinaryReader(new MemoryStream(Bytes(set)))) read = NeighbourSet.Read(r);
            Assert.That(read.Get(1).Population, Is.EqualTo(outlooks.Get(1).Population));
        }

        [Test]
        public void SessionSeedsOncePerMap()
        {
            var mapA = new object();
            var mapB = new object();
            try
            {
                NeighbourSet first = NeighbourSession.For(mapA, RealTerritory(), 1);
                Assert.That(NeighbourSession.For(mapA, RealTerritory(), 1), Is.SameAs(first));
                Assert.That(NeighbourSession.Of(mapA), Is.SameAs(first));
                Assert.That(NeighbourSession.Of(mapB), Is.Null);
                Assert.That(NeighbourSession.For(mapB, RealTerritory(), 1), Is.Not.SameAs(first));
            }
            finally
            {
                NeighbourSession.Clear();
            }
        }

        [Test]
        public void AGovernedNeighbourLeavesTheSummedModelAndComesBack()
        {
            NeighbourSet set = NeighbourSet.Seed(RealTerritory(), 6);
            set.AdvanceMonth(6, 0);
            NeighbourMunicipality lisboa = set.Find(2);
            int population = lisboa.Population, jobs = lisboa.Jobs;
            long summedBefore = set.TotalPopulation;

            Assert.That(set.IsGoverned(TerritorySet.Governed), Is.True);
            Assert.That(set.IsGoverned(2), Is.False);
            Assert.That(set.Govern(2), Is.True);
            Assert.That(set.Govern(2), Is.False, "already governed");
            Assert.That(set.Govern(99), Is.False, "no such neighbour");
            Assert.That(set.GovernanceRevision, Is.EqualTo(1));
            Assert.That(set.IsGoverned(2) && set.AnyGoverned, Is.True);
            Assert.That(set.IsGoverned(3), Is.False);
            Assert.That(set.IsGoverned(TerritorySet.Outside), Is.False);

            // Out of the summed model: the totals, what migrants compare with, and the months.
            Assert.That(set.Count, Is.EqualTo(3));
            Assert.That(set.Summed.Select(n => n.Number).ToArray(), Is.EqualTo(new byte[] { 3, 4 }));
            Assert.That(set.TotalPopulation, Is.EqualTo(summedBefore - population));
            INeighbourOutlooks outlooks = set;
            Assert.That(outlooks.Count, Is.EqualTo(2));
            Assert.That(outlooks.Get(0).Population, Is.EqualTo(set.Find(3).Population));
            for (int m = 1; m < 25; m++) set.AdvanceMonth(6, m);
            Assert.That(lisboa.Population, Is.EqualTo(population), "a governed neighbour's record stands still");
            Assert.That(lisboa.Jobs, Is.EqualTo(jobs));

            // Saved and read back governed; carrying on alike.
            NeighbourSet read;
            using (var r = new BinaryReader(new MemoryStream(Bytes(set)))) read = NeighbourSet.Read(r);
            Assert.That(read.Find(2).Governed, Is.True);
            Assert.That(read.Summed.Count, Is.EqualTo(2));
            Assert.That(Bytes(read), Is.EqualTo(Bytes(set)));

            // Summed again, from what the full simulation counted there.
            Assert.That(set.Release(3), Is.False, "not governed");
            Assert.That(set.Release(2, 1_000, 400), Is.True);
            Assert.That(set.GovernanceRevision, Is.EqualTo(2));
            Assert.That(set.IsGoverned(2), Is.False);
            Assert.That(lisboa.Population, Is.EqualTo(1_000));
            Assert.That(lisboa.Jobs, Is.EqualTo(400));
            Assert.That(set.Summed.Count, Is.EqualTo(3));
            set.AdvanceMonth(6, 25);
            Assert.That(set.Summed, Has.Member(lisboa), "it advances again");

            // Without figures it resumes from those it had when taken over.
            read.Release(2);
            Assert.That(read.Find(2).Population, Is.EqualTo(population));
        }

        [Test]
        public void SessionTellsGovernedLandApart()
        {
            var map = new object();
            try
            {
                Assert.That(NeighbourSession.IsGoverned(map, TerritorySet.Governed), Is.True);
                Assert.That(NeighbourSession.IsGoverned(map, 2), Is.False, "no neighbours yet: only the governed municipality");
                NeighbourSession.For(map, RealTerritory(), 1).Govern(3);
                Assert.That(NeighbourSession.IsGoverned(map, 3), Is.True);
                Assert.That(NeighbourSession.IsGoverned(map, 2), Is.False);
                Assert.That(NeighbourSession.IsGoverned(new object(), 3), Is.False, "another map's neighbours");
            }
            finally
            {
                NeighbourSession.Clear();
            }
        }

        [Test]
        public void ReadsLayoutOneAsSummed()
        {
            NeighbourSet set = NeighbourSet.Seed(RealTerritory(), 8);
            set.AdvanceMonth(8, 0);
            using var ms = new MemoryStream();
            using (var w = new BinaryWriter(ms))
            {
                // Layout 1: as now, without the governed flag.
                w.Write(set.Months);
                w.Write(set.Count);
                foreach (NeighbourMunicipality n in set.All)
                {
                    w.Write(n.Number);
                    w.Write(n.Name);
                    w.Write(n.OsmId);
                    w.Write((byte)n.Seed);
                    w.Write(n.Population);
                    w.Write(n.Jobs);
                    w.Write(n.JobsPerThousand);
                    w.Write(n.UnemploymentPermille);
                    w.Write(n.QualityOfLife);
                    w.Write(n.Attractiveness);
                    w.Write(n.GrowthPermillePerYear);
                    w.Write(n.MigrationThisMonth);
                    w.Write(n.Remainder);
                    w.Write(n.History.Count);
                    foreach (int p in n.History) w.Write(p);
                }
            }

            NeighbourSet read;
            using (var r = new BinaryReader(new MemoryStream(ms.ToArray()))) read = NeighbourSet.Read(r, 1);
            Assert.That(read.AnyGoverned, Is.False);
            Assert.That(Bytes(read), Is.EqualTo(Bytes(set)));
        }

        static byte[] Bytes(NeighbourSet set)
        {
            using (var ms = new MemoryStream())
            {
                using (var w = new BinaryWriter(ms)) set.Write(w);
                return ms.ToArray();
            }
        }
    }
}
