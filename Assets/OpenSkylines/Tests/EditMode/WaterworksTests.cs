using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Geology;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Underground;

namespace OpenSkylines.Tests
{
    /// <summary>Retaining walls, flood walls, levees, quays and canals, and the high waters they hold back (issue #38, <see cref="Waterworks"/>).</summary>
    public class WaterworksTests
    {
        const float Cell = 8f;

        /// <summary>A map's layer 1 over a ground given by a function, on a plain grid, with its play-time water.</summary>
        sealed class Grid : IPitGround
        {
            readonly float[] m_Delta;
            readonly Func<int, int, float> m_Original;

            public Grid(int samples, Func<int, int, float> original)
            {
                SamplesX = SamplesZ = samples;
                m_Original = original;
                m_Delta = new float[samples * samples];
                Water = new PlayWater(samples, samples, 0f, 0f, Cell, (i, j) => OriginalY(i, j) + Delta(i, j));
            }

            public int SamplesX { get; }
            public int SamplesZ { get; }
            public float MinX => 0f;
            public float MinZ => 0f;
            public float CellSize => Cell;
            public float OriginalY(int i, int j) => m_Original(Math.Clamp(i, 0, SamplesX - 1), Math.Clamp(j, 0, SamplesZ - 1));
            public float Delta(int i, int j) => m_Delta[Math.Clamp(j, 0, SamplesZ - 1) * SamplesX + Math.Clamp(i, 0, SamplesX - 1)];
            public void SetDelta(int i, int j, float value) => m_Delta[j * SamplesX + i] = value;
            public void Commit(float minX, float minZ, float maxX, float maxZ) => Water.GroundChanged(minX, minZ, maxX, maxZ);
            public PlayWater Water { get; }
            public float Y(int i, int j) => OriginalY(i, j) + Delta(i, j);
        }

        /// <summary>Ground of one dig class all the way down.</summary>
        sealed class Rock : IGroundModel
        {
            readonly DigClass m_Class;
            public Rock(DigClass c) => m_Class = c;
            public DigClass DigClassAt(float x, float z, float depthBelowSurface) => m_Class;
            public float WaterTableDepth(float x, float z) => 10f;
        }

        static readonly IGroundModel Soil = new Rock(DigClass.Soil);

        /// <summary>A wall straight across the map at sample column <paramref name="i"/>, beyond both edges.</summary>
        static (float[] xs, float[] zs) Across(int i, int samples) => (new[] { i * Cell, i * Cell }, new[] { -2 * Cell, (samples + 2) * Cell });

        [Test]
        public void AFloodWallHoldsWaterBelowItsCrestAndLetsItOverAbove()
        {
            var g = new Grid(64, (i, j) => 1f);
            var works = new Waterworks();
            (float[] xs, float[] zs) = Across(32, 64);
            WallPlan plan = Waterworks.PlanWall(g, Soil, WallKind.FloodWall, null, xs, zs, 3f);
            Assert.That(plan.Reason, Is.Null);
            Assert.That(plan.MaxHeightM, Is.EqualTo(2f).Within(1e-4f));
            Assert.That(plan.CostCents, Is.GreaterThan(0));
            WaterWall wall = works.BuildWall(plan, g, 0, false);
            Assert.That(g.Water.CrestCount, Is.GreaterThanOrEqualTo(64), "a crest on every sample of its line");
            Assert.That(g.Water.CrestAt(32, 10), Is.EqualTo(3f));

            WaterBody flood = g.Water.Add(WaterBodyKind.Flood, 5, 30, 0, 0, 63, 63, 5f, 2f);
            Assert.That(g.Water.BodyAt(10, 30), Is.EqualTo(flood.Id), "the river side floods");
            Assert.That(g.Water.BodyAt(50, 30), Is.EqualTo(0), "the land behind stays dry below the crest");

            g.Water.SetLevel(flood.Id, 3.5f);
            Assert.That(g.Water.BodyAt(50, 30), Is.EqualTo(flood.Id), "over the crest, the water crosses");

            works.Step(1000, 1, g.Water);
            List<WaterworksEvent> events = works.TakeEvents();
            Assert.That(events.Any(e => e.Kind == WaterworksEventKind.Overtopped && e.Id == wall.Id), Is.True);
            Assert.That(wall.OvertopM, Is.EqualTo(0.5f).Within(1e-4f));
            Assert.That(wall.Breached, Is.False, "a concrete wall stands half a metre of overtopping for a while");
        }

