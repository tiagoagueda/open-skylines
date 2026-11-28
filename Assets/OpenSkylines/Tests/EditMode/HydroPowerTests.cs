using System;
using System.IO;
using NUnit.Framework;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Underground;
using OpenSkylines.Core.Utilities;

namespace OpenSkylines.Tests
{
    /// <summary>Hydropower at dams (issue #396): power from head and flow, turbines by site, the plants' draws on the reservoir's account, pumped storage, the water value, saving.</summary>
    public class HydroPowerTests
    {
        const int N = 101;
        const float Cell = 10f;

        // The valley of DamTests: a V 0.5 m up per sample from i = 50, the floor rising 0.2 m a sample northwards.
        static float Valley(int i, int j) => Math.Abs(i - 50) * 0.5f + j * 0.2f;

        static FacilityType Type(string id) => UtilityCatalog.Facility(id);

        /// <summary>A finished dam, full, its bed 6 m and full level 15 m: 9 m of head at its foot.</summary>
        static (DamWorks works, PlayWater water, Dam dam) FullDam(DamMode mode = DamMode.Automatic)
        {
            DamPlan plan = DamPlanner.Plan(new DamRequest { Xs = new[] { 200f, 800f }, Zs = new[] { 300f, 300f }, CrestLevel = 16f, Type = DamType.Embankment },
                N, N, 0f, 0f, Cell, Valley, new StandInGround());
            var water = new PlayWater(N, N, 0f, 0f, Cell, Valley);
            var works = new DamWorks();
            Dam dam = works.Add(plan, 0, startFull: true);
            dam.Rules.Mode = mode;
            works.Step(dam.DoneMs, 3_600, water, d => (0d, 0d), null);
            return (works, water, dam);
        }

        static float LevelOf(PlayWater water, Dam dam) => water.Get(dam.BodyId).Level;

        [Test]
        public void PowerComesFromFlowAndHead()
        {
            // 10 m³/s falling 100 m at 90 %: 8.83 MW.
            Assert.That(HydroPower.Watts(10, 100, 900), Is.EqualTo(8_829_000).Within(1));
            Assert.That(HydroPower.FlowFor(8_829_000, 100, 900), Is.EqualTo(10).Within(1e-6));
            Assert.That(HydroPower.Watts(10, 50, 900), Is.EqualTo(HydroPower.Watts(10, 100, 900) / 2).Within(1), "half the head, half the power");
            Assert.That(HydroPower.Watts(10, 0.5, 900), Is.Zero, "no head, no power");
        }

        [Test]
        public void TheTurbinesSuitTheHead()
        {
            Assert.That(HydroPower.TurbineFor(8), Is.EqualTo(TurbineKind.Kaplan));
            Assert.That(HydroPower.TurbineFor(120), Is.EqualTo(TurbineKind.Francis));
            Assert.That(HydroPower.TurbineFor(800), Is.EqualTo(TurbineKind.Pelton));
            foreach (TurbineKind k in new[] { TurbineKind.Kaplan, TurbineKind.Francis, TurbineKind.Pelton })
            {
                Assert.That(HydroPower.EfficiencyPermille(k), Is.InRange(880, 950), k.ToString());
            }

            Assert.That(HydroPower.IsHydro(Type(HydroPower.LargeTypeId)), Is.True);
            Assert.That(HydroPower.IsHydro(Type(HydroPower.SmallTypeId)), Is.True);
            Assert.That(HydroPower.IsHydro(Type(PowerStorage.PumpedTypeId)), Is.True);
            Assert.That(HydroPower.IsHydro(Type(PowerStorage.BatteryTypeId)), Is.False);
            Assert.That(HydroPower.IsHydro(Type("power.gas_ccgt")), Is.False);
        }

