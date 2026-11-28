using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Underground;

namespace OpenSkylines.Tests
{
    /// <summary>Flood control and dam safety (issue #401): design floods and spillways, floods routed through the reservoir, overtopping, condition and inspections, dam breaks and their wave, saving.</summary>
    public class DamSafetyTests
    {
        const int N = 101;
        const float Cell = 10f;

        sealed class Rock : IGroundModel
        {
            public DigClass DigClassAt(float x, float z, float depthBelowSurface) => DigClass.HardRock;
            public float WaterTableDepth(float x, float z) => 0f;
        }

        // The valley of DamTests: a V 0.5 m up per sample from its floor at i = 50, the floor rising 0.2 m a sample northwards (the river runs south).
        static float Valley(int i, int j) => Math.Abs(i - 50) * 0.5f + j * 0.2f;

        /// <summary>A finished, full dam across the valley at z = 300 (crest 16 m, full level 15 m), saving water (no rule releases), with its safety linked.</summary>
        static (DamWorks works, DamSafetyWorks safety, PlayWater water, Dam dam) FullDam(DamType type = DamType.Embankment, int years = 1000,
            double mean = 1, double catchment = 1e7)
        {
            DamPlan plan = DamPlanner.Plan(new DamRequest { Xs = new[] { 200f, 800f }, Zs = new[] { 300f, 300f }, CrestLevel = 16f, Type = type },
                N, N, 0f, 0f, Cell, Valley, type == DamType.Embankment ? new StandInGround() : new Rock());
            Assert.That(plan.Reason, Is.Null);
            var water = new PlayWater(N, N, 0f, 0f, Cell, Valley);
            var works = new DamWorks();
            var safety = new DamSafetyWorks();
            Dam dam = works.Add(plan, 0, startFull: true);
            dam.Rules.Mode = DamMode.Conserve;
            works.Step(dam.DoneMs, 3_600, water, d => (0d, 0d), null);
            safety.Attach(works, d => (mean, catchment));
            DamSafetyWorks.Size(dam.Safety, dam, years, mean, catchment);
            return (works, safety, water, dam);
        }

        /// <summary>Steps the dam and its safety an hour with this inflow; returns the release.</summary>
        static double Hour(DamWorks works, DamSafetyWorks safety, PlayWater water, ref long now, double inflow, double mean = 1)
        {
            now += GameCalendar.MsPerHour;
            double released = double.NaN;
            safety.Attach(works, d => (mean, 1e7));
            works.Step(now, 3_600, water, d => (inflow, mean), (d, m3s) => released = m3s);
            safety.Step(works, now, 3_600, water, Valley);
            return released;
        }

        [Test]
        public void DesignFloodsGrowWithTheirRarity()
        {
            Assert.That(DamFloodDesign.GrowthFactor(100), Is.EqualTo(2.88).Within(0.05));
            Assert.That(DamFloodDesign.GrowthFactor(1000), Is.EqualTo(3.96).Within(0.05));
            Assert.That(DamFloodDesign.GrowthFactor(10000), Is.EqualTo(5.04).Within(0.05));
            Assert.That(DamFloodDesign.IndexFloodRatio(1e8), Is.EqualTo(23.9).Within(0.2), "100 km²");
            Assert.That(DamFloodDesign.IndexFloodRatio(1e6), Is.GreaterThan(DamFloodDesign.IndexFloodRatio(1e10)), "small catchments are flashier");
            Assert.That(DamFloodDesign.ExtraCostCents(10, 1e8, 100), Is.Zero, "the base cost covers a 100-year spillway");
            Assert.That(DamFloodDesign.ExtraCostCents(10, 1e8, 10000), Is.GreaterThan(DamFloodDesign.ExtraCostCents(10, 1e8, 1000)).And.GreaterThan(0));
            Assert.That(DamFloodDesign.DefaultReturnYears(DamType.Embankment, true), Is.EqualTo(10000));
            Assert.That(DamFloodDesign.DefaultReturnYears(DamType.Gravity, true), Is.EqualTo(1000));
        }