        [Test]
        public void AnOpenGateLetsTheWaterThroughAndAClosedOneHolds()
        {
            var g = new Grid(64, (i, j) => 1f);
            var works = new Waterworks();
            (float[] xs, float[] zs) = Across(32, 64);
            WaterWall wall = works.BuildWall(Waterworks.PlanWall(g, Soil, WallKind.FloodWall, null, xs, zs, 3f), g, 0, false);
            WaterBody flood = g.Water.Add(WaterBodyKind.Flood, 5, 30, 0, 0, 63, 63, 5f, 2f);

            int gate = works.AddGate(wall.Id, 32 * Cell, 30 * Cell, 16f, g.Water);
            Assert.That(gate, Is.EqualTo(0));
            Assert.That(g.Water.BodyAt(50, 30), Is.EqualTo(flood.Id), "an open gate lets the flood in");

            Assert.That(works.SetGate(wall.Id, gate, true, g.Water), Is.True);
            Assert.That(g.Water.BodyAt(50, 30), Is.EqualTo(0), "closed, it holds as the wall does");
        }

        [Test]
        public void AnOvertoppedLeveeWashesOutAndTheBreachLetsWaterThroughBelowTheCrest()
        {
            var g = new Grid(64, (i, j) => 1f);
            var works = new Waterworks();
            (float[] xs, float[] zs) = Across(32, 64);
            WallPlan plan = Waterworks.PlanWall(g, Soil, WallKind.Levee, null, xs, zs, 3f);
            Assert.That(plan.Reason, Is.Null);
            WaterWall levee = works.BuildWall(plan, g, 0, false);
            WallPlan wallPlan = Waterworks.PlanWall(g, Soil, WallKind.FloodWall, null, xs, zs, 3f);
            Assert.That(plan.CostCents, Is.LessThan(wallPlan.CostCents), "earth is cheaper than a concrete wall");

            WaterBody flood = g.Water.Add(WaterBodyKind.Flood, 5, 30, 0, 0, 63, 63, 5f, 3.2f);
            works.Step(1000, 60, g.Water);
            Assert.That(levee.Breached, Is.False, "a minute of 20 cm over it does not wash it out yet");
            works.Step(2000, WaterworksDesign.LeveeBreachS, g.Water);
            Assert.That(levee.Breached, Is.True);
            Assert.That(works.TakeEvents().Any(e => e.Kind == WaterworksEventKind.Breached), Is.True);

            g.Water.SetLevel(flood.Id, 2f);
            Assert.That(g.Water.BodyAt(50, 30), Is.EqualTo(flood.Id), "through the breach, below the crest");

            long repair = works.RepairBreach(levee.Id, g.Water);
            Assert.That(repair, Is.GreaterThan(0));
            Assert.That(levee.Breached, Is.False);
            Assert.That(g.Water.BodyAt(50, 30), Is.EqualTo(0), "mended, it holds again");
        }