        [Test]
        public void TheHeadIsTheReservoirOverTheRiverBelow()
        {
            (DamWorks _, PlayWater water, Dam dam) = FullDam();
            FacilityType large = Type(HydroPower.LargeTypeId);
            HydroSite foot = HydroPower.Site(dam, LevelOf(water, dam), float.NaN, large);
            Assert.That(foot.HeadM, Is.EqualTo(9).Within(0.05));
            Assert.That(foot.DesignHeadM, Is.EqualTo(9).Within(0.05));
            Assert.That(foot.Turbine, Is.EqualTo(TurbineKind.Kaplan));
            Assert.That(HydroPower.Watts(foot.MaxFlowM3s, foot.DesignHeadM, foot.EfficiencyPermille), Is.EqualTo(large.Capacity).Within(2), "the units are sized for the rating at full head");

            // A powerhouse down the valley at the end of a penstock works across more head.
            HydroSite below = HydroPower.Site(dam, LevelOf(water, dam), 2f, large);
            Assert.That(below.HeadM, Is.EqualTo(13).Within(0.05));
            Assert.That(below.MaxFlowM3s, Is.LessThan(foot.MaxFlowM3s));

            // A low reservoir makes less power from the same water.
            HydroSite low = HydroPower.Site(dam, 10.5f, float.NaN, large);
            Assert.That(HydroPower.Watts(10, low.HeadM, low.EfficiencyPermille), Is.EqualTo(HydroPower.Watts(10, foot.HeadM, foot.EfficiencyPermille) / 2).Within(0.02).Percent);
        }

        [Test]
        public void LargeHydroGivesWhatTheReservoirLetsItHave()
        {
            (DamWorks works, PlayWater water, Dam dam) = FullDam(DamMode.Automatic);
            FacilityType large = Type(HydroPower.LargeTypeId);
            HydroSite site = HydroPower.Site(dam, LevelOf(water, dam), float.NaN, large);
            Assert.That(dam.Stage, Is.EqualTo(DamStage.Operating));

            // 243 000 m³ less the dead storage over an hour: about 64 m³/s, about 5 MW across 9 m.
            double turbineWater = HydroPower.TurbineWaterM3s(dam);
            Assert.That(turbineWater, Is.EqualTo((dam.VolumeM3 - dam.DeadVolumeM3) / 3_600).Within(1e-6));
            long watts = HydroPower.AvailableWatts(site, large);
            Assert.That(watts, Is.EqualTo(HydroPower.Watts(turbineWater, site.HeadM, site.EfficiencyPermille)).Within(1));
            Assert.That(HydroPower.ReservoirPermille(site, large), Is.EqualTo((int)(watts * 1000 / large.Capacity)));

            // Saving water halves what the turbines may have.
            dam.Rules.Mode = DamMode.Conserve;
            Assert.That(HydroPower.TurbineWaterM3s(dam), Is.EqualTo(turbineWater * dam.Rules.PowerBelowTargetPermille / 1000d).Within(1e-6));
            dam.Rules.Mode = DamMode.Automatic;

            // What it gave sets the turbines' draw: the account lets that water down the river.
            var ledger = new HydroLedger();
            ledger.Begin();
            long given = watts / 2;
            double flow = HydroPower.FlowFor(given, site.HeadM, site.EfficiencyPermille);
            ledger.SetDraw(dam, HydroLedger.TurbinePrefix + HydroLedger.KeyOf(500, 250), DamPurpose.Power, flow);
            ledger.Record(dam, site, given, 0, flow, 0, dam.DoneMs + GameCalendar.MsPerHour, GameCalendar.MsPerHour);
            ledger.End(works);
            double before = dam.VolumeM3;
            works.Step(dam.DoneMs + GameCalendar.MsPerHour, 3_600, water, d => (0d, 0d), null);
            Assert.That(dam.PowerM3s, Is.EqualTo(flow).Within(1e-6));
            Assert.That(dam.VolumeM3, Is.LessThan(before - flow * 3_600 * 0.99));
            Assert.That(ledger.Of(dam.Id).YearWh, Is.EqualTo(given).Within(1), "an hour at that output");
            Assert.That(ledger.Of(dam.Id).YearTurbineM3, Is.EqualTo(flow * 3_600).Within(1e-3));
        }

