using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Terrain.Layers;

namespace OpenSkylines.Tests
{
    /// <summary>Number layers (issue #108): cells, blending, sparse tiles, operations, the set, saving and colour ramps.</summary>
    public class NumberLayerTests
    {
        // A 2000 m by 1200 m map with 8 m cells, centred on the origin.
        const float OriginX = -1000f, OriginZ = -600f, Width = 2000f, Length = 1200f, MapCell = 8f;

        static NumberLayer Layer(int shift = 1, NumberLayerKind kind = NumberLayerKind.Saved, float baseline = 0f, float min = float.NegativeInfinity, float max = float.PositiveInfinity) =>
            new NumberLayer("test", kind, OriginX, OriginZ, Width, Length, MapCell, shift, baseline, min, max);

        static NumberLayerSet Set() => new NumberLayerSet(OriginX, OriginZ, Width, Length, MapCell);

        [Test]
        public void CellSizeFollowsTheSignedShift()
        {
            Assert.That(Layer(0).CellSize, Is.EqualTo(8f));
            Assert.That(Layer(2).CellSize, Is.EqualTo(32f));
            Assert.That(Layer(-3).CellSize, Is.EqualTo(1f));
            Assert.That(Layer(1).CellsX, Is.EqualTo(2000 / 16 + 1));
            Assert.That(Layer(1).CellsZ, Is.EqualTo(1200 / 16 + 1));
            Assert.Throws<ArgumentOutOfRangeException>(() => Layer(-4), "0.5 m cells are finer than any layer may be");
            Assert.That(NumberLayer.CellShiftFor(8f, 16f), Is.EqualTo(1));
            Assert.That(NumberLayer.CellShiftFor(8f, 2f), Is.EqualTo(-2));
            Assert.That(NumberLayer.CellShiftFor(8f, 0.1f), Is.EqualTo(-3), "never under 1 m");
        }

        [Test]
        public void EmptyLayerReadsTheBaselineAndHoldsNoTiles()
        {
            NumberLayer layer = Layer(baseline: 35f);
            Assert.That(layer.IsEmpty);
            Assert.That(layer.Sample(123f, -45f), Is.EqualTo(35f));
            Assert.That(layer.Get(-5, 99999), Is.EqualTo(35f));
            layer.Set(3, 3, 35f);
            Assert.That(layer.TileCount, Is.EqualTo(0), "writing the baseline makes no tile");
        }

        [Test]
        public void SampleBlendsBilinearly()
        {
            NumberLayer layer = Layer(1);
            layer.Set(10, 10, 100f);
            float x = layer.CellX(10), z = layer.CellZ(10);
            Assert.That(layer.Sample(x, z), Is.EqualTo(100f).Within(1e-4f));
            Assert.That(layer.Sample(x + 8f, z), Is.EqualTo(50f).Within(1e-4f), "halfway to the next cell");
            Assert.That(layer.Sample(x + 8f, z + 8f), Is.EqualTo(25f).Within(1e-4f));
            Assert.That(layer.Sample(x + 16f, z), Is.EqualTo(0f).Within(1e-4f));
            Assert.That(layer.Nearest(x + 7f, z), Is.EqualTo(100f));
        }

        [Test]
        public void AddPointKeepsTheTotalAndReadsBackWhereItWasAdded()
        {
            NumberLayer layer = Layer(1);
            layer.AddPoint(13.7f, -21.2f, 80f);
            Assert.That(layer.Sample(13.7f, -21.2f), Is.GreaterThan(0f));
            Assert.That(Total(layer), Is.EqualTo(80f).Within(1e-3f));
        }

        [Test]
        public void SplatFallsOffAndCombines()
        {
            NumberLayer layer = Layer(0);
            int written = layer.Splat(0f, 0f, 40f, 10f, NumberFalloff.Linear);
            Assert.That(written, Is.GreaterThan(50));
            Assert.That(layer.Sample(0f, 0f), Is.EqualTo(10f).Within(1e-4f));
            Assert.That(layer.Sample(24f, 0f), Is.EqualTo(4f).Within(1e-4f));
            Assert.That(layer.Sample(48f, 0f), Is.EqualTo(0f));

            layer.Splat(0f, 0f, 40f, 6f, NumberFalloff.Flat, NumberCombine.Max);
            Assert.That(layer.Sample(0f, 0f), Is.EqualTo(10f).Within(1e-4f), "max keeps the larger");
            Assert.That(layer.Sample(24f, 0f), Is.EqualTo(6f).Within(1e-4f));

            layer.Splat(0f, 0f, 40f, 1f, NumberFalloff.Flat, NumberCombine.Replace);
            Assert.That(layer.Sample(0f, 0f), Is.EqualTo(1f));
        }