        [Test]
        public void AStormSurgeRisesAndFallsAndTheWallHoldsItBack()
        {
            // The sea in the west (ground -3), land at 1 m east of it.
            var g = new Grid(64, (i, j) => i < 12 ? -3f : 1f);
            var works = new Waterworks();
            (float[] xs, float[] zs) = Across(32, 64);
            works.BuildWall(Waterworks.PlanWall(g, Soil, WallKind.FloodWall, null, xs, zs, 4f), g, 0, false);

            HighWater hw = works.StartHighWater(HighWaterKind.StormSurge, new[] { (2 * Cell, 30 * Cell, 0f) }, 2.5f, 0,
                3_600, 3_600, 3_600, 600f, 1f, g.Water);
            Assert.That(hw, Is.Not.Null);
            Assert.That(works.TakeEvents().Any(e => e.Kind == WaterworksEventKind.HighWaterRising), Is.True);

            works.Step(2 * 3_600_000L, 600, g.Water, tideNow: 0.5f);
            HighWaterStation s = hw.Stations[0];
            Assert.That(s.BodyId, Is.GreaterThan(0));
            Assert.That(g.Water.Get(s.BodyId).Level, Is.EqualTo(3f).Within(1e-4f), "the surge on top of the tide");
            Assert.That(g.Water.BodyAt(20, 30), Is.EqualTo(s.BodyId), "the land before the wall floods");
            Assert.That(g.Water.BodyAt(45, 30), Is.EqualTo(0), "behind the wall it stays dry");
            Assert.That(DamSafetyWorks.WaveSurfaceAt(g.Water, 20, 30), Is.EqualTo(3f).Within(1e-4f), "flood damage reads it as any flood");

            works.Step(4 * 3_600_000L, 600, g.Water);
            Assert.That(works.HasHighWater, Is.False, "it has gone down");
            Assert.That(g.Water.Bodies.Any(b => b.Kind == WaterBodyKind.Flood), Is.False);
            Assert.That(works.TakeEvents().Any(e => e.Kind == WaterworksEventKind.HighWaterOver), Is.True);
        }

        [Test]
        public void ARetainingWallHoldsAStepInsteadOfASlope()
        {
            // Ground climbing east, 0.1 a metre.
            var g = new Grid(64, (i, j) => i * Cell * 0.1f);
            (float[] xs, float[] zs) = Across(32, 64);
            float top = g.Y(34, 10), foot = g.Y(30, 10);
            WallPlan plan = Waterworks.PlanWall(g, Soil, WallKind.Retaining, null, xs, zs, top, foot, highSideLeft: false, bandM: 24f);
            Assert.That(plan.Reason, Is.Null);
            Assert.That(plan.MaxHeightM, Is.EqualTo(top - foot).Within(1e-3f));
            Assert.That(plan.Type, Is.EqualTo(RetainingType.Cantilever), "the cheapest type for a 3.2 m wall");
            WallPlan low = Waterworks.PlanWall(g, Soil, WallKind.Retaining, null, xs, zs, foot + 1f, foot, highSideLeft: false, bandM: 24f);
            Assert.That(low.Type, Is.EqualTo(RetainingType.Gravity), "and for a 1 m one");
            Assert.That(plan.CutM3 + plan.FillM3, Is.GreaterThan(0));

            var works = new Waterworks();
            works.BuildWall(plan, g, 0, false);
            Assert.That(g.Y(33, 10), Is.EqualTo(top).Within(1e-3f), "level ground behind the wall");
            Assert.That(g.Y(35, 10), Is.EqualTo(top).Within(1e-3f));
            Assert.That(g.Y(31, 10), Is.EqualTo(foot).Within(1e-3f), "level ground in front");
            Assert.That(g.Y(32, 10) - g.Y(31, 10), Is.EqualTo(top - foot).Within(1e-3f), "the whole step between neighbouring samples, not a slope");
            Assert.That(g.Water.CrestCount, Is.EqualTo(0), "a retaining wall holds ground, not water");
        }

