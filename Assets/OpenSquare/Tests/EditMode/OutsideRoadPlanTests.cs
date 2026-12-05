using System;
using NUnit.Framework;
using OpenSquare.Core.Setup;

namespace OpenSquare.Tests
{
    /// <summary>The road to the outside world of a new generated map (issue #637).</summary>
    public class OutsideRoadPlanTests
    {
        static double Flat(double x, double z) => 10.0;

        static void AssertSound(OutsideRoadPlan plan, double width, double length, Func<double, double, double> ground)
        {
            Assert.That(plan, Is.Not.Null);
            Assert.That(plan.Points.Count, Is.GreaterThan(1));
            (double X, double Z) end = plan.Points[plan.Points.Count - 1];
            double toEdge = Math.Min(width / 2 - Math.Abs(end.X), length / 2 - Math.Abs(end.Z));
            Assert.That(toEdge, Is.InRange(0.0, 40.0), "the road ends where a road end counts as a link to the outside");
            for (int i = 1; i < plan.Points.Count; i++)
            {
                (double X, double Z) a = plan.Points[i - 1], b = plan.Points[i];
                double piece = Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Z - a.Z) * (b.Z - a.Z));
                Assert.That(piece, Is.InRange(40.0, OutsideRoadPlan.MaxPiece + 0.001));
                Assert.That(OutsideRoadPlan.IsDry(a, b, ground, 33.0), Is.True, "piece " + i + " stays dry");
            }
        }

        [Test]
        public void ARoadLeadsFromTheMiddleToTheNearestEdge()
        {
            OutsideRoadPlan plan = OutsideRoadPlan.Find(8000.0, 6000.0, Flat);
            AssertSound(plan, 8000.0, 6000.0, Flat);
            Assert.That(Math.Abs(plan.Points[0].X) + Math.Abs(plan.Points[0].Z), Is.LessThan(200.0));
            Assert.That(Math.Abs(plan.Points[plan.Points.Count - 1].Z), Is.GreaterThan(2950.0), "the shorter way out");
            Assert.That(plan.PowerAt, Is.Not.Null);
            Assert.That(plan.WaterAt, Is.Not.Null);
            double dx = plan.PowerAt.Value.X - plan.WaterAt.Value.X, dz = plan.PowerAt.Value.Z - plan.WaterAt.Value.Z;
            Assert.That(Math.Sqrt(dx * dx + dz * dz), Is.GreaterThan(30.0), "on either side of the road");

            // The transformer and the water connection join the streets' cables and mains: within 20 m of the road's end.
            (double X, double Z) end = plan.Points[0];
            foreach ((double X, double Z) spot in new[] { plan.TransformerAt.Value, plan.WaterAt.Value })
            {
                double fromEnd = Math.Sqrt((spot.X - end.X) * (spot.X - end.X) + (spot.Z - end.Z) * (spot.Z - end.Z));
                Assert.That(fromEnd, Is.LessThan(19.0));
            }
        }

        [Test]
        public void TheSameGroundGivesTheSameRoad()
        {
            Func<double, double, double> ground = (x, z) => 20.0 + 15.0 * Math.Sin(x / 400.0) * Math.Cos(z / 300.0);
            OutsideRoadPlan a = OutsideRoadPlan.Find(8000.0, 8000.0, ground), b = OutsideRoadPlan.Find(8000.0, 8000.0, ground);
            AssertSound(a, 8000.0, 8000.0, ground);
            Assert.That(b.Points, Is.EqualTo(a.Points));
            Assert.That(b.PowerAt, Is.EqualTo(a.PowerAt));
            Assert.That(b.TransformerAt, Is.EqualTo(a.TransformerAt));
            Assert.That(b.WaterAt, Is.EqualTo(a.WaterAt));
        }

        [Test]
        public void TheRoadGoesRoundWaterAndStartsOnDryGround()
        {
            // The middle is a bay; water closes every side but the west, with a lake in that way too.
            Func<double, double, double> ground = (x, z) =>
            {
                if (x * x + z * z < 300.0 * 300.0) return -5.0;
                if (Math.Abs(z) > 2000.0 || x > 2000.0) return x < -2000.0 ? 10.0 : -5.0;
                if ((x + 1500.0) * (x + 1500.0) + z * z < 600.0 * 600.0) return -5.0;
                return 10.0;
            };
            OutsideRoadPlan plan = OutsideRoadPlan.Find(8000.0, 8000.0, ground);
            AssertSound(plan, 8000.0, 8000.0, ground);
            Assert.That(plan.Points[plan.Points.Count - 1].X, Is.LessThan(-3900.0));
        }

        [Test]
        public void TheStarterAreaLiesBesideTheRoadsTownEnd()
        {
            OutsideRoadPlan road = OutsideRoadPlan.Find(8000.0, 8000.0, Flat);
            var patches = road.StarterArea(8000.0, 8000.0, Flat);
            Assert.That(patches.ConvertAll(p => p.Use), Is.EqualTo(new[]
            {
                OutsideRoadPlan.StarterUse.Homes, OutsideRoadPlan.StarterUse.Shops, OutsideRoadPlan.StarterUse.LightIndustry,
            }));
            foreach (OutsideRoadPlan.StarterPatch patch in patches)
            {
                Assert.That(patch.Centres, Is.Not.Empty);
                foreach ((double X, double Z) c in patch.Centres)
                {
                    double nearest = double.MaxValue;
                    for (int i = 1; i < road.Points.Count; i++) nearest = Math.Min(nearest, ToSegment(c, road.Points[i - 1], road.Points[i]));
                    Assert.That(nearest, Is.InRange(40.0, 140.0), "beside the road, not on it or far off");
                    double dx = c.X - road.Points[0].X, dz = c.Z - road.Points[0].Z;
                    Assert.That(Math.Sqrt(dx * dx + dz * dz), Is.LessThan(600.0), "by the town's end");
                }
            }

            Assert.That(road.StarterArea(8000.0, 8000.0, Flat)[0].Centres, Is.EqualTo(patches[0].Centres), "the same road, the same area");
        }

        [Test]
        public void TheStarterAreaKeepsToDryGround()
        {
            OutsideRoadPlan road = OutsideRoadPlan.Find(8000.0, 8000.0, Flat);
            Assert.That(road.StarterArea(8000.0, 8000.0, (x, z) => -5.0), Is.Empty);
        }

        static double ToSegment((double X, double Z) p, (double X, double Z) a, (double X, double Z) b)
        {
            double dx = b.X - a.X, dz = b.Z - a.Z;
            double t = Math.Max(0.0, Math.Min(1.0, ((p.X - a.X) * dx + (p.Z - a.Z) * dz) / (dx * dx + dz * dz)));
            double ex = p.X - a.X - dx * t, ez = p.Z - a.Z - dz * t;
            return Math.Sqrt(ex * ex + ez * ez);
        }

        [Test]
        public void AnIslandWithNoDryWayOutGetsNoRoad()
        {
            Assert.That(OutsideRoadPlan.Find(8000.0, 8000.0, (x, z) => x * x + z * z < 1000.0 * 1000.0 ? 10.0 : -5.0), Is.Null);
            Assert.That(OutsideRoadPlan.Find(8000.0, 8000.0, (x, z) => -5.0), Is.Null);
        }

        // An island 1000 m across the middle, a strait 300 m wide, then the mainland to the edge.
        static double Strait(double x, double z)
        {
            double r = Math.Sqrt(x * x + z * z);
            return r < 1000.0 || r > 1300.0 ? 10.0 : -5.0;
        }

        [Test]
        public void AnIslandBeyondANarrowStraitGetsABridge()
        {
            OutsideRoadPlan plan = OutsideRoadPlan.Find(8000.0, 8000.0, Strait);
            Assert.That(plan, Is.Not.Null);
            int bridges = 0;
            for (int i = 1; i < plan.Points.Count; i++)
            {
                (double X, double Z) a = plan.Points[i - 1], b = plan.Points[i];
                double piece = Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Z - a.Z) * (b.Z - a.Z));
                if (plan.IsBridged(i))
                {
                    bridges++;
                    Assert.That(piece, Is.LessThanOrEqualTo(OutsideRoadPlan.MaxBridge));
                    Assert.That(Strait(a.X, a.Z), Is.GreaterThan(0.0), "a bridge starts on dry ground");
                    Assert.That(Strait(b.X, b.Z), Is.GreaterThan(0.0), "and ends on dry ground");
                }
                else
                {
                    Assert.That(piece, Is.LessThanOrEqualTo(OutsideRoadPlan.MaxPiece + 0.001));
                    Assert.That(OutsideRoadPlan.IsDry(a, b, Strait, 33.0), Is.True, "the rest stays dry");
                }
            }

            Assert.That(bridges, Is.EqualTo(1), "one crossing, at the narrowest place");
            (double X, double Z) end = plan.Points[plan.Points.Count - 1];
            Assert.That(Math.Min(4000.0 - Math.Abs(end.X), 4000.0 - Math.Abs(end.Z)), Is.InRange(0.0, 40.0));
        }

        [Test]
        public void AStraitTooWideForABridgeStillGetsNoRoad()
        {
            Assert.That(OutsideRoadPlan.Find(8000.0, 8000.0,
                (x, z) => Math.Sqrt(x * x + z * z) is double r && (r < 1000.0 || r > 1800.0) ? 10.0 : -5.0), Is.Null);
        }

        [Test]
        public void ADryMapHasNoBridges()
        {
            OutsideRoadPlan plan = OutsideRoadPlan.Find(8000.0, 6000.0, Flat);
            for (int i = 0; i < plan.Points.Count; i++) Assert.That(plan.IsBridged(i), Is.False);
        }
    }
}
