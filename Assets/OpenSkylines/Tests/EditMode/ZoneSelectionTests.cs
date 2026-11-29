using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Zoning;

namespace OpenSkylines.Tests
{
    /// <summary>Which cells a rectangle, a strip along a road and a block fill take (issue #687).</summary>
    public class ZoneSelectionTests
    {
        /// <summary>400 m square of 8 m cells.</summary>
        static readonly ZoneGrid Grid = new ZoneGrid(0f, 0f, 8f, 51, 51);

        static List<(float X, float Z)> Line(float ax, float az, float bx, float bz)
        {
            var line = new List<(float X, float Z)>();
            for (int k = 0; k <= 50; k++) line.Add((ax + (bx - ax) * k / 50f, az + (bz - az) * k / 50f));
            return line;
        }

        static HashSet<int> Covered(params List<(float X, float Z)>[] roads)
        {
            var covered = new HashSet<int>();
            foreach (List<(float X, float Z)> road in roads) ZoneSelection.Cover(Grid, road, 6f, covered);
            return covered;
        }

        static ZoneFillResult Fill(HashSet<int> covered, float x, float z, List<(int X, int Z)> cells, int max = ZoneSelection.MaxFillCells)
        {
            (int i, int j) = Grid.CellAt(x, z);
            return ZoneSelection.Fill(Grid, i, j, (a, b) => covered.Contains(Grid.Index(a, b)), (a, b) => false, cells, max);
        }

        [Test]
        public void ARectangleTakesTheCellsInsideItAndStaysOnTheMap()
        {
            List<(int X, int Z)> cells = ZoneSelection.Rectangle(Grid, 7f, 7f, 25f, 17f);
            Assert.That(cells.Count, Is.EqualTo(6), "cells at 8, 16 and 24 by 8 and 16");
            Assert.That(cells, Has.Member((1, 1)));
            Assert.That(cells, Has.Member((3, 2)));
            Assert.That(ZoneSelection.Rectangle(Grid, -100f, -100f, 0f, 0f), Is.EqualTo(new[] { (0, 0) }));
        }

        [Test]
        public void AStripFollowsOneSideToItsDepthOrBothFromTheRoad()
        {
            // A street along +x at z = 200: looking along it, the right is -z.
            List<(float X, float Z)> road = Line(80f, 200f, 320f, 200f);
            Assert.That(ZoneSelection.SideAt(road, 200f, 180f, 6f, out float distance), Is.EqualTo(1));
            Assert.That(distance, Is.EqualTo(20f).Within(0.01f));
            Assert.That(ZoneSelection.SideAt(road, 200f, 220f, 6f, out _), Is.EqualTo(-1));
            Assert.That(ZoneSelection.SideAt(road, 200f, 203f, 6f, out _), Is.EqualTo(0));

            List<(int X, int Z)> right = ZoneSelection.Strip(Grid, road, 6f, 24f, 1);
            Assert.That(right, Is.Not.Empty);
            Assert.That(right.Max(c => Grid.Z(c.Z)), Is.LessThanOrEqualTo(204f), "nothing across the road");
            Assert.That(right.Min(c => Grid.Z(c.Z)), Is.EqualTo(168f), "24 m beyond the 6 m half width, and half a cell more");
            Assert.That(right.Min(c => Grid.X(c.X)), Is.EqualTo(80f), "it ends where the road ends");
            Assert.That(right.Max(c => Grid.X(c.X)), Is.EqualTo(320f));

            List<(int X, int Z)> both = ZoneSelection.Strip(Grid, road, 6f, 24f, 0);
            Assert.That(both.Max(c => Grid.Z(c.Z)), Is.EqualTo(232f));
            Assert.That(both.Min(c => Grid.Z(c.Z)), Is.EqualTo(168f));
            Assert.That(ZoneSelection.Strip(Grid, road, 6f, 40f, 0).Count, Is.GreaterThan(both.Count));
        }

        [Test]
        public void ABlockClosedByRoadsFillsAndItsRoadEdgeWithIt()
        {
            HashSet<int> covered = Covered(Line(80f, 80f, 240f, 80f), Line(240f, 80f, 240f, 240f), Line(240f, 240f, 80f, 240f), Line(80f, 240f, 80f, 80f));
            var cells = new List<(int X, int Z)>();
            Assert.That(Fill(covered, 160f, 160f, cells), Is.EqualTo(ZoneFillResult.Filled));
            Assert.That(cells, Has.Member(Grid.CellAt(88f, 88f)), "the corner of the block");
            Assert.That(cells, Has.Member(Grid.CellAt(80f, 160f)), "the road's edge, as the brush takes it");
            Assert.That(cells.All(c => Grid.X(c.X) >= 80f && Grid.X(c.X) <= 240f && Grid.Z(c.Z) >= 80f && Grid.Z(c.Z) <= 240f), Is.True);
            Assert.That(cells.Distinct().Count(), Is.EqualTo(cells.Count));

            Assert.That(Fill(covered, 80f, 160f, cells), Is.EqualTo(ZoneFillResult.NotInABlock));
            Assert.That(Fill(covered, 160f, 160f, cells, max: 20), Is.EqualTo(ZoneFillResult.NotEnclosed), "too large");
            Assert.That(cells, Is.Empty);
            Assert.That(Fill(covered, 40f, 40f, cells), Is.EqualTo(ZoneFillResult.NotEnclosed), "outside the block, to the map's edge");
        }

        [Test]
        public void ASlantedRoadHasNoGapAndAMissingSideLeaks()
        {
            var cells = new List<(int X, int Z)>();
            // A triangle with a slanted side, on a 6 m wide road: nothing slips through it.
            HashSet<int> triangle = Covered(Line(83f, 85f, 307f, 85f), Line(307f, 85f, 83f, 281f), Line(83f, 281f, 83f, 85f));
            Assert.That(Fill(triangle, 130f, 130f, cells), Is.EqualTo(ZoneFillResult.Filled));

            HashSet<int> open = Covered(Line(83f, 85f, 307f, 85f), Line(307f, 85f, 83f, 281f));
            Assert.That(Fill(open, 130f, 130f, cells), Is.EqualTo(ZoneFillResult.NotEnclosed));
        }

        [Test]
        public void WaterClosesABlockToo()
        {
            HashSet<int> covered = Covered(Line(80f, 80f, 240f, 80f), Line(240f, 80f, 240f, 240f), Line(80f, 240f, 80f, 80f));
            var cells = new List<(int X, int Z)>();
            (int i, int j) = Grid.CellAt(160f, 160f);
            ZoneFillResult result = ZoneSelection.Fill(Grid, i, j, (a, b) => covered.Contains(Grid.Index(a, b)), (a, b) => Grid.Z(b) >= 240f, cells);
            Assert.That(result, Is.EqualTo(ZoneFillResult.Filled));
            Assert.That(cells.Where(c => !covered.Contains(Grid.Index(c.X, c.Z))).Max(c => Grid.Z(c.Z)), Is.LessThan(240f),
                "no water is zoned, only the roads' own cells reach its line");
        }
    }
}
