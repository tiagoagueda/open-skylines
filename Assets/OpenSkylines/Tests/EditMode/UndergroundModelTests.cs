using System.Collections.Generic;
using System.Numerics;
using NUnit.Framework;
using OpenSkylines.Core.Underground;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// The Unity-free parts of the underground: clearance envelopes, clash
    /// checks and what clears them, the dig planner's choice of method, and the
    /// view's depth slice. All at true scale, map metres, y up.
    /// </summary>
    public class UndergroundModelTests
    {
        static readonly UndergroundOwner Tunnel = new UndergroundOwner(UndergroundKind.Tunnel, 1);
        static readonly UndergroundOwner Water = new UndergroundOwner(UndergroundKind.UtilityLine, 7, 1);

        /// <summary>A flat map with its surface at 10 m above sea level.</summary>
        static float Flat(float x, float z) => 10f;

        /// <summary>A water main 1 m below a flat surface at 10 m, along x from -50 to 50 at z = 0 (0.4 m working room).</summary>
        static UndergroundVolume WaterMain() => UndergroundVolume.Line(Water, new Vector3(-50f, 8.6f, 0f), new Vector3(50f, 8.6f, 0f), 0.4f);

        /// <summary>A 10 m wide, 7 m high tunnel along z crossing x = 0, its centre <paramref name="axisDepth"/> below the surface.</summary>
        static UndergroundVolume[] TunnelAt(float axisDepth) => new[]
        {
            new UndergroundVolume(Tunnel, new Vector3(0f, 10f - axisDepth, -40f), new Vector3(0f, 10f - axisDepth, 40f), 5f, 3.5f),
        };

        [Test]
        public void ABoxHasTheSizeAskedFor()
        {
            UndergroundVolume box = UndergroundVolume.Box(new UndergroundOwner(UndergroundKind.CarPark, 3), 100f, 200f, new Vector2(1f, 0f), 50f, 40f, 10f, 2.5f);
            Assert.That(box.Length, Is.EqualTo(50f).Within(1e-4));
            Assert.That(box.HalfWidth, Is.EqualTo(20f));
            Assert.That(box.Top, Is.EqualTo(10f).Within(1e-4));
            Assert.That(box.Bottom, Is.EqualTo(2.5f).Within(1e-4));
            Assert.That(box.A.X, Is.EqualTo(75f).Within(1e-4));
            Assert.That(box.B.X, Is.EqualTo(125f).Within(1e-4));
        }

        [Test]
        public void AShallowTunnelHitsTheMainItCrosses()
        {
            List<Clash> clashes = ClashCheck.Find(TunnelAt(5f), new[] { WaterMain() });
            Assert.That(clashes, Has.Count.EqualTo(1));
            Assert.That(clashes[0].Owner, Is.EqualTo(Water));
            // The tunnel's top is 1.5 m below the surface; the main's bottom 1.8 m. Going 0.3 m down clears it.
            Assert.That(clashes[0].LowerBy, Is.EqualTo(0.3f).Within(1e-3));
            // Only the 10 m of main inside the tunnel's width counts (two 5 m pieces of it).
            Assert.That(clashes[0].Length, Is.EqualTo(10f).Within(1e-3));
        }

        [Test]
        public void ADeepTunnelPassesUnderTheMain()
        {
            Assert.That(ClashCheck.Find(TunnelAt(12f), new[] { WaterMain() }), Is.Empty);
        }

        [Test]
        public void ATunnelBesideTheMainDoesNotClash()
        {
            var beside = new[] { new UndergroundVolume(Tunnel, new Vector3(60f, 5f, -40f), new Vector3(60f, 5f, 40f), 5f, 3.5f) };
            Assert.That(ClashCheck.Find(beside, new[] { WaterMain() }), Is.Empty);
        }

        [Test]
        public void ADiagonalCrossingIsFound()
        {
            var diagonal = new[] { new UndergroundVolume(Tunnel, new Vector3(-30f, 5f, -30f), new Vector3(30f, 5f, 30f), 5f, 3.5f) };
            Assert.That(ClashCheck.Find(diagonal, new[] { WaterMain() }), Has.Count.EqualTo(1));
        }

        [Test]
        public void WorksDoNotClashWithThemselves()
        {
            UndergroundVolume[] t = TunnelAt(5f);
            Assert.That(ClashCheck.Find(t, t), Is.Empty);
        }

        [Test]
        public void ResolvingAClashWithAMainOffersDeeperAndMovingIt()
        {
            ClashResolution r = ClashCheck.Resolve(TunnelAt(5f), new[] { WaterMain() }, Flat, minCover: 1f);
            Assert.That(r.Clear, Is.False);
            Assert.That(r.Deeper, Is.EqualTo(0.3f).Within(0.11f));
            // Going up would leave the tunnel's top above the surface: no shallower option.
            Assert.That(float.IsNaN(r.Shallower), Is.True);
            Assert.That(r.CanRelocate, Is.True);
            Assert.That(r.RelocateLength, Is.EqualTo(10f + 2f * ClashCheck.RelocateTransition).Within(1e-3));
            Assert.That(r.RelocateCents, Is.EqualTo(30 * ClashCheck.RelocatePerMetreCents));
        }

        [Test]
        public void ResolvingSearchesPastTheNextThingDown()
        {
            // A car park 5 m to 12 m below a flat surface at 10 m, right under the main.
            UndergroundVolume park = UndergroundVolume.Box(new UndergroundOwner(UndergroundKind.CarPark, 2), 0f, 0f, Vector2.UnitY, 50f, 40f, 5f, -2f);
            ClashResolution r = ClashCheck.Resolve(TunnelAt(5f), new[] { WaterMain(), park }, Flat, minCover: 1f);
            Assert.That(r.CanRelocate, Is.False, "a car park cannot be moved out of the way");
            // Going down must clear the car park's floor at -2 m: the top (8.5 m) to -2 m is 10.5 m.
            Assert.That(r.Deeper, Is.EqualTo(10.5f).Within(0.11f));
        }

        [Test]
        public void ClearRoutesNeedNothing()
        {
            ClashResolution r = ClashCheck.Resolve(TunnelAt(15f), new[] { WaterMain() }, Flat, 1f);
            Assert.That(r.Clear, Is.True);
            Assert.That(r.Deeper, Is.EqualTo(0f));
        }

        [Test]
        public void CoverIsMeasuredToTheTopOfTheWorks()
        {
            Assert.That(ClashCheck.Cover(TunnelAt(5f), Flat), Is.EqualTo(1.5f).Within(1e-4));
        }

        // ---------- What each kind of works does about what is in its way (#231) ----------

        /// <summary>A car park 50 m along z, 40 m across, from the surface at 10 m down to 3 m, centred on the origin.</summary>
        static UndergroundVolume ParkAt(float x, float z, int index = 2) =>
            UndergroundVolume.Box(new UndergroundOwner(UndergroundKind.CarPark, index), x, z, Vector2.UnitY, 50f, 40f, 10f, 3f);

        [Test]
        public void LinesCrossLinesButNotWhatIsDug()
        {
            Assert.That(ClashCheck.Action(UndergroundKind.UtilityLine, UndergroundKind.UtilityLine), Is.EqualTo(ClashAction.Ignore));
            Assert.That(ClashCheck.Action(UndergroundKind.UtilityLine, UndergroundKind.CarPark), Is.EqualTo(ClashAction.Block));
            Assert.That(ClashCheck.Action(UndergroundKind.UtilityLine, UndergroundKind.Foundation), Is.EqualTo(ClashAction.Block));
            Assert.That(ClashCheck.Action(UndergroundKind.UtilityLine, UndergroundKind.Tunnel), Is.EqualTo(ClashAction.Block));
            Assert.That(ClashCheck.Action(UndergroundKind.CarPark, UndergroundKind.UtilityLine), Is.EqualTo(ClashAction.Relocate));
            Assert.That(ClashCheck.Action(UndergroundKind.CarPark, UndergroundKind.Foundation), Is.EqualTo(ClashAction.Block));
            Assert.That(ClashCheck.Action(UndergroundKind.Foundation, UndergroundKind.UtilityLine), Is.EqualTo(ClashAction.Ignore));
            Assert.That(ClashCheck.Action(UndergroundKind.Foundation, UndergroundKind.Foundation), Is.EqualTo(ClashAction.Ignore));
            Assert.That(ClashCheck.Action(UndergroundKind.Foundation, UndergroundKind.Tunnel), Is.EqualTo(ClashAction.Block));
            Assert.That(ClashCheck.Action(UndergroundKind.Tunnel, UndergroundKind.UtilityLine), Is.EqualTo(ClashAction.Relocate));
            Assert.That(ClashCheck.Action(UndergroundKind.CarPark, (UndergroundKind)30), Is.EqualTo(ClashAction.Block), "kinds added later block");
        }

        [Test]
        public void OnlyTheKindsThatMatterAreRelevant()
        {
            uint line = ClashCheck.Relevant(UndergroundKind.UtilityLine);
            Assert.That(line & ClashCheck.Mask(UndergroundKind.UtilityLine), Is.Zero);
            Assert.That(line & ClashCheck.Mask(UndergroundKind.CarPark), Is.Not.Zero);
            uint basement = ClashCheck.Relevant(UndergroundKind.Foundation);
            Assert.That(basement & (ClashCheck.Mask(UndergroundKind.UtilityLine) | ClashCheck.Mask(UndergroundKind.Foundation)), Is.Zero);
            Assert.That(basement & ClashCheck.Mask(UndergroundKind.Tunnel), Is.Not.Zero);
            Assert.That(ClashCheck.Relevant(UndergroundKind.CarPark), Is.EqualTo(ClashCheck.AllKinds));
        }

        [Test]
        public void AMainThroughACarParkIsRefused()
        {
            var main = new[] { UndergroundVolume.Line(new UndergroundOwner(UndergroundKind.UtilityLine, -1, 1), new Vector3(-50f, 8.6f, 0f), new Vector3(50f, 8.6f, 0f), 0.4f) };
            ClashVerdict v = ClashCheck.Judge(main, new[] { WaterMain(), ParkAt(0f, 0f) }, UndergroundKind.UtilityLine);
            Assert.That(v.Blocked, Is.True);
            Assert.That(v.BlockedBy, Is.EqualTo(new UndergroundOwner(UndergroundKind.CarPark, 2)));
            Assert.That(v.Relocated, Is.Zero, "the other main it runs beside is no clash for a line");

            Assert.That(ClashCheck.Judge(main, new[] { ParkAt(0f, 100f) }, UndergroundKind.UtilityLine).Clear, Is.True);
        }

        [Test]
        public void ACarParkMovesTheMainInItsWayAtAPrice()
        {
            ClashVerdict v = ClashCheck.Judge(new[] { ParkAt(0f, 0f, -1) }, new[] { WaterMain() }, UndergroundKind.CarPark);
            Assert.That(v.Blocked, Is.False);
            Assert.That(v.Relocated, Is.EqualTo(1));
            // The 40 m of main across the car park's width (eight 5 m pieces), and a transition at each end.
            Assert.That(v.RelocateLength, Is.EqualTo(40f + 2f * ClashCheck.RelocateTransition).Within(1e-3));
            Assert.That(v.RelocateCents, Is.EqualTo(60 * ClashCheck.RelocatePerMetreCents));

            ClashVerdict next = ClashCheck.Judge(new[] { ParkAt(0f, 0f, -1) }, new[] { WaterMain(), ParkAt(30f, 30f) }, UndergroundKind.CarPark);
            Assert.That(next.Blocked, Is.True, "car parks do not overlap");
        }

        [Test]
        public void ABasementStopsAboveATunnelOrIsRefused()
        {
            // A building 16 m square, its basement and raft from the surface at 10 m down to 6.5 m.
            UndergroundVolume Basement(float bottom) =>
                UndergroundVolume.Box(new UndergroundOwner(UndergroundKind.Foundation, -1), 0f, 0f, Vector2.UnitY, 16f, 16f, 10f, bottom);

            // The tunnel's top is 1.5 m down (8.5 m): a cut-and-cover box right under the street.
            Assert.That(ClashCheck.Judge(new[] { Basement(6.5f) }, TunnelAt(5f), UndergroundKind.Foundation).BlockedBy.Kind, Is.EqualTo(UndergroundKind.Tunnel));
            // Bored 20 m down, its top 16.5 m below: the basement clears it.
            Assert.That(ClashCheck.Judge(new[] { Basement(6.5f) }, TunnelAt(20f), UndergroundKind.Foundation).Clear, Is.True);
            // Pipes and the neighbour's basement are not its concern.
            UndergroundVolume neighbour = UndergroundVolume.Box(new UndergroundOwner(UndergroundKind.Foundation, 4), 10f, 0f, Vector2.UnitY, 16f, 16f, 10f, 4f);
            Assert.That(ClashCheck.Judge(new[] { Basement(6.5f) }, new[] { WaterMain(), neighbour }, UndergroundKind.Foundation).Clear, Is.True);
        }

        // ---------- Dig planner ----------

        static Vector3[] Straight(float length, float axisDepth) =>
            new[] { new Vector3(0f, 10f - axisDepth, 0f), new Vector3(0f, 10f - axisDepth, length) };

        [Test]
        public void AShortShallowBoxIsCutAndCover()
        {
            // 200 m of road tunnel 10 m wide, 7 m high, roof 2 m down: soil all the way.
            DigPlan plan = DigPlanner.Plan(Straight(200f, 5.5f), 10f, 7f, new StandInGround(Flat), Flat);
            Assert.That(plan.Length, Is.EqualTo(200f).Within(1e-3));
            Assert.That(plan.MainGround, Is.EqualTo(DigClass.Soil));
            Assert.That(plan.MinCover, Is.EqualTo(2f).Within(1e-3));
            Assert.That(plan.Recommended, Is.EqualTo(DigMethod.CutAndCover));
            Assert.That(plan.Estimate(DigMethod.TunnelBoring).Feasible, Is.False, "2 m of cover is too little for a 10 m machine");
            Assert.That(plan.Estimate(DigMethod.DrillAndBlast).Feasible, Is.False, "no blasting in soil");
            Assert.That(plan.Estimate(DigMethod.CutAndCover).SurfaceClosedArea, Is.EqualTo(12f * 200f).Within(1e-2));
        }

        [Test]
        public void ALongDeepRouteInSoftRockIsBored()
        {
            // 3 km of dry soft rock with its axis 22 m down, floor 27 m down.
            DigPlan plan = DigPlanner.Plan(Straight(3000f, 22f), 10f, 10f, new FixedGround(DigClass.SoftRock, 100f), Flat);
            Assert.That(plan.MainGround, Is.EqualTo(DigClass.SoftRock));
            Assert.That(plan.Estimate(DigMethod.CutAndCover).Feasible, Is.False, "a 27 m floor is too deep to dig from above");
            Assert.That(plan.Recommended, Is.EqualTo(DigMethod.TunnelBoring));
            DigEstimate tbm = plan.Estimate(DigMethod.TunnelBoring);
            // 3 km of 10 m bore at 800 €/m³ plus 12 M€ setup: 188 M€ + 12 M€.
            double perMetre = System.Math.PI * 25.0 * 800.0;
            Assert.That(tbm.CostCents / 100.0, Is.EqualTo(3000.0 * perMetre + 12_000_000.0).Within(3000.0 * perMetre * 0.001));
            Assert.That(tbm.Days, Is.EqualTo(120 + 200));
        }

        [Test]
        public void HardRockIsBlasted()
        {
            // 400 m at 40 m: hard rock.
            DigPlan plan = DigPlanner.Plan(Straight(400f, 40f), 8f, 7f, new StandInGround(Flat), Flat);
            Assert.That(plan.MainGround, Is.EqualTo(DigClass.HardRock));
            Assert.That(plan.Recommended, Is.EqualTo(DigMethod.DrillAndBlast));
        }

        [Test]
        public void BelowTheWaterTableCostsMore()
        {
            Vector3[] route = Straight(200f, 5.5f);
            DigPlan dry = DigPlanner.Plan(route, 10f, 7f, new StandInGround(Flat), Flat);
            // The water table at the surface everywhere.
            DigPlan wet = DigPlanner.Plan(route, 10f, 7f, new FixedGround(DigClass.Soil, 0f), Flat);
            Assert.That(dry.LengthBelowWaterTable, Is.EqualTo(0f));
            Assert.That(wet.LengthBelowWaterTable, Is.EqualTo(200f).Within(1e-3));
            long a = dry.Estimate(DigMethod.CutAndCover).CostCents, b = wet.Estimate(DigMethod.CutAndCover).CostCents;
            Assert.That((double)b / a, Is.EqualTo(1.3).Within(1e-6));
            Assert.That(wet.Estimate(DigMethod.CutAndCover).Days, Is.GreaterThan(dry.Estimate(DigMethod.CutAndCover).Days));
        }

        [Test]
        public void ARouteAboveTheGroundIsNotATunnel()
        {
            DigPlan plan = DigPlanner.Plan(Straight(100f, 1f), 10f, 7f, new StandInGround(Flat), Flat);
            Assert.That(plan.Recommended, Is.Null);
        }

        [Test]
        public void TheStandInPutsTheWaterTableAtSeaLevel()
        {
            var g = new StandInGround((x, z) => 12f);
            Assert.That(g.WaterTableDepth(0f, 0f), Is.EqualTo(12f));
            Assert.That(g.DigClassAt(0f, 0f, 3f), Is.EqualTo(DigClass.Soil));
            Assert.That(g.DigClassAt(0f, 0f, 10f), Is.EqualTo(DigClass.SoftRock));
            Assert.That(g.DigClassAt(0f, 0f, 30f), Is.EqualTo(DigClass.HardRock));
        }

        // ---------- View ----------

        [Test]
        public void TheSliceStepsDownAndBackUp()
        {
            Assert.That(UndergroundSlice.Step(0f, 1), Is.EqualTo(1f));
            Assert.That(UndergroundSlice.Step(5f, 1), Is.EqualTo(6f));
            Assert.That(UndergroundSlice.Step(5f, -1), Is.EqualTo(4.5f));
            Assert.That(UndergroundSlice.Step(0f, -1), Is.EqualTo(0f));
            Assert.That(UndergroundSlice.Step(100f, 1), Is.EqualTo(100f));
        }

        [Test]
        public void ASliceHidesWhatIsAboveIt()
        {
            UndergroundVolume main = WaterMain();     // 1.4 m to 2.2 m below a surface at 10 m
            Assert.That(UndergroundSlice.Shown(main, UndergroundViewMode.XRay, 20f, 10f), Is.True);
            Assert.That(UndergroundSlice.Shown(main, UndergroundViewMode.Slice, 1f, 10f), Is.True);
            Assert.That(UndergroundSlice.Shown(main, UndergroundViewMode.Slice, 3f, 10f), Is.False);
            Assert.That(UndergroundSlice.Shown(main, UndergroundViewMode.Off, 0f, 10f), Is.False);
        }

        sealed class FixedGround : IGroundModel
        {
            readonly DigClass m_Class;
            readonly float m_Water;
            public FixedGround(DigClass c, float water) { m_Class = c; m_Water = water; }
            public DigClass DigClassAt(float x, float z, float depth) => m_Class;
            public float WaterTableDepth(float x, float z) => m_Water;
        }
    }
}