        [Test]
        public void TinySplatIsNotLostBetweenCells()
        {
            NumberLayer layer = Layer(2);
            layer.Splat(5f, 5f, 1f, 12f);
            Assert.That(Total(layer), Is.EqualTo(12f).Within(1e-4f));
        }

        [Test]
        public void ValuesAreClampedToTheRange()
        {
            NumberLayer layer = Layer(min: 0f, max: 100f);
            layer.Add(4, 4, -5f);
            Assert.That(layer.Get(4, 4), Is.EqualTo(0f));
            layer.Add(4, 4, 500f);
            Assert.That(layer.Get(4, 4), Is.EqualTo(100f));
            layer.Set(4, 4, float.NaN);
            Assert.That(layer.Get(4, 4), Is.EqualTo(0f), "NaN reads as the baseline");
        }

        [Test]
        public void DecayFadesTowardsTheBaselineAndFreesTiles()
        {
            NumberLayer layer = Layer(baseline: 10f);
            layer.Set(1, 1, 30f);
            layer.Set(100, 50, 0f);
            Assert.That(layer.TileCount, Is.EqualTo(2));
            layer.Decay(0.5f);
            Assert.That(layer.Get(1, 1), Is.EqualTo(20f));
            Assert.That(layer.Get(100, 50), Is.EqualTo(5f));
            for (int n = 0; n < 40; n++) layer.Decay(0.5f);
            Assert.That(layer.IsEmpty, "every tile back at the baseline is freed");
            Assert.That(layer.Get(1, 1), Is.EqualTo(10f));
        }

        [Test]
        public void DiffuseSpreadsAcrossTilesAndKeepsTheTotal()
        {
            NumberLayer layer = Layer(0);
            // On the last column of the first tile, so it must spread into the next tile.
            layer.Set(NumberLayer.TileSize - 1, 5, 100f);
            float before = Total(layer);
            for (int n = 0; n < 10; n++) layer.Diffuse(0.2f);
            Assert.That(layer.Get(NumberLayer.TileSize, 5), Is.GreaterThan(0f));
            Assert.That(layer.Get(NumberLayer.TileSize - 1, 5), Is.LessThan(100f));
            Assert.That(layer.TileCount, Is.EqualTo(2));
            Assert.That(Total(layer), Is.EqualTo(before).Within(1e-2f));
        }

        [Test]
        public void DiffuseAtTheMapsEdgeLosesNothing()
        {
            NumberLayer layer = Layer(1);
            layer.Set(0, 0, 50f);
            for (int n = 0; n < 5; n++) layer.Diffuse(0.25f);
            Assert.That(Total(layer), Is.EqualTo(50f).Within(1e-3f));
        }

        [Test]
        public void FillKeepsEmptyTilesFree()
        {
            NumberLayer layer = Layer(0, NumberLayerKind.Derived);
            layer.Fill((x, z) => x < -900f && z < -500f ? 1f : 0f);
            Assert.That(layer.TileCount, Is.EqualTo(1));
            Assert.That(layer.Nearest(-950f, -550f), Is.EqualTo(1f));
            Assert.That(layer.Nearest(0f, 0f), Is.EqualTo(0f));
        }

        [Test]
        public void MeanAveragesTheCellsInAnArea()
        {
            NumberLayer layer = Layer(0);
            layer.Fill((x, z) => x >= 0f ? 10f : 0f);
            Assert.That(layer.Mean(new LayerArea(-40f, -40f, 40f - 8f, 40f)), Is.EqualTo(5f).Within(1e-4f));
            Assert.That(layer.Mean(new LayerArea(1f, 1f, 2f, 2f)), Is.EqualTo(layer.Sample(1.5f, 1.5f)), "smaller than a cell reads the blend");
            layer.Range(out float low, out float high);
            Assert.That(low, Is.EqualTo(0f));
            Assert.That(high, Is.EqualTo(10f));
        }

