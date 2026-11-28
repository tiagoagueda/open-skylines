using System;
using System.IO;
using NUnit.Framework;
using OpenSkylines.Core.Geology;
using OpenSkylines.Core.Terrain.Layers;

namespace OpenSkylines.Tests
{
    /// <summary>Natural resources by the amount (issue #121, <see cref="ResourceDeposits"/>).</summary>
    public class ResourceDepositsTests
    {
        const float Size = 8_000f;

        static GeologyModel Model(GeologyUnit unit, uint seed = 3) =>
            new GeologyModel(seed, 0f, (x, z) => unit, (x, z) => 120f);

        static NumberLayerSet Layers() => new NumberLayerSet(0f, 0f, Size, Size, 8f);

        /// <summary>The first cell (by Z then X) holding some of a kind.</summary>
        static (int i, int j) Rich(ResourceDeposits deposits, ResourceKind kind)
        {
            NumberLayer grid = deposits.Grid;
            for (int j = 0; j < grid.CellsZ; j += 7)
            {
                for (int i = 0; i < grid.CellsX; i += 7)
                {
                    if (deposits.Original(kind, i, j) > 0f) return (i, j);
                }
            }

            Assert.Fail($"no {kind} anywhere");
            return default;
        }

        [Test]
        public void CellsAre32MetresAndKindsHaveIds()
        {
            var deposits = new ResourceDeposits(Model(GeologyUnit.CoalMeasures), Layers());
            Assert.That(deposits.Grid.CellSize, Is.EqualTo(32f));
            foreach (ResourceKind kind in ResourceDeposits.Kinds)
            {
                Assert.That(ResourceDeposits.Parse(ResourceDeposits.Id(kind)), Is.EqualTo(kind));
                Assert.That(ResourceDeposits.YieldPerCubicMetre(kind), Is.GreaterThan(0f));
            }

            Assert.That(ResourceDeposits.Parse("nothing"), Is.EqualTo(ResourceKind.None));
            Assert.That(ResourceDeposits.ForIndustryResource("oil_gas"), Has.Member(ResourceKind.NaturalGas));
            Assert.That(ResourceDeposits.ForIndustryResource("aggregates"), Has.Member(ResourceKind.SandGravel));
            Assert.That(ResourceDeposits.ForIndustryResource("fish"), Is.Empty);
        }

        [Test]
        public void OriginalAmountFollowsTheColumnsDeposits()
        {
            GeologyModel model = Model(GeologyUnit.CoalMeasures);
            var deposits = new ResourceDeposits(model, Layers());
            (int i, int j) = Rich(deposits, ResourceKind.Coal);
            NumberLayer grid = deposits.Grid;

            double expected = 0;
            foreach (Deposit d in model.ColumnAt(grid.CellX(i), grid.CellZ(j)).Deposits)
            {
                if (d.Kind == ResourceKind.Coal) expected += (d.TopY - d.BottomY) * 32.0 * 32.0 * 1.35 * d.GradePermille / 1000.0;
            }

            Assert.That(deposits.Original(ResourceKind.Coal, i, j), Is.EqualTo((float)expected).Within(expected * 1e-4));
            Assert.That(deposits.Remaining(ResourceKind.Coal, i, j), Is.EqualTo(deposits.Original(ResourceKind.Coal, i, j)));
            Assert.That(deposits.Original(ResourceKind.Oil, i, j), Is.EqualTo(0f), "coal measures hold no oil");

            // The same map gives the same amounts; another seed other patches.
            var again = new ResourceDeposits(Model(GeologyUnit.CoalMeasures), Layers());
            Assert.That(again.Original(ResourceKind.Coal, i, j), Is.EqualTo(deposits.Original(ResourceKind.Coal, i, j)));
        }

