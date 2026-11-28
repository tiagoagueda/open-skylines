using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Underground;

namespace OpenSkylines.Tests
{
    /// <summary>Dams (issue #394): the wall and reservoir worked out from the ground, the types a site allows, building and filling, saving; the water account and operating rules (#395).</summary>
    public class DamTests
    {
        const int N = 101;
        const float Cell = 10f;

        sealed class Rock : IGroundModel
        {
            readonly DigClass m_Class;
            public Rock(DigClass c) => m_Class = c;
            public DigClass DigClassAt(float x, float z, float depthBelowSurface) => m_Class;
            public float WaterTableDepth(float x, float z) => 0f;
        }

        // A V-shaped valley 0.5 m up per sample from its floor at i = 50; the floor rises 0.2 m a sample northwards (the river runs south).
        static float Valley(int i, int j) => Math.Abs(i - 50) * 0.5f + j * 0.2f;

        static DamPlan Plan(Func<int, int, float> ground, float x0, float x1, float z, float crest, IGroundModel geology = null, DamType? type = null, int year = int.MaxValue) =>
            DamPlanner.Plan(new DamRequest { Xs = new[] { x0, x1 }, Zs = new[] { z, z }, CrestLevel = crest, Type = type, Year = year },
                N, N, 0f, 0f, Cell, ground, geology ?? new StandInGround());

        [Test]
        public void AWallAcrossAValleyHoldsAReservoirUpstream()
        {
            // Bed 6 m at j = 30; crest 16 m; full level 1 m below.
            DamPlan plan = Plan(Valley, 200f, 800f, 300f, 16f, type: DamType.Embankment);

            Assert.That(plan.Reason, Is.Null);
            Assert.That(plan.BedLevel, Is.EqualTo(6f).Within(0.01f));
            Assert.That(plan.HeightM, Is.EqualTo(10f).Within(0.01f));
            Assert.That(plan.FullLevel, Is.EqualTo(15f).Within(0.01f));
            Assert.That(plan.UpZ, Is.GreaterThan(0.9f), "upstream is where the valley floor rises");
            Assert.That(plan.Drowns(50, 50), Is.True);
            Assert.That(plan.Drowns(50, 20), Is.False, "nothing below the wall");
            Assert.That(plan.Drowns(50, 80), Is.False, "the floor stands above the full level 75 samples up");
            Assert.That(plan.ReachUpstreamM, Is.EqualTo(450f).Within(20f));
            Assert.That(plan.ReachesEdge, Is.False);

            // Triangular sections 20 D wide at depth D = 15 - 0.2 j, from the wall to j = 75: 243 000 m³.
            Assert.That(plan.StoredM3, Is.EqualTo(243_000d).Within(15).Percent);
            Assert.That(plan.AreaM2, Is.GreaterThan(0d));
            Assert.That(plan.WallM3, Is.GreaterThan(0d));
            Assert.That(plan.CostCents, Is.GreaterThan(DamDesign.FixedWorksCents(DamType.Embankment)));
            Assert.That(plan.BuildDays, Is.GreaterThan(plan.DiversionDays + plan.FoundationDays));
            Assert.That(plan.Large, Is.False, "10 m high, holding under 3 million m³");
            Assert.That(plan.Preview.CellsOf(plan.PreviewBody).Count(), Is.EqualTo(plan.Preview.Get(plan.PreviewBody).FullCells));
        }

        [Test]
        public void TheEndsAreCarriedOnToGroundAboveTheCrest()
        {
            // Drawn from i = 40 to 60; the sides reach 16 m at |i - 50| = 20.
            DamPlan plan = Plan(Valley, 400f, 600f, 300f, 16f);
            Assert.That(plan.Reason, Is.Null);
            Assert.That(plan.Xs[0], Is.EqualTo(300f).Within(Cell));
            Assert.That(plan.Xs[1], Is.EqualTo(700f).Within(Cell));
            Assert.That(plan.LengthM, Is.EqualTo(400f).Within(2 * Cell));
        }