        [Test]
        public void TheSpillwayIsSizedForItsDesignFlood()
        {
            (_, _, _, Dam dam) = FullDam(years: 1000, mean: 1, catchment: 1e7);
            DamSafety s = dam.Safety;
            Assert.That(s, Is.Not.Null);
            Assert.That(s.ReturnYears, Is.EqualTo(1000));
            Assert.That(s.DesignPeakM3s, Is.EqualTo(1 * DamFloodDesign.IndexFloodRatio(1e7) * DamFloodDesign.GrowthFactor(1000)).Within(1e-9));
            Assert.That(s.SpillwayAt(s.DesignHeadM), Is.EqualTo(s.SpillwayM3s).Within(1e-9));
            Assert.That(s.DesignHeadM, Is.LessThan(dam.CrestLevel - dam.FullLevel), "a third of the freeboard is left at the design flood");
            Assert.That(s.OutletM3s, Is.GreaterThan(0));
            Assert.That(s.Unlimited, Is.False);
        }

        [Test]
        public void AFloodIsAttenuatedThroughTheReservoir()
        {
            (DamWorks works, DamSafetyWorks safety, PlayWater water, Dam dam) = FullDam(years: 1000);
            long now = dam.DoneMs;
            double[] flood = { 1, 1, 50, 120, 50, 1, 1, 1, 1, 1, 1, 1 };
            double peakIn = 0, peakOut = 0, afterOut = 0;
            bool stood = false;
            for (int h = 0; h < flood.Length; h++)
            {
                double released = Hour(works, safety, water, ref now, flood[h]);
                peakIn = Math.Max(peakIn, flood[h]);
                peakOut = Math.Max(peakOut, released);
                if (h == 5) afterOut = released;
                stood |= dam.Safety.HeadM > 0.01;
                Assert.That(dam.Safety.OvertopM, Is.Zero, "a flood under the design flood stays below the crest");
            }

            Assert.That(stood, Is.True, "the flood stood above the full level for a while");
            Assert.That(peakOut, Is.LessThan(peakIn), "the peak below is lower than the peak above");
            Assert.That(afterOut, Is.GreaterThan(flood[5]), "what was held back goes on after the peak");
            Assert.That(dam.Safety.HeadM, Is.LessThan(0.05), "back to about full once the flood has passed (a little water stands over the sill to pass the river)");
            Assert.That(dam.Safety.PeakInM3s, Is.EqualTo(peakIn).Within(1e-9));
        }

        [Test]
        public void AFloodLargerThanTheSpillwayOvertopsAndWashesAnEmbankmentAway()
        {
            (DamWorks works, DamSafetyWorks safety, PlayWater water, Dam dam) = FullDam(years: 100, mean: 0.05, catchment: 1e7);
            long now = dam.DoneMs;
            int id = dam.Id, hours = 0;
            for (; hours < 48 && works.Dams.Count > 0; hours++) Hour(works, safety, water, ref now, 400);

            Assert.That(works.Dams.Count, Is.Zero, "the embankment washed away");
            Assert.That(hours, Is.GreaterThan(1), "it took some hours of water over the crest");
            Assert.That(safety.Waves.Count, Is.EqualTo(1));
            DamBreakWave wave = safety.Waves[0];
            Assert.That(wave.DamId, Is.EqualTo(id));
            Assert.That(wave.Cause, Is.EqualTo(DamFailureCause.Overtopping));
            Assert.That(wave.Stations.Count, Is.GreaterThan(0));
            Assert.That(water.Bodies.Any(b => b.Kind == WaterBodyKind.Reservoir), Is.False, "the reservoir went with it");
            List<DamSafetyEvent> events = safety.TakeEvents();
            Assert.That(events.Any(e => e.Kind == DamSafetyEventKind.Overtopping), Is.True);
            Assert.That(events.Any(e => e.Kind == DamSafetyEventKind.Broke && e.Wave == wave), Is.True);
        }

        [Test]
        public void AConcreteDamUsuallySurvivesOvertopping()
        {
            (DamWorks works, DamSafetyWorks safety, PlayWater water, Dam dam) = FullDam(DamType.Gravity, years: 100, mean: 0.05, catchment: 1e7);
            long now = dam.DoneMs;
            bool overtopped = false;
            for (int h = 0; h < 6; h++)
            {
                Hour(works, safety, water, ref now, 300);
                overtopped |= dam.Safety.OvertopM > 0;
            }

            Assert.That(overtopped, Is.True);
            Assert.That(works.Dams.Count, Is.EqualTo(1), "concrete held");
            Assert.That(dam.Safety.ErosionPermille, Is.Zero);
            Assert.That(dam.Safety.OvertopHours, Is.GreaterThan(0));
        }

