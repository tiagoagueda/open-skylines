using NUnit.Framework;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Roads.Lanes;

namespace OpenSkylines.Tests
{
    /// <summary>Road build times and the strips phased works close (#152): the Unity-free parts.</summary>
    public class RoadWorksRulesTests
    {
        static RoadBuildQuantities Street(double metres) => new RoadBuildQuantities { Class = RoadClass.Local, Length = metres, Width = 12.0 };

        [Test]
        public void ALocalStreetTakesWeeksAndALongerOneLonger()
        {
            var rules = new RoadWorksRules();
            int short_ = rules.BuildDays(Street(100));
            int long_ = rules.BuildDays(Street(600));
            // 4 days set-up, 1200 m² at 400 a day.
            Assert.That(short_, Is.EqualTo(7));
            Assert.That(long_, Is.EqualTo(4 + 18));
            Assert.That(rules.BuildDays(Street(0)), Is.EqualTo(rules.MinDays + 2), "the set-up still takes its days");
        }

        [Test]
        public void AMotorwayTakesLongerThanAStreetOfTheSameSize()
        {
            var rules = new RoadWorksRules();
            RoadBuildQuantities street = Street(500);
            RoadBuildQuantities motorway = street;
            motorway.Class = RoadClass.Motorway;
            Assert.That(rules.BuildDays(motorway), Is.GreaterThan(rules.BuildDays(street)));
        }

        [Test]
        public void EarthworksTakeLongerInRock()
        {
            var rules = new RoadWorksRules();
            RoadBuildQuantities soil = Street(200);
            soil.Cut = 40_000;
            soil.DigCostBp = 10_000;
            RoadBuildQuantities rock = soil;
            rock.DigCostBp = 40_000;
            Assert.That(rules.BuildDays(soil), Is.EqualTo(rules.BuildDays(Street(200)) + 20), "40 000 m³ at 2000 a day");
            Assert.That(rules.BuildDays(rock), Is.EqualTo(rules.BuildDays(soil) + 60), "four times as hard to dig");

            RoadBuildQuantities fill = Street(200);
            fill.Fill = 40_000;
            fill.DigCostBp = 40_000;
            Assert.That(rules.BuildDays(fill), Is.EqualTo(rules.BuildDays(soil)), "fill goes at the ordinary rate");
        }

        [Test]
        public void AViaductAddsItsSetUpAndGoesSlowerThanPaving()
        {
            var rules = new RoadWorksRules();
            RoadBuildQuantities ground = Street(400);
            RoadBuildQuantities bridged = ground;
            bridged.StructureLength = 200;
            // 200 m less paving (6 days), 30 days of set-up and 100 of deck.
            Assert.That(rules.BuildDays(bridged), Is.EqualTo(rules.BuildDays(ground) - 6 + 30 + 100));
        }

        [Test]
        public void ARebuildTakesItsReworkedWidthAndPhasingCostsTime()
        {
            var rules = new RoadWorksRules();
            Assert.That(rules.RebuildDays(RoadClass.Local, 200, 0, false), Is.EqualTo(0), "nothing reworked");
            int whole = rules.RebuildDays(RoadClass.Local, 200, 7, false);
            Assert.That(whole, Is.EqualTo(2 + 4), "half the set-up, 1400 m²");
            Assert.That(rules.RebuildDays(RoadClass.Local, 200, 7, true), Is.GreaterThan(whole));
        }

        [Test]
        public void PhasedWorksDoOneHalfThenTheOther()
        {
            Assert.That(RoadWorksRules.PhaseAt(10, 0.0), Is.EqualTo(0));
            Assert.That(RoadWorksRules.PhaseAt(10, 4.9), Is.EqualTo(0));
            Assert.That(RoadWorksRules.PhaseAt(10, 5.0), Is.EqualTo(1));
            Assert.That(RoadWorksRules.PhaseAt(0, 3.0), Is.EqualTo(0));
        }

        [Test]
        public void AStreetKeepsOneLaneAndOnePavementOpenInEachPhase()
        {
            LaneType[] types = { LaneType.Sidewalk, LaneType.Driving, LaneType.Driving, LaneType.Sidewalk };
            LaneDirection[] dirs = { LaneDirection.Both, LaneDirection.Backward, LaneDirection.Forward, LaneDirection.Both };
            bool[] a = RoadWorksRules.ClosedStrips(types, dirs, 0);
            bool[] b = RoadWorksRules.ClosedStrips(types, dirs, 1);
            Assert.That(a, Is.EqualTo(new[] { true, true, false, false }));
            Assert.That(b, Is.EqualTo(new[] { false, false, true, true }));
        }

        [Test]
        public void AnAvenueKeepsALaneEachWayInEachPhase()
        {
            LaneType[] types =
            {
                LaneType.Sidewalk, LaneType.Driving, LaneType.Driving, LaneType.Median, LaneType.Driving, LaneType.Driving, LaneType.Sidewalk,
            };
            LaneDirection[] dirs =
            {
                LaneDirection.Both, LaneDirection.Backward, LaneDirection.Backward, LaneDirection.Both,
                LaneDirection.Forward, LaneDirection.Forward, LaneDirection.Both,
            };

            for (int phase = 0; phase < 2; phase++)
            {
                bool[] closed = RoadWorksRules.ClosedStrips(types, dirs, phase);
                Assert.That(closed[1] && closed[2], Is.False, $"phase {phase}: a lane westbound stays open");
                Assert.That(closed[4] && closed[5], Is.False, $"phase {phase}: a lane eastbound stays open");
                Assert.That(closed[0] && closed[6], Is.False, $"phase {phase}: a pavement stays open");
            }

            // Every strip is worked on in one phase or the other.
            bool[] first = RoadWorksRules.ClosedStrips(types, dirs, 0);
            bool[] second = RoadWorksRules.ClosedStrips(types, dirs, 1);
            for (int i = 0; i < types.Length; i++)
            {
                Assert.That(first[i] ^ second[i], Is.True, $"strip {i}");
            }
        }
    }
}
