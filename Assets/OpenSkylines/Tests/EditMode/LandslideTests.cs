using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using OpenSkylines.Core.Disasters;
using OpenSkylines.Core.Geology;
using OpenSkylines.Core.Terrain.Layers;

namespace OpenSkylines.Tests
{
    /// <summary>Landslides (issue #350): the slopes close to going, the seeds of slides, a slide's source, run and debris, the disaster kind and its saving.</summary>
    public class LandslideTests
    {
        const long Now = 1_800_000_000_000L;

        // A valley floor (height 0) west of x = 0, a 50 % clay slope rising east of it to x = 400.
        static float Height(float x, float z) => x < 0f ? 0f : x * 0.5f;

        static SlipSurface ClayPlane(float x) =>
            LandslideRisk.SurfaceOf(new GroundColumn(x, 0f, GeologyUnit.ClayVale, Height(x, 0f), Height(x, 0f), Height(x, 0f) - 5f, new[]
            {
                new Stratum(GroundMaterial.Clay, Height(x, 0f), Height(x, 0f) - 20f),
                new Stratum(GroundMaterial.Granite, Height(x, 0f) - 20f, GroundColumn.DeepY),
            }, null), 0.5f, 0f);

        static LandslideHazard Hillside()
        {
            var h = new LandslideHazard(-1000f, -1000f, 16f, 126, 126);
            for (int j = 0; j < h.CellsZ; j++)
            {
                float z = h.CellZ(j);
                if (z < -200f || z > 200f) continue;
                for (int i = 0; i < h.CellsX; i++)
                {
                    float x = h.CellX(i);
                    if (x > 0f && x <= 400f) h.Add(i, j, ClayPlane(x));
                }
            }

            return h;
        }

        sealed class World : ILandslideWorld
        {
            public LandslideHazard Hazard { get; set; }
            public float WaterRise { get; set; }
            public float WaterFromX = float.NegativeInfinity;
            public readonly List<LandslidePlan> Applied = new List<LandslidePlan>();
            public bool LastWarned;

            public float HeightAt(float x, float z) => Height(x, z);

            public bool IsWater(float x, float z) => x < WaterFromX;

            public LandslideLosses Apply(Disaster d, LandslidePlan plan, bool warned, long nowMs)
            {
                Applied.Add(plan);
                LastWarned = warned;
                return new LandslideLosses { Toll = new DisasterToll { Destroyed = 2, Damaged = 1, CostCents = 5_000_000 }, Roads = 1, OutOfUse = 3 };
            }
        }

        [TearDown]
        public void Reset()
        {
            LandslideKind.World = null;
            LandslideKind.Next = null;
        }

        [Test]
        public void HazardCellsAreKeptInKeyOrder()
        {
            var h = new LandslideHazard(0f, 0f, 16f, 10, 10);
            SlipSurface s = ClayPlane(100f);
            h.Add(5, 5, s);
            h.Add(2, 1, s);
            h.Add(9, 9, s);
            h.Add(2, 1, s);
            Assert.That(h.Count, Is.EqualTo(3));
            Assert.That(h.KeyAt(0), Is.EqualTo(h.Key(2, 1)));
            Assert.That(h.KeyAt(2), Is.EqualTo(h.Key(9, 9)));
            Assert.That(h.TryGet(5, 5, out _), Is.True);
            Assert.That(h.TryGet(4, 5, out _), Is.False);
            Assert.That(h.IOf(h.Key(7, 3)), Is.EqualTo(7));
            Assert.That(h.JOf(h.Key(7, 3)), Is.EqualTo(3));
        }

        [Test]
        public void HeavyRainOrAQuakeBringsTheSlopeDownButOrdinaryWeatherDoesNot()
        {
            LandslideHazard h = Hillside();
            int weakest = LandslideTriggers.Weakest(h, 0f, null, null, out float dry);
            Assert.That(weakest, Is.GreaterThanOrEqualTo(0));
            Assert.That(dry, Is.GreaterThanOrEqualTo(LandslideTriggers.SlideFs));
            Assert.That(LandslideTriggers.Seeds(h, 0f, null, null, 8), Is.Empty);
            Assert.That(LandslideTriggers.Seeds(h, 0.5f, null, null, 8), Is.Empty, "a wet week is not enough");

            List<int> rain = LandslideTriggers.Seeds(h, 2f, null, null, 8);
            Assert.That(rain.Count, Is.EqualTo(8));
            for (int a = 0; a < rain.Count; a++)
            {
                for (int b = a + 1; b < rain.Count; b++)
                {
                    bool apart = System.Math.Abs(h.IOf(rain[a]) - h.IOf(rain[b])) >= LandslideTriggers.SeedSpacing
                                 || System.Math.Abs(h.JOf(rain[a]) - h.JOf(rain[b])) >= LandslideTriggers.SeedSpacing;
                    Assert.That(apart, Is.True, "separate slides");
                }
            }

            List<int> quake = LandslideTriggers.Seeds(h, 0f, _ => LandslideRisk.SeismicCoefficient(0.3f), null, 3);
            Assert.That(quake.Count, Is.EqualTo(3));

            // Slopes that slid rest.
            var resting = new HashSet<int>();
            for (int n = 0; n < h.Count; n++) resting.Add(h.KeyAt(n));
            Assert.That(LandslideTriggers.Seeds(h, 2f, null, resting, 8), Is.Empty);
            Assert.That(LandslideTriggers.Weakest(h, 2f, null, resting, out _), Is.EqualTo(-1));
        }