        [Test]
        public void RetainingWallsAreLimitedByTypeAndTheGround()
        {
            var g = new Grid(64, (i, j) => i < 32 ? 0f : 9f);
            (float[] xs, float[] zs) = Across(32, 64);
            WallPlan gravity = Waterworks.PlanWall(g, Soil, WallKind.Retaining, RetainingType.Gravity, xs, zs, 9f, 0f, highSideLeft: false);
            Assert.That(gravity.Reason, Is.Not.Null, "9 m is too high for a gravity wall");
            WallPlan auto = Waterworks.PlanWall(g, Soil, WallKind.Retaining, null, xs, zs, 9f, 0f, highSideLeft: false);
            Assert.That(auto.Reason, Is.Null);
            Assert.That(auto.Type, Is.Not.EqualTo(RetainingType.Gravity));

            WallPlan piles = Waterworks.PlanWall(g, new Rock(DigClass.HardRock), WallKind.Retaining, RetainingType.SheetPile, xs, zs, 6f, 0f, highSideLeft: false);
            Assert.That(piles.Reason, Is.Not.Null, "sheet piles cannot be driven into hard rock");

            WallPlan soft = Waterworks.PlanWall(g, Soil, WallKind.Retaining, RetainingType.Cantilever, xs, zs, 6f, 0f, highSideLeft: false);
            WallPlan hard = Waterworks.PlanWall(g, new Rock(DigClass.HardRock), WallKind.Retaining, RetainingType.Cantilever, xs, zs, 6f, 0f, highSideLeft: false);
            Assert.That(hard.CostCents, Is.GreaterThan(soft.CostCents), "foundations cost more in rock");
        }

        [Test]
        public void AQuayIsDredgedToItsBerthAndSetsWhatCanMoor()
        {
            // The sea west of column 20 (mean sea level 0, ground -4), land at 2 m.
            var g = new Grid(64, (i, j) => i < 20 ? -4f : 2f);
            Func<int, int, float> sea = (i, j) => i < 20 ? 0f : float.NaN;
            (float[] xs, float[] zs) = (new[] { 20 * Cell, 20 * Cell }, new[] { 10 * Cell, 40 * Cell });
            WallPlan plan = Waterworks.PlanWall(g, Soil, WallKind.Quay, null, xs, zs, float.NaN, 8f, waterAt: sea, tideFallM: 1.5f);
            Assert.That(plan.Reason, Is.Null);
            Assert.That(plan.FootY, Is.EqualTo(-9.5f).Within(1e-4f), "8 m below low water");
            Assert.That(plan.TopY, Is.EqualTo(2.5f).Within(1e-4f), "a metre over high water, above the land");
            Assert.That(plan.Bollards, Is.EqualTo((int)(240f / 20f) + 1));
            Assert.That(plan.DredgeM3, Is.GreaterThan(0));

            var works = new Waterworks();
            WaterWall quay = works.BuildWall(plan, g, 0, false);
            Assert.That(g.Y(18, 25), Is.EqualTo(-9.5f).Within(1e-3f), "the berth is dredged");
            Assert.That(quay.LeastDepthM, Is.EqualTo(8f).Within(1e-4f));
            Assert.That(quay.CanMoor(7.5f, -1.5f), Is.True, "a 7.5 m draught lies there at low water");
            Assert.That(quay.CanMoor(8.5f, -1.5f), Is.False);
            Assert.That(quay.CanMoor(8.5f, 1.5f), Is.True, "and deeper ships at high water");
            Assert.That(works.Quays.Single(), Is.SameAs(quay));

            WallPlan dry = Waterworks.PlanWall(g, Soil, WallKind.Quay, null, new[] { 40 * Cell, 40 * Cell }, new[] { 10 * Cell, 40 * Cell },
                float.NaN, 5f, waterAt: sea);
            Assert.That(dry.Reason, Is.Not.Null, "a quay is built at the water's edge");
        }