        [Test]
        public void TheWallAgesAndInspectionsRepairIt()
        {
            (DamWorks kept, DamSafetyWorks keptSafety, PlayWater keptWater, Dam keptDam) = FullDam();
            (DamWorks left, DamSafetyWorks leftSafety, PlayWater leftWater, Dam leftDam) = FullDam();
            leftDam.Safety.Inspections = false;
            long now = keptDam.DoneMs;
            for (int month = 0; month < 12 * 25; month++)
            {
                now += 30 * GameCalendar.MsPerDay;
                foreach ((DamWorks w, DamSafetyWorks s, PlayWater water) in new[] { (kept, keptSafety, keptWater), (left, leftSafety, leftWater) })
                {
                    s.Attach(w, d => (1d, 1e7));
                    w.Step(now, 30 * 86_400d, water, d => (0d, 1d), null);
                    s.Step(w, now, 30 * 86_400d, water, Valley);
                }
            }

            Assert.That(kept.Dams.Count, Is.EqualTo(1));
            Assert.That(left.Dams.Count, Is.EqualTo(1));
            Assert.That(keptDam.Safety.InspectedDay, Is.GreaterThan(keptDam.Safety.BuiltDay));
            Assert.That(keptDam.Safety.ConditionPermille, Is.GreaterThan(leftDam.Safety.ConditionPermille));
            Assert.That(leftDam.Safety.ConditionPermille, Is.LessThan(900), "25 years without inspections");
            Assert.That(keptSafety.TakeCosts(), Is.GreaterThan(leftSafety.TakeCosts()), "inspections and repairs cost money");
            Assert.That(keptSafety.TakeCosts(), Is.Zero, "taken once");
            Assert.That(DamSafetyWorks.ConditionFactor(leftDam.Safety.Condition), Is.GreaterThan(DamSafetyWorks.ConditionFactor(keptDam.Safety.Condition)),
                "a neglected dam is likelier to break");
        }

        [Test]
        public void ABreakSendsAFloodWaveDownTheValley()
        {
            (DamWorks works, DamSafetyWorks safety, PlayWater water, Dam dam) = FullDam();
            double held = dam.VolumeM3;
            DamBreakWave preview = DamSafetyWorks.Preview(dam, water, Valley);
            Assert.That(preview.Stations.Count, Is.GreaterThan(0), "the map of what a break would flood");

            long now = dam.DoneMs + GameCalendar.MsPerHour;
            DamBreakWave wave = safety.Break(works, dam, DamFailureCause.Triggered, now, water, Valley);
            Assert.That(wave, Is.Not.Null);
            Assert.That(works.Dams.Count, Is.Zero);
            Assert.That(wave.VolumeM3, Is.EqualTo(held).Within(1e-6));
            Assert.That(wave.Stations.Select(s => s.Z).All(z => z < 300f), Is.True, "down the valley, away from the reservoir");
            Assert.That(wave.Stations[0].DepthM, Is.GreaterThan(wave.Stations[wave.Stations.Count - 1].DepthM - 1e-6f));

            // The breach lets the whole volume out.
            double outM3 = 0;
            for (long t = 0; t < (long)(wave.DurationS * 1000) + 60_000; t += 10_000) outM3 += wave.OutflowM3s(now + t) * 10;
            Assert.That(outM3, Is.EqualTo(held).Within(2).Percent);

            // The wave reaches the first station, flooding it, then goes down and away.
            bool flooded = false, surged = false;
            double surgeAfter = 0;
            for (int m = 1; m <= 24 * 6 && safety.Waves.Count > 0; m++)
            {
                now += 10 * GameCalendar.MsPerMinute;
                safety.Step(works, now, 600, water, Valley, null, (w, m3s) => { if (m3s > 0) surged = true; surgeAfter = m3s; });
                DamBreakStation first = wave.Stations[0];
                float surface = DamSafetyWorks.WaveSurfaceAt(water, first.I, first.J);
                if (!float.IsNaN(surface) && surface > first.Ground + 0.1f) flooded = true;
            }

            Assert.That(flooded, Is.True);
            Assert.That(surged, Is.True, "the breach's outflow goes down the river");
            Assert.That(safety.Waves.Count, Is.Zero, "the wave has passed");
            Assert.That(double.IsNaN(surgeAfter), Is.True, "the river is told the surge is over");
            Assert.That(water.Bodies.Any(b => b.Kind == WaterBodyKind.Flood), Is.False, "the flood water has gone");
        }

