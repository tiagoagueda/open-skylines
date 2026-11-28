using System;
using System.IO;
using NUnit.Framework;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Underground;
using OpenSkylines.Core.Utilities;

namespace OpenSkylines.Tests
{
    /// <summary>Drinking water from a dam's reservoir (issue #397): finding the dam, the intake's offtakes and what it may give, the dry-year yield, rationing.</summary>
    public class ReservoirIntakeTests
    {
        const int N = 101;
        const float Cell = 10f;

        // DamTests' valley: a V 0.5 m up per sample from its floor at i = 50, rising 0.2 m a sample northwards.
        static float Valley(int i, int j) => Math.Abs(i - 50) * 0.5f + j * 0.2f;

        static (DamWorks works, PlayWater water, Dam dam) FullDam()
        {
            DamPlan plan = DamPlanner.Plan(new DamRequest { Xs = new[] { 200f, 800f }, Zs = new[] { 300f, 300f }, CrestLevel = 16f, Type = DamType.Embankment },
                N, N, 0f, 0f, Cell, Valley, new StandInGround());
            Assert.That(plan.Reason, Is.Null);
            var water = new PlayWater(N, N, 0f, 0f, Cell, Valley);
            var works = new DamWorks();
            Dam dam = works.Add(plan, 0, startFull: true);
            dam.Rules.Mode = DamMode.Conserve;
            works.Step(dam.DoneMs, 3_600, water, d => (0d, 0d), null);
            return (works, water, dam);
        }

        [Test]
        public void TheTowerTypeDrawsOnReservoirs()
        {
            FacilityType tower = UtilityCatalog.Facility("water.reservoir_intake");
            Assert.That(tower, Is.Not.Null);
            Assert.That(tower.RawWater, Is.True, "raw water, for a treatment works");
            Assert.That(tower.Site, Is.EqualTo(SiteRequirement.Reservoir));
            Assert.That(tower.Layer, Is.EqualTo(UtilityLayer.WaterSources));
            Assert.That(ReservoirIntakes.DrawsOnReservoir(tower), Is.True);
            Assert.That(ReservoirIntakes.DrawsOnReservoir(UtilityCatalog.Facility("water.lake_intake")), Is.True, "a lake intake on a dam's reservoir too");
            Assert.That(ReservoirIntakes.DrawsOnReservoir(UtilityCatalog.Facility("water.river_works")), Is.False);
            Assert.That(ReservoirIntakes.DrawKey(512.4f, -20.6f), Is.EqualTo("water@512,-21"));
        }

        [Test]
        public void AnIntakeFindsItsDamByTheWallOrTheReservoir()
        {
            (DamWorks works, PlayWater water, Dam dam) = FullDam();
            Assert.That(ReservoirIntakes.Find(works, water, 500f, 310f, 30f), Is.SameAs(dam), "by the wall");
            Assert.That(ReservoirIntakes.Find(works, water, 500f, 500f, 30f), Is.SameAs(dam), "out on the reservoir");
            Assert.That(ReservoirIntakes.Find(works, water, 500f, 100f, 30f), Is.Null, "below the wall, away from it");
            Assert.That(ReservoirIntakes.Find(works, water, 500f, 950f, 30f), Is.Null, "above the reservoir's reach");
        }

        [Test]
        public void TheIntakeGivesWhatStandsAboveItsLowestOfftake()
        {
            (DamWorks works, PlayWater water, Dam dam) = FullDam();
            WaterBody body = water.Get(dam.BodyId);
            long cap = 500_000;
            Assert.That(ReservoirIntakes.AvailableMlPerS(dam, body, float.NaN, cap, 3_600), Is.EqualTo(cap), "a full reservoir: the tower's capacity");

            // Above the surface: nothing.
            Assert.That(ReservoirIntakes.AvailableMlPerS(dam, body, body.Level + 1f, cap, 3_600), Is.Zero);

            // Little left above the dead storage: what lasts the solve.
            dam.VolumeM3 = dam.DeadVolumeM3 + 360;
            Assert.That(ReservoirIntakes.AvailableMlPerS(dam, body, float.NaN, cap, 3_600), Is.EqualTo(100_000), "360 m³ over an hour is 100 L/s");
            dam.VolumeM3 = dam.DeadVolumeM3;
            Assert.That(ReservoirIntakes.AvailableMlPerS(dam, body, float.NaN, cap, 3_600), Is.Zero, "refused at the dead storage");

            // A higher intake keeps more water back.
            dam.VolumeM3 = dam.FullVolumeM3;
            float mid = (body.FullLevel + dam.BedLevel) * 0.5f;
            Assert.That(ReservoirIntakes.FloorVolumeM3(dam, body.Table, mid), Is.GreaterThan(dam.DeadVolumeM3));
            Assert.That(ReservoirIntakes.FloorVolumeM3(dam, body.Table, dam.BedLevel), Is.EqualTo(dam.DeadVolumeM3), "never below the dead storage");
        }

        [Test]
        public void TheTowerDrawsFromItsHighestSubmergedOfftake()
        {
            Assert.That(ReservoirIntakes.ActiveOfftake(100f, 117f), Is.EqualTo(115f), "offtakes at 100, 105, 110, 115; 115 is 2 m under");
            Assert.That(ReservoirIntakes.ActiveOfftake(100f, 116.5f), Is.EqualTo(110f));
            Assert.That(ReservoirIntakes.ActiveOfftake(100f, 101f), Is.EqualTo(100f), "shallow: the lowest");
            Assert.That(float.IsNaN(ReservoirIntakes.ActiveOfftake(100f, 99f)), Is.True, "below the lowest: none");
        }

