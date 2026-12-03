using System;
using System.IO;
using NUnit.Framework;
using OpenSkylines.Core.Terrain;

namespace OpenSkylines.Tests
{
    public class WaterworksDetailTests
    {
        sealed class Ground : IWaterworksDetailGround
        {
            readonly float[] deltas = new float[33 * 33];
            public int SamplesX => 33;
            public int SamplesZ => 33;
            public float MinX => 0;
            public float MinZ => 0;
            public float CellSize => 8;
            public TerrainDetail Detail { get; } = new TerrainDetail(0, 0, 256, 256, 8);
            public float OriginalY(int i, int j) => 4 + (i * 8 - 128) * .05f;
            public float Delta(int i, int j) => deltas[j * 33 + i];
            public void SetDelta(int i, int j, float value) => deltas[j * 33 + i] = value;
            public void Commit(float minX, float minZ, float maxX, float maxZ) => Detail.Commit();
            public PlayWater Water => null;
            public Ground Reload()
            {
                var loaded = new Ground();
                Array.Copy(deltas, loaded.deltas, deltas.Length);
                using var stream = new MemoryStream();
                using var writer = new BinaryWriter(stream);
                Detail.Write(writer);
                stream.Position = 0;
                using var reader = new BinaryReader(stream);
                loaded.Detail.Read(reader);
                return loaded;
            }
            public float Height(float x, float z)
            {
                int i = Math.Min(31, (int)(x / 8)), j = Math.Min(31, (int)(z / 8));
                float fx = x / 8 - i, fz = z / 8 - j;
                float Y(int a, int b) => OriginalY(a, b) + Delta(a, b);
                return (Y(i, j) * (1 - fx) + Y(i + 1, j) * fx) * (1 - fz) +
                       (Y(i, j + 1) * (1 - fx) + Y(i + 1, j + 1) * fx) * fz + Detail.ResidualAt(x, z);
            }
        }

        static WallPlan Quay(Ground ground, float x = 128.25f) => Waterworks.PlanWall(ground, null, WallKind.Quay, null,
            new[] { x, x }, new[] { 48f, 208f }, 6f, 4f, waterAt: (i, j) => i * 8 < x ? 2f : float.NaN);

        static byte[] Save(Waterworks works)
        {
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream);
            works.Write(writer);
            return stream.ToArray();
        }

        [Test]
        public void AQuayMeetsItsCrestAndDredgedFootWithinOneMetreOfItsFace()
        {
            var ground = new Ground();
            var works = new Waterworks();
            WallPlan plan = Quay(ground);
            Assert.That(plan.Reason, Is.Null);
            works.BuildWall(plan, ground, 0, false);
            Assert.That(ground.Height(128, 120), Is.EqualTo(plan.FootY).Within(.0001));
            Assert.That(ground.Height(129, 120), Is.EqualTo(plan.TopY).Within(.0001));
            Assert.That(ground.Detail.FinestSpacingIn(127, 119, 130, 121), Is.EqualTo(1));
            Assert.That(ground.Height(240, 120), Is.EqualTo(9.6f).Within(.0001));
        }

        [Test]
        public void RemovingALoadedQuayRestoresTheCoarseAndFineGround()
        {
            var ground = new Ground();
            ground.Detail.SetResidual(2, 65, 60, .75f);
            ground.Detail.Commit();
            float before = ground.Height(130, 120);
            var works = new Waterworks();
            int id = works.BuildWall(Quay(ground), ground, 0, false).Id;
            byte[] saved = Save(works);
            ground = ground.Reload();
            var loaded = new Waterworks();
            using (var reader = new BinaryReader(new MemoryStream(saved))) loaded.Read(reader, null, ground);
            Assert.That(Save(loaded), Is.EqualTo(saved));
            Assert.That(loaded.RemoveWall(id, null, ground), Is.True);
            Assert.That(ground.Height(130, 120), Is.EqualTo(before).Within(.0001));
            Assert.That(ground.Height(127, 120), Is.EqualTo(3.95f).Within(.0001));
        }

        [Test]
        public void IdenticalPeersMakeIdenticalDetailAndRestorationRecords()
        {
            var a = new Ground(); var b = new Ground();
            var wa = new Waterworks(); var wb = new Waterworks();
            wa.BuildWall(Quay(a), a, 300, false); wb.BuildWall(Quay(b), b, 300, false);
            Assert.That(Save(wa), Is.EqualTo(Save(wb)));
            var ta = a.Detail.SortedTiles(); var tb = b.Detail.SortedTiles();
            Assert.That(tb.Count, Is.EqualTo(ta.Count));
            for (int i = 0; i < ta.Count; i++) Assert.That(tb[i].Residuals, Is.EqualTo(ta[i].Residuals));
        }