        [Test]
        public void TheRiverFlowSaysWhichSideIsUpstream()
        {
            DamPlan plan = DamPlanner.Plan(new DamRequest { Xs = new[] { 200f, 800f }, Zs = new[] { 300f, 300f }, CrestLevel = 16f, FlowX = 0f, FlowZ = -1f },
                N, N, 0f, 0f, Cell, Valley, new StandInGround());
            Assert.That(plan.UpZ, Is.GreaterThan(0.9f), "against the flow");
        }

        [Test]
        public void ImpossibleWallsAreRefused()
        {
            Assert.That(Plan(Valley, 200f, 800f, 300f, 6.5f).Reason, Is.Not.Null, "crest hardly above the bed");
            Assert.That(Plan(Valley, 495f, 505f, 300f, 16f).Reason, Is.Not.Null, "too short");

            // A flat plain: no bank to reach.
            DamPlan flat = Plan((i, j) => j * 0.01f, 200f, 800f, 300f, 10f);
            Assert.That(flat.Reason, Is.Not.Null);
        }

        [Test]
        public void TheGeologyAndTheValleyDecideTheTypes()
        {
            // The stand-in ground: soil to 8 m, soft rock to 25 m, hard rock below.
            DamPlan plan = Plan(Valley, 200f, 800f, 300f, 16f);
            Assert.That(plan.Allows(DamType.Embankment), Is.True);
            Assert.That(plan.Allows(DamType.Gravity), Is.True, "rock 8 m down");
            Assert.That(plan.Allows(DamType.Arch), Is.False, "no hard rock near the surface, and a wide valley");
            Assert.That(plan.Allows(DamType.Weir), Is.False, "10 m is too high for a weir");
            Assert.That(plan.Suggested, Is.EqualTo(plan.CostOf(DamType.Embankment) <= plan.CostOf(DamType.Gravity) ? DamType.Embankment : DamType.Gravity));
            Assert.That(plan.Type, Is.EqualTo(plan.Suggested), "no type asked for: the cheapest that fits");

            // Deep soil: no concrete.
            DamPlan soil = Plan(Valley, 200f, 800f, 300f, 16f, new Rock(DigClass.Soil));
            Assert.That(soil.Allows(DamType.Gravity), Is.False);
            Assert.That(Plan(Valley, 200f, 800f, 300f, 16f, new Rock(DigClass.Soil), DamType.Gravity).Reason, Is.Not.Null, "asked for a type the site refuses");

            // A narrow gorge in hard rock takes an arch, but not before the 1930s.
            float Gorge(int i, int j) => Math.Abs(i - 50) * 6f + j * 0.2f;
            DamPlan gorge = Plan(Gorge, 460f, 540f, 300f, 30f, new Rock(DigClass.HardRock));
            Assert.That(gorge.Allows(DamType.Arch), Is.True, gorge.WhyNot(DamType.Arch));
            Assert.That(gorge.Allows(DamType.Gravity), Is.True);
            Assert.That(Plan(Gorge, 460f, 540f, 300f, 30f, new Rock(DigClass.HardRock), year: 1900).Allows(DamType.Arch), Is.False);
            Assert.That(gorge.HeightM, Is.EqualTo(24f).Within(0.01f));
            Assert.That(gorge.Large, Is.True, "24 m high");

            // A low wall can be a weir, whose full level is its crest.
            DamPlan weir = Plan(Valley, 200f, 800f, 300f, 10f, type: DamType.Weir);
            Assert.That(weir.Reason, Is.Null);
            Assert.That(weir.FullLevel, Is.EqualTo(10f));
        }

