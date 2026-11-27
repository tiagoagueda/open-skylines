using System;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Geology;
using OpenSkylines.Core.Networks;
using OpenSkylines.Core.Utilities;

namespace OpenSkylines.Tests
{
    /// <summary>Issue #233: trenches for buried lines and road cuttings priced by the ground along them.</summary>
    public class TrenchesTests
    {
        static GeologyModel Uniform(GeologyUnit unit, float height) =>
            new GeologyModel(1, 0f, (x, z) => unit, (x, z) => height);

        /// <summary>Dry dune sand west of x = 500, wet coastal marsh east of it.</summary>
        static GeologyModel SandThenMarsh() =>
            new GeologyModel(1, 0f, (x, z) => x < 500f ? GeologyUnit.DuneSand : GeologyUnit.CoastalMarsh, (x, z) => x < 500f ? 200f : 2f);

        static readonly (float x, float z)[] West = { (0f, 0f), (400f, 0f) };
        static readonly (float x, float z)[] East = { (600f, 0f), (1000f, 0f) };
        static readonly (float x, float z)[] Across = { (0f, 0f), (1000f, 0f) };

        static LineType Main => UtilityCatalog.Line("water.pipe_150");
        static LineType Sewer => UtilityCatalog.Lines.First(l => l.Kind == UtilityKind.Sewage && !l.RisingMain);
        static LineType Fibre => UtilityCatalog.Lines.First(l => l.Kind == UtilityKind.Fibre);

        [Test]
        public void TrenchesAreDeeperForSewersAndNoneForOverheadLines()
        {
            Assert.That(Trenches.Depth(UtilityCatalog.Line("power.hv_overhead")), Is.EqualTo(0f));
            Assert.That(Trenches.Depth(Sewer), Is.GreaterThan(Trenches.Depth(Main)));
            Assert.That(Trenches.Depth(Main), Is.GreaterThan(Trenches.Depth(Fibre)));
            Assert.That(Trenches.Depth(Main, 2f), Is.GreaterThan(Trenches.Depth(Main)), "a module's own cover is used");
        }

        [Test]
        public void TheGroundIsSampledAlongTheWholeLine()
        {
            var samples = Trenches.Samples(new[] { (0f, 0f), (100f, 0f) });
            Assert.That(samples.Count, Is.EqualTo(5));
            Assert.That(samples[0].x, Is.EqualTo(10f).Within(1e-3f));
            Assert.That(samples[4].x, Is.EqualTo(90f).Within(1e-3f));

            // Round a corner: 100 m east then 100 m north, ten samples, half on each leg.
            var corner = Trenches.Samples(new[] { (0f, 0f), (100f, 0f), (100f, 100f) });
            Assert.That(corner.Count, Is.EqualTo(10));
            Assert.That(corner.Count(p => p.z == 0f), Is.EqualTo(5));
            Assert.That(corner.Last().x, Is.EqualTo(100f).Within(1e-3f));
            Assert.That(corner.Last().z, Is.EqualTo(90f).Within(1e-3f));

            Assert.That(Trenches.Samples(new[] { (0f, 0f), (100_000f, 0f) }).Count, Is.EqualTo(Trenches.MaxSamples));
            Assert.That(Trenches.Samples(new[] { (5f, 5f), (5f, 5f) }).Count, Is.EqualTo(1));
            Assert.That(Trenches.Samples(Array.Empty<(float, float)>()).Count, Is.EqualTo(0));
        }

        [Test]
        public void ALineCrossingWetGroundCostsMoreThanOneInDrySand()
        {
            GeologyModel model = SandThenMarsh();
            Func<float, float, GroundColumn> at = model.ColumnAt;
            float depth = Trenches.Depth(Main);
            int dry = Trenches.AlongDigCostBp(at, West, depth);
            int wet = Trenches.AlongDigCostBp(at, East, depth);
            int across = Trenches.AlongDigCostBp(at, Across, depth);
            Assert.That(wet, Is.GreaterThan(dry));
            Assert.That(across, Is.GreaterThan(dry).And.LessThan(wet), "the ground along the whole line, not one end");
            Assert.That(Trenches.AlongDigCostBp(at, Across, depth), Is.EqualTo(across), "deterministic");

            const long ordinary = 10_000_000;
            long west = Trenches.LineCostCents(at, Main, West, ordinary);
            long east = Trenches.LineCostCents(at, Main, East, ordinary);
            Assert.That(east, Is.GreaterThan(west));
            Assert.That(east, Is.LessThan(ordinary * 2), "only the trench share scales with the ground");

            // No geology, or an overhead line: the ordinary price.
            Assert.That(Trenches.LineCostCents(null, Main, East, ordinary), Is.EqualTo(ordinary));
            Assert.That(Trenches.LineCostCents(at, UtilityCatalog.Line("power.hv_overhead"), East, ordinary), Is.EqualTo(ordinary));
        }

