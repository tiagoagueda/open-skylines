using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Assets;
using OpenSkylines.Core.Modding;

namespace OpenSkylines.Tests
{
    /// <summary>Trees swaying and fountains running (#386): which assets sway, the sway and the jet, and the base game's fountains and trees.</summary>
    public class LivingMotionTests
    {
        static AssetDefinition Prop(string id, string icon = "", string toml = "")
        {
            string text = $@"id = ""{id}""
name = ""Test""
type = ""prop""
zones = []
model = ""model.glb""
width_m = 5.0
depth_m = 5.0
height_m = 10.0
" + (icon.Length > 0 ? $"icon = \"{icon}\"\n" : "") + toml;
            return AssetDefinition.Parse(text);
        }

        [Test]
        public void TreesAreThePropsNamedOrDrawnAsTrees()
        {
            Assert.That(LivingMotion.SwaysAsTree(Prop("tree-plane", "trees")), Is.True);
            Assert.That(LivingMotion.SwaysAsTree(Prop("tree")), Is.True);
            Assert.That(LivingMotion.SwaysAsTree(Prop("tree-cherry-blossom", "flower-2")), Is.True, "the id is enough");
            Assert.That(LivingMotion.SwaysAsTree(Prop("old-oak", "tree-deciduous")), Is.True, "so is the icon");
            Assert.That(LivingMotion.SwaysAsTree(Prop("treehouse", "house")), Is.False);
            Assert.That(LivingMotion.SwaysAsTree(Prop("fountain", "droplets")), Is.False);
            Assert.That(LivingMotion.SwaysAsTree(null), Is.False);
            Assert.That(LivingMotion.SwaysAsTree(Prop("tree-plane", "trees", "\n[animation]\nparts = [\"crown:wind\"]\n")), Is.False,
                "a tree that declares its parts sways only those");
            Assert.That(LivingMotion.SwaysAsTree(Prop("tree-plane", "trees", "\n[animation]\ndegradation = []\n")), Is.True);
        }

        [Test]
        public void ACalmLeavesTreesStill()
        {
            for (double t = 0; t < 30; t += 0.7)
            {
                LivingMotion.Sway(0f, t, out double along, out double across);
                Assert.That(along, Is.EqualTo(0.0));
                Assert.That(across, Is.EqualTo(0.0));
            }
        }

        [Test]
        public void TreesLeanDownwindMoreAsTheWindRises()
        {
            double Mean(float wind)
            {
                double sum = 0;
                int n = 0;
                for (double t = 0; t < 120; t += 0.1, n++)
                {
                    LivingMotion.Sway(wind, t, out double along, out double across);
                    Assert.That(Math.Abs(along), Is.LessThanOrEqualTo(LivingMotion.MaxLean + LivingMotion.MaxSway + 1e-9));
                    Assert.That(Math.Abs(across), Is.LessThanOrEqualTo(LivingMotion.MaxSway));
                    sum += along;
                }

                return sum / n;
            }

            double breeze = Mean(0.3f), gale = Mean(1f);
            Assert.That(breeze, Is.GreaterThan(0.0));
            Assert.That(gale, Is.GreaterThan(breeze * 3));

            LivingMotion.Sway(0.5f, 12.3, out double a1, out double c1);
            LivingMotion.Sway(0.5f, 12.3, out double a2, out double c2);
            Assert.That((a1, c1), Is.EqualTo((a2, c2)), "the same moment, the same bend");
        }

        [Test]
        public void GustsReachTreesDownwindLater()
        {
            LivingMotion.BlowingTowards(270, out double toX, out double toZ);
            Assert.That(toX, Is.EqualTo(1.0).Within(1e-9), "a west wind blows east");
            Assert.That(toZ, Is.EqualTo(0.0).Within(1e-9));
            LivingMotion.BlowingTowards(0, out toX, out toZ);
            Assert.That(toZ, Is.EqualTo(-1.0).Within(1e-9), "a north wind blows south");

            double upwind = LivingMotion.GustDelay(0, 0, 1, 0), downwind = LivingMotion.GustDelay(200, 0, 1, 0);
            Assert.That(downwind - upwind, Is.GreaterThan(200 / LivingMotion.GustSpeed - 2.5));
            Assert.That(LivingMotion.GustDelay(13.2, -7.9, 1, 0), Is.EqualTo(LivingMotion.GustDelay(13.2, -7.9, 1, 0)));

            var delays = new HashSet<double>();
            for (int i = 0; i < 20; i++) delays.Add(LivingMotion.Jitter(i * 3.0, 5.0));
            Assert.That(delays.Count, Is.GreaterThan(15), "neighbours do not move in step");
            Assert.That(delays.All(d => d >= 0 && d < 1), Is.True);
        }