        [Test]
        public void ACanalOnFlatGroundIsOnePoundOfWaterHeldInByItsBanks()
        {
            var g = new Grid(96, (i, j) => 10f);
            float[] xs = { 8 * Cell, 80 * Cell }, zs = { 40 * Cell, 40 * Cell };
            CanalPlan plan = Waterworks.PlanCanal(g, Soil, xs, zs, new[] { 20f }, new[] { 3f }, CanalBank.Walled, CanalUse.Navigation);
            Assert.That(plan.Reason, Is.Null);
            Assert.That(plan.Pounds.Count, Is.EqualTo(1));
            Assert.That(plan.Locks, Is.Empty);
            Assert.That(plan.Pounds[0].Level, Is.EqualTo(10f - WaterworksDesign.FreeboardM).Within(1e-4f));
            Assert.That(plan.CostCents, Is.GreaterThan(0));

            var works = new Waterworks();
            WaterCanal canal = works.BuildCanal(plan, g, 0, false);
            Assert.That(canal.Pounds[0].BodyId, Is.GreaterThan(0));
            WaterBody body = g.Water.Get(canal.Pounds[0].BodyId);
            Assert.That(body.Kind, Is.EqualTo(WaterBodyKind.Canal));
            Assert.That(g.Water.BodyAt(40, 40), Is.EqualTo(body.Id), "the channel holds water");
            Assert.That(g.Y(40, 40), Is.EqualTo(6.5f).Within(1e-3f), "dug 3 m below its level");
            Assert.That(g.Water.BodyAt(40, 50), Is.EqualTo(0), "the land beside it stays dry");

            Assert.That(canal.MaxDraughtM, Is.EqualTo(3f - WaterworksDesign.UnderKeelM).Within(1e-4f));
            Assert.That(canal.MaxBeamM, Is.EqualTo(18f).Within(1e-4f));
            Assert.That(canal.WaterwayClass, Is.EqualTo(4), "class IV: 9.5 m wide, 2.5 m deep (Va needs 2.8 m)");
            Assert.That(canal.Carries(11.4f, 2.6f), Is.True);
            Assert.That(canal.Carries(11.4f, 3f), Is.False);
            Assert.That(works.NavigableCanals.Single(), Is.SameAs(canal));
            Assert.That(works.CanalAt(40 * Cell, 41 * Cell, 20f), Is.SameAs(canal));

            Assert.That(works.RemoveCanal(canal.Id, g.Water), Is.True);
            Assert.That(g.Water.Count, Is.EqualTo(0));
        }

        [Test]
        public void ANavigableCanalJoinsTheBoatsWaterNetwork()
        {
            var g = new Grid(96, (i, j) => 10f);
            float[] xs = { 8 * Cell, 40 * Cell, 80 * Cell }, zs = { 40 * Cell, 44 * Cell, 40 * Cell };
            var works = new Waterworks();
            WaterCanal canal = works.BuildCanal(Waterworks.PlanCanal(g, Soil, xs, zs, new[] { 20f }, new[] { 3f }, CanalBank.Walled, CanalUse.Navigation), g, 0, false);

            var net = new OpenSkylines.Core.Shipping.WaterwayNetwork();
            int lane = Waterworks.LinkToShipping(net, canal);
            Assert.That(lane, Is.GreaterThanOrEqualTo(0));
            Assert.That(net.Lane(lane).Kind, Is.EqualTo(OpenSkylines.Core.Shipping.WaterwayKind.Canal));
            Assert.That(net.Lane(lane).Depth, Is.EqualTo(3f));
            Assert.That(net.FindNode(Waterworks.ShippingKey(canal.Id)), Is.GreaterThanOrEqualTo(0));

            var barge = new OpenSkylines.Core.Shipping.BoatFit(2.5f, 9.5f, 5f, 3f);
            var start = new System.Numerics.Vector2(xs[0], zs[0]);
            var end = new System.Numerics.Vector2(xs[2], zs[2]);
            Assert.That(net.FindRoute(start, end, barge, null, 10f), Is.Not.Null, "a barge sails its length");
            Assert.That(net.FindRoute(start, end, new OpenSkylines.Core.Shipping.BoatFit(3f, 9.5f, 5f, 3f), null, 10f), Is.Null, "one drawing too much does not");

            Waterworks.UnlinkFromShipping(net, canal.Id);
            Assert.That(net.FindNode(Waterworks.ShippingKey(canal.Id)), Is.EqualTo(-1));

            WaterCanal drain = works.BuildCanal(Waterworks.PlanCanal(g, Soil, new[] { 8 * Cell, 80 * Cell }, new[] { 70 * Cell, 70 * Cell }, new[] { 4f }, new[] { 1f },
                CanalBank.Earth, CanalUse.Drainage), g, 0, false);
            Assert.That(Waterworks.LinkToShipping(net, drain), Is.EqualTo(-1), "a drain carries no boats");
        }