        [Test]
        public void EarthquakesBreakOnlyWhatShakesHarderThanItWasBuiltFor()
        {
            (_, _, _, Dam dam) = FullDam();
            Assert.That(DamSafetyWorks.EarthquakeChance(dam, 0.01, 1000), Is.Zero);
            Assert.That(DamSafetyWorks.EarthquakeChance(dam, 0.3, 1000), Is.GreaterThan(0));
            Assert.That(DamSafetyWorks.EarthquakeChance(dam, 0.3, 300), Is.GreaterThan(DamSafetyWorks.EarthquakeChance(dam, 0.3, 1000)));
        }

        [Test]
        public void ALandslideIntoTheReservoirOvertopsAndCanBreakTheDam()
        {
            // Issue #584: a slide's wave at the wall, by the earth's volume over the lake.
            Assert.That(DamSafetyWorks.SlideWaveM(2.7e8, 2.5e6), Is.EqualTo(216).Within(1), "Vajont-sized");
            Assert.That(DamSafetyWorks.SlideWaveM(1e12, 1e4), Is.EqualTo(DamSafetyWorks.MaxSlideWaveM));
            Assert.That(DamSafetyWorks.SlideWaveM(-5, 1e6), Is.Zero);

            // A small slide stays under the freeboard: nothing happens.
            (DamWorks works, DamSafetyWorks safety, PlayWater water, Dam dam) = FullDam();
            WaterBody body = water.Get(dam.BodyId);
            Assert.That(body, Is.Not.Null);
            double freeboard = dam.CrestLevel - body.Level;
            Assert.That(freeboard, Is.GreaterThan(0));
            double small = freeboard * 0.25 * body.Area;   // a wave of half the freeboard
            Assert.That(safety.Slide(works, dam, small, dam.DoneMs, water, Valley), Is.Null);
            Assert.That(works.Dams.Count, Is.EqualTo(1));
            Assert.That(safety.TakeEvents(), Is.Empty);

            // A large one washes the embankment away.
            double large = (freeboard + 3) * 0.5 * body.Area;   // 3 m over the crest
            DamBreakWave wave = safety.Slide(works, dam, large, dam.DoneMs + 1, water, Valley);
            Assert.That(wave, Is.Not.Null);
            Assert.That(wave.Cause, Is.EqualTo(DamFailureCause.Landslide));
            Assert.That(works.Dams.Count, Is.Zero);

            // Concrete overtopped by a few metres for minutes holds (Vajont's arch did), and says so.
            (DamWorks cw, DamSafetyWorks cs, PlayWater cwater, Dam arch) = FullDam(DamType.Gravity);
            WaterBody cb = cwater.Get(arch.BodyId);
            double over = (arch.CrestLevel - cb.Level + 1) * 0.5 * cb.Area;
            Assert.That(cs.Slide(cw, arch, over, arch.DoneMs, cwater, Valley), Is.Null);
            Assert.That(cw.Dams.Count, Is.EqualTo(1));
            List<DamSafetyEvent> events = cs.TakeEvents();
            Assert.That(events.Count, Is.EqualTo(1));
            Assert.That(events[0].Kind, Is.EqualTo(DamSafetyEventKind.SlideWave));
            Assert.That(events[0].WaveM, Is.EqualTo(1f).Within(0.01f));
        }