        [Test]
        public void AFountainIsOffWhenShutAndFullWhenOpen()
        {
            Assert.That(LivingMotion.JetDropCount(0f), Is.EqualTo(0));
            Assert.That(LivingMotion.JetDropCount(1f), Is.EqualTo(LivingMotion.JetDrops));
            Assert.That(LivingMotion.JetDropCount(0.5f), Is.InRange(1, LivingMotion.JetDrops - 1), "easing open");
            Assert.That(LivingMotion.JetDropCount(float.NaN), Is.EqualTo(0));
        }

        [Test]
        public void TheJetRisesAndFallsBackIntoItsBowl()
        {
            double top = 0, bottom = 0, reach = 0;
            for (double t = 0; t < 10; t += 0.05)
            {
                for (int i = 0; i < LivingMotion.JetDrops; i++)
                {
                    LivingMotion.JetDrop(i, t, 1f, 0f, 1, 0, out double x, out double y, out double z);
                    top = Math.Max(top, y);
                    bottom = Math.Min(bottom, y);
                    reach = Math.Max(reach, Math.Sqrt(x * x + z * z));
                }
            }

            Assert.That(top, Is.EqualTo(LivingMotion.JetHeight).Within(0.05));
            Assert.That(bottom, Is.GreaterThanOrEqualTo(-LivingMotion.JetFall - 1e-6));
            Assert.That(bottom, Is.LessThan(-LivingMotion.JetFall * 0.8));
            Assert.That(reach, Is.LessThanOrEqualTo(1.0 + 1e-6), "it lands within a metre of the nozzle in a calm");

            double lowTop = 0;
            for (double t = 0; t < 10; t += 0.05)
            {
                LivingMotion.JetDrop(0, t, 0.2f, 0f, 1, 0, out _, out double y, out _);
                lowTop = Math.Max(lowTop, y);
            }

            Assert.That(lowTop, Is.LessThan(top * 0.6), "a jet easing on is lower");
        }

        [Test]
        public void TheWindBlowsTheWaterDownwind()
        {
            double calm = 0, windy = 0;
            for (double t = 0; t < 10; t += 0.05)
            {
                for (int i = 0; i < LivingMotion.JetDrops; i++)
                {
                    LivingMotion.JetDrop(i, t, 1f, 0f, 0, -1, out _, out _, out double z0);
                    LivingMotion.JetDrop(i, t, 1f, 1f, 0, -1, out _, out _, out double z1);
                    calm += z0;
                    windy += z1;
                }
            }

            Assert.That(windy, Is.LessThan(calm - 1.0), "a north wind blows the spray south");
        }

        static string Package(string id)
        {
            foreach (string start in new[] { TestContext.CurrentContext.TestDirectory, Directory.GetCurrentDirectory() })
            {
                for (string d = Path.GetFullPath(start); d != null; d = Path.GetDirectoryName(d))
                {
                    string candidate = Path.Combine(d, "Assets", "StreamingAssets", "Packages", id);
                    if (Directory.Exists(candidate)) return candidate;
                }
            }

            Assert.Fail($"{id} not found");
            return null;
        }

        static List<AssetDefinition> ReadAll(string id)
        {
            using ModPackage package = ModPackage.Open(Package(id));
            var errors = new List<string>();
            List<AssetDefinition> assets = AssetDefinition.ReadAll(package, errors);
            Assert.That(errors, Is.Empty, string.Join("\n", errors));
            return assets;
        }

        [TestCase("core.europe-city")]
        [TestCase("core.europe-parks")]
        public void TheBaseGameFountainsRunInOpeningHours(string package)
        {
            AssetDefinition fountain = ReadAll(package).Single(a => a.Id == "fountain");
            Assert.That(fountain.Animation, Is.Not.Null);
            AnimationEffect water = fountain.Animation.Living.Single();
            Assert.That(water.Effect, Is.EqualTo("water"));
            Assert.That(water.Driver, Is.EqualTo(AnimationDriver.Hours));
            Assert.That(fountain.Animation.TryGetPoint(water.Point, out AnimationPoint p), Is.True);
            Assert.That(p.Y, Is.GreaterThan(1.0).And.LessThan(fountain.HeightMetres));
            Assert.That(LivingMotion.SwaysAsTree(fountain), Is.False);
        }

        [TestCase("core.europe-starter")]
        [TestCase("core.europe-city")]
        [TestCase("core.europe-parks")]
        public void TheBaseGameTreesSway(string package)
        {
            List<AssetDefinition> trees = ReadAll(package).Where(a => a.Id.StartsWith("tree", StringComparison.Ordinal)).ToList();
            Assert.That(trees, Is.Not.Empty);
            foreach (AssetDefinition tree in trees)
            {
                Assert.That(LivingMotion.SwaysAsTree(tree), Is.True, tree.Id);
            }

            Assert.That(ReadAll(package).Where(a => a.Type != BuildingType.Prop).Any(LivingMotion.SwaysAsTree), Is.False);
        }
    }
}
