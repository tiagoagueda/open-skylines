using System.IO;
using NUnit.Framework;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Forestry;
using OpenSkylines.Core.Terrain.Layers;

namespace OpenSkylines.Tests
{
    /// <summary>Vegetation growth and forestry (issue #311): stands from the plan, growth, regrowth, felling and replanting, the economy's view, tree cover, saving.</summary>
    public class ForestryTests
    {
        const byte Residential = 1, Natural = 6, Protected = 7;

        // A 1024 m square map: natural land west of x = 512, protected north-east, homes south-east.
        static byte Plan(float x, float z) => x < 512f ? Natural : z >= 512f ? Protected : Residential;

        static ForestStands Seeded()
        {
            var s = new ForestStands(0f, 0f, 1024f, 1024f);
            s.Sync(Plan, null, null);
            return s;
        }

        static byte[] Bytes(ForestStands s)
        {
            using var ms = new MemoryStream();
            using (var w = new BinaryWriter(ms)) s.Write(w);
            return ms.ToArray();
        }

        [Test]
        public void StandsFollowThePlanUnevenAged()
        {
            ForestStands s = Seeded();
            Assert.That(s.CellsX, Is.EqualTo(16));
            Assert.That(s.Count, Is.EqualTo(16 * 8 + 8 * 8));
            Assert.That(s.TryGet(0, 0, out Stand west), Is.True);
            Assert.That(west.Use, Is.EqualTo(StandUse.Managed));
            Assert.That(s.TryGet(15, 15, out Stand reserve), Is.True);
            Assert.That(reserve.Use, Is.EqualTo(StandUse.Reserve));
            Assert.That(s.TryGet(15, 0, out _), Is.False, "no woods on homes");

            float young = float.MaxValue, old = 0f;
            for (int j = 0; j < s.CellsZ; j++)
            {
                for (int i = 0; i < 8; i++)
                {
                    s.TryGet(i, j, out Stand st);
                    young = System.Math.Min(young, st.AgeYears);
                    old = System.Math.Max(old, st.AgeYears);
                    Assert.That(st.VolumePerHa, Is.EqualTo((float)TreeKinds.VolumeAt(st.Kind, st.Site, st.AgeYears)).Within(1e-3f));
                }
            }

            Assert.That(old - young, Is.GreaterThan(40f), "uneven-aged woods");
            Assert.That(Bytes(Seeded()), Is.EqualTo(Bytes(s)), "deterministic");
        }

        [Test]
        public void TreesGrowUpToWhatTheSiteHolds()
        {
            ForestStands s = Seeded();
            s.TryGet(3, 3, out Stand before);
            s.Grow(1.0);
            s.TryGet(3, 3, out Stand after);
            Assert.That(after.AgeYears, Is.EqualTo(before.AgeYears + 1f).Within(1e-4f));
            Assert.That(after.VolumePerHa, Is.GreaterThanOrEqualTo(before.VolumePerHa));
            s.Grow(500.0);
            s.TryGet(3, 3, out Stand ancient);
            Assert.That(ancient.VolumePerHa, Is.EqualTo(TreeKinds.MaxVolume(ancient.Kind) * ancient.Site).Within(1e-2f));

            // The S curve: slow, fast, then levelling off; a poorer site holds less.
            Assert.That(TreeKinds.Curve(TreeKind.Conifer, 10) - TreeKinds.Curve(TreeKind.Conifer, 0),
                Is.LessThan(TreeKinds.Curve(TreeKind.Conifer, 35) - TreeKinds.Curve(TreeKind.Conifer, 25)));
            Assert.That(ForestStands.SiteFactor(0.2f), Is.LessThan(ForestStands.SiteFactor(0.75f)));
            Assert.That(ForestStands.SiteFactor(0.9f), Is.EqualTo(1f));
        }