        [TestCase(WallKind.Retaining)]
        [TestCase(WallKind.Levee)]
        public void WallsAndLeveesGradeAndRestoreDetail(WallKind kind)
        {
            var ground = new Ground(); var works = new Waterworks();
            WallPlan plan = Waterworks.PlanWall(ground, null, kind, null, new[] { 128.25f, 128.25f }, new[] { 48f, 208f }, 6f, 2f);
            Assert.That(plan.Reason, Is.Null);
            int id = works.BuildWall(plan, ground, 0, false).Id;
            Assert.That(ground.Height(128, 120), Is.EqualTo(6f).Within(.0001));
            works.RemoveWall(id, null, ground);
            Assert.That(ground.Height(128, 120), Is.EqualTo(4f).Within(.0001));
            Assert.That(ground.Detail.TileCount, Is.EqualTo(0));
        }

        [Test]
        public void WalledCanalBanksAndReprofilingUseTheFineGround()
        {
            var ground = new Ground(); var works = new Waterworks();
            var plan = Waterworks.PlanCanal(ground, null, new[] { 128f, 128f }, new[] { 48f, 208f }, new[] { 16f }, new[] { 2f }, CanalBank.Walled, CanalUse.Navigation);
            Assert.That(plan.Reason, Is.Null);
            var canal = works.BuildCanal(plan, ground, 0, false);
            float level = canal.Pounds[0].Level;
            Assert.That(ground.Height(135, 120), Is.EqualTo(level - 2).Within(.0001));
            Assert.That(ground.Height(137, 120), Is.GreaterThanOrEqualTo(level + WaterworksDesign.FreeboardM - .0001));
            var narrower = works.PlanReprofile(ground, null, canal.Id, new[] { 8f }, new[] { 2f });
            Assert.That(narrower.Reason, Is.Null);
            works.Reprofile(canal.Id, narrower, ground);
            Assert.That(ground.Height(135, 120), Is.GreaterThanOrEqualTo(level + WaterworksDesign.FreeboardM - .0001));
            works.RemoveCanal(canal.Id, null, ground);
            Assert.That(ground.Height(128, 120), Is.EqualTo(4f).Within(.0001));
            Assert.That(ground.Detail.TileCount, Is.EqualTo(0));
        }

        [Test]
        public void RemovingAWallKeepsLaterTerrainEdits()
        {
            var ground = new Ground(); var works = new Waterworks();
            int id = works.BuildWall(Quay(ground), ground, 0, false).Id;
            ground.Detail.SetResidual(1, 129, 120, 25f);
            ground.Detail.Commit();
            float edited = ground.Height(129, 120);
            works.RemoveWall(id, null, ground);
            Assert.That(ground.Height(129, 120), Is.EqualTo(edited).Within(.0001));
        }

        [Test]
        public void VersionThreeSavesStillLoadWithoutGroundBackups()
        {
            byte[] current = Save(new Waterworks());
            var old = new byte[current.Length - 4]; // Version four appends the empty patch count.
            Array.Copy(current, old, old.Length);
            old[0] = 3;
            var loaded = new Waterworks();
            using (var reader = new BinaryReader(new MemoryStream(old))) loaded.Read(reader, null);
            Assert.That(loaded.Walls, Is.Empty);
            Assert.That(loaded.Canals, Is.Empty);
        }

