using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using OpenSkylines.Core.Terrain.Layers;

namespace OpenSkylines.Tests
{
    /// <summary>Ground contamination (issue #113): build-up, slow fading, effects on building, clean-up, old industry, saving.</summary>
    public class GroundContaminationTests
    {
        // A 2000 m square map with 8 m cells, centred on the origin.
        static NumberLayerSet Set() => new NumberLayerSet(-1000f, -1000f, 2000f, 2000f, 8f);

        static ContaminationSource Plant(ulong id, float x, float z, int pollutionClass = 3) =>
            new ContaminationSource(ContaminationSourceKind.Industry, id, x, z, 40f, GroundContamination.IndustryPerYear(pollutionClass));

        [Test]
        public void TheLayerIsSavedWithSixteenMetreCells()
        {
            NumberLayerSet set = Set();
            NumberLayer layer = GroundContamination.Layer(set);
            Assert.That(layer.Kind, Is.EqualTo(NumberLayerKind.Saved));
            Assert.That(layer.CellSize, Is.EqualTo(16f));
            Assert.That(GroundContamination.Layer(set), Is.SameAs(layer), "asked again, the same layer");
            Assert.That(GroundContamination.Existing(Set()), Is.Null, "nothing until a system makes it");
        }

        [Test]
        public void MonthlyKeepHalvesInTheHalfLife()
        {
            double kept = Math.Pow(GroundContamination.MonthlyKeep, 12 * GroundContamination.HalfLifeYears);
            Assert.That(kept, Is.EqualTo(0.5).Within(1e-4));
        }

        [Test]
        public void AHeavyPlantReachesTheInterventionValueInAboutTwentyYears()
        {
            NumberLayer layer = GroundContamination.Layer(Set());
            // (8, 8) is a cell centre.
            var sources = new[] { Plant(1, 8f, 8f) };
            int months = 0;
            while (layer.Sample(8f, 8f) < GroundContamination.Intervention && months < 1200)
            {
                GroundContamination.StepMonth(layer, sources);
                months++;
            }

            Assert.That(months / 12f, Is.InRange(18f, 22f));
            Assert.That(layer.Sample(200f, 8f), Is.EqualTo(0f), "nothing far from the plant");
            Assert.That(layer.Sample(36f, 8f), Is.GreaterThan(0f).And.LessThan(layer.Sample(8f, 8f)), "less towards its edge");
        }

        [Test]
        public void CleanIndustryLeavesNothing()
        {
            NumberLayer layer = GroundContamination.Layer(Set());
            Assert.That(GroundContamination.StepMonth(layer, new[] { Plant(1, 0f, 0f, pollutionClass: 0) }), Is.EqualTo(0));
            Assert.That(layer.IsEmpty);
        }

        [Test]
        public void ContaminationLeftAloneFadesVerySlowly()
        {
            NumberLayer layer = GroundContamination.Layer(Set());
            layer.Splat(0f, 0f, 50f, 2f, NumberFalloff.Flat, NumberCombine.Replace);
            for (int m = 0; m < 120; m++) GroundContamination.StepMonth(layer, null);
            Assert.That(layer.Sample(0f, 0f), Is.EqualTo(2f * Math.Pow(GroundContamination.MonthlyKeep, 120)).Within(1e-4));
            Assert.That(layer.Sample(0f, 0f), Is.GreaterThan(1.6f), "ten years take off less than a fifth");
        }

        [Test]
        public void TheOrderSourcesComeInDoesNotMatter()
        {
            var sources = new List<ContaminationSource>
            {
                Plant(3, 10f, 4f), Plant(1, 20f, -6f), Plant(2, -12f, 3f),
                new ContaminationSource(ContaminationSourceKind.Fuel, 9, 5f, 5f, 12f, GroundContamination.FuelPerYear),
                new ContaminationSource(ContaminationSourceKind.Landfill, 4, 0f, 30f, 60f, GroundContamination.LandfillPerYear),
            };

            NumberLayer a = GroundContamination.Layer(Set()), b = GroundContamination.Layer(Set());
            var reversed = new List<ContaminationSource>(sources);
            reversed.Reverse();
            for (int m = 0; m < 24; m++)
            {
                GroundContamination.StepMonth(a, sources);
                GroundContamination.StepMonth(b, reversed);
            }

            Assert.That(Bytes(b), Is.EqualTo(Bytes(a)));
        }

        [Test]
        public void HomesAndFarmsShunContaminatedGround()
        {
            Assert.That(GroundContamination.SensitivePermille(0f), Is.EqualTo(1000));
            Assert.That(GroundContamination.SensitivePermille(GroundContamination.Target), Is.EqualTo(1000));
            Assert.That(GroundContamination.SensitivePermille(0.55f), Is.EqualTo(500));
            Assert.That(GroundContamination.SensitivePermille(GroundContamination.Intervention), Is.EqualTo(0));
            Assert.That(GroundContamination.SensitivePermille(5f), Is.EqualTo(0));
            Assert.That(GroundContamination.TolerantPermille(5f), Is.EqualTo(500), "shops and offices mind less");
            Assert.That(GroundContamination.HomeAttractionPermille(5f), Is.EqualTo(250));
            Assert.That(GroundContamination.HomeAttractionPermille(0f), Is.EqualTo(1000));
        }

