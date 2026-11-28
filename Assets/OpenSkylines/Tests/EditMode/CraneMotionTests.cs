using System;
using System.IO;
using NUnit.Framework;
using OpenSkylines.Core.Assets;

namespace OpenSkylines.Tests
{
    /// <summary>Port cranes at work (#390): the boom, trolley, slew and jib from how hard the crane works, and the base game's cranes declaring them.</summary>
    public class CraneMotionTests
    {
        [Test]
        public void CranePartsAreFoundByTheirNodesNames()
        {
            Assert.That(CraneMotion.PartOf("boom"), Is.EqualTo(CranePart.Boom));
            Assert.That(CraneMotion.PartOf("boom.001"), Is.EqualTo(CranePart.Boom));
            Assert.That(CraneMotion.PartOf("Trolley"), Is.EqualTo(CranePart.Trolley));
            Assert.That(CraneMotion.PartOf("slew"), Is.EqualTo(CranePart.Slew));
            Assert.That(CraneMotion.PartOf("jib_main"), Is.EqualTo(CranePart.Jib));
            Assert.That(CraneMotion.PartOf("boomerang"), Is.EqualTo(CranePart.None));
            Assert.That(CraneMotion.PartOf("vane"), Is.EqualTo(CranePart.None));
            Assert.That(CraneMotion.PartOf(null), Is.EqualTo(CranePart.None));
        }

        [Test]
        public void AnIdleContainerCraneRaisesItsBoomWithTheTrolleyParked()
        {
            for (double t = 0; t < 600; t += 7.3)
            {
                CraneMotion.ContainerCrane(0f, t, 0.37, out double boom, out double trolley);
                Assert.That(boom, Is.EqualTo(CraneMotion.BoomRaisedDegrees));
                Assert.That(trolley, Is.EqualTo(CraneMotion.TrolleyParked));
            }
        }

        [Test]
        public void TheTrolleyRunsOnlyOnceTheBoomIsDown()
        {
            for (float w = 0f; w <= 1.0001f; w += 0.05f)
            {
                for (double t = 0; t < 400; t += 3.1)
                {
                    CraneMotion.ContainerCrane(w, t, 0.61, out double boom, out double trolley);
                    Assert.That(boom, Is.InRange(0.0, CraneMotion.BoomRaisedDegrees));
                    if (boom > 0) Assert.That(trolley, Is.EqualTo(CraneMotion.TrolleyParked), $"work {w}: the trolley is parked behind the hinge while the boom is up");
                    if (trolley > 0) Assert.That(boom, Is.EqualTo(0.0), "out on the boom only while it is level");
                }
            }

            CraneMotion.ContainerCrane(0.5f, 10, 0.2, out double down, out double parked);
            Assert.That(down, Is.EqualTo(0.0).Within(1e-9), "half way into work the boom is down");
            Assert.That(parked, Is.EqualTo(CraneMotion.TrolleyParked));
        }

        [Test]
        public void AWorkingContainerCraneMovesBoxesBetweenTheShipAndTheLanes()
        {
            double min = double.MaxValue, max = double.MinValue;
            double last = double.NaN;
            for (double t = 0; t < 3600; t += 0.25)
            {
                CraneMotion.ContainerCrane(1f, t, 0.42, out double boom, out double trolley);
                Assert.That(boom, Is.EqualTo(0.0));
                Assert.That(trolley, Is.InRange(CraneMotion.LaneFar, CraneMotion.ShipFar));
                if (!double.IsNaN(last)) Assert.That(Math.Abs(trolley - last), Is.LessThan(1.5), $"no jump at {t} s");
                last = trolley;
                min = Math.Min(min, trolley);
                max = Math.Max(max, trolley);
            }

            Assert.That(max, Is.GreaterThan(CraneMotion.ShipNear), "out over the ship");
            Assert.That(min, Is.LessThan(CraneMotion.LaneNear + 0.01), "back over the lanes under the portal");
        }

        [Test]
        public void CranesAlongAQuayDoNotMoveInStep()
        {
            double a = CraneMotion.PhaseAt(100.0, 50.0), b = CraneMotion.PhaseAt(160.0, 50.0);
            Assert.That(a, Is.Not.EqualTo(b));
            int differ = 0;
            for (double t = 0; t < 600; t += 10)
            {
                CraneMotion.ContainerCrane(1f, t, a, out _, out double ta);
                CraneMotion.ContainerCrane(1f, t, b, out _, out double tb);
                if (Math.Abs(ta - tb) > 1.0) differ++;
            }

            Assert.That(differ, Is.GreaterThan(20));
            CraneMotion.ContainerCrane(1f, 123.4, a, out _, out double again1);
            CraneMotion.ContainerCrane(1f, 123.4, a, out _, out double again2);
            Assert.That(again1, Is.EqualTo(again2), "the same moment, the same pose");
        }