        [Test]
        public void TheEarthThatSlidTakesRoomFromTheReservoir()
        {
            // Issue #584: debris laid in the lake raises its bed; the level-volume table is worked out again from the ground.
            var raised = new float[N, N];
            float Ground(int i, int j) => Valley(i, j) + raised[i, j];
            DamPlan plan = DamPlanner.Plan(new DamRequest { Xs = new[] { 200f, 800f }, Zs = new[] { 300f, 300f }, CrestLevel = 16f, Type = DamType.Gravity },
                N, N, 0f, 0f, Cell, Ground, new Rock());
            Assert.That(plan.Reason, Is.Null);
            var water = new PlayWater(N, N, 0f, 0f, Cell, Ground);
            var works = new DamWorks();
            Dam dam = works.Add(plan, 0, startFull: true);
            dam.Rules.Mode = DamMode.Conserve;
            long now = dam.DoneMs;
            works.Step(now, 3_600, water, d => (0d, 0d), null);
            double room = dam.FullVolumeM3;
            double area = water.Get(dam.BodyId).Area;
            Assert.That(room, Is.GreaterThan(0));

            // Five metres of earth over a patch of the lake's floor, near the wall.
            for (int i = 45; i <= 55; i++)
            {
                for (int j = 32; j <= 40; j++) raised[i, j] = 5f;
            }

            water.GroundChanged(440f, 320f, 560f, 400f);
            works.Step(now + GameCalendar.MsPerHour, 3_600, water, d => (0d, 0d), null);
            Assert.That(dam.FullVolumeM3, Is.LessThan(room - 1000), "less room behind the wall");
            Assert.That(dam.VolumeM3, Is.LessThanOrEqualTo(dam.FullVolumeM3 + 1e-6), "what no longer fits spills");
            Assert.That(water.Get(dam.BodyId).Area, Is.LessThanOrEqualTo(area), "the earth stands out of the lake or under it, never adds to it");
        }

        [Test]
        public void TheBuilderChoosesTheDesignFloodAndGates()
        {
            // Issue #584: the defaults reproduce the spillway every dam had; a rarer flood and gates cost more.
            DamPlan Priced(DamType type, int years, bool gated, bool large = false)
            {
                var p = new DamPlan { Type = type, Large = large, MeanInflowM3s = 10, DesignReturnYears = years, Gated = gated, CostCents = 1_000 };
                DamFloodDesign.Price(p, 1e8);
                return p;
            }

            DamPlan old = Priced(DamType.Gravity, 0, false);
            Assert.That(old.SpillwayYears, Is.EqualTo(DamFloodDesign.DefaultReturnYears(DamType.Gravity, false)));
            Assert.That(old.CostCents - 1_000, Is.EqualTo(DamFloodDesign.ExtraCostCents(10, 1e8, old.SpillwayYears)), "as before the choice");
            Assert.That(old.DesignPeakM3s, Is.EqualTo(DamFloodDesign.PeakM3s(10, 1e8, old.SpillwayYears)).Within(1e-9));
            Assert.That(Priced(DamType.Gravity, 777, false).SpillwayYears, Is.EqualTo(old.SpillwayYears), "not a rarity offered: the default");
            Assert.That(Priced(DamType.Gravity, 10000, false).CostCents, Is.GreaterThan(old.CostCents));
            Assert.That(Priced(DamType.Gravity, 100, false).SpillwayExtraCents, Is.Zero, "the base cost covers a 100-year spillway");
            DamPlan gated = Priced(DamType.Gravity, 0, true);
            Assert.That(gated.SpillwayExtraCents - old.SpillwayExtraCents, Is.EqualTo(DamFloodDesign.GateCostCents(10, 1e8, old.SpillwayYears)));
            Assert.That(Priced(DamType.Weir, 0, true).SpillwayExtraCents, Is.EqualTo(Priced(DamType.Weir, 0, false).SpillwayExtraCents), "no gates on a weir");
            Assert.That(DamFloodDesign.Describe(gated), Does.Contain("1"), "the preview names the flood");
        }

