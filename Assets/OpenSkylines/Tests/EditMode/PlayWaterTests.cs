using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Terrain.Layers;

namespace OpenSkylines.Tests
{
    /// <summary>Water that changes in play (issue #392): wet area from the ground, level-to-volume table, barriers, saving.</summary>
    public class PlayWaterTests
    {
        const int N = 101;
        const float Cell = 10f;

        /// <summary>A layer over a 1 km square of ground heights (by sample), origin at (0, 0).</summary>
        static PlayWater Over(float[] ground) => new PlayWater(N, N, 0f, 0f, Cell, (i, j) => ground[j * N + i]);

        static float[] Ground(Func<int, int, float> f)
        {
            var g = new float[N * N];
            for (int j = 0; j < N; j++)
            for (int i = 0; i < N; i++)
                g[j * N + i] = f(i, j);
            return g;
        }

        // A round hollow, 0 m at (50, 50), 1 m ten samples (100 m) out.
        static float[] Bowl() => Ground((i, j) => ((i - 50) * (i - 50) + (j - 50) * (j - 50)) * 0.01f);

        [Test]
        public void ABodyFillsTheHollowUpToItsLevel()
        {
            PlayWater water = Over(Bowl());
            WaterBody body = water.Add(WaterBodyKind.Reservoir, 50, 50, 0, 0, N - 1, N - 1, fullLevel: 1f, level: 0.5f);

            Assert.That(body.Id, Is.EqualTo(1));
            Assert.That(water.SurfaceAt(50, 50), Is.EqualTo(0.5f));
            Assert.That(water.SurfaceAt(55, 50), Is.EqualTo(0.5f), "0.25 m ground under 0.5 m water");
            Assert.That(float.IsNaN(water.SurfaceAt(58, 50)), Is.True, "0.64 m ground stands above the water");
            Assert.That(water.BodyAt(50, 50), Is.EqualTo(body.Id));
            Assert.That(water.BodyAt(58, 50), Is.EqualTo(0));
            Assert.That(water.BankAt(58, 50), Is.GreaterThan(0f), "covered when full, bare now");
            Assert.That(water.BankAt(70, 50), Is.EqualTo(0f), "never covered");
            Assert.That(water.BankAt(50, 50), Is.EqualTo(0f), "under water");
        }

        [Test]
        public void TheTableTurnsVolumeIntoLevelAndBack()
        {
            PlayWater water = Over(Bowl());
            WaterBody body = water.Add(WaterBodyKind.Reservoir, 50, 50, 0, 0, N - 1, N - 1, 1f, 1f);
            LevelVolumeTable t = body.Table;

            Assert.That(t.Bottom, Is.EqualTo(0f));
            Assert.That(t.Top, Is.EqualTo(1f));
            Assert.That(t.Rows, Is.EqualTo(5), "every 0.25 m from 0 to 1");
            // A paraboloid of depth 1 m and radius 100 m holds pi * 100^2 / 2 m^3.
            Assert.That(t.FullVolume, Is.EqualTo(Math.PI * 100 * 100 / 2).Within(3).Percent);
            Assert.That(t.AreaAt(1f), Is.EqualTo(Math.PI * 100 * 100).Within(5).Percent);
            Assert.That(t.VolumeAt(0f), Is.EqualTo(0d));
            for (float level = 0.1f; level < 1f; level += 0.13f)
            {
                Assert.That(t.LevelAt(t.VolumeAt(level)), Is.EqualTo(level).Within(1e-4f));
            }

            Assert.That(t.LevelAt(-5d), Is.EqualTo(0f));
            Assert.That(t.LevelAt(t.FullVolume * 10), Is.EqualTo(1f), "more than it holds spills");

            water.SetVolume(body.Id, t.FullVolume / 2);
            Assert.That(body.Volume, Is.EqualTo(t.FullVolume / 2).Within(1e-3).Percent);
            Assert.That(body.Level, Is.GreaterThan(0.5f).And.LessThan(1f), "half the volume of a bowl stands above half its depth");
        }

        [Test]
        public void LevelsAreClampedBetweenTheBottomAndTheFullLevel()
        {
            PlayWater water = Over(Bowl());
            WaterBody body = water.Add(WaterBodyKind.Reservoir, 50, 50, 0, 0, N - 1, N - 1, 1f, 7f);
            Assert.That(body.Level, Is.EqualTo(1f));
            water.SetLevel(body.Id, -3f);
            Assert.That(body.Level, Is.EqualTo(0f));
            Assert.That(float.IsNaN(water.SurfaceAt(50, 50)), Is.True, "empty");
            Assert.That(body.Volume, Is.EqualTo(0d));
        }