        [Test]
        public void TheAccountTakesTheIntakesDrawAndStopsAtItsLevel()
        {
            (DamWorks works, PlayWater water, Dam dam) = FullDam();
            WaterBody body = water.Get(dam.BodyId);
            string key = ReservoirIntakes.DrawKey(500f, 500f);
            dam.SetDraw(key, DamPurpose.Drinking, 0.5);
            double before = dam.VolumeM3;
            works.Step(dam.DoneMs + 3_600_000, 3_600, water, d => (0d, 0d), null);
            Assert.That(dam.Draw(key).SuppliedM3s, Is.EqualTo(0.5).Within(1e-9));
            Assert.That(before - dam.VolumeM3, Is.EqualTo(0.5 * 3_600).Within(5), "drawn (with a little seepage)");

            // With its lowest offtake above the water: nothing.
            dam.SetDraw(key, DamPurpose.Drinking, 0.5, body.Level + 0.5f);
            works.Step(dam.DoneMs + 7_200_000, 3_600, water, d => (0d, 0d), null);
            Assert.That(dam.Draw(key).SuppliedM3s, Is.Zero.Within(1e-9));
        }

        [Test]
        public void ADryYearYieldComesFromStorageAndTheLowFlow()
        {
            // 10 million m³ active over half a year is about 0.63 m³/s; plus 2 m³/s of low flow, less 1 (a tenth of a 10 m³/s mean) passed on.
            double y = ReservoirIntakes.FirmYieldM3s(10_500_000, 500_000, 0, 2, 10, 0.1);
            Assert.That(y, Is.EqualTo(1 + 10_000_000 / (183 * 86_400d)).Within(1e-6));
            Assert.That(ReservoirIntakes.FirmYieldM3s(10_500_000, 500_000, 2_000_000, 2, 10, 0.1), Is.LessThan(y), "evaporation from its surface");
            Assert.That(ReservoirIntakes.FirmYieldM3s(10_500_000, 500_000, 0, 2, 10, 0.1, irrigationM3s: 1), Is.EqualTo(y - 1).Within(1e-6), "irrigation shares it");
            Assert.That(ReservoirIntakes.FirmYieldM3s(0, 0, 0, 0, 10, 0.1), Is.Zero);
        }

        [Test]
        public void RationingFollowsHowLongTheWaterWouldLast()
        {
            (DamWorks works, PlayWater water, Dam dam) = FullDam();
            Assert.That(ReservoirIntakes.StageFor(dam, RationingStage.None), Is.EqualTo(RationingStage.None), "no drinking water draws");

            dam.SetDraw("water@1,1", DamPurpose.Drinking, 1);
            dam.Rules.DeadPermille = 0;
            works.Step(dam.DoneMs + 3_600_000, 3_600, water, d => (0d, 0d), null);
            Assert.That(dam.Stage, Is.EqualTo(DamStage.Operating));
            double days = dam.DaysOfSupply;
            Assert.That(days, Is.LessThan(ReservoirIntakes.RestrictionDays), "this small reservoir lasts days at 1 m³/s");
            Assert.That(ReservoirIntakes.StageFor(dam, RationingStage.None), Is.EqualTo(days < ReservoirIntakes.SevereDays ? RationingStage.Severe : RationingStage.Restrictions));

            dam.ClearDraw("water@1,1");
            Assert.That(ReservoirIntakes.StageFor(dam, RationingStage.Severe), Is.EqualTo(RationingStage.None));

            Assert.That(ReservoirIntakes.Decide(RationingPolicy.Off, RationingStage.Severe), Is.EqualTo(RationingStage.None));
            Assert.That(ReservoirIntakes.Decide(RationingPolicy.Restrictions, RationingStage.None), Is.EqualTo(RationingStage.Restrictions));
            Assert.That(ReservoirIntakes.Decide(RationingPolicy.Restrictions, RationingStage.Severe), Is.EqualTo(RationingStage.Severe));
            Assert.That(ReservoirIntakes.Decide(RationingPolicy.Severe, RationingStage.None), Is.EqualTo(RationingStage.Severe));
            Assert.That(ReservoirIntakes.Decide(RationingPolicy.Automatic, RationingStage.Restrictions), Is.EqualTo(RationingStage.Restrictions));
            Assert.That(ReservoirIntakes.DemandPermille(RationingStage.None), Is.EqualTo(1000));
            Assert.That(ReservoirIntakes.DemandPermille(RationingStage.Restrictions), Is.LessThan(1000));
            Assert.That(ReservoirIntakes.DemandPermille(RationingStage.Severe), Is.LessThan(ReservoirIntakes.DemandPermille(RationingStage.Restrictions)));
        }

        [Test]
        public void TheIntakesLevelIsSavedWithTheDam()
        {
            (DamWorks works, PlayWater water, Dam dam) = FullDam();
            string key = ReservoirIntakes.DrawKey(500f, 500f);
            dam.SetDraw(key, DamPurpose.Drinking, 0.25, 12.5f);
            var ms = new MemoryStream();
            works.Write(new BinaryWriter(ms));
            ms.Position = 0;
            var again = new DamWorks();
            again.Read(new BinaryReader(ms));
            DamDraw draw = again.Get(dam.Id).Draw(key);
            Assert.That(draw, Is.Not.Null);
            Assert.That(draw.Purpose, Is.EqualTo(DamPurpose.Drinking));
            Assert.That(draw.IntakeLevel, Is.EqualTo(12.5f));
            Assert.That(draw.DemandM3s, Is.EqualTo(0.25));
        }
    }
}
