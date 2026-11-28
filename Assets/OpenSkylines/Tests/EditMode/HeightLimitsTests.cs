using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using OpenSkylines.Core.Terrain.Layers;

namespace OpenSkylines.Tests
{
    /// <summary>Height limits (issue #119): airport cones, protected views, the layer worked out from them, footprints, saving.</summary>
    public class HeightLimitsTests
    {
        // A 40 km square map with 8 m cells, centred on the origin.
        static NumberLayerSet Set() => new NumberLayerSet(-20000f, -20000f, 40000f, 40000f, 8f);

        const float Elevation = 50f;

        // A 3 km precision runway along X through the origin.
        static HeightLimitSet WithRunway(NumberLayerSet layers = null)
        {
            var limits = new HeightLimitSet(layers);
            limits.SetRunway(7, 0, AerodromeClass.International, Elevation, -1500f, 0f, 1500f, 0f);
            return limits;
        }

        [Test]
        public void TheLayerIsWorkedOutWithThirtyTwoMetreCells()
        {
            NumberLayerSet set = Set();
            NumberLayer layer = HeightLimits.Layer(set);
            Assert.That(layer.Kind, Is.EqualTo(NumberLayerKind.Derived), "the surfaces are saved, not the cells");
            Assert.That(layer.CellSize, Is.EqualTo(32f));
            Assert.That(layer.Baseline, Is.EqualTo(HeightLimits.NoLimit));
            Assert.That(HeightLimits.Layer(set), Is.SameAs(layer));
        }

        [Test]
        public void NothingRisesAboveTheRunwayStrip()
        {
            HeightLimitSet limits = WithRunway();
            Assert.That(limits.LimitAt(0f, 0f), Is.EqualTo(Elevation));
            Assert.That(limits.LimitAt(1000f, 120f), Is.EqualTo(Elevation), "inside the 280 m strip");
            // Transitional: 1 in 7 up from the strip's edge.
            Assert.That(limits.LimitAt(0f, 140f + 70f), Is.EqualTo(Elevation + 70f * 0.143f).Within(1e-3f));
        }

        [Test]
        public void TheInnerHorizontalAndConicalSurfacesRingTheRunway()
        {
            HeightLimitSet limits = WithRunway();
            Assert.That(limits.LimitAt(0f, 3000f), Is.EqualTo(Elevation + 45f).Within(1e-3f), "inner horizontal, 45 m");
            Assert.That(limits.LimitAt(0f, 4500f), Is.EqualTo(Elevation + 45f + 500f * 0.05f).Within(1e-3f), "conical, 5 %");
            Assert.That(limits.LimitAt(0f, -6100f), Is.EqualTo(Elevation + 150f).Within(1e-3f), "past the conical surface, beside the approaches: the outer horizontal (#573)");
            Assert.That(limits.LimitAt(0f, -15100f), Is.EqualTo(float.PositiveInfinity), "past the outer horizontal surface");
            Assert.That(limits.SourceAt(0f, 3000f), Is.EqualTo(HeightLimitSource.Airport));
            Assert.That(limits.SourceAt(0f, -15100f), Is.EqualTo(HeightLimitSource.None));
        }

        [Test]
        public void TheApproachesRiseOutFromBothEnds()
        {
            HeightLimitSet limits = WithRunway();
            // 1 km out from the inner edge (60 m past the end): 2 %.
            Assert.That(limits.LimitAt(1560f + 1000f, 0f), Is.EqualTo(Elevation + 20f).Within(1e-3f));
            Assert.That(limits.LimitAt(-1560f - 1000f, 0f), Is.EqualTo(Elevation + 20f).Within(1e-3f));
            // 12 km out the approach has levelled off at 150 m, far past the conical surface.
            Assert.That(limits.LimitAt(1560f + 12000f, 0f), Is.EqualTo(Elevation + 150f).Within(1e-3f));
            // The approach widens 15 % a side: 12 km out it is 150 + 1800 m wide each side.
            Assert.That(limits.LimitAt(1560f + 12000f, 1900f), Is.EqualTo(Elevation + 150f).Within(1e-3f));
            Assert.That(limits.LimitAt(1560f + 12000f, 2400f), Is.EqualTo(Elevation + 150f).Within(1e-3f), "beside it, the outer horizontal surface at the same height");
            Assert.That(limits.LimitAt(1560f + 14000f, 6000f), Is.EqualTo(float.PositiveInfinity), "beside the approach and past the outer horizontal");
        }

        [Test]
        public void LiftingAnAirportLiftsItsCones()
        {
            NumberLayerSet set = Set();
            HeightLimitSet limits = WithRunway(set);
            Assert.That(limits.Layer.IsEmpty, Is.False);
            Assert.That(limits.RemoveAirport(7), Is.True);
            Assert.That(limits.RemoveAirport(7), Is.False);
            Assert.That(limits.LimitAt(0f, 3000f), Is.EqualTo(float.PositiveInfinity));
            Assert.That(limits.Layer.IsEmpty, Is.True, "the layer is worked out again");
        }