        [Test]
        public void ACanalClimbsByLocksAndEachPoundKeepsItsLevel()
        {
            // Ground climbing east at 4 %: 1.2 km climbs 48 m.
            var g = new Grid(192, (i, j) => i * Cell * 0.04f);
            float[] xs = { 10 * Cell, 160 * Cell }, zs = { 96 * Cell, 96 * Cell };
            CanalPlan plan = Waterworks.PlanCanal(g, Soil, xs, zs, new[] { 12f }, new[] { 2.5f }, CanalBank.Earth, CanalUse.Navigation);
            Assert.That(plan.Reason, Is.Null);
            Assert.That(plan.Locks.Count, Is.GreaterThanOrEqualTo(3), "locks where the ground climbs");
            Assert.That(plan.Pounds.Count, Is.EqualTo(plan.Locks.Count + 1));
            for (int k = 1; k < plan.Pounds.Count; k++) Assert.That(plan.Pounds[k].Level, Is.GreaterThan(plan.Pounds[k - 1].Level));
            Assert.That(plan.Locks.All(l => l.Navigable && l.RiseM <= WaterworksDesign.MaxLockRiseM), Is.True);

            var works = new Waterworks();
            WaterCanal canal = works.BuildCanal(plan, g, 0, false);
            Assert.That(canal.Pounds.All(p => p.BodyId > 0), Is.True);
            foreach (CanalPound p in canal.Pounds)
            {
                WaterBody body = g.Water.Get(p.BodyId);
                Assert.That(body.Level, Is.EqualTo(p.Level).Within(1e-4f), "each pound stands at its own level");
                Assert.That(body.FullCells, Is.GreaterThan(0));
            }

            // The middle of the first and last pounds are wet at their own levels.
            int first = g.Water.BodyAt(14, 96), last = g.Water.BodyAt(158, 96);
            Assert.That(first, Is.EqualTo(canal.Pounds[0].BodyId));
            Assert.That(last, Is.EqualTo(canal.Pounds[canal.Pounds.Count - 1].BodyId));

            CanalPlan drain = Waterworks.PlanCanal(g, Soil, xs, zs, new[] { 3f }, new[] { 1f }, CanalBank.Earth, CanalUse.Drainage);
            Assert.That(drain.Reason, Is.Null);
            Assert.That(drain.Locks.Count, Is.GreaterThan(0));
            Assert.That(drain.Locks.All(l => !l.Navigable), Is.True, "a drainage channel steps at weirs");
            Assert.That(drain.CostCents, Is.LessThan(plan.CostCents));
        }

        [Test]
        public void ACanalFillsFromTheRiverItStartsAt()
        {
            // A river at 4 m along column 10; the land at 6 m.
            var g = new Grid(96, (i, j) => i <= 10 ? 1f : 6f);
            Func<int, int, float> river = (i, j) => i <= 10 ? 4f : float.NaN;
            float[] xs = { 8 * Cell, 70 * Cell }, zs = { 40 * Cell, 40 * Cell };
            CanalPlan plan = Waterworks.PlanCanal(g, Soil, xs, zs, new[] { 16f }, new[] { 2f }, CanalBank.Earth, CanalUse.Irrigation, river);
            Assert.That(plan.Reason, Is.Null);
            Assert.That(plan.SourceLevel, Is.EqualTo(4f));
            Assert.That(plan.Pounds[0].Level, Is.EqualTo(4f), "at the river's level");
            Assert.That(plan.Changes.Any(c => c.i <= 10 && c.delta > 0), Is.False, "the river is not dammed by the canal's banks");

            var too = Waterworks.PlanCanal(g, Soil, xs, zs, new[] { 3f }, new[] { 0.5f }, CanalBank.Earth, CanalUse.Navigation, river);
            Assert.That(too.Reason, Is.Not.Null, "too small for boats");
        }

