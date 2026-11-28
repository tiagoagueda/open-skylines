using System.Collections.Generic;
using System.Numerics;
using NUnit.Framework;
using OpenSkylines.Core.Transit;

namespace OpenSkylines.Tests
{
    /// <summary>Street lifts' arithmetic (issue #198): timing, capacity, price, placement and which street corner each end joins.</summary>
    public class StreetLiftTests
    {
        static StreetLiftType Tower => StreetLifts.Type("lift.tower");
        static StreetLiftType Panoramic => StreetLifts.Type("lift.panoramic");

        [Test]
        public void TheTypesAreKnownAndSane()
        {
            Assert.That(StreetLifts.Types.Count, Is.GreaterThanOrEqualTo(2));
            foreach (StreetLiftType t in StreetLifts.Types)
            {
                Assert.That(StreetLifts.Type(t.Id), Is.SameAs(t));
                Assert.That(t.Cabins, Is.GreaterThan(0));
                Assert.That(t.CabinCapacity, Is.GreaterThan(0));
                Assert.That(t.SpeedMs, Is.GreaterThan(0f));
                Assert.That(t.MaxRise, Is.GreaterThan(StreetLifts.MinRise));
            }

            Assert.That(StreetLifts.Type("lift.none"), Is.Null);
        }

        [Test]
        public void TheTypesNameTheirModels()
        {
            Assert.That(Tower.AssetId, Is.EqualTo("core.europe-transit/street-lift-tower"));
            Assert.That(Panoramic.AssetId, Is.EqualTo("core.europe-transit/street-lift-panoramic"));
            foreach (StreetLiftType t in new[] { Tower, Panoramic })
            {
                Assert.That(t.CabinAsset, Is.EqualTo("core.europe-transit/street-lift-cabin"), t.Id);
                // The climb the model is built for (Tools/assets/transit_lifts.py): one the type can make.
                Assert.That(t.ModelRise, Is.InRange(StreetLifts.MinRise, t.MaxRise), t.Id);
            }

            Assert.That(Tower.ModelRise, Is.EqualTo(30f));
            Assert.That(Panoramic.ModelRise, Is.EqualTo(20f));
        }

        [Test]
        public void ASantaJustaClimbTakesAboutAMinuteAndAHalfAcross()
        {
            // About 45 m up and 25 m of walkway, as from the Rua do Ouro to the Largo do Carmo.
            float rise = 45f, bridge = 25f;
            float run = StreetLifts.RunSeconds(Tower, rise);
            Assert.That(run, Is.EqualTo(45f + StreetLifts.AccelerationSeconds).Within(1e-3f));
            float cycle = StreetLifts.CycleSeconds(Tower, rise);
            Assert.That(cycle, Is.EqualTo(2f * (run + Tower.DwellSeconds)).Within(1e-3f));
            // Two cabins counterbalanced: one leaves each landing every half cycle.
            Assert.That(StreetLifts.HeadwaySeconds(Tower, rise), Is.EqualTo(cycle / 2f).Within(1e-3f));
            Assert.That(StreetLifts.MeanWaitSeconds(Tower, rise), Is.EqualTo(cycle / 4f).Within(1e-3f));

            float across = StreetLifts.CrossingSeconds(Tower, rise, bridge);
            Assert.That(across, Is.EqualTo(cycle / 4f + Tower.DwellSeconds + run + bridge / StreetLifts.WalkSpeed).Within(1e-3f));
            Assert.That(across, Is.InRange(90f, 180f));
            Assert.That(across, Is.LessThan(StreetLifts.StairsSeconds(rise)), "the lift beats the stairs");
        }

        [Test]
        public void CapacityFollowsTheCabinsAndTheCycle()
        {
            int tower = StreetLifts.CapacityPerHour(Tower, 45f);
            Assert.That(tower, Is.EqualTo((int)System.Math.Floor(2 * 24 * 3600f / StreetLifts.CycleSeconds(Tower, 45f))));
            Assert.That(StreetLifts.CapacityPerHour(Tower, 20f), Is.GreaterThan(tower), "a shorter climb turns round sooner");
            Assert.That(StreetLifts.CapacityPerHour(Panoramic, 20f), Is.GreaterThan(0));
        }

        [Test]
        public void PriceAndUpkeepGrowWithTheClimbAndTheBridge()
        {
            long low = StreetLifts.BuildCostCents(Tower, 20f, 10f);
            long high = StreetLifts.BuildCostCents(Tower, 40f, 10f);
            long longer = StreetLifts.BuildCostCents(Tower, 20f, 30f);
            Assert.That(low, Is.EqualTo(Tower.BaseCents + 20 * Tower.PerRiseMetreCents + 10 * Tower.PerBridgeMetreCents));
            Assert.That(high, Is.GreaterThan(low));
            Assert.That(longer, Is.GreaterThan(low));
            Assert.That(StreetLifts.UpkeepCentsPerYear(Tower, low), Is.EqualTo(low * Tower.UpkeepBpPerYear / 10_000));
            Assert.That(StreetLifts.BuildCostCents(Panoramic, 20f, 10f), Is.LessThan(low));
        }