        [Test]
        public void SetAirportReplacesItsRunways()
        {
            var limits = new HeightLimitSet(null);
            limits.SetAirport(3, AerodromeClass.Airfield, 10f, new List<(float, float, float, float)> { (0f, 0f, 800f, 0f), (0f, 500f, 800f, 500f) });
            Assert.That(limits.Runways.Count, Is.EqualTo(2));
            limits.SetAirport(3, AerodromeClass.Airfield, 10f, new List<(float, float, float, float)> { (0f, 0f, 800f, 0f) });
            Assert.That(limits.Runways.Count, Is.EqualTo(1));
            limits.SetRunway(3, 0, AerodromeClass.Regional, 12f, 0f, 0f, 900f, 0f);
            Assert.That(limits.Runways.Count, Is.EqualTo(1), "the same runway again replaces it");
            Assert.That(limits.Runways[0].Class, Is.EqualTo(AerodromeClass.Regional));
        }

        [Test]
        public void TheLayerHoldsTheLowestSurfaceAtEachCell()
        {
            NumberLayerSet set = Set();
            HeightLimitSet limits = WithRunway(set);
            int view = limits.AddView("castle", 0f, 2000f, 60f, 0f, 3000f, 80f, 5f, 40f);
            Assert.That(view, Is.EqualTo(1));
            NumberLayer layer = limits.Layer;
            foreach ((int i, int j) in new[] { (625, 625), (625, 700), (625, 710), (700, 625), (625, 20), (100, 100) })
            {
                float x = layer.CellX(i), z = layer.CellZ(j);
                float expected = limits.LimitAt(x, z);
                Assert.That(layer.Get(i, j), Is.EqualTo(float.IsPositiveInfinity(expected) ? HeightLimits.NoLimit : expected).Within(1e-3f), $"cell ({x}, {z})");
            }

            // On the view's centre line, half-way: the sight line, under the inner horizontal surface.
            Assert.That(limits.LimitAt(0f, 2500f), Is.EqualTo(70f).Within(1e-3f));
            Assert.That(limits.SourceAt(0f, 2500f), Is.EqualTo(HeightLimitSource.ProtectedView));
        }

        [Test]
        public void TheOrderSurfacesAreSetInDoesNotMatter()
        {
            NumberLayerSet a = Set(), b = Set();
            var first = new HeightLimitSet(a);
            first.SetRunway(1, 0, AerodromeClass.Airfield, 20f, 0f, 0f, 900f, 0f);
            first.SetRunway(2, 0, AerodromeClass.Airfield, 25f, 500f, 2000f, 500f, 2900f);
            var second = new HeightLimitSet(b);
            second.SetRunway(2, 0, AerodromeClass.Airfield, 25f, 500f, 2000f, 500f, 2900f);
            second.SetRunway(1, 0, AerodromeClass.Airfield, 20f, 0f, 0f, 900f, 0f);
            Assert.That(Bytes(first.Layer.Write), Is.EqualTo(Bytes(second.Layer.Write)));
            Assert.That(Bytes(first.Write), Is.EqualTo(Bytes(second.Write)));
        }

        [Test]
        public void AProtectedViewLimitsOnlyItsCorridorUpToTheLandmark()
        {
            var limits = new HeightLimitSet(null);
            // From a hilltop at 100 m to a dome 4 km away whose drum is at 60 m: the sight line falls 1 m in 100.
            limits.AddView("dome", 0f, 0f, 100f, 0f, 4000f, 60f, 5f, 45f);
            Assert.That(limits.LimitAt(0f, 2000f), Is.EqualTo(80f).Within(1e-3f));
            Assert.That(limits.LimitAt(20f, 2000f), Is.EqualTo(80f).Within(1e-3f), "inside: 25 m half width half-way");
            Assert.That(limits.LimitAt(30f, 2000f), Is.EqualTo(float.PositiveInfinity), "outside the corridor");
            Assert.That(limits.LimitAt(0f, 4100f), Is.EqualTo(float.PositiveInfinity), "behind the landmark");
            Assert.That(limits.LimitAt(0f, -10f), Is.EqualTo(float.PositiveInfinity), "behind the viewer");
            Assert.That(limits.RemoveView(1), Is.True);
            Assert.That(limits.LimitAt(0f, 2000f), Is.EqualTo(float.PositiveInfinity));
        }