        [Test]
        public void LevelsFollowTheTargetAndInterventionValues()
        {
            Assert.That(GroundContamination.LevelOf(0.05f), Is.EqualTo(ContaminationLevel.Clean));
            Assert.That(GroundContamination.LevelOf(0.2f), Is.EqualTo(ContaminationLevel.Slight));
            Assert.That(GroundContamination.LevelOf(0.7f), Is.EqualTo(ContaminationLevel.Contaminated));
            Assert.That(GroundContamination.LevelOf(1.5f), Is.EqualTo(ContaminationLevel.Serious));
        }

        [Test]
        public void CleanUpCostsWhatItRemovesAndClearsTheCells()
        {
            NumberLayer layer = GroundContamination.Layer(Set());
            Assert.That(GroundContamination.Quote(layer, 0f, 0f, 50f, out _, out int none), Is.EqualTo(0), "clean ground costs nothing");
            Assert.That(none, Is.EqualTo(0));

            layer.Splat(0f, 0f, 40f, 1f, NumberFalloff.Flat, NumberCombine.Replace);
            long cost = GroundContamination.Quote(layer, 0f, 0f, 60f, out double removed, out int cells);
            Assert.That(cells, Is.GreaterThan(10));
            Assert.That(removed, Is.EqualTo(cells * 16.0 * 16.0).Within(1e-3), "every cell held 1");
            Assert.That(cost, Is.EqualTo(GroundContamination.CleanUpSetUpCents + (long)Math.Round(removed * GroundContamination.CleanUpCentsPerIndexSquareMetre)));

            Assert.That(GroundContamination.CleanUp(layer, 0f, 0f, 60f), Is.EqualTo(cells));
            Assert.That(layer.Sample(0f, 0f), Is.EqualTo(0f));
            layer.Compact();
            Assert.That(layer.IsEmpty);
        }

        [Test]
        public void ATinyCleanUpStillTakesTheNearestCell()
        {
            NumberLayer layer = GroundContamination.Layer(Set());
            layer.CellOf(5f, 5f, out int i, out int j);
            layer.Set(i, j, 2f);
            Assert.That(GroundContamination.CleanUp(layer, 5f, 5f, 0f), Is.EqualTo(1));
            Assert.That(layer.Get(i, j), Is.EqualTo(0f));
        }

        [Test]
        public void OldIndustrySeedsOnlyRaises()
        {
            NumberLayer layer = GroundContamination.Layer(Set());
            layer.CellOf(-100f, 0f, out int hi, out int hj);
            layer.Set(hi, hj, 3f);
            // West of x = 0 heavy industry, east light.
            int raised = GroundContamination.Seed(layer, new LayerArea(-200f, -50f, 200f, 50f),
                (x, z) => GroundContamination.OldIndustry(x < 0f ? (byte)LandUseClassHeavy : (byte)LandUseClassLight));
            Assert.That(raised, Is.GreaterThan(0));
            Assert.That(layer.Nearest(-50f, 0f), Is.EqualTo(1.2f));
            Assert.That(layer.Nearest(50f, 0f), Is.EqualTo(0.25f));
            Assert.That(layer.Get(hi, hj), Is.EqualTo(3f), "worse ground stays as it was");
            Assert.That(layer.Nearest(500f, 0f), Is.EqualTo(0f), "outside the area untouched");
            Assert.That(GroundContamination.OldIndustry(1), Is.EqualTo(0f), "homes leave nothing");
        }

        [Test]
        public void ContaminationComesBackFromASave()
        {
            NumberLayerSet set = Set();
            NumberLayer layer = GroundContamination.Layer(set);
            for (int m = 0; m < 36; m++) GroundContamination.StepMonth(layer, new[] { Plant(1, 100f, -50f) });

            var stream = new MemoryStream();
            set.Write(new BinaryWriter(stream));
            NumberLayerSet loaded = Set();
            NumberLayer kept = GroundContamination.Layer(loaded);
            stream.Position = 0;
            loaded.Read(new BinaryReader(stream));
            Assert.That(GroundContamination.Layer(loaded), Is.SameAs(kept), "filled in place");
            Assert.That(Bytes(kept), Is.EqualTo(Bytes(layer)));
        }

        [Test]
        public void TheRampHidesCleanGroundAndDarkensWithContamination()
        {
            NumberRamp ramp = GroundContamination.Ramp();
            Assert.That(ramp.Colour(0f) & 0xFFu, Is.EqualTo(0u), "clean ground shows through");
            Assert.That(ramp.Colour(1f) & 0xFFu, Is.EqualTo(0xFFu));
            Assert.That(Brightness(ramp.Rgb(3f)), Is.LessThan(Brightness(ramp.Rgb(0.3f))));
        }

        // LandUse's values (not linked into the .NET tests: it uses UnityEngine).
        const int LandUseClassLight = 3, LandUseClassHeavy = 4;

        static int Brightness(int rgb) => (rgb >> 16 & 0xFF) + (rgb >> 8 & 0xFF) + (rgb & 0xFF);

        static byte[] Bytes(NumberLayer layer)
        {
            var stream = new MemoryStream();
            layer.Write(new BinaryWriter(stream));
            return stream.ToArray();
        }
    }
}