        [Test]
        public void GrowthComesEveryThirtyDays()
        {
            ForestStands s = Seeded();
            s.TryGet(2, 2, out Stand a);
            Assert.That(s.StepDay(100), Is.False, "the first day starts the count");
            Assert.That(s.GrowthDue(129), Is.False);
            Assert.That(s.StepDay(129), Is.False);
            Assert.That(s.StepDay(130), Is.True);
            s.TryGet(2, 2, out Stand b);
            Assert.That(b.AgeYears, Is.EqualTo(a.AgeYears + 30f / 365f).Within(1e-4f));
        }

        [Test]
        public void LandLeftToNatureRegrowsFromBareGround()
        {
            ForestStands s = Seeded();
            // Homes south-east turned to natural land: new stands start bare.
            Assert.That(s.Sync((x, z) => x < 512f || z < 512f ? Natural : Protected, null, null), Is.True);
            Assert.That(s.TryGet(15, 0, out Stand regrowth), Is.True);
            Assert.That(regrowth.AgeYears, Is.EqualTo(0f));
            Assert.That(regrowth.VolumePerHa, Is.EqualTo(0f));
            Assert.That(ForestStands.CanopyOf(regrowth), Is.EqualTo(0f));
            s.Grow(30.0);
            s.TryGet(15, 0, out Stand grown);
            Assert.That(grown.VolumePerHa, Is.GreaterThan(0f));
            Assert.That(ForestStands.CanopyOf(grown), Is.EqualTo(0.5f).Within(1e-4f), "canopy closed by 30 years");

            // Woods built over go.
            s.Sync((x, z) => Residential, null, null);
            Assert.That(s.Count, Is.EqualTo(0));
        }

        [Test]
        public void ForestryFellsOldestMatureFirstAndReplants()
        {
            ForestStands s = Seeded();
            double mature = s.MatureTonnes(256f, 512f, 5000f);
            Assert.That(mature, Is.GreaterThan(0));

            // Find the oldest mature stand; it is felled first.
            int oi = -1, oj = -1;
            float oldest = -1f;
            for (int j = 0; j < s.CellsZ; j++)
            {
                for (int i = 0; i < s.CellsX; i++)
                {
                    if (s.TryGet(i, j, out Stand st) && ForestStands.IsMature(st) && st.AgeYears > oldest)
                    {
                        oldest = st.AgeYears;
                        oi = i;
                        oj = j;
                    }
                }
            }

            s.TryGet(oi, oj, out Stand first);
            double firstTonnes = first.VolumePerHa * ForestStands.StandHectares * ForestStands.TonnesPerCubicMetre;
            double got = s.Fell(256f, 512f, 5000f, firstTonnes + 1.0);
            Assert.That(got, Is.EqualTo(firstTonnes + 1.0).Within(1e-6));
            s.TryGet(oi, oj, out Stand replanted);
            Assert.That(replanted.AgeYears, Is.EqualTo(0f), "replanted");
            Assert.That(replanted.VolumePerHa, Is.EqualTo(0f));
            Assert.That(replanted.Kind, Is.EqualTo(first.Kind));
            Assert.That(s.Fellings, Is.EqualTo(1));
            Assert.That(s.MatureTonnes(256f, 512f, 5000f), Is.EqualTo(mature - got).Within(1e-3 * mature));

            // Reserves are never felled; felling everything leaves none mature.
            double all = s.Fell(256f, 512f, 5000f, 1e12);
            Assert.That(s.MatureTonnes(256f, 512f, 5000f), Is.EqualTo(0).Within(1e-6));
            Assert.That(all, Is.LessThan(1e12));
            s.TryGet(15, 15, out Stand reserve);
            Assert.That(reserve.Use, Is.EqualTo(StandUse.Reserve));
            Assert.That(reserve.VolumePerHa, Is.GreaterThan(0f));
        }

        sealed class Quarry : INaturalResources
        {
            public bool Reaches(string resource, MapPoint at, int floorAreaM2) => resource == "aggregates";
            public double RemainingTonnes(string resource, string good, MapPoint at, int floorAreaM2) => 42;
            public double Extract(string resource, string good, MapPoint at, int floorAreaM2, double tonnes) => tonnes / 2;
        }

