using System;
using System.Collections.Generic;
using NUnit.Framework;
using OpenSkylines.Core.Utilities;
using System.Numerics;

namespace OpenSkylines.Tests
{
    /// <summary>How overhead wires hang: sag between poles, and poles added to keep the wire clear of the ground.</summary>
    public class OverheadSpansTests
    {
        static readonly Func<Vector2, float> Flat = _ => 10f;

        [Test]
        public void WiresSagMoreOnLongerAndSlackerSpans()
        {
            Assert.That(OverheadSpans.MidSpanSag(40f, OverheadSpans.PowerTautness(4)), Is.EqualTo(0.4f).Within(0.01f), "40 m low-voltage span");
            Assert.That(OverheadSpans.MidSpanSag(80f, OverheadSpans.PowerTautness(150)), Is.EqualTo(1.0f).Within(0.01f), "80 m 15 kV span");
            Assert.That(OverheadSpans.MidSpanSag(300f, OverheadSpans.PowerTautness(600)), Is.EqualTo(7.5f).Within(0.01f), "300 m pylon span");

            var from = new Vector3(0f, 20f, 0f);
            var to = new Vector3(80f, 20f, 0f);
            Assert.That(OverheadSpans.WireAt(from, to, 0.5f, 800f).Y, Is.EqualTo(19f).Within(0.01f), "lowest in the middle");
            Assert.That(OverheadSpans.WireAt(from, to, 0f, 800f).Y, Is.EqualTo(20f), "hangs from the pole");
        }

        [Test]
        public void OnFlatGroundPolesStandEvenly()
        {
            List<Vector3> poles = OverheadSpans.Poles(new Vector3(0f, 0f, 0f), new Vector3(400f, 0f, 0f), 80f, 11f, 6f, 800f, Flat);
            Assert.That(poles.Count, Is.EqualTo(6));
            for (int i = 0; i < poles.Count; i++)
            {
                Assert.That(poles[i].X, Is.EqualTo(80f * i).Within(0.01f));
                Assert.That(poles[i].Y, Is.EqualTo(10f), "on the ground");
            }
        }

        [Test]
        public void ARiseBetweenPolesGetsAnotherPoleSoTheWireStaysClear()
        {
            // A 9 m bank in the middle of an 80 m span: the wire, 11 m up at the poles, would pass 1 m over it.
            Func<Vector2, float> bank = xz => 10f + 9f * Math.Max(0f, 1f - Math.Abs(xz.X - 40f) / 12f);
            Vector3 a = new Vector3(0f, 0f, 0f), b = new Vector3(80f, 0f, 0f);
            Assert.That(OverheadSpans.LowestClearance(new List<Vector3> { new Vector3(0f, 10f, 0f), new Vector3(80f, 10f, 0f) }, 11f, 800f, bank),
                Is.LessThan(6f), "without help the wire comes too near");

            List<Vector3> poles = OverheadSpans.Poles(a, b, 80f, 11f, 6f, 800f, bank);
            Assert.That(poles.Count, Is.GreaterThan(2), "a pole is added");
            Assert.That(OverheadSpans.LowestClearance(poles, 11f, 800f, bank), Is.GreaterThanOrEqualTo(6f - 0.01f), "and the wire clears the bank");
            for (int i = 1; i < poles.Count; i++)
            {
                Assert.That(poles[i].X - poles[i - 1].X, Is.GreaterThanOrEqualTo(OverheadSpans.ShortestSpan - 0.01f), "no span shorter than the shortest");
            }
        }

        [Test]
        public void ASpanIsNeverSplitBelowTheShortest()
        {
            // A wall right under an 18 m span: halving it would leave spans under the shortest, so it stays as it is.
            Func<Vector2, float> wall = xz => xz.X > 7f && xz.X < 11f ? 30f : 10f;
            List<Vector3> poles = OverheadSpans.Poles(new Vector3(0f, 0f, 0f), new Vector3(18f, 0f, 0f), 18f, 7f, 5.5f, 500f, wall);
            Assert.That(poles.Count, Is.EqualTo(2));
        }
    }
}
