using System.Collections.Generic;
using NUnit.Framework;
using OpenSkylines.Core.Roads.Osm;
using OpenSkylines.Core.Setup;

namespace OpenSkylines.Tests
{
    /// <summary>A new game's import of the existing city (issue #151): its default, batches and progress.</summary>
    public class CityImportTests
    {
        static List<OsmStreetPiece> Pieces(params int[] edges)
        {
            var list = new List<OsmStreetPiece>();
            foreach (int e in edges) list.Add(new OsmStreetPiece { Edge = e });
            return list;
        }

        [Test]
        public void ImportingTheExistingCityIsOffByDefault()
        {
            Assert.That(new GameSetup().ImportExistingCity, Is.False, "a real place brings land and water only, unless asked");
            var on = new GameSetup { ImportExistingCity = true };
            Assert.That(on.Clone().ImportExistingCity, Is.True, "the choice is kept with the setup");
        }

        [Test]
        public void StreetBatchesNeverSplitAStreet()
        {
            List<OsmStreetPiece> pieces = Pieces(1, 2, 2, 2, 3, 4, 4, 5);
            Assert.That(OsmStreetNetwork.NextBatch(pieces, 0, 2), Is.EqualTo(4), "street 2 is kept whole");
            Assert.That(OsmStreetNetwork.NextBatch(pieces, 4, 2), Is.EqualTo(3), "street 4 is kept whole");
            Assert.That(OsmStreetNetwork.NextBatch(pieces, 7, 2), Is.EqualTo(1));
            Assert.That(OsmStreetNetwork.NextBatch(pieces, 8, 2), Is.EqualTo(0), "nothing left");
            Assert.That(OsmStreetNetwork.NextBatch(pieces, 0, 0), Is.EqualTo(1), "at least one piece");
            Assert.That(OsmStreetNetwork.NextBatch(null, 0, 10), Is.EqualTo(0));
        }

        [Test]
        public void StreetBatchesCoverEveryPieceOnceInOrder()
        {
            List<OsmStreetPiece> pieces = Pieces(1, 1, 1, 2, 3, 3, 4, 4, 4, 4, 5, 6, 6);
            int start = 0, batches = 0;
            for (int n; (n = OsmStreetNetwork.NextBatch(pieces, start, 3)) > 0; start += n)
            {
                batches++;
                if (start > 0) Assert.That(pieces[start].Edge, Is.Not.EqualTo(pieces[start - 1].Edge), "a batch starts on a new street");
            }

            Assert.That(start, Is.EqualTo(pieces.Count));
            Assert.That(batches, Is.GreaterThan(1));
        }

        [Test]
        public void ProgressIsWeightedAndRunsThroughTheStages()
        {
            var p = new CityImportProgress();
            Assert.That(p.Fraction, Is.EqualTo(0f));
            Assert.That(p.Current, Is.EqualTo(CityImportProgress.Stage.Streets));

            p.Plan(CityImportProgress.Stage.Streets, 10, 20f);   // 200
            p.Plan(CityImportProgress.Stage.Buildings, 150, 1f); // 150
            p.Plan(CityImportProgress.Stage.Population, 1, 50f); // 50
            p.Advance(CityImportProgress.Stage.Streets, 5);
            Assert.That(p.Fraction, Is.EqualTo(100f / 400f).Within(1e-5f));
            Assert.That(p.Current, Is.EqualTo(CityImportProgress.Stage.Streets));

            p.Advance(CityImportProgress.Stage.Streets, 50); // never past the total
            Assert.That(p.Done(CityImportProgress.Stage.Streets), Is.EqualTo(10));
            Assert.That(p.Current, Is.EqualTo(CityImportProgress.Stage.Buildings));

            p.Finish(CityImportProgress.Stage.Buildings);
            Assert.That(p.Current, Is.EqualTo(CityImportProgress.Stage.Population));
            Assert.That(p.IsFinished, Is.False);
            p.Finish(CityImportProgress.Stage.Population);
            Assert.That(p.IsFinished, Is.True);
            Assert.That(p.Fraction, Is.EqualTo(1f));
        }

        [Test]
        public void AnEmptyImportIsFinishedAtOnce()
        {
            var p = new CityImportProgress();
            p.Plan(CityImportProgress.Stage.Streets, 0, CityImportProgress.StreetPieceWeight);
            p.Plan(CityImportProgress.Stage.Buildings, 0, CityImportProgress.BuildingWeight);
            Assert.That(p.Current, Is.EqualTo(CityImportProgress.Stage.Population), "unplanned stages are still to come");
            p.Finish(CityImportProgress.Stage.Population);
            Assert.That(p.IsFinished, Is.True);
            Assert.That(p.Fraction, Is.EqualTo(1f));
            Assert.That(CityImportProgress.PopulationWeight(0), Is.EqualTo(CityImportProgress.MinPopulationWeight));
            Assert.That(CityImportProgress.PopulationWeight(10_000), Is.EqualTo(2500f));
        }
    }
}