        [Test]
        public void LineFactorScalesOnlyTheTrenchShare()
        {
            Assert.That(Trenches.LineFactorBp(Main, 10_000), Is.EqualTo(10_000));
            Assert.That(Trenches.LineFactorBp(Main, 20_000), Is.EqualTo(10_000 + Trenches.TrenchShareBp(Main)));
            Assert.That(Trenches.LineFactorBp(Fibre, 20_000), Is.GreaterThan(Trenches.LineFactorBp(Main, 20_000)), "a duct is mostly trench");
            Assert.That(Trenches.LineFactorBp(Main, 0), Is.GreaterThanOrEqualTo(5_000));
        }

        [Test]
        public void ModulesUnderARoadArePricedByTheGroundAlongIt()
        {
            GeologyModel model = SandThenMarsh();
            Func<float, float, GroundColumn> at = model.ColumnAt;
            var lines = new[] { (Main, Trenches.Depth(Main)), (Sewer, Trenches.Depth(Sewer)) };
            Assert.That(Trenches.ModulesFactorBp(at, lines, East), Is.GreaterThan(Trenches.ModulesFactorBp(at, lines, West)));
            Assert.That(Trenches.ModulesFactorBp(null, lines, East), Is.EqualTo(10_000));
            Assert.That(Trenches.ModulesFactorBp(at, Array.Empty<(LineType, float)>(), East), Is.EqualTo(10_000));
            Assert.That(Trenches.Scale(1_000, 12_345), Is.EqualTo(1_235));
        }

        [Test]
        public void CuttingsArePricedByTheGroundTheyGoThrough()
        {
            Func<float, float, GroundColumn> marsh = Uniform(GeologyUnit.CoastalMarsh, 2f).ColumnAt;
            Func<float, float, GroundColumn> sand = Uniform(GeologyUnit.DuneSand, 200f).ColumnAt;
            var cuts = Enumerable.Range(0, 200).Select(i => (i * 4f, 0f, i % 10 == 0 ? 4f : 0f)).ToArray();
            Assert.That(Trenches.CuttingDigCostBp(marsh, cuts), Is.GreaterThan(Trenches.CuttingDigCostBp(sand, cuts)));
            Assert.That(Trenches.CuttingDigCostBp(marsh, cuts.Select(c => (c.Item1, c.Item2, 0f)).ToArray()), Is.EqualTo(10_000), "an embankment cuts nothing");
            Assert.That(Trenches.CuttingDigCostBp(null, cuts), Is.EqualTo(10_000));

            // Deep cuttings count most: the column's dig cost down to their depth.
            GroundColumn c0 = marsh(0f, 0f);
            var one = new[] { (0f, 0f, 3f) };
            Assert.That(Trenches.CuttingDigCostBp(marsh, one), Is.EqualTo(Excavation.DigCostBp(c0, 0f, 3f)));

            // Cut repriced, fill not.
            Assert.That(Trenches.EarthworksCost(1_000.0, 50.0, 50.0, 10_000), Is.EqualTo(1_000.0).Within(1e-9));
            Assert.That(Trenches.EarthworksCost(1_000.0, 50.0, 50.0, 20_000), Is.EqualTo(1_500.0).Within(1e-9));
            Assert.That(Trenches.EarthworksCost(1_000.0, 0.0, 100.0, 30_000), Is.EqualTo(1_000.0).Within(1e-9));
            Assert.That(Trenches.EarthworksCost(0.0, 50.0, 50.0, 30_000), Is.EqualTo(0.0), "the scenario editor's free earthworks stay free");
        }
    }
}