        [Test]
        public void NothingWhileTheReservoirFirstFills()
        {
            DamPlan plan = DamPlanner.Plan(new DamRequest { Xs = new[] { 200f, 800f }, Zs = new[] { 300f, 300f }, CrestLevel = 16f, Type = DamType.Embankment },
                N, N, 0f, 0f, Cell, Valley, new StandInGround());
            var water = new PlayWater(N, N, 0f, 0f, Cell, Valley);
            var works = new DamWorks();
            Dam dam = works.Add(plan, 0);
            works.Step(dam.DoneMs, 3_600, water, d => (10d, 10d), null);
            Assert.That(dam.Stage, Is.EqualTo(DamStage.Filling));
            Assert.That(HydroPower.TurbineWaterM3s(dam), Is.Zero);
            HydroSite site = HydroPower.Site(dam, LevelOf(water, dam), float.NaN, Type(PowerStorage.PumpedTypeId));
            Assert.That(HydroPower.StoredWh(site), Is.Zero);
        }

        [Test]
        public void RunOfRiverTakesWhatTheWeirLetsThrough()
        {
            (DamWorks works, PlayWater water, Dam dam) = FullDam(DamMode.Automatic);
            works.Step(dam.DoneMs + GameCalendar.MsPerHour, 3_600, water, d => (20d, 20d), null);
            FacilityType small = Type(HydroPower.SmallTypeId);
            HydroSite site = HydroPower.Site(dam, LevelOf(water, dam), float.NaN, small);
            double through = Math.Min(site.MaxFlowM3s, dam.ReleaseM3s - dam.SeepageM3s);
            Assert.That(through, Is.GreaterThan(0));
            int permille = HydroPower.RunOfRiverPermille(site, small);
            Assert.That(permille, Is.EqualTo((int)(HydroPower.Watts(through, site.HeadM, site.EfficiencyPermille) * 1000 / small.Capacity)));
            Assert.That(permille, Is.InRange(1, 1000));
        }

        [Test]
        public void TheWaterValueRisesAsTheReservoirFalls()
        {
            (DamWorks works, PlayWater water, Dam dam) = FullDam(DamMode.Automatic);
            const long import = 100_000;
            dam.Rules.SetTargets(800);
            works.Step(dam.DoneMs + GameCalendar.MsPerHour, 3_600, water, d => (0d, 0d), null);
            Assert.That(HydroPower.WaterValueCentsPerMwh(dam, import), Is.Zero, "well above its target: use it rather than release it");

            dam.Rules.SetTargets(1000);
            dam.SetDraw("drain", DamPurpose.Power, 40);
            works.Step(dam.DoneMs + 2 * GameCalendar.MsPerHour, 3_600, water, d => (0d, 0d), null);
            dam.ClearDraw("drain");
            Assert.That(dam.FullPermille, Is.LessThan(dam.TargetPermille - 100));
            Assert.That(HydroPower.WaterValueCentsPerMwh(dam, import), Is.GreaterThan(import), "far below its target: kept for the peaks the grid cannot meet");
        }