        [Test]
        public void ADamIsBuiltInStagesThenFillsFromTheRiver()
        {
            DamPlan plan = Plan(Valley, 200f, 800f, 300f, 16f, type: DamType.Embankment);
            var water = new PlayWater(N, N, 0f, 0f, Cell, Valley);
            var works = new DamWorks();
            Dam dam = works.Add(plan, 0);
            dam.Rules.SetTargets(1000);   // working level: full (#395's rule curve would start working earlier)
            double released = -1;
            (double, double) River(Dam d) => (10d, 10d);
            void Release(Dam d, double m3s) => released = m3s;

            long day = GameCalendar.MsPerDay;
            works.Step(day, 86_400, water, River, Release);
            Assert.That(dam.Stage, Is.EqualTo(DamStage.Diverting));
            Assert.That(water.Count, Is.Zero, "no reservoir while building");
            Assert.That(double.IsNaN(released), Is.True, "the river runs free round the site");

            works.Step((dam.DiversionDays + dam.FoundationDays + 1) * day, 86_400, water, River, Release);
            Assert.That(dam.Stage, Is.EqualTo(DamStage.Rising));
            Assert.That(dam.WallShare((dam.DiversionDays + dam.FoundationDays + 1) * day), Is.GreaterThan(0f).And.LessThan(1f));

            long now = dam.DoneMs;
            works.Step(now, 3_600, water, River, Release);
            Assert.That(dam.Stage, Is.EqualTo(DamStage.Filling));
            Assert.That(dam.BodyId, Is.Not.Zero);
            WaterBody body = water.Get(dam.BodyId);
            Assert.That(body.Kind, Is.EqualTo(WaterBodyKind.Reservoir));
            Assert.That(dam.VolumeM3, Is.EqualTo(9d * 3_600).Within(1e-6), "inflow less the minimum flow kept below");
            Assert.That(released, Is.EqualTo(1d).Within(1e-9));
            Assert.That(body.Volume, Is.EqualTo(dam.VolumeM3).Within(0.1).Percent);

            // 243 000 m³ at 9 m³/s: under 8 hours.
            for (int h = 0; h < 12; h++)
            {
                now += GameCalendar.MsPerHour;
                works.Step(now, 3_600, water, River, Release);
            }

            Assert.That(dam.Stage, Is.EqualTo(DamStage.Operating));
            Assert.That(body.Level, Is.EqualTo(dam.FullLevel));
            Assert.That(released, Is.EqualTo(10d).Within(1e-6), "full: all that comes in goes over the spillway");
        }

        [Test]
        public void ARemovedDamEmptiesItsReservoirFirst()
        {
            DamPlan plan = Plan(Valley, 200f, 800f, 300f, 16f, type: DamType.Embankment);
            var water = new PlayWater(N, N, 0f, 0f, Cell, Valley);
            var works = new DamWorks();
            Dam dam = works.Add(plan, 0);
            (double, double) River(Dam d) => (10d, 10d);
            long now = dam.DoneMs;
            for (int h = 0; h < 12; h++, now += GameCalendar.MsPerHour)
            {
                works.Step(now, 3_600, water, River, null);
            }

            Assert.That(works.Remove(dam.Id, water), Is.True);
            Assert.That(dam.Stage, Is.EqualTo(DamStage.Emptying));
            int gone = 0;
            for (int h = 0; h < 24 && works.Dams.Count > 0; h++, now += GameCalendar.MsPerHour)
            {
                works.Step(now, 3_600, water, River, null, d => gone++);
            }

            Assert.That(works.Dams.Count, Is.Zero);
            Assert.That(gone, Is.EqualTo(1));
            Assert.That(water.Count, Is.Zero, "the reservoir went with it");

            // One still being built goes at once.
            Dam other = works.Add(plan, now);
            Assert.That(works.Remove(other.Id, water), Is.True);
            Assert.That(works.Dams.Count, Is.Zero);
        }

        [Test]
        public void DamsAreSavedAndReadBack()
        {
            DamPlan plan = Plan(Valley, 200f, 800f, 300f, 16f, type: DamType.Embankment);
            var water = new PlayWater(N, N, 0f, 0f, Cell, Valley);
            var works = new DamWorks();
            Dam dam = works.Add(plan, 0);
            works.Step(dam.DoneMs, 3_600, water, d => (10d, 10d), null);

            var stream = new MemoryStream();
            using (var w = new BinaryWriter(stream, System.Text.Encoding.UTF8, true)) works.Write(w);
            stream.Position = 0;
            var back = new DamWorks();
            using (var r = new BinaryReader(stream)) back.Read(r);

            Dam b = back.Get(dam.Id);
            Assert.That(b, Is.Not.Null);
            Assert.That(b.Type, Is.EqualTo(dam.Type));
            Assert.That(b.Stage, Is.EqualTo(DamStage.Filling));
            Assert.That(b.CrestLevel, Is.EqualTo(dam.CrestLevel));
            Assert.That(b.Wall, Is.EqualTo(dam.Wall));
            Assert.That(b.BodyId, Is.EqualTo(dam.BodyId));
            Assert.That(b.VolumeM3, Is.EqualTo(dam.VolumeM3));
            Assert.That(b.CostCents, Is.EqualTo(dam.CostCents));
            Assert.That(back.Add(plan, 0).Id, Is.EqualTo(dam.Id + 1), "ids are never reused");
        }