        [Test]
        public void TheEconomyFellsTheWoodsAndDigsTheRestAsBefore()
        {
            ForestStands s = Seeded();
            var r = new ForestResources(() => s, new Quarry());
            var inWoods = new MapPoint(256, 512);
            Assert.That(r.Reaches("forest", inWoods, 900), Is.True);
            Assert.That(r.Reaches("forest", new MapPoint(100_000, 100_000), 900), Is.False, "no woods in reach");
            Assert.That(r.Reaches("aggregates", inWoods, 900), Is.True);
            Assert.That(r.RemainingTonnes("aggregates", "aggregates", inWoods, 900), Is.EqualTo(42));
            Assert.That(r.Extract("aggregates", "aggregates", inWoods, 900, 10), Is.EqualTo(5));
            double left = r.RemainingTonnes("forest", "logs", inWoods, 900);
            Assert.That(left, Is.EqualTo(s.MatureTonnes(256f, 512f, ForestStands.Reach(900))));
            Assert.That(r.Extract("forest", "logs", inWoods, 900, 9), Is.EqualTo(9).Within(1e-9));
            Assert.That(r.RemainingTonnes("forest", "logs", inWoods, 900), Is.EqualTo(left - 9).Within(1e-3));
            Assert.That(new ForestResources(() => null, null).Reaches("forest", inWoods, 900), Is.False);
        }

        [Test]
        public void TreeCoverFollowsTheStands()
        {
            var set = new NumberLayerSet(0f, 0f, 1024f, 1024f, 8f);
            NumberLayer trees = GreenCover.TreeCover(set);
            NumberLayer green = GreenCover.GreenSpace(set);
            ForestStands s = new ForestStands(0f, 0f, 1024f, 1024f);
            s.Sync(Plan, null, null);
            s.Fell(32f, 32f, 1f, 1e9); // the stand at (0, 0) if mature
            s.Sync((x, z) => x < 64f && z < 64f ? Residential : Plan(x, z), null, null);
            s.Sync(Plan, null, null); // back to natural: bare regrowth there
            GreenCover.Rebuild(trees, green, Plan, null, s.CanopyAt);
            Assert.That(trees.Sample(32f, 32f), Is.EqualTo(0f).Within(1e-4f), "bare regrowth");
            s.TryGet(5, 5, out Stand st);
            Assert.That(trees.Sample(5 * 64f + 32f, 5 * 64f + 32f), Is.EqualTo(ForestStands.CanopyOf(st)).Within(1e-4f));
            Assert.That(trees.Sample(900f, 100f), Is.EqualTo(0f), "homes");

            GreenCover.Rebuild(trees, green, Plan, null);
            Assert.That(trees.Sample(32f, 32f), Is.EqualTo(GreenCover.LandTreeCover(Natural)).Within(1e-4f), "without stands: the defaults");
        }

        [Test]
        public void StandsRoundTrip()
        {
            ForestStands s = Seeded();
            s.StepDay(10);
            s.StepDay(45);
            s.Fell(256f, 512f, 3000f, 500);
            byte[] bytes = Bytes(s);
            ForestStands back;
            using (var r = new BinaryReader(new MemoryStream(bytes))) back = ForestStands.Read(r);
            Assert.That(Bytes(back), Is.EqualTo(bytes));
            Assert.That(back.Seeded, Is.True);
            Assert.That(back.LastGrowthDay, Is.EqualTo(45));
            Assert.That(back.FelledTonnes, Is.EqualTo(s.FelledTonnes));
            Assert.That(back.Covers(0f, 0f, 1024f, 1024f), Is.True);

            // Both grow on alike.
            s.StepDay(80);
            back.StepDay(80);
            Assert.That(Bytes(back), Is.EqualTo(Bytes(s)));
        }
    }
}