        [Test]
        public void AFootprintTakesTheLowestLimitAnywhereOnIt()
        {
            var limits = new HeightLimitSet(null);
            limits.AddView("dome", 0f, 0f, 100f, 0f, 4000f, 60f, 5f, 45f);
            // A 20 m square plot whose middle is 8 m outside the corridor: its near side is in it.
            float lowest = limits.LowestOver(25f + 8f, 2000f, 0f, 1f, 10f, 10f);
            Assert.That(lowest, Is.EqualTo(80f).Within(0.2f));
            Assert.That(limits.LowestOver(200f, 2000f, 0f, 1f, 10f, 10f), Is.EqualTo(float.PositiveInfinity), "clear of it");
            // Turned 45 degrees, it still finds the corridor.
            Assert.That(limits.LowestOver(25f + 10f, 2000f, 1f, 1f, 10f, 10f), Is.LessThan(81f));
        }

        [Test]
        public void TheRulesSayHowMuchIsTooTall()
        {
            Assert.That(HeightLimits.Headroom(float.PositiveInfinity, 10f), Is.EqualTo(float.PositiveInfinity));
            Assert.That(HeightLimits.Headroom(95f, 50f), Is.EqualTo(45f));
            Assert.That(HeightLimits.Headroom(40f, 50f), Is.EqualTo(0f));
            Assert.That(HeightLimits.Fits(95f, 50f, 45f), Is.True);
            Assert.That(HeightLimits.Refusal(95f, 50f, 45f, HeightLimitSource.Airport), Is.Null);
            Assert.That(HeightLimits.Refusal(95f, 50f, 50f, HeightLimitSource.Airport), Is.Not.Null);
            Assert.That(HeightLimits.Refusal(95f, 50f, 50f, HeightLimitSource.ProtectedView), Is.Not.Null);
            Assert.That(HeightLimits.Refusal(float.PositiveInfinity, 50f, 500f, HeightLimitSource.None), Is.Null);
        }

        [Test]
        public void TheMapModeShowsTheRoomLeftAboveTheGround()
        {
            NumberLayerSet set = Set();
            HeightLimitSet limits = WithRunway(set);
            NumberLayer room = limits.RoomLayer((x, z) => Elevation, groundRevision: 1);
            room.CellOf(0f, 3000f, out int i, out int j);
            Assert.That(HeightLimits.RoomOf(room.Get(i, j)), Is.EqualTo(45f).Within(1e-3f), "inner horizontal: 45 m to build in");
            room.CellOf(0f, 0f, out i, out j);
            Assert.That(HeightLimits.RoomOf(room.Get(i, j)), Is.EqualTo(0f).Within(1e-3f), "the strip: nothing");
            room.CellOf(15000f, 15000f, out i, out j);
            Assert.That(room.Get(i, j), Is.EqualTo(0f), "no limit: drawn clear");
            Assert.That(limits.RoomLayer((x, z) => Elevation, groundRevision: 1), Is.SameAs(room));
            // Raised ground leaves less room.
            NumberLayer raised = limits.RoomLayer((x, z) => Elevation + 20f, groundRevision: 2);
            raised.CellOf(0f, 3000f, out i, out j);
            Assert.That(HeightLimits.RoomOf(raised.Get(i, j)), Is.EqualTo(25f).Within(1e-3f));
        }

        [Test]
        public void TheSurfacesAreSavedAndReadBack()
        {
            NumberLayerSet set = Set();
            HeightLimitSet limits = WithRunway(set);
            limits.AddView("castle", 0f, 2000f, 60f, 0f, 3000f, 80f, 5f, 40f);
            limits.AddView("bridge", 100f, -2000f, 30f, 800f, -3000f, 70f, 5f, 60f);
            limits.RemoveView(1);
            byte[] saved = Bytes(limits.Write);

            NumberLayerSet otherSet = Set();
            var read = new HeightLimitSet(otherSet);
            read.SetRunway(99, 0, AerodromeClass.Airfield, 0f, 0f, 0f, 500f, 0f); // replaced by what is read
            using (var stream = new MemoryStream(saved))
            using (var reader = new BinaryReader(stream))
            {
                read.Read(reader);
            }

            Assert.That(Bytes(read.Write), Is.EqualTo(saved));
            Assert.That(read.Runways.Count, Is.EqualTo(1));
            Assert.That(read.Views.Count, Is.EqualTo(1));
            Assert.That(read.Views[0].Name, Is.EqualTo("bridge"));
            Assert.That(read.NextViewId, Is.EqualTo(3), "ids are never reused");
            Assert.That(Bytes(read.Layer.Write), Is.EqualTo(Bytes(limits.Layer.Write)), "the layer is worked out again on reading");
        }

        static byte[] Bytes(System.Action<BinaryWriter> write)
        {
            using var stream = new MemoryStream();
            using (var writer = new BinaryWriter(stream))
            {
                write(writer);
            }

            return stream.ToArray();
        }
    }
}