        // ------------------------------------------------------------------ the water account (#395)

        /// <summary>A finished dam with its reservoir full (the scenario editor's way), stepped once with no flow so its body exists.</summary>
        static (DamWorks works, PlayWater water, Dam dam) FullDam(DamMode mode = DamMode.Conserve)
        {
            DamPlan plan = Plan(Valley, 200f, 800f, 300f, 16f, type: DamType.Embankment);
            var water = new PlayWater(N, N, 0f, 0f, Cell, Valley);
            var works = new DamWorks();
            Dam dam = works.Add(plan, 0, startFull: true);
            dam.Rules.Mode = mode;
            works.Step(dam.DoneMs, 3_600, water, d => (0d, 0d), null);
            return (works, water, dam);
        }

        [Test]
        public void EvaporationDependsOnTheWeather()
        {
            var summer = new DamWeather(0, 25, 0.4, 3);
            var winter = new DamWeather(0, 8, 0.85, 4);
            Assert.That(summer.EvaporationMmPerDay, Is.EqualTo(7).Within(1));
            Assert.That(winter.EvaporationMmPerDay, Is.EqualTo(1.2).Within(0.5));
            Assert.That(DamWeather.None.EvaporationMmPerDay, Is.Zero);
        }

        [Test]
        public void RainFallsOnAndWaterEvaporatesFromTheSurface()
        {
            (DamWorks works, PlayWater water, Dam dam) = FullDam();
            Assert.That(dam.Stage, Is.EqualTo(DamStage.Operating));
            double area = water.Get(dam.BodyId).Area;
            double before = dam.VolumeM3;
            long now = dam.DoneMs + GameCalendar.MsPerDay;
            works.Step(now, 86_400, water, d => (0d, 0d), null, null, new DamWeather(0, 25, 0.4, 3), null);
            Assert.That(dam.EvaporationM3s * 86_400, Is.EqualTo(area * new DamWeather(0, 25, 0.4, 3).EvaporationMmPerDay / 1000).Within(0.1).Percent);
            Assert.That(dam.SeepageM3s, Is.GreaterThan(0d));
            Assert.That(before - dam.VolumeM3, Is.EqualTo((dam.EvaporationM3s + dam.SeepageM3s) * 86_400).Within(1e-6).Percent, "no other way out with no river");
            Assert.That(dam.ReleaseM3s, Is.EqualTo(dam.SeepageM3s).Within(1e-12), "seepage goes on down the river");

            // A downpour on the nearly full reservoir: it goes over the spillway.
            works.Step(now + GameCalendar.MsPerHour, 3_600, water, d => (0d, 0d), null, null, new DamWeather(50, 10, 1, 0), null);
            Assert.That(dam.RainM3s, Is.GreaterThan(0d));
            Assert.That(dam.SpillM3s, Is.GreaterThan(0d));
            Assert.That(dam.FullPermille, Is.EqualTo(1000));
        }

        [Test]
        public void AutomaticDamsFollowTheRuleCurveAndConservingDamsKeepTheirWater()
        {
            (DamWorks works, PlayWater water, Dam dam) = FullDam(DamMode.Automatic);
            dam.Rules.SetTargets(500);
            long now = dam.DoneMs;
            for (int day = 0; day < 30; day++)
            {
                now += GameCalendar.MsPerDay;
                works.Step(now, 86_400, water, d => (10d, 10d), null);
                Assert.That(dam.FullPermille, Is.GreaterThanOrEqualTo(499), "never released below the target");
            }

            Assert.That(dam.FullPermille, Is.EqualTo(500).Within(5));
            Assert.That(dam.TargetPermille, Is.EqualTo(500));

            // Held at the target, what comes in goes out.
            works.Step(now + GameCalendar.MsPerDay, 86_400, water, d => (10d, 10d), null);
            Assert.That(dam.ReleaseM3s, Is.EqualTo(10d).Within(0.5));

            // Saving water: only the minimum flow goes out, and it refills.
            dam.Rules.Mode = DamMode.Conserve;
            works.Step(now + 2 * GameCalendar.MsPerDay, 86_400, water, d => (10d, 10d), null);
            Assert.That(dam.RuleReleaseM3s, Is.Zero);
            Assert.That(dam.MinimumReleasedM3s, Is.EqualTo(1d).Within(1e-9));
            Assert.That(dam.FullPermille, Is.GreaterThan(500));

            // Manual: the player's release through the bottom outlet.
            dam.Rules.Mode = DamMode.Manual;
            dam.Rules.ManualReleaseM3s = 4;
            works.Step(now + 3 * GameCalendar.MsPerDay, 3_600, water, d => (10d, 10d), null);
            Assert.That(dam.MinimumReleasedM3s + dam.RuleReleaseM3s, Is.EqualTo(4d).Within(1e-9));
        }

