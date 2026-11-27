using System;
using System.IO;
using NUnit.Framework;
using OpenSkylines.Core.Terrain;

namespace OpenSkylines.Tests
{
    /// <summary>The terrain detail layer on its own (issue #127): tiles, refining, shared edges, saving.</summary>
    public class TerrainDetailTests
    {
        // A 1000 m by 600 m map with 8 m cells, centred on the origin: not a whole number of 64 m tiles.
        static TerrainDetail Detail(float cell = 8f) => new TerrainDetail(-500f, -300f, 1000f, 600f, cell);

        [Test]
        public void EmptyReadsZeroEverywhere()
        {
            TerrainDetail d = Detail();
            Assert.That(d.TilesX, Is.EqualTo(16));
            Assert.That(d.TilesZ, Is.EqualTo(10));
            Assert.That(d.ResidualAt(12.3f, -45.6f), Is.EqualTo(0f));
            Assert.That(d.SpacingAt(0f, 0f), Is.EqualTo(0));
            Assert.That(d.FinestSpacingIn(-500f, -300f, 500f, 300f), Is.EqualTo(0));
        }

        [Test]
        public void SpacingsAreFinerThanTheMapsCells()
        {
            Assert.That(Detail(8f).Allows(4), Is.True);
            Assert.That(Detail(8f).Allows(3), Is.False);
            Assert.That(Detail(4f).Allows(4), Is.False, "a 4 m map gets only 2 and 1 m detail");
            Assert.That(Detail(4f).Allows(2), Is.True);
            Assert.That(Detail(8f).SpacingFor(3f), Is.EqualTo(2));
            Assert.That(Detail(4f).SpacingFor(10f), Is.EqualTo(2));
            Assert.That(Detail(16f).SpacingFor(0.3f), Is.EqualTo(1));
            Assert.Throws<ArgumentOutOfRangeException>(() => Detail().SetResidual(3, 0, 0, 1f));
        }

        [Test]
        public void TheBrushPicksItsResolutionFromItsSize()
        {
            Assert.That(Detail(8f).SpacingForBrush(16f), Is.EqualTo(2), "the smallest brush: about 8 samples across its radius");
            Assert.That(Detail(8f).SpacingForBrush(48f), Is.EqualTo(4));
            Assert.That(Detail(8f).SpacingForBrush(64f), Is.EqualTo(0), "the map's own 8 m cells are fine enough");
            Assert.That(Detail(8f).SpacingForBrush(400f), Is.EqualTo(0));
            Assert.That(Detail(8f).SpacingForBrush(4f), Is.EqualTo(1));
            Assert.That(Detail(4f).SpacingForBrush(24f), Is.EqualTo(2), "a 4 m map has no 4 m detail");
            Assert.That(Detail(4f).SpacingForBrush(32f), Is.EqualTo(0));
            Assert.That(Detail(16f).SpacingForBrush(120f), Is.EqualTo(4));
            Assert.That(Detail(16f).SpacingForBrush(128f), Is.EqualTo(0));
        }

        [Test]
        public void ASampleIsReadBackAndInterpolatedAround()
        {
            TerrainDetail d = Detail();
            // Sample (510, 310) at 1 m is world (10, 10), inside tile (7, 4).
            d.SetResidual(1, 510, 310, 2f);
            d.Commit();
            Assert.That(d.TileCount, Is.EqualTo(1));
            Assert.That(d.GetTile(7, 4).Spacing, Is.EqualTo(1));
            Assert.That(d.ResidualAt(10f, 10f), Is.EqualTo(2f));
            Assert.That(d.ResidualAt(10.5f, 10f), Is.EqualTo(1f).Within(1e-6f));
            Assert.That(d.ResidualAt(11f, 10f), Is.EqualTo(0f));
            Assert.That(d.Residual(1, 510, 310), Is.EqualTo(2f));
            Assert.That(d.SpacingAt(10f, 10f), Is.EqualTo(1));
            Assert.That(d.FinestSpacingIn(0f, 0f, 20f, 20f), Is.EqualTo(1));
            Assert.That(d.FinestSpacingIn(200f, 0f, 300f, 20f), Is.EqualTo(0));
        }

        [Test]
        public void RefiningKeepsTheSurface()
        {
            TerrainDetail d = Detail();
            // A 4 m bump at world (12, 12): sample (128, 78) at 4 m.
            d.SetResidual(4, 128, 78, 4f);
            float before = d.ResidualAt(13f, 11f);
            Assert.That(before, Is.EqualTo(4f * 0.75f * 0.75f).Within(1e-5f));

            // Writing one 1 m sample elsewhere in the tile refines it to 1 m.
            d.SetResidual(1, 540, 300, 0.5f);
            Assert.That(d.GetTile(8, 4).Spacing, Is.EqualTo(1));
            Assert.That(d.ResidualAt(13f, 11f), Is.EqualTo(before).Within(1e-5f));
            Assert.That(d.ResidualAt(12f, 12f), Is.EqualTo(4f));
        }