        [Test]
        public void PumpedStorageHoldsTheWaterAboveItsDam()
        {
            (DamWorks works, PlayWater water, Dam dam) = FullDam(DamMode.Manual);
            FacilityType pumped = Type(PowerStorage.PumpedTypeId);
            HydroSite site = HydroPower.Site(dam, LevelOf(water, dam), float.NaN, pumped);
            long rating = HydroPower.EnergyRatingWh(site);
            Assert.That(rating, Is.GreaterThan(0));
            Assert.That(HydroPower.StoredWh(site), Is.EqualTo(rating).Within(0.5).Percent, "full");

            // Let some out through the turbines, then pump it back up.
            dam.SetDraw("hydro:t", DamPurpose.Power, 30);
            long now = dam.DoneMs + GameCalendar.MsPerHour;
            works.Step(now, 3_600, water, d => (0d, 0d), null);
            dam.ClearDraw("hydro:t");
            double low = dam.VolumeM3;
            HydroSite lowSite = HydroPower.Site(dam, LevelOf(water, dam), float.NaN, pumped);
            Assert.That(HydroPower.StoredWh(lowSite), Is.LessThan(HydroPower.StoredWh(site)));

            long chargeW = 1_000_000;   // about 17 m³/s across this low head
            double lift = HydroPower.PumpFlowM3s(lowSite, chargeW);
            dam.SetDraw("pump:t", DamPurpose.Pumping, lift);
            works.Step(now + GameCalendar.MsPerHour, 3_600, water, d => (0d, 0d), null);
            Assert.That(dam.PumpedM3s, Is.EqualTo(lift).Within(1e-9));
            Assert.That(dam.VolumeM3, Is.EqualTo(low + lift * 3_600).Within(0.5).Percent, "pumping adds water to the account");

            // About three quarters comes back: the round trip.
            long back = HydroPower.Watts(lift, lowSite.HeadM, lowSite.EfficiencyPermille);
            Assert.That(back / (double)chargeW, Is.EqualTo(pumped.RoundTripPermille / 1000d).Within(0.01));
        }

        [Test]
        public void PlantsThatGoLoseTheirDrawsAndTheFiguresAreSaved()
        {
            (DamWorks works, PlayWater water, Dam dam) = FullDam();
            FacilityType large = Type(HydroPower.LargeTypeId);
            HydroSite site = HydroPower.Site(dam, LevelOf(water, dam), float.NaN, large);
            var ledger = new HydroLedger();
            string key = HydroLedger.TurbinePrefix + HydroLedger.KeyOf(500.4f, 250.6f);
            Assert.That(key, Is.EqualTo("hydro:500,251"));
            dam.SetDraw("town", DamPurpose.Drinking, 1);

            long year = GameCalendar.MsPerDay * 400;
            ledger.Begin();
            ledger.SetDraw(dam, key, DamPurpose.Power, 5);
            ledger.Record(dam, site, 4_000_000, 0, 5, 0, year, GameCalendar.MsPerHour);
            ledger.End(works);
            Assert.That(dam.Draw(key), Is.Not.Null);

            var buffer = new MemoryStream();
            using (var w = new BinaryWriter(buffer, System.Text.Encoding.UTF8, true)) ledger.Write(w);
            buffer.Position = 0;
            var back = new HydroLedger();
            using (var r = new BinaryReader(buffer)) back.Read(r);
            DamPower p = back.Of(dam.Id);
            Assert.That(p.OutputW, Is.EqualTo(4_000_000));
            Assert.That(p.YearWh, Is.EqualTo(4_000_000));
            Assert.That(p.Turbine, Is.EqualTo(TurbineKind.Kaplan));
            Assert.That(p.HeadM, Is.EqualTo(site.HeadM).Within(1e-9));

            // A new year starts the totals again and keeps the last.
            long next = year + GameCalendar.MsPerDay * 366;
            back.Begin();
            back.Record(dam, site, 1_000_000, 0, 1, 0, next, GameCalendar.MsPerHour);
            back.End(works);
            Assert.That(back.Of(dam.Id).YearWh, Is.EqualTo(1_000_000));
            Assert.That(back.Of(dam.Id).LastYearWh, Is.EqualTo(4_000_000));

            // The plant went: its draw is cleared, other draws stay.
            ledger.Begin();
            ledger.End(works);
            Assert.That(dam.Draw(key), Is.Null);
            Assert.That(dam.Draw("town"), Is.Not.Null);
            Assert.That(ledger.Of(dam.Id), Is.Null);
        }
    }
}