        [Test]
        public void PlacementNeedsAClimbTheLiftCanMakeAndAShortBridge()
        {
            var foot = new Vector3(0f, 10f, 0f);
            Assert.That(StreetLifts.Check(Tower, foot, new Vector3(20f, 40f, 0f)), Is.Null);
            Assert.That(StreetLifts.Check(Tower, new Vector3(20f, 40f, 0f), foot), Is.Null, "either order");
            Assert.That(StreetLifts.Check(Tower, foot, new Vector3(20f, 12f, 0f)), Is.Not.Null, "nearly level");
            Assert.That(StreetLifts.Check(Tower, foot, new Vector3(20f, 70f, 0f)), Is.Not.Null, "too high");
            Assert.That(StreetLifts.Check(Panoramic, foot, new Vector3(0f, 50f, 0f)), Is.Not.Null, "too high for the smaller lift");
            Assert.That(StreetLifts.Check(Tower, foot, new Vector3(80f, 40f, 0f)), Is.Not.Null, "bridge too long");
            Assert.That(StreetLifts.Check(null, foot, new Vector3(20f, 40f, 0f)), Is.Not.Null);

            (Vector3 bottom, Vector3 top) = StreetLifts.Order(new Vector3(1f, 30f, 2f), new Vector3(3f, 5f, 4f));
            Assert.That(bottom.Y, Is.EqualTo(5f));
            Assert.That(top.Y, Is.EqualTo(30f));
        }

        [Test]
        public void EachEndJoinsTheNearestCornerAtItsOwnLevel()
        {
            var corners = new List<Vector3>
            {
                new Vector3(0f, 0f, 0f),    // lower street
                new Vector3(30f, 0f, 0f),   // lower street, further
                new Vector3(5f, 40f, 5f),   // upper street, right over the foot
                new Vector3(10f, 40f, 30f), // upper street, by the bridge's end
            };

            var bottom = new Vector3(8f, 0f, 2f);
            var top = new Vector3(8f, 40f, 28f);
            Assert.That(StreetLifts.Anchor(bottom, corners), Is.EqualTo(0), "the foot finds the lower street, not the upper one overhead");
            Assert.That(StreetLifts.Anchor(top, corners, 0), Is.EqualTo(3));
            Assert.That(StreetLifts.Anchor(new Vector3(500f, 0f, 0f), corners), Is.EqualTo(-1), "out of reach");
            Assert.That(StreetLifts.Anchor(new Vector3(0f, 20f, 0f), corners), Is.EqualTo(-1), "no street at mid height");
            Assert.That(StreetLifts.Anchor(bottom, new List<Vector3> { corners[0] }, 0), Is.EqualTo(-1), "the other end's corner is never taken");
        }

        [Test]
        public void TheWayThroughGoesUpTheShaftThenOverTheBridge()
        {
            var from = new Vector3(0f, 0f, 0f);
            var bottom = new Vector3(8f, 0f, 2f);
            var top = new Vector3(8f, 40f, 28f);
            var to = new Vector3(10f, 40f, 30f);
            List<Vector3> path = StreetLifts.Path(from, bottom, top, to);
            Assert.That(path, Is.EqualTo(new[] { from, bottom, new Vector3(8f, 40f, 2f), top, to }));

            // A foot on the corner itself and a bridge landing on the other: the repeats go.
            Assert.That(StreetLifts.Path(bottom, bottom, top, top).Count, Is.EqualTo(3));

            // The pace makes walking the way take as long as the crossing plus the walks to and from it.
            float length = 0f;
            for (int i = 1; i < path.Count; i++) length += Vector3.Distance(path[i - 1], path[i]);
            float walk = StreetLifts.Flat(from, bottom) + StreetLifts.Flat(top, to);
            float crossing = StreetLifts.CrossingSeconds(Tower, 40f, StreetLifts.Flat(bottom, top));
            float speed = StreetLifts.PathSpeed(length, crossing, walk, 2f);
            Assert.That(length / speed, Is.EqualTo(crossing + walk / StreetLifts.WalkSpeed).Within(0.01f));
            Assert.That(StreetLifts.PathSpeed(1000f, 1f, 0f, 2f), Is.EqualTo(2f), "never faster than walking allows");
        }

        [Test]
        public void TheSameLiftsAreTheSameSpansAndAnyChangeIsNot()
        {
            var a = new StreetLiftSpan(7, new Vector3(0f, 0f, 0f), new Vector3(0f, 30f, 20f), 60f);
            var b = new StreetLiftSpan(9, new Vector3(100f, 5f, 0f), new Vector3(100f, 25f, 15f), 45f);

            // Nothing changed (another world touched the shared version): no rebuild, empty or not.
            Assert.That(StreetLifts.SameSpans(new List<StreetLiftSpan>(), null), Is.True);
            Assert.That(StreetLifts.SameSpans(new[] { a, b }, new List<StreetLiftSpan> { a, b }), Is.True);

            // A lift built or taken down, moved, slower, or the lifts in another order: rebuild.
            Assert.That(StreetLifts.SameSpans(new[] { a }, new[] { a, b }), Is.False);
            Assert.That(StreetLifts.SameSpans(new[] { a, b }, new[] { b, a }), Is.False);
            Assert.That(StreetLifts.SameSpans(new[] { a }, new[] { new StreetLiftSpan(7, a.Bottom, new Vector3(0f, 30f, 21f), 60f) }), Is.False);
            Assert.That(StreetLifts.SameSpans(new[] { a }, new[] { new StreetLiftSpan(7, a.Bottom, a.Top, 61f) }), Is.False);
            Assert.That(StreetLifts.SameSpans(new[] { a }, new[] { new StreetLiftSpan(8, a.Bottom, a.Top, 60f) }), Is.False);
        }
    }
}