        [Test]
        public void ChangesAreAnnouncedAndCounted()
        {
            NumberLayer layer = Layer(0);
            int raised = 0;
            LayerArea last = default;
            layer.Changed += area => { raised++; last = area; };
            uint revision = layer.Revision;
            layer.Set(2, 3, 1f);
            layer.Set(5, 6, 1f);
            Assert.That(layer.Revision, Is.GreaterThan(revision));
            Assert.That(raised, Is.EqualTo(0), "single cells wait for Flush");
            layer.Flush();
            Assert.That(raised, Is.EqualTo(1));
            Assert.That(last.MinX, Is.EqualTo(layer.CellX(2)));
            Assert.That(last.MaxZ, Is.EqualTo(layer.CellZ(6)));
            layer.Splat(0f, 0f, 30f, 1f);
            Assert.That(raised, Is.EqualTo(2));
        }

        [Test]
        public void SameOperationsGiveTheSameBytes()
        {
            Assert.That(Bytes(Run()), Is.EqualTo(Bytes(Run())));

            static NumberLayer Run()
            {
                NumberLayer layer = Layer(-1, min: 0f);
                for (int n = 0; n < 30; n++) layer.Splat(-900f + n * 61.3f, -500f + n * 37.1f, 25f + n, 3f + n * 0.7f, NumberFalloff.Smooth);
                layer.Diffuse(0.2f);
                layer.Decay(0.93f);
                layer.Diffuse(0.1f);
                return layer;
            }
        }

        [Test]
        public void WriteAndReadRoundTrip()
        {
            NumberLayer layer = Layer(1, baseline: 2f, min: 0f, max: 1000f);
            layer.Splat(100f, 100f, 80f, 50f);
            layer.Set(0, 0, 7f);
            byte[] bytes = Bytes(layer);
            using var reader = new BinaryReader(new MemoryStream(bytes));
            NumberLayer back = NumberLayer.Read(reader, OriginX, OriginZ, Width, Length, MapCell);
            Assert.That(back.Name, Is.EqualTo("test"));
            Assert.That(back.CellShift, Is.EqualTo(1));
            Assert.That(back.Baseline, Is.EqualTo(2f));
            Assert.That(back.Max, Is.EqualTo(1000f));
            Assert.That(back.TileCount, Is.EqualTo(layer.TileCount));
            Assert.That(Bytes(back), Is.EqualTo(bytes));
            Assert.That(back.Sample(103f, 97f), Is.EqualTo(layer.Sample(103f, 97f)));
        }

        [Test]
        public void TilesBroughtBackToTheBaselineAreNotWritten()
        {
            NumberLayer a = Layer(0), b = Layer(0);
            a.Set(3, 3, 4f);
            a.Set(3, 3, 0f);
            Assert.That(Bytes(a), Is.EqualTo(Bytes(b)));
            a.Compact();
            Assert.That(a.IsEmpty);
        }

        [Test]
        public void SetHandsOutOneLayerPerName()
        {
            NumberLayerSet set = Set();
            NumberLayer noise = set.GetOrCreate("noise", NumberLayerKind.Derived, 1, min: 0f);
            Assert.That(set.GetOrCreate("noise", NumberLayerKind.Derived, 1, min: 0f), Is.SameAs(noise));
            Assert.That(set.Get("noise"), Is.SameAs(noise));
            Assert.That(set.Get("missing"), Is.Null);
            Assert.That(set.GetOrCreateMetres("heat", NumberLayerKind.Derived, 30f).CellShift, Is.EqualTo(2));
            Assert.That(set.All.Select(l => l.Name).ToArray(), Is.EqualTo(new[] { "heat", "noise" }));
        }

        [Test]
        public void NewSettingsResampleTheOldValues()
        {
            NumberLayerSet set = Set();
            NumberLayer coarse = set.GetOrCreate("value", NumberLayerKind.Saved, 2);
            coarse.Fill((x, z) => 100f);
            NumberLayer fine = set.GetOrCreate("value", NumberLayerKind.Saved, 0);
            Assert.That(fine, Is.Not.SameAs(coarse));
            Assert.That(fine.CellShift, Is.EqualTo(0));
            Assert.That(fine.Sample(10f, 10f), Is.EqualTo(100f).Within(1e-3f));
            Assert.That(set.Get("value"), Is.SameAs(fine));
        }