        [Test]
        public void ExtractionTakesFromTheTopDownAndNeverMoreThanIsThere()
        {
            var deposits = new ResourceDeposits(Model(GeologyUnit.Alluvium), Layers());
            (int i, int j) = Rich(deposits, ResourceKind.SandGravel);
            Deposit[] beds = deposits.DepositsAt(ResourceKind.SandGravel, i, j);
            Assert.That(beds.Length, Is.GreaterThan(0));
            Deposit top = beds[0];
            float whole = deposits.Original(ResourceKind.SandGravel, i, j);
            float mid = (top.TopY + top.BottomY) / 2f;
            float upperHalf = deposits.OriginalBetween(ResourceKind.SandGravel, i, j, float.PositiveInfinity, mid);

            // A quarry floor above the deposit reaches nothing.
            Assert.That(deposits.Extract(ResourceKind.SandGravel, i, j, 1000f, floorY: top.TopY + 1f), Is.EqualTo(0f));

            // Taking the upper half leaves nothing above the middle and all of the rest.
            float taken = deposits.Extract(ResourceKind.SandGravel, i, j, upperHalf);
            Assert.That(taken, Is.EqualTo(upperHalf));
            Assert.That(deposits.RemainingBetween(ResourceKind.SandGravel, i, j, float.PositiveInfinity, mid), Is.EqualTo(0f).Within(whole * 1e-4));
            Assert.That(deposits.Remaining(ResourceKind.SandGravel, i, j), Is.EqualTo(whole - upperHalf).Within(whole * 1e-4));

            // A floor in the middle has nothing more to give; without one, the rest and no more.
            Assert.That(deposits.Extract(ResourceKind.SandGravel, i, j, 1000f, floorY: mid), Is.EqualTo(0f).Within(whole * 1e-4));
            float rest = deposits.Extract(ResourceKind.SandGravel, i, j, whole * 10f);
            Assert.That(rest, Is.EqualTo(whole - upperHalf).Within(whole * 1e-4));
            Assert.That(deposits.Remaining(ResourceKind.SandGravel, i, j), Is.EqualTo(0f).Within(whole * 1e-4));
            Assert.That(deposits.Extract(ResourceKind.SandGravel, i, j, 5f), Is.EqualTo(0f).Within(whole * 1e-4));
        }

        [Test]
        public void ExtractAroundSharesByWhatEachCellHas()
        {
            var deposits = new ResourceDeposits(Model(GeologyUnit.CoalMeasures), Layers());
            (int i, int j) = Rich(deposits, ResourceKind.Coal);
            NumberLayer grid = deposits.Grid;
            float x = grid.CellX(i), z = grid.CellZ(j);
            double before = 0;
            foreach ((int ci, int cj) in deposits.CellsAround(x, z, 100f)) before += deposits.Remaining(ResourceKind.Coal, ci, cj);

            float taken = deposits.ExtractAround(ResourceKind.Coal, x, z, 100f, 1000f);
            Assert.That(taken, Is.EqualTo(1000f).Within(0.5f));
            double after = 0;
            foreach ((int ci, int cj) in deposits.CellsAround(x, z, 100f)) after += deposits.Remaining(ResourceKind.Coal, ci, cj);
            Assert.That(before - after, Is.EqualTo(1000.0).Within(1.0));

            float all = deposits.ExtractAround(ResourceKind.Coal, x, z, 100f, float.MaxValue / 4f);
            Assert.That(all, Is.EqualTo((float)after).Within(after * 1e-4));
        }

