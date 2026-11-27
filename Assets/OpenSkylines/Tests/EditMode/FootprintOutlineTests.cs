using System;
using System.Collections.Generic;
using NUnit.Framework;
using OpenSkylines.Core.Zoning;
using OpenSkylines.UI;

namespace OpenSkylines.Tests
{
    /// <summary>Footprints that aren't rectangles (issue #263): cleaning, courtyards, triangles, roofs moved in and picking.</summary>
    public class FootprintOutlineTests
    {
        // An L: 20 by 16 with a 10 by 8 corner cut away (area 240), clockwise and closed as OSM gives it.
        static readonly float[] L = { 0, 0, 0, 16, 10, 16, 10, 8, 20, 8, 20, 0, 0, 0 };

        static double TriangleArea(FootprintOutline o)
        {
            List<int> t = o.Triangulate(out float[] p);
            double sum = 0;
            for (int i = 0; i + 2 < t.Count; i += 3)
            {
                int a = t[i], b = t[i + 1], c = t[i + 2];
                double cross = (p[2 * b] - p[2 * a]) * (double)(p[2 * c + 1] - p[2 * a + 1]) - (p[2 * b + 1] - p[2 * a + 1]) * (double)(p[2 * c] - p[2 * a]);
                Assert.That(cross, Is.GreaterThan(0), "every triangle turns counter-clockwise");
                sum += cross * 0.5;
            }

            return sum;
        }

        [Test]
        public void AnLIsCleanedAndTurnedCounterClockwise()
        {
            FootprintOutline o = FootprintOutline.FromRings(new[] { L }, 1);
            Assert.That(o, Is.Not.Null);
            Assert.That(o.RingCount, Is.EqualTo(1));
            Assert.That(o.Ring(0).Length / 2, Is.EqualTo(6), "the closing point goes");
            Assert.That(FootprintOutline.SignedArea(o.Ring(0)), Is.GreaterThan(0));
            Assert.That(o.Area, Is.EqualTo(240f).Within(1e-3f));
            Assert.That(o.Contains(5f, 12f), Is.True);
            Assert.That(o.Contains(15f, 12f), Is.False, "the cut corner is outside");
        }

        [Test]
        public void StraightLinePointsAndDuplicatesAreDropped()
        {
            float[] square = { 0, 0, 5, 0, 5, 0.01f, 10, 0, 10, 10, 10, 10.1f, 0, 10 };
            FootprintOutline o = FootprintOutline.FromRings(new[] { square }, 1);
            Assert.That(o.Ring(0).Length / 2, Is.EqualTo(4));
        }

        [Test]
        public void LongRingsAreSimplifiedToTheLimit()
        {
            int n = 200;
            var circle = new float[n * 2];
            for (int i = 0; i < n; i++)
            {
                circle[2 * i] = 30f * (float)Math.Cos(2 * Math.PI * i / n);
                circle[2 * i + 1] = 30f * (float)Math.Sin(2 * Math.PI * i / n);
            }

            FootprintOutline o = FootprintOutline.FromRings(new[] { circle }, 1);
            Assert.That(o.Ring(0).Length / 2, Is.LessThanOrEqualTo(FootprintOutline.MaxRingPoints));
            Assert.That(o.Area, Is.EqualTo(Math.PI * 900).Within(30));
        }

        [Test]
        public void ARingThatCrossesItselfIsRefused()
        {
            float[] bowTie = { 0, 0, 10, 10, 10, 0, 0, 10 };
            Assert.That(FootprintOutline.FromRings(new[] { bowTie }, 1), Is.Null);
        }

        [Test]
        public void TrianglesCoverAnL()
        {
            FootprintOutline o = FootprintOutline.FromRings(new[] { L }, 1);
            Assert.That(TriangleArea(o), Is.EqualTo(240).Within(1e-2));
        }

        [Test]
        public void ACourtyardIsKeptOpen()
        {
            FootprintOutline o = FootprintOutline.Courtyard(100f, 50f, 0f, 1f, 20f, 15f, 8f, 5f);
            Assert.That(o.HasHoles, Is.True);
            Assert.That(o.Area, Is.EqualTo(40 * 30 - 16 * 10).Within(1e-2f));
            Assert.That(o.Contains(100f, 50f), Is.False, "the yard is open");
            Assert.That(o.Contains(100f, 50f + 12f), Is.True, "the front wing is building");
            Assert.That(TriangleArea(o), Is.EqualTo(40 * 30 - 16 * 10).Within(0.5));
        }

        [Test]
        public void AHoleOutsideTheBuildingIsDropped()
        {
            float[] outer = { 0, 0, 10, 0, 10, 10, 0, 10 };
            float[] stray = { 20, 20, 22, 20, 22, 22, 20, 22 };
            FootprintOutline o = FootprintOutline.FromRings(new[] { outer, stray }, 1);
            Assert.That(o.RingCount, Is.EqualTo(1));
            Assert.That(o.HasHoles, Is.False);
        }

        [Test]
        public void ARealCourtyardFromOsmTriangulates()
        {
            // A U-ish block with a courtyard off-centre and an irregular outer ring.
            float[] outer = { 0, 0, 40, 2, 42, 30, 25, 33, 20, 28, 2, 31 };
            float[] yard = { 10, 8, 10, 20, 30, 22, 31, 9 };
            FootprintOutline o = FootprintOutline.FromRings(new[] { outer, yard }, 1);
            Assert.That(o.HasHoles, Is.True);
            Assert.That(TriangleArea(o), Is.EqualTo(o.Area).Within(o.Area * 0.001));
        }