        [Test]
        public void TheChanceAnHourRisesAsTheSlopeWeakens()
        {
            Assert.That(LandslideTriggers.ChancePerHour(1.01f), Is.EqualTo(0d));
            Assert.That(LandslideTriggers.ChancePerHour(0.99f), Is.GreaterThan(0.2d).And.LessThan(0.3d));
            Assert.That(LandslideTriggers.ChancePerHour(0.7f), Is.EqualTo(1d));
            Assert.That(LandslideTriggers.MaxCells(0), Is.EqualTo(4));
            Assert.That(LandslideTriggers.MaxCells(1), Is.EqualTo(24));
            Assert.That(LandslideTriggers.SeverityOf(LandslideTriggers.MaxCells(0.5)), Is.EqualTo(0.5).Within(1e-9));
        }

        [Test]
        public void TheDebrisRunsDownhillAndStopsOnTheValleyFloor()
        {
            LandslideHazard h = Hillside();
            h.CellOf(200f, 0f, out int si, out int sj);
            LandslidePlan plan = LandslidePlanner.Plan(h, h.Key(si, sj), 12, 2f, null, Height, null);
            Assert.That(plan.IsEmpty, Is.False);
            Assert.That(plan.Source.Count, Is.EqualTo(12));
            Assert.That(plan.VolumeM3, Is.GreaterThan(12 * 256f * 2f));
            float sourceMinX = float.MaxValue;
            foreach (LandslideCell c in plan.Source)
            {
                Assert.That(c.ChangeM, Is.LessThan(0f));
                sourceMinX = System.Math.Min(sourceMinX, h.CellX(h.IOf(c.Key)));
            }

            Assert.That(plan.ToeX, Is.LessThan(0f), "it ran out onto the valley floor");
            Assert.That(plan.ToeX, Is.GreaterThan(-400f), "but not for ever");
            Assert.That(plan.DropM / plan.RunoutM, Is.GreaterThanOrEqualTo(LandslidePlanner.ReachTangent(plan.VolumeM3) - 1e-4f));
            Assert.That(plan.Deposit, Is.Not.Empty);
            foreach (LandslideCell c in plan.Deposit)
            {
                Assert.That(c.ChangeM, Is.GreaterThan(0f).And.LessThanOrEqualTo(LandslidePlanner.MaxDepositM));
                Assert.That(h.CellX(h.IOf(c.Key)), Is.LessThan(sourceMinX + 16f * 2f), "below the source");
            }

            Assert.That(plan.IntoWater, Is.False);

            // The same plan every time.
            LandslidePlan again = LandslidePlanner.Plan(h, h.Key(si, sj), 12, 2f, null, Height, null);
            Assert.That(again.ToeX, Is.EqualTo(plan.ToeX));
            Assert.That(again.Deposit.Count, Is.EqualTo(plan.Deposit.Count));
        }

        [Test]
        public void DebrisStopsInARiver()
        {
            LandslideHazard h = Hillside();
            h.CellOf(200f, 0f, out int si, out int sj);
            LandslidePlan plan = LandslidePlanner.Plan(h, h.Key(si, sj), 8, 2f, null, Height, (x, z) => x < 40f);
            Assert.That(plan.IntoWater, Is.True);
            Assert.That(plan.ToeX, Is.LessThan(40f).And.GreaterThan(0f));
        }

        [Test]
        public void BiggerSlidesRunFarther()
        {
            Assert.That(LandslidePlanner.ReachTangent(500f), Is.GreaterThan(LandslidePlanner.ReachTangent(50_000f)));
            Assert.That(LandslidePlanner.ReachTangent(1e6f), Is.EqualTo(0.25f));
        }

        static DisasterScheduler Scheduler()
        {
            var registry = new DisasterRegistry();
            registry.Register(new LandslideKind());
            return new DisasterScheduler(registry, 7)
            {
                Settings = new DisasterSettings { Natural = true, Frequency = 1d, GodMode = true },
                Site = new DisasterSite { MinX = -1000f, MinZ = -1000f, MaxX = 1000f, MaxZ = 1000f },
            };
        }

