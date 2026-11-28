using System;
using System.IO;
using NUnit.Framework;
using OpenSkylines.Core.Geology;
using OpenSkylines.Core.Terrain.Layers;

namespace OpenSkylines.Tests
{
    /// <summary>Soil fertility (issue #120): natural fertility from the ground, wear by farming, recovery, contamination, saving.</summary>
    public class SoilFertilityTests
    {
        // A 2000 m square map with 8 m cells, centred on the origin.
        static NumberLayerSet Set() => new NumberLayerSet(-1000f, -1000f, 2000f, 2000f, 8f);

        static SoilGround Level(GeologyUnit unit, byte plan = 0) => new SoilGround(unit, plan, 0f, 5f, 20f, false);

        [Test]
        public void LayersHaveTheirKindsAndThirtyTwoMetreCells()
        {
            NumberLayerSet set = Set();
            Assert.That(SoilFertility.Layer(set).Kind, Is.EqualTo(NumberLayerKind.Derived));
            Assert.That(SoilFertility.Natural(set).Kind, Is.EqualTo(NumberLayerKind.Derived));
            Assert.That(SoilFertility.Depletion(set).Kind, Is.EqualTo(NumberLayerKind.Saved));
            Assert.That(SoilFertility.Layer(set).CellSize, Is.EqualTo(32f));
            Assert.That(SoilFertility.Depletion(set), Is.SameAs(SoilFertility.Depletion(set)));
            Assert.That(SoilFertility.ExistingDepletion(Set()), Is.Null, "no wear until something farms");
        }

        [Test]
        public void MonthlyKeepHalvesInTheRecoveryHalfLife()
        {
            double kept = Math.Pow(SoilFertility.MonthlyKeep, 12 * SoilFertility.RecoveryHalfLifeYears);
            Assert.That(kept, Is.EqualTo(0.5).Within(1e-4));
        }

        [Test]
        public void RiverSiltIsRicherThanDuneSand()
        {
            SoilClimate c = SoilClimate.Temperate;
            float alluvium = SoilFertility.NaturalAt(Level(GeologyUnit.Alluvium), c);
            float dune = SoilFertility.NaturalAt(Level(GeologyUnit.DuneSand), c);
            Assert.That(alluvium, Is.GreaterThan(0.85f));
            Assert.That(SoilFertility.ClassOf(alluvium), Is.EqualTo(FertilityClass.Prime));
            Assert.That(dune, Is.LessThan(0.2f));
            Assert.That(SoilFertility.NaturalAt(new SoilGround(GeologyUnit.Alluvium, 0, 0f, 5f, 0f, true), c), Is.EqualTo(0f), "water");
        }

        [Test]
        public void SlopesWetGroundColdAndDryClimatesAndBuiltUpLandLowerIt()
        {
            SoilClimate c = SoilClimate.Temperate;
            float flat = SoilFertility.NaturalAt(Level(GeologyUnit.MarlBasin), c);
            Assert.That(SoilFertility.NaturalAt(new SoilGround(GeologyUnit.MarlBasin, 0, 0.35f, 5f, 20f, false), c), Is.LessThan(flat * 0.5f));
            Assert.That(SoilFertility.NaturalAt(new SoilGround(GeologyUnit.MarlBasin, 0, 0f, 0.2f, 20f, false), c), Is.EqualTo(flat * 0.5f).Within(1e-5f));
            Assert.That(SoilFertility.NaturalAt(Level(GeologyUnit.MarlBasin), new SoilClimate(12f, 250f, 0f)), Is.LessThan(flat * 0.5f), "semi-arid");
            Assert.That(SoilFertility.NaturalAt(new SoilGround(GeologyUnit.MarlBasin, 0, 0f, 5f, 2000f, false), c), Is.LessThan(flat), "colder up high");
            Assert.That(SoilFertility.NaturalAt(Level(GeologyUnit.MarlBasin, 4), c), Is.LessThan(flat * 0.5f), "heavy industry");
            Assert.That(SoilFertility.NaturalAt(Level(GeologyUnit.MarlBasin, 5), c), Is.GreaterThan(flat), "long-tended farmland");
        }

        [Test]
        public void ContaminationLowersIt()
        {
            Assert.That(SoilFertility.ContaminationFactor(0f), Is.EqualTo(1f));
            Assert.That(SoilFertility.ContaminationFactor(GroundContamination.Target), Is.EqualTo(1f));
            Assert.That(SoilFertility.ContaminationFactor(GroundContamination.Intervention), Is.EqualTo(0.4f).Within(1e-5f));
            Assert.That(SoilFertility.ContaminationFactor(5f), Is.EqualTo(0.1f));
            Assert.That(SoilFertility.Combine(0.8f, 0.1f, GroundContamination.Intervention), Is.EqualTo(0.8f * 0.4f - 0.1f).Within(1e-5f));
            Assert.That(SoilFertility.Combine(0.1f, 0.5f, 0f), Is.EqualTo(0f), "never below 0");
        }

        [Test]
        public void FarmingWearsItAndItLevelsOff()
        {
            NumberLayer depletion = SoilFertility.Depletion(Set());
            // A farm covering whole cells round (16, 16) (a cell centre on 32 m cells is a multiple of 32 from -1000).
            var farm = SoilUse.Square(1, -8f, -8f, 64f, SoilFertility.FarmWearPerYear);
            for (int month = 0; month < 12 * 40; month++) SoilFertility.StepMonth(depletion, new[] { farm });
            float worn = depletion.Sample(-8f, -8f);
            Assert.That(worn, Is.EqualTo(0.22f).Within(0.02f), "levels off where wear meets recovery");
            Assert.That(depletion.Sample(500f, 500f), Is.EqualTo(0f), "far away untouched");
        }