        [Test]
        public void OnlyGroundJoinedToTheSeedBelowTheLevelIsWet()
        {
            // Two hollows 40 samples apart with a 2 m ridge between them.
            float[] g = Ground((i, j) =>
            {
                float a = ((i - 30) * (i - 30) + (j - 50) * (j - 50)) * 0.01f;
                float b = ((i - 70) * (i - 70) + (j - 50) * (j - 50)) * 0.01f;
                return Math.Min(Math.Min(a, b), 2f);
            });
            PlayWater water = Over(g);
            WaterBody body = water.Add(WaterBodyKind.Reservoir, 30, 50, 0, 0, N - 1, N - 1, 1.5f, 1.5f);
            Assert.That(water.SurfaceAt(30, 50), Is.EqualTo(1.5f));
            Assert.That(float.IsNaN(water.SurfaceAt(70, 50)), Is.True, "the other hollow is not joined below the ridge");

            water.SetFullLevel(body.Id, 2.5f);
            water.SetLevel(body.Id, 2.5f);
            Assert.That(water.SurfaceAt(70, 50), Is.EqualTo(2.5f), "over the ridge both fill");
            water.SetLevel(body.Id, 1f);
            Assert.That(float.IsNaN(water.SurfaceAt(70, 50)), Is.True,
                "below the ridge the far hollow is cut off again; what it would keep is not modelled (one flat level, not a fluid simulation)");
            Assert.That(water.FillLevelAt(70, 50, out int owner), Is.EqualTo(2f));
            Assert.That(owner, Is.EqualTo(body.Id));
        }

        [Test]
        public void TheSeedRunsDownhillToTheBottom()
        {
            PlayWater water = Over(Bowl());
            WaterBody body = water.Add(WaterBodyKind.Basin, 56, 47, 0, 0, N - 1, N - 1, 1f, 1f);
            Assert.That(body.Table.Bottom, Is.EqualTo(0f));
            Assert.That(water.SurfaceAt(50, 50), Is.EqualTo(1f));
        }

        // A trough along X: 0 m along j = 50, rising 0.5 m a sample to either side.
        static float[] Trough() => Ground((i, j) => Math.Abs(j - 50) * 0.5f);

        [Test]
        public void TheBarrierHoldsTheWaterBack()
        {
            PlayWater water = Over(Trough());
            var wall = new List<(int i, int j)>();
            for (int j = 0; j < N; j++) wall.Add((60, j));
            WaterBody body = water.Add(WaterBodyKind.Reservoir, 20, 50, 0, 0, N - 1, N - 1, 2f, 2f, wall);
            Assert.That(water.SurfaceAt(59, 50), Is.EqualTo(2f));
            Assert.That(float.IsNaN(water.SurfaceAt(60, 50)), Is.True, "the wall itself");
            Assert.That(float.IsNaN(water.SurfaceAt(61, 50)), Is.True, "below the dam");

            // The wall taken down: the water runs on along the trough to the edge of the extent.
            water.SetBarrier(body.Id, null);
            Assert.That(water.SurfaceAt(90, 50), Is.EqualTo(2f));
        }

        [Test]
        public void TheExtentBoundsTheWater()
        {
            PlayWater water = Over(Trough());
            water.Add(WaterBodyKind.Canal, 20, 50, 10, 40, 40, 60, 2f, 2f);
            Assert.That(water.SurfaceAt(40, 50), Is.EqualTo(2f));
            Assert.That(float.IsNaN(water.SurfaceAt(41, 50)), Is.True);
            Assert.That(float.IsNaN(water.SurfaceAt(9, 50)), Is.True);
        }

        [Test]
        public void TheLowerIdKeepsSharedGroundAndOthersSpreadWhenItGoes()
        {
            PlayWater water = Over(Trough());
            WaterBody first = water.Add(WaterBodyKind.Reservoir, 20, 50, 0, 0, 50, N - 1, 2f, 2f);
            WaterBody second = water.Add(WaterBodyKind.Reservoir, 80, 50, 0, 0, N - 1, N - 1, 3f, 3f);
            Assert.That(water.SurfaceAt(20, 50), Is.EqualTo(2f), "the first body's water");
            Assert.That(water.SurfaceAt(80, 50), Is.EqualTo(3f));
            Assert.That(water.BodyAt(30, 50), Is.EqualTo(first.Id));

            Assert.That(water.Remove(first.Id), Is.True);
            Assert.That(water.SurfaceAt(20, 50), Is.EqualTo(3f), "the second spreads into the ground the first held");
            Assert.That(water.Get(first.Id), Is.Null);
            Assert.That(water.Add(WaterBodyKind.Basin, 5, 5, 0, 0, 10, 10, 1f, 1f).Id, Is.EqualTo(3), "ids are never reused");
            Assert.That(water.Bodies.Count, Is.EqualTo(2));
            Assert.That(second.Id, Is.EqualTo(2));
        }

