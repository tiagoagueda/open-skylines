using System;
using NUnit.Framework;
using OpenSkylines.Core.Setup;

namespace OpenSkylines.Tests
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
        public void AnIslandWithNoDryWayOutGetsNoRoad()
        {
            Assert.That(OutsideRoadPlan.Find(8000.0, 8000.0, (x, z) => x * x + z * z < 1000.0 * 1000.0 ? 10.0 : -5.0), Is.Null);
            Assert.That(OutsideRoadPlan.Find(8000.0, 8000.0, (x, z) => -5.0), Is.Null);
        }
    }
}