        [Test]
        public void TheDefaultRuleCurveKeepsFloodSpaceInTheWetSeason()
        {
            var rules = new DamRules();
            Assert.That(rules.TargetAt(GameCalendar.ToMilliseconds(2026, 6, 1)), Is.EqualTo(1000), "full by early summer");
            Assert.That(rules.TargetAt(GameCalendar.ToMilliseconds(2026, 11, 1)), Is.LessThan(1000), "room for floods");
            Assert.That(rules.TargetAt(GameCalendar.ToMilliseconds(2026, 3, 16)), Is.InRange(900, 950), "between the months");
            rules.Mode = DamMode.FloodSpace;
            Assert.That(rules.TargetAt(GameCalendar.ToMilliseconds(2026, 6, 1)), Is.EqualTo(DamRules.FloodSpacePermille));
            Assert.That(rules.SetOrder(new[] { DamPurpose.Power, DamPurpose.Power, DamPurpose.Drinking, DamPurpose.Irrigation }), Is.False);
            Assert.That(rules.Order, Is.EqualTo(DamRules.DefaultOrder));
        }

        [Test]
        public void ShortWaterIsSharedInTheOrderOfPurposes()
        {
            DamPlan plan = Plan(Valley, 200f, 800f, 300f, 16f, type: DamType.Embankment);
            var water = new PlayWater(N, N, 0f, 0f, Cell, Valley);
            var works = new DamWorks();
            Dam dam = works.Add(plan, 0);
            dam.Rules.DeadPermille = 0;
            dam.SetDraw("town", DamPurpose.Drinking, 5);
            long now = dam.DoneMs;

            // An empty reservoir and 2 m³/s coming in: drinking water first, the minimum flow (2 of a 20 m³/s mean) goes without.
            works.Step(now, 3_600, water, d => (2d, 20d), null);
            Assert.That(dam.Draw("town").SuppliedM3s, Is.EqualTo(2d).Within(1e-9));
            Assert.That(dam.MinimumM3s, Is.EqualTo(2d).Within(1e-9));
            Assert.That(dam.MinimumReleasedM3s, Is.Zero);
            Assert.That(dam.ShortM3, Is.EqualTo(2d * 3_600).Within(1e-6));

            // The river first.
            Assert.That(dam.Rules.SetOrder(new[] { DamPurpose.MinimumFlow, DamPurpose.Drinking, DamPurpose.Irrigation, DamPurpose.Power }), Is.True);
            works.Step(now + GameCalendar.MsPerHour, 3_600, water, d => (2d, 20d), null);
            Assert.That(dam.MinimumReleasedM3s, Is.EqualTo(2d).Within(1e-9));
            Assert.That(dam.Draw("town").SuppliedM3s, Is.Zero.Within(1e-9));

            // Dead storage: draws cannot take what lies below the lowest intake.
            dam.Rules.DeadPermille = 500;
            dam.VolumeM3 = dam.FullVolumeM3 * 0.5;
            works.Step(now + 2 * GameCalendar.MsPerHour, 3_600, water, d => (0d, 0d), null);
            Assert.That(dam.Draw("town").SuppliedM3s, Is.Zero.Within(1e-9));
            Assert.That(dam.DaysOfSupply, Is.EqualTo(0).Within(0.01));

            // The month's shortfall is taken once, at the new month.
            Assert.That(works.TakeShortfall(now), Is.Zero, "the first call starts the count");
            long nextMonth = GameCalendar.ToMilliseconds(GameCalendar.ToDate(now).Year + 1, 1, 1);
            Assert.That(works.TakeShortfall(nextMonth), Is.EqualTo(2d * 3_600).Within(1e-6));
            Assert.That(works.TakeShortfall(nextMonth), Is.Zero);
            Assert.That(dam.ShortM3, Is.Zero);
        }