        [Test]
        public void EdgeSamplesGoIntoEveryTileThatHoldsThem()
        {
            TerrainDetail d = Detail();
            // World (-52, 20) is 448 m and 320 m from the map's corner: a corner of four tiles.
            d.SetResidual(2, 224, 160, 3f);
            d.Commit();
            Assert.That(d.TileCount, Is.EqualTo(4));
            foreach ((int x, int z) in new[] { (6, 4), (7, 4), (6, 5), (7, 5) })
            {
                Assert.That(d.GetTile(x, z), Is.Not.Null, $"tile {x},{z}");
                Assert.That(d.GetTile(x, z).Spacing, Is.EqualTo(2));
            }

            // Either side of the edge reads the same: no step between tiles.
            Assert.That(d.ResidualAt(-52.001f, 20f), Is.EqualTo(d.ResidualAt(-51.999f, 20f)).Within(1e-3f));
            Assert.That(d.ResidualAt(-52f, 21f), Is.EqualTo(1.5f).Within(1e-5f));
        }

        [Test]
        public void NeighboursAgreeAlongTheirEdgeAfterRefiningOne()
        {
            TerrainDetail d = Detail();
            // A 4 m sample on the edge between tiles (7,4) and (8,4) (world x = 12, z = -20).
            d.SetResidual(4, 128, 70, 2f);
            // Refine only tile (8,4) by writing inside it, away from the edge.
            d.SetResidual(1, 540, 300, 1f);
            Assert.That(d.GetTile(7, 4).Spacing, Is.EqualTo(4));
            Assert.That(d.GetTile(8, 4).Spacing, Is.EqualTo(1));
            Assert.That(d.ResidualAt(12f, -20f), Is.EqualTo(2f));
            for (float v = 0f; v <= 64f; v += 0.5f)
            {
                float left = d.GetTile(7, 4).Sample(64f, v);
                float right = d.GetTile(8, 4).Sample(0f, v);
                Assert.That(right, Is.EqualTo(left).Within(1e-5f), $"v {v}");
            }
        }

        [Test]
        public void FlatTilesAreDropped()
        {
            TerrainDetail d = Detail();
            d.SetResidual(1, 510, 310, 2f);
            d.Commit();
            uint revision = d.Revision;
            d.SetResidual(1, 510, 310, 0f);
            d.Commit();
            Assert.That(d.TileCount, Is.EqualTo(0));
            Assert.That(d.Revision, Is.GreaterThan(revision));

            // Zero into a missing tile makes nothing.
            d.SetResidual(1, 700, 400, 0f);
            Assert.That(d.TileCount, Is.EqualTo(0));
        }

        [Test]
        public void SamplesOffTheMapAreIgnored()
        {
            TerrainDetail d = Detail();
            d.SetResidual(1, 1001, 10, 5f);
            d.SetResidual(1, -1, 10, 5f);
            Assert.That(d.TileCount, Is.EqualTo(0));
            // The last sample, on the map's far edge (x = 500 m), is in the partial last tile.
            d.SetResidual(1, 1000, 600, 5f);
            Assert.That(d.TileCount, Is.EqualTo(1));
            Assert.That(d.ResidualAt(500f, 300f), Is.EqualTo(5f));
            Assert.That(d.ResidualAt(900f, 900f), Is.EqualTo(5f), "outside the map reads its edge");
        }

        [Test]
        public void SampleRangeIsClippedToTheMap()
        {
            TerrainDetail d = Detail();
            Assert.That(d.SampleRange(2, -600f, 10.5f, -490f, 13f, out int sx0, out int sz0, out int sx1, out int sz1), Is.True);
            Assert.That((sx0, sx1), Is.EqualTo((0, 5)));
            Assert.That((sz0, sz1), Is.EqualTo((156, 156)));
            Assert.That(d.SampleRange(1, 600f, 0f, 700f, 1f, out _, out _, out _, out _), Is.False);
        }

        [Test]
        public void SurvivesASaveRoundTripInAFixedOrder()
        {
            TerrainDetail d = Detail();
            d.SetResidual(1, 510, 310, 2f);
            d.SetResidual(4, 10, 10, -1.25f);
            d.SetResidual(2, 224, 160, 3f);
            d.Commit();

            var stream = new MemoryStream();
            d.Write(new BinaryWriter(stream));
            byte[] first = stream.ToArray();

            TerrainDetail loaded = Detail();
            loaded.SetResidual(1, 100, 100, 9f); // replaced by the read
            loaded.Read(new BinaryReader(new MemoryStream(first)));
            Assert.That(loaded.TileCount, Is.EqualTo(d.TileCount));
            Assert.That(loaded.ResidualAt(10f, 10f), Is.EqualTo(2f));
            Assert.That(loaded.ResidualAt(-460f, -260f), Is.EqualTo(-1.25f));
            Assert.That(loaded.ResidualAt(-52f, 20f), Is.EqualTo(3f));
            Assert.That(loaded.ResidualAt(-400f, -200f), Is.EqualTo(0f));

            var again = new MemoryStream();
            loaded.Write(new BinaryWriter(again));
            Assert.That(again.ToArray(), Is.EqualTo(first), "the same layer always writes the same bytes");
        }

        [Test]
        public void ReadingRefusesSomethingElse()
        {
            var stream = new MemoryStream();
            new BinaryWriter(stream).Write(0x12345678u);
            stream.Position = 0;
            Assert.Throws<InvalidDataException>(() => Detail().Read(new BinaryReader(stream)));
        }
    }
}
