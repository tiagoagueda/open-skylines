using NUnit.Framework;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Roads.Lanes;

namespace OpenSkylines.Tests
{
    /// <summary>Least curve radius per road class (#140): refused outside towns, driven slower on urban streets.</summary>
    public class RoadCurveTests
    {
        [TearDown]
        public void TearDown() => RoadCurves.Reset();

        [Test]
        public void TheStandardRadiusGrowsWithTheSquareOfDesignSpeed()
        {
            // R = V² / (127 (e + f)): close to the default ruleset's table (40 -> 55 m, 60 -> 130 m, 120 -> 700 m).
            Assert.That(RoadCurves.RadiusFor(40f), Is.EqualTo(55f).Within(3f));
            Assert.That(RoadCurves.RadiusFor(60f), Is.EqualTo(130f).Within(8f));
            Assert.That(RoadCurves.RadiusFor(120f), Is.EqualTo(700f).Within(20f));
            Assert.That(RoadCurves.RadiusFor(0f), Is.EqualTo(0f));
        }

        [Test]
        public void MotorwaysAndRuralRoadsRefuseTightCurvesStreetsDoNot()
        {
            Assert.That(RoadCurves.Refuses(RoadClass.Motorway, 300f), Is.True);
            Assert.That(RoadCurves.Refuses(RoadClass.Motorway, 800f), Is.False);
            Assert.That(RoadCurves.Refuses(RoadClass.Trunk, 100f), Is.True);
            Assert.That(RoadCurves.Refuses(RoadClass.Rural, 50f), Is.True);
            Assert.That(RoadCurves.Refuses(RoadClass.Rural, float.PositiveInfinity), Is.False, "a straight road");
            // A street corner of 10 m is fine on local streets, collectors, avenues and footways.
            Assert.That(RoadCurves.Refuses(RoadClass.Local, 10f), Is.False);
            Assert.That(RoadCurves.Refuses(RoadClass.Collector, 10f), Is.False);
            Assert.That(RoadCurves.Refuses(RoadClass.Arterial, 10f), Is.False);
            Assert.That(RoadCurves.Refuses(RoadClass.Footway, 5f), Is.False);
        }

        [Test]
        public void ASlowerRoadOfAClassMayCurveTighter()
        {
            // A 30 km/h dirt track is a rural road, but not designed for 70 km/h.
            float rural = RoadCurves.MinRadius(RoadClass.Rural);
            Assert.That(RoadCurves.MinRadius(RoadClass.Rural, 90f), Is.EqualTo(rural), "a limit above the design speed changes nothing");
            Assert.That(RoadCurves.MinRadius(RoadClass.Rural, 35f), Is.EqualTo(rural / 4f).Within(0.01f));
            Assert.That(RoadCurves.Refuses(RoadClass.Rural, 60f, 35f), Is.False);
            Assert.That(RoadCurves.Refuses(RoadClass.Rural, 60f, 90f), Is.True);
            Assert.That(RoadCurves.DesignSpeedKmh(RoadClass.Rural, 0f), Is.EqualTo(70f), "no limit given");
        }

        [Test]
        public void TrafficSlowsOnStreetCurvesTighterThanTheClassAllows()
        {
            float least = RoadCurves.MinRadius(RoadClass.Local);
            Assert.That(RoadCurves.AdvisedSpeedKmh(RoadClass.Local, least + 1f), Is.EqualTo(float.PositiveInfinity));
            Assert.That(RoadCurves.AdvisedSpeedKmh(RoadClass.Local, float.PositiveInfinity), Is.EqualTo(float.PositiveInfinity));
            // A quarter of the least radius: half the design speed (same e + f).
            Assert.That(RoadCurves.AdvisedSpeedKmh(RoadClass.Local, least / 4f), Is.EqualTo(20f).Within(0.01f));
            Assert.That(RoadCurves.AdvisedSpeedKmh(RoadClass.Local, 0.5f), Is.EqualTo(RoadCurves.MinAdvisedSpeedKmh), "never to a crawl");
            Assert.That(RoadCurves.AdvisedSpeedKmh(60f, 130f, 130f), Is.EqualTo(60f));
        }

        [Test]
        public void TheRulesetSetsRadiiAndWhichClassesRefuse()
        {
            RoadCurves.Set(c => c switch
            {
                RoadClass.Local => (40f, 55f, false),
                RoadClass.Motorway => (120f, 700f, true),
                RoadClass.Rural => (60f, 130f, false),
                _ => ((float, float, bool)?)null,
            });

            Assert.That(RoadCurves.MinRadius(RoadClass.Motorway), Is.EqualTo(700f));
            Assert.That(RoadCurves.Refuses(RoadClass.Motorway, 690f), Is.True);
            Assert.That(RoadCurves.Refuses(RoadClass.Rural, 50f), Is.False, "the ruleset made rural roads urban-like");
            Assert.That(RoadCurves.MinRadius(RoadClass.Collector), Is.EqualTo(55f), "uncovered collectors take the local street's");
            Assert.That(RoadCurves.DesignSpeedKmh(RoadClass.Footway), Is.EqualTo(40f));
            Assert.That(RoadCurves.Strict(RoadClass.Trunk), Is.True, "uncovered classes keep the defaults");
            Assert.That(RoadCurves.MinRadius(RoadClass.Trunk), Is.EqualTo(RoadCurves.RadiusFor(90f)));

            RoadCurves.Set(null);
            Assert.That(RoadCurves.MinRadius(RoadClass.Motorway), Is.EqualTo(RoadCurves.RadiusFor(120f)));
        }
    }
}