        [Test]
        public void OverlappingWallsCanBeRemovedInBuildOrderWithoutResurrectingTheFirst()
        {
            var ground = new Ground(); var works = new Waterworks();
            int first = works.BuildWall(Quay(ground), ground, 0, false).Id;
            var secondPlan = Quay(ground);
            secondPlan.TopY = 7f;
            int second = works.BuildWall(secondPlan, ground, 0, false).Id;
            works.RemoveWall(first, null, ground);
            Assert.That(ground.Height(129, 120), Is.EqualTo(7f).Within(.0001));
            works.RemoveWall(second, null, ground);
            Assert.That(ground.Height(129, 120), Is.EqualTo(4.05f).Within(.0001));
            Assert.That(ground.Detail.TileCount, Is.EqualTo(0));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void IdenticalWallsKeepTheirFoundationUntilBothAreRemoved(bool reverse)
        {
            var ground = new Ground(); var works = new Waterworks();
            int first = works.BuildWall(Quay(ground), ground, 0, false).Id;
            int second = works.BuildWall(Quay(ground), ground, 0, false).Id;
            works.RemoveWall(reverse ? second : first, null, ground);
            Assert.That(ground.Height(129, 120), Is.EqualTo(6f).Within(.0001));
            Assert.That(ground.Height(128, 120), Is.EqualTo(-2f).Within(.0001));
            works.RemoveWall(reverse ? first : second, null, ground);
            Assert.That(ground.Height(129, 120), Is.EqualTo(4.05f).Within(.0001));
            Assert.That(ground.Detail.TileCount, Is.EqualTo(0));
        }

        [Test]
        public void ASeparateWallInTheSameTileDoesNotDelayRestoration()
        {
            var ground = new Ground(); var works = new Waterworks();
            int first = works.BuildWall(Quay(ground, 100.25f), ground, 0, false).Id;
            int second = works.BuildWall(Quay(ground, 140.25f), ground, 0, false).Id;
            works.RemoveWall(first, null, ground);
            Assert.That(ground.Height(101, 120), Is.EqualTo(2.65f).Within(.0001));
            Assert.That(ground.Height(141, 120), Is.EqualTo(6f).Within(.0001));
            works.RemoveWall(second, null, ground);
            Assert.That(ground.Detail.TileCount, Is.EqualTo(0));
        }

        [Test]
        public void ReversedQuayLineKeepsTheWaterOnTheSameSide()
        {
            var ground = new Ground(); var works = new Waterworks();
            var plan = Waterworks.PlanWall(ground, null, WallKind.Quay, null,
                new[] { 128.25f, 128.25f }, new[] { 208f, 48f }, 6f, 4f,
                waterAt: (i, j) => i * 8 < 128.25f ? 2f : float.NaN);
            Assert.That(plan.Reason, Is.Null);
            works.BuildWall(plan, ground, 0, false);
            Assert.That(ground.Height(128, 120), Is.EqualTo(plan.FootY).Within(.0001));
            Assert.That(ground.Height(129, 120), Is.EqualTo(plan.TopY).Within(.0001));
        }

        [Test]
        public void DiagonalQuayKeepsItsStepAcrossATileCorner()
        {
            var ground = new Ground(); var works = new Waterworks();
            var plan = Waterworks.PlanWall(ground, null, WallKind.Quay, null,
                new[] { 48.25f, 208.25f }, new[] { 48f, 208f }, 6f, 4f,
                waterAt: (i, j) => i <= j ? 2f : float.NaN);
            Assert.That(plan.Reason, Is.Null);
            int id = works.BuildWall(plan, ground, 0, false).Id;
            Assert.That(ground.Height(128, 128), Is.EqualTo(plan.FootY).Within(.0001));
            Assert.That(ground.Height(129, 128), Is.EqualTo(plan.TopY).Within(.0001));
            works.RemoveWall(id, null, ground);
            Assert.That(ground.Detail.TileCount, Is.EqualTo(0));
        }

        [Test]
        public void VaryingCanalWidthsKeepTheNarrowBankFine()
        {
            var ground = new Ground(); var works = new Waterworks();
            var plan = Waterworks.PlanCanal(ground, null, new[] { 128f, 128f, 128f },
                new[] { 16f, 160f, 240f }, new[] { 200f, 8f, 8f }, new[] { 2f }, CanalBank.Walled, CanalUse.Navigation);
            Assert.That(plan.Reason, Is.Null);
            works.BuildCanal(plan, ground, 0, false);
            Assert.That(ground.Detail.SpacingAt(132, 200), Is.EqualTo(1));
            float level = plan.Pounds[0].Level;
            Assert.That(ground.Height(131, 200), Is.EqualTo(level - 2).Within(.0001));
            Assert.That(ground.Height(133, 200), Is.GreaterThanOrEqualTo(level + WaterworksDesign.FreeboardM - .0001));
        }

        [Test]
        public void FineCanalBanksDoNotDamTheirSourceWater()
        {
            var ground = new Ground(); var works = new Waterworks();
            var plan = Waterworks.PlanCanal(ground, null, new[] { 128f, 128f }, new[] { 48f, 208f },
                new[] { 16f }, new[] { 2f }, CanalBank.Walled, CanalUse.Navigation, waterAt: (i, j) => 5f);
            Assert.That(plan.Reason, Is.Null);
            works.BuildCanal(plan, ground, 0, false);
            Assert.That(ground.Height(139, 120), Is.EqualTo(4.55f).Within(.0001), "The wet bank is an inlet, not new fill.");
        }
    }
}
