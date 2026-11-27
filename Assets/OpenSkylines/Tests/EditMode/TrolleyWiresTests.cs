using System;
using System.Collections.Generic;
using NUnit.Framework;
using OpenSkylines.Core.Transit;

namespace OpenSkylines.Tests
{
    /// <summary>Trolleybus wires as a network at junctions: runs, turnouts, merges, crossings, wire ends and pole funnels.</summary>
    public class TrolleyWiresTests
    {
        /// <summary>A two-way street leaving the junction at <paramref name="degrees"/>, right-hand traffic: in on its right, out on its left.</summary>
        static TrolleyWires.Arm Street(float degrees, bool wired)
        {
            float a = degrees * (float)Math.PI / 180f;
            return new TrolleyWires.Arm { Wired = wired, HasIn = true, InAngle = a + 0.1f, HasOut = true, OutAngle = a - 0.1f };
        }

        [Test]
        public void StraightThroughIsOneRunEachWay()
        {
            var arms = new List<TrolleyWires.Arm> { Street(0, true), Street(180, true) };
            TrolleyWires.Plan plan = TrolleyWires.PlanJunction(arms);
            Assert.That(plan.Runs, Has.Member(new TrolleyWires.Run(0, 1)));
            Assert.That(plan.Runs, Has.Member(new TrolleyWires.Run(1, 0)));
            Assert.That(plan.Runs.Count, Is.EqualTo(2));
            Assert.That(plan.Turnouts, Is.Empty);
            Assert.That(plan.Merges, Is.Empty);
            Assert.That(plan.Crossings, Is.Empty);
            Assert.That(plan.WireEnds, Is.Empty);
            Assert.That(plan.PoleFunnels, Is.Empty);
        }

        [Test]
        public void FullyWiredCrossroadsHasTurnoutsMergesAndCrossings()
        {
            var arms = new List<TrolleyWires.Arm> { Street(0, true), Street(90, true), Street(180, true), Street(270, true) };
            TrolleyWires.Plan plan = TrolleyWires.PlanJunction(arms);
            Assert.That(plan.Runs.Count, Is.EqualTo(12), "every approach to each other exit, no U-turns");
            Assert.That(plan.Turnouts.Count, Is.EqualTo(4));
            Assert.That(plan.TurnoutCount, Is.EqualTo(8), "three ways out of each approach: two turnouts");
            Assert.That(plan.MergeCount, Is.EqualTo(8));
            Assert.That(plan.Crossings.Count, Is.GreaterThan(0));
            int east = plan.Runs.IndexOf(new TrolleyWires.Run(0, 2)), north = plan.Runs.IndexOf(new TrolleyWires.Run(1, 3));
            Assert.That(plan.Crossings, Has.Member((Math.Min(east, north), Math.Max(east, north))), "the two straight runs cross");
        }

        [Test]
        public void ParallelOppositeRunsDoNotCross()
        {
            var arms = new List<TrolleyWires.Arm> { Street(0, true), Street(180, true) };
            Assert.That(TrolleyWires.Cross(arms, new TrolleyWires.Run(0, 1), new TrolleyWires.Run(1, 0)), Is.False);
        }

        [Test]
        public void NearSideTurnsDoNotCrossTheOppositeNearSideTurn()
        {
            // Right-hand traffic: from the east turning right goes north (counter-clockwise angles: 0 east, 90 north).
            var arms = new List<TrolleyWires.Arm> { Street(0, true), Street(90, true), Street(180, true), Street(270, true) };
            Assert.That(TrolleyWires.Cross(arms, new TrolleyWires.Run(0, 1), new TrolleyWires.Run(2, 3)), Is.False);
        }

        [Test]
        public void UnwiredStreetGetsWireEndsAndPoleFunnels()
        {
            var arms = new List<TrolleyWires.Arm> { Street(0, true), Street(90, false), Street(180, true) };
            TrolleyWires.Plan plan = TrolleyWires.PlanJunction(arms);
            Assert.That(plan.Runs.Count, Is.EqualTo(2), "no wires into or out of the unwired street");
            Assert.That(plan.WireEnds, Has.Member(0));
            Assert.That(plan.WireEnds, Has.Member(2));
            Assert.That(plan.WireEnds, Has.No.Member(1));
            Assert.That(plan.PoleFunnels, Has.Member(0));
            Assert.That(plan.PoleFunnels, Has.Member(2));
        }

        [Test]
        public void EndOfTheWiresOnAStreetThatGoesOn()
        {
            var arms = new List<TrolleyWires.Arm> { Street(0, true), Street(180, false) };
            TrolleyWires.Plan plan = TrolleyWires.PlanJunction(arms);
            Assert.That(plan.Runs, Is.Empty);
            Assert.That(plan.WireEnds, Has.Member(0));
            Assert.That(plan.PoleFunnels, Has.Member(0));
        }

        [Test]
        public void OneWayArmsOnlyWireTheirDirection()
        {
            var arms = new List<TrolleyWires.Arm>
            {
                Street(0, true),
                new TrolleyWires.Arm { Wired = true, HasIn = true, InAngle = (float)Math.PI },
                new TrolleyWires.Arm { Wired = true, HasOut = true, OutAngle = (float)Math.PI / 2f },
            };
            TrolleyWires.Plan plan = TrolleyWires.PlanJunction(arms);
            Assert.That(plan.Runs, Has.No.Member(new TrolleyWires.Run(0, 1)));
            Assert.That(plan.Runs, Has.No.Member(new TrolleyWires.Run(2, 0)));
            Assert.That(plan.Runs, Has.Member(new TrolleyWires.Run(1, 2)));
            Assert.That(plan.Runs, Has.Member(new TrolleyWires.Run(1, 0)));
            Assert.That(plan.Runs, Has.Member(new TrolleyWires.Run(0, 2)));
            Assert.That(plan.WireEnds, Is.Empty);
        }

        [Test]
        public void NoWiredArmsNoWires()
        {
            var arms = new List<TrolleyWires.Arm> { Street(0, false), Street(120, false), Street(240, false) };
            TrolleyWires.Plan plan = TrolleyWires.PlanJunction(arms);
            Assert.That(plan.Runs, Is.Empty);
            Assert.That(plan.WireEnds, Is.Empty);
            Assert.That(plan.PoleFunnels, Is.Empty);
        }
    }
}