        [Test]
        public void FirstFillingCutsTheOutflowToTheMinimum()
        {
            DamPlan plan = Plan(Valley, 200f, 800f, 300f, 16f, type: DamType.Embankment);
            var water = new PlayWater(N, N, 0f, 0f, Cell, Valley);
            var works = new DamWorks();
            Dam dam = works.Add(plan, 0);
            dam.SetDraw("turbines", DamPurpose.Power, 50);
            works.Step(dam.DoneMs, 3_600, water, d => (10d, 10d), null);
            Assert.That(dam.Stage, Is.EqualTo(DamStage.Filling));
            Assert.That(dam.PowerM3s, Is.Zero, "no power until working level");
            Assert.That(dam.ReleaseM3s, Is.EqualTo(1d).Within(1e-9));
        }

        [Test]
        public void DamsOnOneStretchFormAChain()
        {
            // The lower dam's reservoir (full level 9 m) ends at j = 45; the upper wall stands at j = 60.
            DamPlan lower = Plan(Valley, 200f, 800f, 300f, 10f, type: DamType.Embankment);
            DamPlan upper = Plan(Valley, 200f, 800f, 600f, 16f, type: DamType.Embankment);
            Assert.That(lower.Reason, Is.Null);
            Assert.That(upper.Reason, Is.Null);
            var water = new PlayWater(N, N, 0f, 0f, Cell, Valley);
            var works = new DamWorks();
            Dam a = works.Add(lower, 0);
            Dam b = works.Add(upper, 0);
            long now = Math.Max(a.DoneMs, b.DoneMs);
            var told = new System.Collections.Generic.Dictionary<int, double>();

            // The river runs south: further along the stretch is further south.
            works.Step(now, 3_600, water, d => (10d, 10d), (d, m3s) => told[d.Id] = m3s, null, DamWeather.None, d => (0, 1000 - d.BedZ));
            Assert.That(told.Keys, Is.EquivalentTo(new[] { a.Id }), "only the lowest dam sets the stretch's release");
            Assert.That(b.InflowM3s, Is.EqualTo(10d));
            Assert.That(a.InflowM3s, Is.EqualTo(b.ReleaseM3s).Within(1e-12), "the lower dam takes what the upper lets out");
            Assert.That(told[a.Id], Is.EqualTo(a.ReleaseM3s));

            // Without the chain each takes the stretch's flow.
            works.Step(now + GameCalendar.MsPerHour, 3_600, water, d => (10d, 10d), null);
            Assert.That(a.InflowM3s, Is.EqualTo(10d));
        }

        [Test]
        public void TheAccountIsDeterministic()
        {
            string Run()
            {
                (DamWorks works, PlayWater water, Dam dam) = FullDam(DamMode.Automatic);
                dam.SetDraw("town", DamPurpose.Drinking, 0.5);
                dam.SetDraw("turbines", DamPurpose.Power, 8);
                long now = dam.DoneMs;
                for (int h = 0; h < 24 * 40; h++)
                {
                    now += GameCalendar.MsPerHour;
                    works.Step(now, 3_600, water, d => (3 + (now / GameCalendar.MsPerDay % 7), 6d), null, null, new DamWeather(h % 17 == 0 ? 4 : 0, 20, 0.5, 2), null);
                }

                return dam.VolumeM3.ToString("R") + " " + dam.ReleaseM3s.ToString("R") + " " + dam.HistoryCount;
            }

            Assert.That(Run(), Is.EqualTo(Run()));
        }