        [Test]
        public void WorksSaveAndLoadToTheSameBytesAndPutTheCrestsBack()
        {
            var g = new Grid(64, (i, j) => 1f);
            var works = new Waterworks();
            (float[] xs, float[] zs) = Across(32, 64);
            WaterWall wall = works.BuildWall(Waterworks.PlanWall(g, Soil, WallKind.Levee, null, xs, zs, 3f), g, 5, true);
            works.AddGate(wall.Id, 32 * Cell, 20 * Cell, 10f, g.Water);
            works.BuildCanal(Waterworks.PlanCanal(g, Soil, new[] { 4 * Cell, 28 * Cell }, new[] { 50 * Cell, 50 * Cell }, new[] { 12f }, new[] { 2f },
                CanalBank.Earth, CanalUse.Navigation), g, 6, false);
            works.StartHighWater(HighWaterKind.RiverFlood, new[] { (4 * Cell, 10 * Cell, 1.5f) }, 1f, 0, 600, 600, 600, 200f, 0f, g.Water);
            works.Step(300_000, 300, g.Water);

            byte[] saved = Save(works);
            var other = new Grid(64, (i, j) => 1f);
            var loaded = new Waterworks();
            using (var r = new BinaryReader(new MemoryStream(saved))) loaded.Read(r, other.Water);
            Assert.That(Save(loaded), Is.EqualTo(saved), "the same bytes again");
            Assert.That(loaded.Walls.Count, Is.EqualTo(1));
            Assert.That(loaded.Walls[0].StateOwned, Is.True);
            Assert.That(loaded.Walls[0].Gates.Count, Is.EqualTo(1));
            Assert.That(loaded.Canals[0].Pounds.Count, Is.EqualTo(works.Canals[0].Pounds.Count));
            Assert.That(loaded.HighWaters.Count, Is.EqualTo(1));
            Assert.That(other.Water.CrestCount, Is.EqualTo(g.Water.CrestCount), "the crests are back in the water");
            Assert.That(loaded.UpkeepCentsPerMonth(), Is.EqualTo(works.Canals[0].UpkeepCentsPerMonth), "the state's levee is not the city's to keep");
        }

        [Test]
        public void TheSameWorksComeOutTheSame()
        {
            byte[] Build()
            {
                var g = new Grid(96, (i, j) => 5f + (float)Math.Sin(i * 0.2) + j * 0.05f);
                var works = new Waterworks();
                works.BuildWall(Waterworks.PlanWall(g, Soil, WallKind.FloodWall, null, new[] { 3 * Cell, 70 * Cell, 90 * Cell }, new[] { 5 * Cell, 30 * Cell, 80 * Cell }, 12f), g, 0, false);
                works.BuildCanal(Waterworks.PlanCanal(g, Soil, new[] { 5 * Cell, 50 * Cell, 85 * Cell }, new[] { 60 * Cell, 70 * Cell, 40 * Cell },
                    new[] { 10f, 14f, 10f }, new[] { 2f, 3f, 2f }, CanalBank.Walled, CanalUse.Navigation), g, 0, false);
                return Save(works);
            }

            Assert.That(Build(), Is.EqualTo(Build()));
        }

        [Test]
        public void WaterwayClassesFollowBeamAndDraught()
        {
            Assert.That(WaterworksDesign.CemtClass(2.1f, 0.6f), Is.EqualTo(0), "a narrowboat's canal is for small craft");
            Assert.That(WaterworksDesign.CemtClass(5.1f, 1.9f), Is.EqualTo(1), "a Freycinet péniche");
            Assert.That(WaterworksDesign.CemtClass(9.6f, 2.5f), Is.EqualTo(4));
            Assert.That(WaterworksDesign.CemtClass(25f, 3f), Is.EqualTo(6));
            Assert.That(WaterworksDesign.CemtClass(25f, 2f), Is.EqualTo(1), "draught limits it too");
        }

        static byte[] Save(Waterworks works)
        {
            var ms = new MemoryStream();
            using (var w = new BinaryWriter(ms)) works.Write(w);
            return ms.ToArray();
        }
    }
}