        [Test]
        public void ByHandTheSlopeGoesAtOnce()
        {
            var world = new World { Hazard = Hillside() };
            LandslideKind.World = world;
            DisasterScheduler s = Scheduler();
            Disaster d = s.Start(DisasterIds.Landslide, 0.5, new DisasterPlace(200f, 0f, 150f), DisasterOrigin.ByHand, Now, out string reason);
            Assert.That(reason, Is.Null);
            Assert.That(d.Phase, Is.EqualTo(DisasterPhase.Impact));
            Assert.That(world.Applied.Count, Is.EqualTo(1));
            var rec = (LandslideRecord)d.Data;
            Assert.That(rec.Trigger, Is.EqualTo(LandslideTrigger.ByHand));
            Assert.That(rec.Plan.Source.Count, Is.EqualTo(LandslideTriggers.MaxCells(0.5)));
            Assert.That(d.Toll.Destroyed, Is.EqualTo(2));
            Assert.That(d.Toll.Damaged, Is.EqualTo(1));
            Assert.That(d.Toll.CostCents, Is.EqualTo(5_000_000));
            LandslideCell first = rec.Plan.Source[0];
            Assert.That(d.IntensityAt(world.Hazard.CellX(world.Hazard.IOf(first.Key)), world.Hazard.CellZ(world.Hazard.JOf(first.Key)), Now), Is.EqualTo(1f));
            Assert.That(d.IntensityAt(900f, 900f, Now), Is.EqualTo(0f));
        }

        [Test]
        public void ARainSoakedSlopeCreepsForAnHourAndCanBeWarned()
        {
            var world = new World { Hazard = Hillside(), WaterRise = 2f };
            LandslideKind.World = world;
            DisasterScheduler s = Scheduler();
            world.Hazard.CellOf(200f, 0f, out int si, out int sj);
            LandslideKind.Next = new LandslideRecord { Trigger = LandslideTrigger.Rain, SeedKey = world.Hazard.Key(si, sj), WaterRise = 2f };
            Disaster d = s.Start(DisasterIds.Landslide, 0.2, new DisasterPlace(200f, 0f), DisasterOrigin.Natural, Now, out _);
            Assert.That(LandslideKind.Next, Is.Null, "taken");
            Assert.That(d.Phase, Is.EqualTo(DisasterPhase.Warning));
            Assert.That(d.ImpactMs, Is.EqualTo(Now + LandslideKind.CreepMs));
            Assert.That(d.IntensityAt(200f, 0f, Now), Is.GreaterThan(0f), "the slope round it is in danger");
            Assert.That(world.Applied, Is.Empty);

            s.Warn(d, Now + 10 * DisasterTime.Minute);
            s.Step(Now + LandslideKind.CreepMs);
            Assert.That(d.Phase, Is.EqualTo(DisasterPhase.Impact));
            Assert.That(world.Applied.Count, Is.EqualTo(1));
            Assert.That(world.LastWarned, Is.True);
            Assert.That(d.Toll.Destroyed, Is.EqualTo(2));
        }

        [Test]
        public void ANoticeOnlyWhereNothingCanSlide()
        {
            var world = new World { Hazard = Hillside() };
            LandslideKind.World = world;
            DisasterScheduler s = Scheduler();
            Disaster d = s.Start(DisasterIds.Landslide, 0.5, new DisasterPlace(-800f, -800f, 100f), DisasterOrigin.ByHand, Now, out _);
            Assert.That(d, Is.Not.Null);
            Assert.That(((LandslideRecord)d.Data).Plan, Is.Null);
            Assert.That(world.Applied, Is.Empty);
        }

        [Test]
        public void ItNeverComesFromTheHourlyDraws()
        {
            DisasterScheduler s = Scheduler();
            Assert.That(s.YearlyRate(new LandslideKind()), Is.EqualTo(0d));
        }

        [Test]
        public void TheRecordIsSavedWithItsPlan()
        {
            var world = new World { Hazard = Hillside() };
            LandslideKind.World = world;
            DisasterScheduler s = Scheduler();
            Disaster d = s.Start(DisasterIds.Landslide, 0.8, new DisasterPlace(200f, 0f, 150f), DisasterOrigin.ByHand, Now, out _);
            var kind = new LandslideKind();
            var stream = new MemoryStream();
            using (var w = new BinaryWriter(stream, System.Text.Encoding.UTF8, true)) kind.WriteData(d, w);
            var copy = new Disaster();
            stream.Position = 0;
            using (var r = new BinaryReader(stream)) kind.ReadData(copy, r, (int)stream.Length);
            var a = (LandslideRecord)d.Data;
            var b = (LandslideRecord)copy.Data;
            Assert.That(b.Trigger, Is.EqualTo(a.Trigger));
            Assert.That(b.SeedKey, Is.EqualTo(a.SeedKey));
            Assert.That(b.Losses.Toll.Destroyed, Is.EqualTo(2));
            Assert.That(b.Losses.Toll.CostCents, Is.EqualTo(5_000_000));
            Assert.That(b.Losses.OutOfUse, Is.EqualTo(3));
            Assert.That(b.Losses.Roads, Is.EqualTo(1));
            Assert.That(b.Plan.Source.Count, Is.EqualTo(a.Plan.Source.Count));
            Assert.That(b.Plan.Deposit.Count, Is.EqualTo(a.Plan.Deposit.Count));
            Assert.That(b.Plan.ToeX, Is.EqualTo(a.Plan.ToeX));
            Assert.That(b.Plan.ChangeAt(a.Plan.Deposit[0].Key), Is.EqualTo(a.Plan.Deposit[0].ChangeM));
        }
    }
}