        [Test]
        public void TheAccountAndRulesAreSavedAndVersionOneSavesStillRead()
        {
            (DamWorks works, PlayWater water, Dam dam) = FullDam(DamMode.Manual);
            dam.Rules.ManualReleaseM3s = 3;
            dam.Rules.SetTarget(7, 640);
            dam.Rules.SetOrder(new[] { DamPurpose.MinimumFlow, DamPurpose.Drinking, DamPurpose.Power, DamPurpose.Irrigation });
            dam.SetDraw("town", DamPurpose.Drinking, 0.4, 12f);
            long now = dam.DoneMs;
            for (int d = 0; d < 3; d++)
            {
                now += GameCalendar.MsPerDay;
                works.Step(now, 86_400, water, x => (5d, 5d), null);
            }

            var stream = new MemoryStream();
            using (var w = new BinaryWriter(stream, System.Text.Encoding.UTF8, true)) works.Write(w);
            stream.Position = 0;
            var back = new DamWorks();
            using (var r = new BinaryReader(stream, System.Text.Encoding.UTF8, true)) back.Read(r);
            Dam b = back.Get(dam.Id);
            Assert.That(b.Rules.Mode, Is.EqualTo(DamMode.Manual));
            Assert.That(b.Rules.ManualReleaseM3s, Is.EqualTo(3d));
            Assert.That(b.Rules.Target(7), Is.EqualTo(640));
            Assert.That(b.Rules.Order, Is.EqualTo(dam.Rules.Order));
            Assert.That(b.Draw("town").DemandM3s, Is.EqualTo(0.4));
            Assert.That(b.Draw("town").IntakeLevel, Is.EqualTo(12f));
            Assert.That(b.HistoryCount, Is.EqualTo(dam.HistoryCount).And.GreaterThan(0));
            Assert.That(b.History(0), Is.EqualTo(dam.History(0)));
            Assert.That(b.FullVolumeM3, Is.EqualTo(dam.FullVolumeM3));
            Assert.That(b.MinimumReleasedM3s, Is.EqualTo(dam.MinimumReleasedM3s));

            // Version 1 had none of the account: the same dam reads back with the default rules.
            (DamWorks plain, _, Dam p) = FullDam();
            var v2 = new MemoryStream();
            using (var w = new BinaryWriter(v2, System.Text.Encoding.UTF8, true)) plain.Write(w);
            byte[] bytes = v2.ToArray();
            const int account = 9 * 8 + 4 + 8 + 8 + (1 + 1 + 4 + 12 * 2 + 8 + 4 + 4) + 4 + (8 + 1 + 4);
            byte[] v1 = new byte[bytes.Length - account - 8];
            Array.Copy(bytes, v1, v1.Length);
            v1[0] = 1;
            var old = new DamWorks();
            using (var r = new BinaryReader(new MemoryStream(v1))) old.Read(r);
            Dam o = old.Get(p.Id);
            Assert.That(o.VolumeM3, Is.EqualTo(p.VolumeM3));
            Assert.That(o.Rules.Mode, Is.EqualTo(DamMode.Automatic));
            Assert.That(o.Rules.Order, Is.EqualTo(DamRules.DefaultOrder));
            Assert.That(o.Draws.Count, Is.Zero);
        }

        [Test]
        public void TheDroughtNoticeStartsAtTheWarningAndEndsOnlyWellAboveIt()
        {
            // Issue #581: a reservoir hovering at the threshold does not post again and again.
            const int target = 900;
            int threshold = target - DamDesign.DroughtPermille;
            bool on = false;
            int posts = 0;
            void Step(int full, bool operating = true)
            {
                bool next = DamDesign.DroughtNotice(on, operating, full, target);
                if (next != on) posts++;
                on = next;
            }

            Step(threshold + 10);
            Assert.That(on, Is.False, "above the warning");
            Step(threshold - 1);
            Assert.That(on, Is.True, "into the warning");
            foreach (int full in new[] { threshold + 5, threshold - 5, threshold + 20, threshold - 2, threshold + DamDesign.DroughtRecoverPermille - 1 })
            {
                Step(full);
                Assert.That(on, Is.True, "hovering about the threshold keeps the one notice");
            }

            Assert.That(posts, Is.EqualTo(1));
            Step(threshold + DamDesign.DroughtRecoverPermille);
            Assert.That(on, Is.False, "recovered well above it");
            Assert.That(posts, Is.EqualTo(2));
            Step(threshold - 1);
            Step(threshold - 50, operating: false);
            Assert.That(on, Is.False, "a reservoir out of use has no notice");
        }
    }
}