        [Test]
        public void GatesPassAFloodLowerAndOpenAheadOfIt()
        {
            (DamWorks freeWorks, DamSafetyWorks freeSafety, PlayWater freeWater, Dam free) = FullDam(DamType.Gravity, years: 100, mean: 1);
            (DamWorks gatedWorks, DamSafetyWorks gatedSafety, PlayWater gatedWater, Dam gated) = FullDam(DamType.Gravity, years: 100, mean: 1);
            DamSafetyWorks.Configure(gated.Safety, gated, 100, true, DamGateMode.RuleCurve, 1, 1e7);
            Assert.That(gated.Safety.Gated, Is.True);
            long a = free.DoneMs, b = gated.DoneMs;
            double freeHead = 0, gatedHead = 0;
            for (int h = 0; h < 3; h++)
            {
                Hour(freeWorks, freeSafety, freeWater, ref a, 2);
                Hour(gatedWorks, gatedSafety, gatedWater, ref b, 2);
                freeHead = Math.Max(freeHead, free.Safety.HeadM);
                gatedHead = Math.Max(gatedHead, gated.Safety.HeadM);
            }

            Assert.That(freeHead, Is.GreaterThan(0), "a free crest needs water over it to pass the flood");
            Assert.That(gatedHead, Is.LessThan(freeHead), "open gates pass it with the water lower");

            // Worked ahead of a flood: as the river rises to three times its mean, the gates let the reservoir down.
            (DamWorks works, DamSafetyWorks safety, PlayWater water, Dam dam) = FullDam(DamType.Gravity, years: 1000, mean: 1);
            DamSafetyWorks.Configure(dam.Safety, dam, 1000, true, DamGateMode.AheadOfFlood, 1, 1e7);
            long now = dam.DoneMs;
            Hour(works, safety, water, ref now, 1);
            Assert.That(dam.Safety.AheadM3s, Is.Zero, "no flood, nothing let down");
            double full = dam.FullVolumeM3;
            safety.TakeEvents();
            Hour(works, safety, water, ref now, 4);
            Assert.That(dam.Safety.AheadM3s, Is.GreaterThan(0));
            Assert.That(dam.VolumeM3, Is.LessThan(full - 1), "let down below full to make room");
            Assert.That(dam.VolumeM3, Is.GreaterThanOrEqualTo(full * (1000 - DamFloodDesign.FloodAheadPermille) / 1000d - 1), "never further than the flood space");
            Hour(works, safety, water, ref now, 4);
            List<DamSafetyEvent> events = safety.TakeEvents();
            Assert.That(events.Count(e => e.Kind == DamSafetyEventKind.GatesOpened), Is.EqualTo(1), "the release is said once a flood");

            // Saved with the dam's safety.
            var back = new DamSafetyWorks();
            using (var r = new BinaryReader(new MemoryStream(Bytes(safety)))) back.Read(r);
            Assert.That(back.Of(dam.Id).Gated, Is.True);
            Assert.That(back.Of(dam.Id).GateMode, Is.EqualTo(DamGateMode.AheadOfFlood));
            Assert.That(Bytes(back), Is.EqualTo(Bytes(safety)));
        }

        static byte[] Bytes(DamSafetyWorks safety)
        {
            var stream = new MemoryStream();
            using (var w = new BinaryWriter(stream)) safety.Write(w);
            return stream.ToArray();
        }

        [Test]
        public void SafetyIsDeterministicAndSaved()
        {
            byte[] Run()
            {
                (DamWorks works, DamSafetyWorks safety, PlayWater water, Dam dam) = FullDam(years: 100, mean: 0.05, catchment: 1e7);
                long now = dam.DoneMs;
                for (int h = 0; h < 10 && works.Dams.Count > 0; h++) Hour(works, safety, water, ref now, 400);
                for (int h = 0; h < 3; h++) Hour(works, safety, water, ref now, 1);
                return Bytes(safety);
            }

            byte[] a = Run();
            Assert.That(Run(), Is.EqualTo(a), "the same game runs the same way");

            var back = new DamSafetyWorks();
            using (var r = new BinaryReader(new MemoryStream(a))) back.Read(r);
            Assert.That(Bytes(back), Is.EqualTo(a));

            (DamWorks works2, DamSafetyWorks safety2, _, Dam dam2) = FullDam();
            dam2.Safety.Inspections = false;
            dam2.Safety.WarningPlan = false;
            var again = new DamSafetyWorks();
            using (var r = new BinaryReader(new MemoryStream(Bytes(safety2)))) again.Read(r);
            again.Attach(works2, null);
            Assert.That(dam2.Safety, Is.SameAs(again.Of(dam2.Id)), "the dam links up with what was read");
            Assert.That(dam2.Safety.Inspections, Is.False);
            Assert.That(dam2.Safety.WarningPlan, Is.False);
            Assert.That(dam2.Safety.SpillwayM3s, Is.EqualTo(safety2.Of(dam2.Id).SpillwayM3s));
        }

        [Test]
        public void ReadoutDescribesTheSpillwayAndCondition()
        {
            (_, _, PlayWater water, Dam dam) = FullDam();
            string text = DamSafetyReadout.Describe(dam, dam.Safety, DamSafetyWorks.Preview(dam, water, Valley));
            Assert.That(text, Does.Contain("1 in"));
            Assert.That(text, Does.Contain("Condition"));
        }
    }
}