        [Test]
        public void ChangedGroundIsWorkedOutAgain()
        {
            float[] g = Bowl();
            PlayWater water = Over(g);
            WaterBody body = water.Add(WaterBodyKind.Reservoir, 50, 50, 0, 0, N - 1, N - 1, 1f, 1f);
            double before = body.Table.FullVolume;
            var areas = new List<LayerArea>();
            water.Changed += areas.Add;

            // Fill the middle of the hollow up to 0.9 m.
            for (int j = 45; j <= 55; j++)
            for (int i = 45; i <= 55; i++)
                g[j * N + i] = Math.Max(g[j * N + i], 0.9f);
            water.GroundChanged(450f, 450f, 550f, 550f);

            Assert.That(body.Table.FullVolume, Is.LessThan(before));
            Assert.That(body.Table.Bottom, Is.EqualTo(0.36f).Within(1e-4f), "the old bottom is filled in; the water gathers in the ring beside it");
            Assert.That(water.SurfaceAt(56, 50), Is.EqualTo(1f));
            Assert.That(areas.Count, Is.EqualTo(1));

            // Ground changed far away leaves it alone.
            water.GroundChanged(-500f, -500f, -400f, -400f);
            Assert.That(areas.Count, Is.EqualTo(1));
        }

        [Test]
        public void ViewsAreToldToRedrawEveryDrawStep()
        {
            PlayWater water = Over(Bowl());
            WaterBody body = water.Add(WaterBodyKind.Reservoir, 50, 50, 0, 0, N - 1, N - 1, 1f, 0.5f);
            int redraws = 0;
            water.Changed += _ => redraws++;
            uint revision = water.Revision;

            water.SetLevel(body.Id, 0.55f);
            Assert.That(water.Revision, Is.Not.EqualTo(revision), "readers that cache see every change");
            Assert.That(redraws, Is.EqualTo(0), "a small move is not drawn yet");
            water.SetLevel(body.Id, 0.76f);
            Assert.That(redraws, Is.EqualTo(1));
            water.SetLevel(body.Id, 0.76f);
            Assert.That(redraws, Is.EqualTo(1), "no change, no notice");
        }

        [Test]
        public void SavingKeepsTheBodiesAndRebuildsTheSameWater()
        {
            float[] g = Trough();
            PlayWater water = Over(g);
            var wall = new List<(int i, int j)> { (60, 49), (60, 50), (60, 51), (60, 52), (60, 48) };
            water.Add(WaterBodyKind.Reservoir, 20, 50, 0, 0, N - 1, N - 1, 1.2f, 0.8f, wall);
            water.Remove(water.Add(WaterBodyKind.Basin, 90, 90, 80, 80, 100, 100, 1f, 1f).Id);
            water.Add(WaterBodyKind.Flood, 90, 50, 70, 0, N - 1, N - 1, 0.6f, 0.4f);

            var stream = new MemoryStream();
            water.Write(new BinaryWriter(stream));
            byte[] bytes = stream.ToArray();

            PlayWater loaded = Over(g);
            loaded.Add(WaterBodyKind.Basin, 5, 5, 0, 0, 10, 10, 1f, 1f); // replaced by the save
            loaded.Read(new BinaryReader(new MemoryStream(bytes)));

            Assert.That(loaded.Count, Is.EqualTo(2));
            for (int k = 0; k < water.Count; k++)
            {
                WaterBody a = water.Bodies[k], b = loaded.Bodies[k];
                Assert.That(b.Id, Is.EqualTo(a.Id));
                Assert.That(b.Kind, Is.EqualTo(a.Kind));
                Assert.That(b.Level, Is.EqualTo(a.Level));
                Assert.That(b.FullLevel, Is.EqualTo(a.FullLevel));
                Assert.That(b.Barrier, Is.EqualTo(a.Barrier));
                Assert.That(b.Table.FullVolume, Is.EqualTo(a.Table.FullVolume));
            }

            for (int j = 0; j < N; j++)
            for (int i = 0; i < N; i++)
            {
                float x = water.FillLevelAt(i, j, out int ox), y = loaded.FillLevelAt(i, j, out int oy);
                Assert.That(BitConverter.SingleToInt32Bits(y), Is.EqualTo(BitConverter.SingleToInt32Bits(x)));
                Assert.That(oy, Is.EqualTo(ox));
            }

            // The same bytes again from what was read.
            var again = new MemoryStream();
            loaded.Write(new BinaryWriter(again));
            Assert.That(again.ToArray(), Is.EqualTo(bytes));

            Assert.That(loaded.Add(WaterBodyKind.Basin, 5, 5, 0, 0, 10, 10, 1f, 1f).Id, Is.EqualTo(4), "the next id is kept");
        }

        [Test]
        public void ClearLeavesOnlyTheMapsWater()
        {
            PlayWater water = Over(Bowl());
            water.Add(WaterBodyKind.Reservoir, 50, 50, 0, 0, N - 1, N - 1, 1f, 1f);
            water.Clear();
            Assert.That(water.Count, Is.EqualTo(0));
            Assert.That(water.TileCount, Is.EqualTo(0));
            Assert.That(float.IsNaN(water.SurfaceAt(50, 50)), Is.True);
        }

        [Test]
        public void TooLargeAnExtentIsRefused()
        {
            var water = new PlayWater(5000, 5000, 0f, 0f, 1f, (i, j) => 0f);
            Assert.Throws<ArgumentException>(() => water.Add(WaterBodyKind.Reservoir, 10, 10, 0, 0, 4999, 4999, 1f, 1f));
        }
    }
}