        [Test]
        public void SurveysEstimateWithinTheirUncertaintyAndKeepTheSurest()
        {
            var deposits = new ResourceDeposits(Model(GeologyUnit.CoalMeasures), Layers());
            (int i, int j) = Rich(deposits, ResourceKind.Coal);
            float truth = deposits.Original(ResourceKind.Coal, i, j);

            Assert.That(deposits.IsSurveyed(ResourceKind.Coal, i, j), Is.False);
            Assert.That(deposits.KnownRemaining(ResourceKind.Coal, i, j), Is.EqualTo(0f));
            Assert.That(deposits.RemainingAt(ResourceKind.Coal, i, j, ResourceView.True), Is.EqualTo(truth));

            Assert.That(deposits.RecordSurvey(ResourceKind.Coal, i, j, 300), Is.True);
            Assert.That(deposits.UncertaintyAt(ResourceKind.Coal, i, j), Is.EqualTo(300));
            float rough = deposits.KnownOriginal(ResourceKind.Coal, i, j);
            Assert.That(rough, Is.InRange(truth * 0.7f - 1f, truth * 1.3f + 1f));

            Assert.That(deposits.RecordSurvey(ResourceKind.Coal, i, j, 500), Is.False, "a rougher survey does not replace a better one");
            Assert.That(deposits.KnownOriginal(ResourceKind.Coal, i, j), Is.EqualTo(rough));

            Assert.That(deposits.RecordSurvey(ResourceKind.Coal, i, j, 0), Is.True);
            Assert.That(deposits.KnownOriginal(ResourceKind.Coal, i, j), Is.EqualTo(truth));

            deposits.Extract(ResourceKind.Coal, i, j, truth / 4f);
            Assert.That(deposits.KnownRemaining(ResourceKind.Coal, i, j), Is.EqualTo(truth * 0.75f).Within(truth * 1e-4));
            Assert.That(deposits.RemainingAt(ResourceKind.Coal, i, j, ResourceView.Known), Is.EqualTo(truth * 0.75f).Within(truth * 1e-4));
        }

        [Test]
        public void ExtractionAndSurveysSaveWithTheNumberLayers()
        {
            GeologyModel model = Model(GeologyUnit.CoalMeasures);
            NumberLayerSet layers = Layers();
            var deposits = new ResourceDeposits(model, layers);
            (int i, int j) = Rich(deposits, ResourceKind.Coal);
            deposits.Extract(ResourceKind.Coal, i, j, 1234f);
            deposits.RecordSurvey(ResourceKind.Coal, i, j, 200);
            float known = deposits.KnownOriginal(ResourceKind.Coal, i, j);

            var stream = new MemoryStream();
            using (var writer = new BinaryWriter(stream, System.Text.Encoding.UTF8, true)) layers.Write(writer);
            stream.Position = 0;
            NumberLayerSet loaded = Layers();
            using (var reader = new BinaryReader(stream)) loaded.Read(reader);

            var back = new ResourceDeposits(model, loaded);
            Assert.That(back.ExtractedAt(ResourceKind.Coal, i, j), Is.EqualTo(1234f));
            Assert.That(back.UncertaintyAt(ResourceKind.Coal, i, j), Is.EqualTo(200));
            Assert.That(back.KnownOriginal(ResourceKind.Coal, i, j), Is.EqualTo(known));
            Assert.That(loaded.Get(ResourceDeposits.ViewLayerName), Is.Null, "the view layer is derived and not saved");

            // A save from before the layers existed: nothing taken out, nothing surveyed.
            var fresh = new ResourceDeposits(model, Layers());
            Assert.That(fresh.ExtractedAt(ResourceKind.Coal, i, j), Is.EqualTo(0f));
            Assert.That(fresh.IsSurveyed(ResourceKind.Coal, i, j), Is.False);
        }

        [Test]
        public void TheViewShowsWhatIsLeftPerSquareMetre()
        {
            var deposits = new ResourceDeposits(Model(GeologyUnit.CoalMeasures), Layers());
            (int i, int j) = Rich(deposits, ResourceKind.Coal);
            NumberLayer grid = deposits.Grid;
            float x = grid.CellX(i), z = grid.CellZ(j);
            var area = new LayerArea(x - 200f, z - 200f, x + 200f, z + 200f);
            NumberLayer view = deposits.ViewLayer();

            deposits.FillView(view, ResourceKind.Coal, ResourceView.True, area);
            Assert.That(view.Get(i, j), Is.EqualTo(deposits.Original(ResourceKind.Coal, i, j) / 1024f).Within(1e-3f));

            deposits.FillView(view, ResourceKind.Coal, ResourceView.Known, area);
            Assert.That(view.IsEmpty, Is.True, "nothing surveyed, nothing known");

            NumberRamp ramp = ResourceDeposits.Ramp(ResourceKind.Coal);
            Assert.That(ramp.High, Is.EqualTo(ResourceDeposits.RichPerSquareMetre(ResourceKind.Coal)));
        }
    }
}