        [Test]
        public void AHarbourCraneSlewsBetweenShipAndQuayAndParksWhenIdle()
        {
            CraneMotion.HarbourCrane(0f, 55.0, 0.3, out double parkedSlew, out double parkedJib);
            Assert.That(parkedSlew, Is.EqualTo(CraneMotion.SlewParkedDegrees));
            Assert.That(parkedJib, Is.EqualTo(CraneMotion.JibParkedDegrees));

            double minSlew = double.MaxValue, maxSlew = double.MinValue, lastSlew = double.NaN, lastJib = double.NaN;
            for (double t = 0; t < 3600; t += 0.25)
            {
                CraneMotion.HarbourCrane(1f, t, 0.3, out double slew, out double jib);
                Assert.That(jib, Is.InRange(CraneMotion.JibLowestDegrees, CraneMotion.JibParkedDegrees));
                if (!double.IsNaN(lastSlew))
                {
                    Assert.That(Math.Abs(slew - lastSlew), Is.LessThan(5.0), $"no jump at {t} s");
                    Assert.That(Math.Abs(jib - lastJib), Is.LessThan(2.0));
                }

                lastSlew = slew;
                lastJib = jib;
                minSlew = Math.Min(minSlew, slew);
                maxSlew = Math.Max(maxSlew, slew);
            }

            Assert.That(minSlew, Is.LessThan(25.0), "over the ship");
            Assert.That(maxSlew, Is.GreaterThan(145.0), "over the quay behind");
        }

        [Test]
        public void WorkEasesInAndOutAndStopsWhilePaused()
        {
            Assert.That(CraneMotion.Ease(0f, 1f, 0), Is.EqualTo(0f), "paused");
            Assert.That(CraneMotion.Ease(0f, 1f, CraneMotion.WorkEaseSeconds / 4), Is.EqualTo(0.25f).Within(1e-5));
            Assert.That(CraneMotion.Ease(0.9f, 1f, CraneMotion.WorkEaseSeconds), Is.EqualTo(1f));
            Assert.That(CraneMotion.Ease(1f, 0f, CraneMotion.WorkEaseSeconds / 2), Is.EqualTo(0.5f).Within(1e-5));
            Assert.That(CraneMotion.Ease(0.3f, float.NaN, 5), Is.InRange(0f, 1f));
            Assert.That(CraneMotion.Ease(0f, 3f, 1000), Is.EqualTo(1f), "clamped");
        }

        [Test]
        public void TheBaseGamesCranesDeclareTheirPartsDrivenByUse()
        {
            string dir = PortsFolder();
            AssetDefinition container = AssetDefinition.Parse(File.ReadAllText(Path.Combine(dir, "container-crane", "asset.toml")));
            AssetDefinition harbour = AssetDefinition.Parse(File.ReadAllText(Path.Combine(dir, "harbour-crane", "asset.toml")));
            foreach ((AssetDefinition a, string[] nodes) in new[] { (container, new[] { "boom", "trolley" }), (harbour, new[] { "slew", "jib" }) })
            {
                Assert.That(a.Animation, Is.Not.Null, a.Id);
                Assert.That(a.Animation.Parts.Count, Is.EqualTo(nodes.Length), a.Id);
                foreach (string node in nodes)
                {
                    Assert.That(a.Animation.TryGetPart(node, out AnimatedPart part), Is.True, $"{a.Id}: {node}");
                    Assert.That(part.Driver, Is.EqualTo(AnimationDriver.Use), $"{a.Id}: {node}");
                    Assert.That(CraneMotion.PartOf(part.Node), Is.Not.EqualTo(CranePart.None));
                }
            }
        }

        static string PortsFolder()
        {
            foreach (string start in new[] { TestContext.CurrentContext.TestDirectory, Directory.GetCurrentDirectory() })
            {
                for (string d = Path.GetFullPath(start); d != null; d = Path.GetDirectoryName(d))
                {
                    string candidate = Path.Combine(d, "Assets", "StreamingAssets", "Packages", "core.europe-ports", "assets");
                    if (Directory.Exists(candidate)) return candidate;
                }
            }

            Assert.Fail("core.europe-ports not found");
            return null;
        }
    }
}