        [Test]
        public void SetSavesOnlySavedLayersAndRefillsThemInPlace()
        {
            NumberLayerSet set = Set();
            NumberLayer dirt = set.GetOrCreate("contamination", NumberLayerKind.Saved, 0, min: 0f);
            NumberLayer noise = set.GetOrCreate("noise", NumberLayerKind.Derived, 0);
            dirt.Splat(0f, 0f, 30f, 9f);
            noise.Splat(0f, 0f, 30f, 60f);
            float saved = dirt.Sample(5f, 5f);

            var stream = new MemoryStream();
            using (var writer = new BinaryWriter(stream, System.Text.Encoding.UTF8, true)) set.Write(writer);

            dirt.Clear();
            NumberLayer other = set.GetOrCreate("other", NumberLayerKind.Saved, 0);
            other.Set(1, 1, 1f);
            stream.Position = 0;
            using (var reader = new BinaryReader(stream)) set.Read(reader);

            Assert.That(set.Get("contamination"), Is.SameAs(dirt), "an owner's reference stays good across a load");
            Assert.That(dirt.Sample(5f, 5f), Is.EqualTo(saved));
            Assert.That(other.IsEmpty, "a saved layer the save does not have is emptied");
            Assert.That(noise.IsEmpty, Is.False, "derived layers are left to their owners");
        }

        [Test]
        public void SetReadsLayersItHasNotMadeYet()
        {
            NumberLayerSet set = Set();
            set.GetOrCreate("contamination", NumberLayerKind.Saved, 1).Set(4, 4, 3f);
            var stream = new MemoryStream();
            using (var writer = new BinaryWriter(stream, System.Text.Encoding.UTF8, true)) set.Write(writer);

            NumberLayerSet loaded = Set();
            stream.Position = 0;
            using (var reader = new BinaryReader(stream)) loaded.Read(reader);
            Assert.That(loaded.Get("contamination").Get(4, 4), Is.EqualTo(3f));
            Assert.That(loaded.GetOrCreate("contamination", NumberLayerKind.Saved, 1).Get(4, 4), Is.EqualTo(3f), "its system then gets the loaded one");
        }

        [Test]
        public void RampBlendsBetweenStopsAndHidesTheBottom()
        {
            NumberRamp ramp = NumberRamp.Of(0f, (0f, 0x000000), (10f, 0xFF8000));
            Assert.That(ramp.Colour(0f), Is.EqualTo(0u), "at or below the hide value is transparent");
            Assert.That(ramp.Colour(float.NaN), Is.EqualTo(0u));
            Assert.That(ramp.Colour(5f), Is.EqualTo(0x804000FFu));
            Assert.That(ramp.Colour(99f), Is.EqualTo(0xFF8000FFu), "clamped past the top");
            Assert.That(ramp.Rgb(-3f), Is.EqualTo(0x000000));

            float[] legend = ramp.Legend(3).Select(s => s.Value).ToArray();
            Assert.That(legend, Is.EqualTo(new[] { 10f, 5f, 0f }));
            Assert.Throws<ArgumentException>(() => NumberRamp.Of(0f, (5f, 0), (5f, 0)));
        }

        [Test]
        public void ReadyMadeRampsSpanTheirRange()
        {
            NumberRamp noise = NumberRamp.Intensity(80f, 40f);
            Assert.That(noise.Low, Is.EqualTo(40f));
            Assert.That(noise.High, Is.EqualTo(80f));
            Assert.That(noise.Colour(40f), Is.EqualTo(0u));
            Assert.That(noise.Colour(60f) & 0xFF, Is.EqualTo(0xFFu));
            Assert.That(NumberRamp.Diverging(-1f, 0f, 1f).Rgb(0f), Is.EqualTo(0xF4F4F0));
            Assert.That(NumberRamp.Goodness(100f).Rgb(100f), Is.EqualTo(0x1B6B3A));
        }

        static float Total(NumberLayer layer)
        {
            double sum = 0;
            for (int j = 0; j < layer.CellsZ; j++)
            {
                for (int i = 0; i < layer.CellsX; i++)
                {
                    sum += layer.Get(i, j) - layer.Baseline;
                }
            }

            return (float)sum;
        }

        static byte[] Bytes(NumberLayer layer)
        {
            var stream = new MemoryStream();
            using (var writer = new BinaryWriter(stream)) layer.Write(writer);
            return stream.ToArray();
        }
    }
}