        [Test]
        public void TwoCourtyardsTriangulate()
        {
            float[] outer = { 0, 0, 60, 0, 60, 30, 0, 30 };
            float[] a = { 8, 8, 22, 8, 22, 22, 8, 22 };
            float[] b = { 38, 8, 52, 8, 52, 22, 38, 22 };
            FootprintOutline o = FootprintOutline.FromRings(new[] { outer, a, b }, 1);
            Assert.That(o.RingCount, Is.EqualTo(3));
            Assert.That(TriangleArea(o), Is.EqualTo(60 * 30 - 2 * 14 * 14).Within(0.5));
        }

        [Test]
        public void InsetMovesEdgesInAndGrowsCourtyards()
        {
            FootprintOutline o = FootprintOutline.Courtyard(0f, 0f, 0f, 1f, 20f, 15f, 8f, 5f);
            FootprintOutline inset = o.Inset(2f);
            Assert.That(inset, Is.Not.Null);
            Assert.That(inset.Area, Is.EqualTo(36 * 26 - 20 * 14).Within(0.05f));
            Assert.That(o.Inset(5.5f), Is.Null, "the front and back wings are 10 m deep: 5.5 m in from both sides leaves nothing");
        }

        [Test]
        public void InsetOfAnLKeepsItsShape()
        {
            FootprintOutline o = FootprintOutline.FromRings(new[] { L }, 1);
            FootprintOutline inset = o.Inset(1f);
            Assert.That(inset, Is.Not.Null);
            Assert.That(inset.Ring(0).Length, Is.EqualTo(o.Ring(0).Length));
            Assert.That(inset.Area, Is.EqualTo(18 * 6 + 8 * 8).Within(0.05f));
            Assert.That(o.Inset(5f), Is.Null, "the wing is 8 m wide");
        }

        [Test]
        public void LShapeCutsTheBackCornerOnTheChosenSide()
        {
            // Facing +Z (the street to the north); Right is (fz, -fx) = +X.
            FootprintOutline right = FootprintOutline.LShape(0f, 0f, 0f, 1f, 10f, 8f, 6f, 5f, true);
            Assert.That(right.Area, Is.EqualTo(20 * 16 - 30).Within(1e-3f));
            Assert.That(right.Contains(8f, -7f), Is.False, "back right is cut");
            Assert.That(right.Contains(-8f, -7f), Is.True);
            Assert.That(right.Contains(8f, 7f), Is.True, "the street front is whole");
            FootprintOutline left = FootprintOutline.LShape(0f, 0f, 0f, 1f, 10f, 8f, 6f, 5f, false);
            Assert.That(left.Contains(-8f, -7f), Is.False);
        }

        [Test]
        public void RayPrismPicksWallsRoofAndNotTheCourtyard()
        {
            FootprintOutline o = FootprintOutline.Courtyard(0f, 0f, 0f, 1f, 20f, 15f, 8f, 5f);
            // Straight down onto the front wing's roof at 12 m.
            Assert.That(InspectMaths.RayPrism(0f, 100f, 12f, 0f, -1f, 0f, o, 0f, 12f), Is.EqualTo(88f).Within(1e-3f));
            // Straight down into the courtyard: nothing.
            Assert.That(InspectMaths.RayPrism(0f, 100f, 0f, 0f, -1f, 0f, o, 0f, 12f), Is.EqualTo(InspectMaths.Miss));
            // Level from the west at 5 m: the outer wall at x = -20.
            Assert.That(InspectMaths.RayPrism(-50f, 5f, 10f, 1f, 0f, 0f, o, 0f, 12f), Is.EqualTo(30f).Within(1e-3f));
            // Level through the courtyard (z = 0): the outer wall first, from inside the yard the yard wall.
            Assert.That(InspectMaths.RayPrism(0f, 5f, 0f, 1f, 0f, 0f, o, 0f, 12f), Is.EqualTo(8f).Within(1e-3f));
            // Above the roof: misses.
            Assert.That(InspectMaths.RayPrism(-50f, 20f, 10f, 1f, 0f, 0f, o, 0f, 12f), Is.EqualTo(InspectMaths.Miss));
            // Inside the wing: 0.
            Assert.That(InspectMaths.RayPrism(0f, 5f, 12f, 1f, 0f, 0f, o, 0f, 12f), Is.EqualTo(0f));
        }

        [Test]
        public void CleanRingsComeBackAsGiven()
        {
            FootprintOutline o = FootprintOutline.Courtyard(5f, 5f, 0f, 1f, 20f, 15f, 8f, 5f);
            var rings = new List<float[]>();
            var holes = new List<bool>();
            for (int r = 0; r < o.RingCount; r++)
            {
                rings.Add(o.Ring(r));
                holes.Add(o.IsHole(r));
            }

            FootprintOutline back = FootprintOutline.FromCleanRings(rings, holes);
            Assert.That(back.RingCount, Is.EqualTo(2));
            Assert.That(back.Area, Is.EqualTo(o.Area));
            Assert.That(back.IsHole(1), Is.True);
        }
    }
}