        [Test]
        public void FallowGroundWinsBackHalfInTheHalfLife()
        {
            NumberLayer depletion = SoilFertility.Depletion(Set());
            depletion.CellOf(0f, 0f, out int i, out int j);
            depletion.Set(i, j, 0.4f);
            for (int month = 0; month < 12 * 6; month++) SoilFertility.StepMonth(depletion, null);
            Assert.That(depletion.Get(i, j), Is.EqualTo(0.2f).Within(0.002f));
        }

        [Test]
        public void ManureGivesBackButNeverBelowNothing()
        {
            NumberLayer depletion = SoilFertility.Depletion(Set());
            depletion.CellOf(0f, 0f, out int i, out int j);
            depletion.Set(i, j, 0.05f);
            var manure = SoilUse.Square(1, depletion.CellX(i), depletion.CellZ(j), 16f, -1.2f); // 0.1 a month over the whole cell
            SoilFertility.StepMonth(depletion, new[] { manure });
            Assert.That(depletion.Get(i, j), Is.EqualTo(0f));
        }

        [Test]
        public void WearIsSharedByCoverAndIndependentOfOrder()
        {
            NumberLayerSet a = Set(), b = Set();
            var uses = new[]
            {
                new SoilUse(7, 10f, 20f, 0.6f, 0.8f, 12f, 30f, 0.05f),
                new SoilUse(3, -40f, 5f, 0f, 1f, 8f, 8f, 0.03f),
                new SoilUse(9, 100f, -60f, 1f, 0f, 50f, 20f, 0.02f),
            };
            Assert.That(SoilFertility.StepMonth(SoilFertility.Depletion(a), uses), Is.EqualTo(3));
            SoilFertility.StepMonth(SoilFertility.Depletion(b), new[] { uses[2], uses[0], uses[1] });
            byte[] Bytes(NumberLayerSet s)
            {
                using var stream = new MemoryStream();
                using (var w = new BinaryWriter(stream)) SoilFertility.Depletion(s).Write(w);
                return stream.ToArray();
            }

            Assert.That(Bytes(b), Is.EqualTo(Bytes(a)));

            // A plot a quarter of a 32 m cell takes a quarter of the cell's wear.
            NumberLayer one = SoilFertility.Depletion(Set());
            one.CellOf(0f, 0f, out int i, out int j);
            SoilFertility.Wear(one, SoilUse.Square(1, one.CellX(i), one.CellZ(j), 8f, 0f), 1f);
            one.Flush();
            Assert.That(one.Get(i, j), Is.EqualTo(0.25f).Within(1e-5f));
        }

        [Test]
        public void RebuildCombinesNaturalDepletionAndContamination()
        {
            NumberLayerSet set = Set();
            NumberLayer natural = SoilFertility.Natural(set);
            SoilFertility.RebuildNatural(natural, (x, z) => Level(x < 0f ? GeologyUnit.Alluvium : GeologyUnit.DuneSand), SoilClimate.Temperate);
            NumberLayer depletion = SoilFertility.Depletion(set);
            depletion.CellOf(-500f, 0f, out int i, out int j);
            depletion.Set(i, j, 0.3f);
            NumberLayer contamination = GroundContamination.Layer(set);
            contamination.Splat(-500f, 500f, 40f, 1f, NumberFalloff.Flat, NumberCombine.Replace);

            NumberLayer fertility = SoilFertility.Layer(set);
            SoilFertility.Rebuild(fertility, natural, depletion, contamination);
            float clean = fertility.Sample(-500f, -500f);
            Assert.That(clean, Is.EqualTo(0.9f).Within(1e-4f));
            Assert.That(fertility.Get(i, j), Is.EqualTo(0.6f).Within(1e-4f));
            Assert.That(fertility.Nearest(-500f, 500f), Is.EqualTo(0.36f).Within(1e-3f));
            Assert.That(fertility.Sample(500f, 0f), Is.LessThan(0.2f));
        }

        [Test]
        public void YieldAndDevelopment()
        {
            Assert.That(SoilFertility.YieldPermille(SoilFertility.Prime), Is.EqualTo(1000));
            Assert.That(SoilFertility.YieldPermille(1f), Is.EqualTo(1000));
            Assert.That(SoilFertility.YieldPermille(SoilFertility.Prime / 2f), Is.EqualTo(500));
            Assert.That(SoilFertility.YieldPermille(0f), Is.EqualTo(0));
            Assert.That(SoilFertility.DevelopmentPermille(SoilFertility.Good), Is.EqualTo(1000));
            Assert.That(SoilFertility.DevelopmentPermille(0f), Is.EqualTo(250));
            Assert.That(SoilFertility.DevelopmentPermille(SoilFertility.Good / 2f), Is.EqualTo(625));
        }

        [Test]
        public void TheDepletionIsSavedAndReadBack()
        {
            NumberLayerSet set = Set();
            NumberLayer depletion = SoilFertility.Depletion(set);
            SoilFertility.StepMonth(depletion, new[] { SoilUse.Square(4, 100f, 100f, 60f, 0.5f) });
            SoilFertility.Layer(set); // derived: not written
            byte[] saved;
            using (var stream = new MemoryStream())
            {
                using (var w = new BinaryWriter(stream)) set.Write(w);
                saved = stream.ToArray();
            }

            NumberLayerSet loaded = Set();
            using (var r = new BinaryReader(new MemoryStream(saved))) loaded.Read(r);
            NumberLayer back = SoilFertility.ExistingDepletion(loaded);
            Assert.That(back, Is.Not.Null);
            Assert.That(back.Sample(100f, 100f), Is.EqualTo(depletion.Sample(100f, 100f)));
            Assert.That(loaded.Get(SoilFertility.LayerName), Is.Null, "the derived layer is rebuilt, not saved");
        }
    }
}
