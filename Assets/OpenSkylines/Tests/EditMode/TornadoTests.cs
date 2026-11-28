using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using OpenSkylines.Core.Disasters;

namespace OpenSkylines.Tests
{
    /// <summary>Tornadoes, the pure part (issue #349, docs/design/DISASTERS.md "Tornado").</summary>
    public class TornadoTests
    {
        /// <summary>A tornado going north along x = 0 from z = -1000, 2 km long.</summary>
        static Tornado Straight(int rating = 3, float peak = 70f, float width = 300f, float length = 2000f)
        {
            return new Tornado
            {
                Id = 1, Rating = rating, PeakMs = peak, WidthM = width, LengthM = length, SpeedMs = 14f,
                StartX = 0f, StartZ = -1000f, Heading = 0f, WanderM = 0f, WanderWaveM = 0f,
            };
        }

        static TornadoSite House(ulong id, float x, float z, int homes = 4, int warnedBp = 0) =>
            new TornadoSite { Id = id, X = x, Z = z, Radius = 6f, Construction = WindConstruction.House, Homes = homes, WarnedBp = warnedBp };

        /// <summary>Runs a tornado from 0 until well after it lifts, a second at a time.</summary>
        static List<TornadoEvent> Run(Tornado t, List<TornadoSite> sites, double lead = 0, double until = 2000)
        {
            var events = new List<TornadoEvent>();
            t.Form(0, lead);
            for (double now = 0; now <= until; now += 1) t.Step(now, () => sites, events);
            return events;
        }

        [Test]
        public void TheScaleRatesGustsAndMostTornadoesAreWeak()
        {
            Assert.AreEqual(-1, TornadoScale.RatingOf(20f));
            Assert.AreEqual(0, TornadoScale.RatingOf(30f));
            Assert.AreEqual(2, TornadoScale.RatingOf(55f));
            Assert.AreEqual(5, TornadoScale.RatingOf(100f));
            double sum = 0;
            for (int r = 0; r <= TornadoScale.MaxRating; r++) sum += TornadoScale.Share(r);
            Assert.AreEqual(1.0, sum, 1e-9);
            Assert.AreEqual(0, TornadoScale.Draw(0.0));
            Assert.AreEqual(0, TornadoScale.Draw(0.5));
            Assert.AreEqual(5, TornadoScale.Draw(0.99999));
            Assert.Less(TornadoScale.MeanWidthM(0), TornadoScale.MeanWidthM(5));
            Assert.AreEqual("EF3", TornadoScale.Name(3));
        }

        [Test]
        public void DamageGrowsWithTheGustAndEngineeredFramesStandLonger()
        {
            Assert.AreEqual(0, TornadoDamage.DamagePermille(30f, WindConstruction.House));
            Assert.AreEqual(1000, TornadoDamage.DamagePermille(90f, WindConstruction.House));
            int prev = -1;
            for (float g = 30f; g <= 90f; g += 5f)
            {
                int d = TornadoDamage.DamagePermille(g, WindConstruction.House);
                Assert.GreaterOrEqual(d, prev);
                prev = d;
            }

            Assert.Greater(TornadoDamage.DamagePermille(60f, WindConstruction.Light), TornadoDamage.DamagePermille(60f, WindConstruction.House));
            Assert.Greater(TornadoDamage.DamagePermille(60f, WindConstruction.House), TornadoDamage.DamagePermille(60f, WindConstruction.Engineered));
            Assert.AreEqual(WindConstruction.Engineered, TornadoDamage.ConstructionOf(6, 3000f, 0f, 0f));
            Assert.AreEqual(WindConstruction.Light, TornadoDamage.ConstructionOf(1, 1000f, 900f, 0f));
            Assert.AreEqual(WindConstruction.House, TornadoDamage.ConstructionOf(2, 200f, 0f, 0f));
        }

        [Test]
        public void TheVortexIsStrongestAtItsCoreAndOnItsRight()
        {
            Tornado t = Straight();
            float core = t.CoreM;
            Assert.Greater(core, 0f);
            // Heading north, the right is +X.
            Assert.AreEqual(70f, TornadoDamage.GustAt(70f, core, 14f, core, core), 0.01f);
            Assert.Less(TornadoDamage.GustAt(70f, core, 14f, core, -core), TornadoDamage.GustAt(70f, core, 14f, core, core));
            Assert.Less(TornadoDamage.GustAt(70f, core, 14f, core * 4, core * 4), TornadoDamage.GustAt(70f, core, 14f, core, core));

            // The damage path, from its left edge to its right one, is its width; wider on the right.
            double right = SearchEdge(t, 1), left = SearchEdge(t, -1);
            Assert.AreEqual(t.WidthM, right + left, t.WidthM * 0.05);
            Assert.Greater(right, left);
            Assert.AreEqual(right, t.ReachM, 2.0);
        }

        // Where the gust falls to the damaging one across the track at its strongest (the middle), metres.
        static double SearchEdge(Tornado t, int side)
        {
            double s = t.LengthM * 0.5;
            (double cx, double cz) = t.At(s);
            for (double d = t.CoreM; d < 5000; d += 0.5)
            {
                if (t.GustAt(s, cx + side * d, cz) < TornadoScale.DamagingMs) return d;
            }

            return double.NaN;
        }

        [Test]
        public void PlanningIsDeterministicAndFollowsTheWind()
        {
            DisasterRandom ra = DisasterRandom.For(42u, 7u, 3, 99ul), rb = DisasterRandom.For(42u, 7u, 3, 99ul), rc = DisasterRandom.For(42u, 7u, 3, 100ul);
            Tornado a = TornadoPlanner.Plan(ref ra, 2, 100f, -200f, 270f);
            Tornado b = TornadoPlanner.Plan(ref rb, 2, 100f, -200f, 270f);
            Tornado c = TornadoPlanner.Plan(ref rc, 2, 100f, -200f, 270f);
            Assert.AreEqual(a.PeakMs, b.PeakMs);
            Assert.AreEqual(a.StartX, b.StartX);
            Assert.AreEqual(a.Heading, b.Heading);
            Assert.IsFalse(a.PeakMs == c.PeakMs && a.StartX == c.StartX);
            Assert.AreEqual(TornadoStage.Forming, a.Stage);
            // A west wind sends it east (veered a little to the right, south of east).
            Assert.Greater(Math.Sin(a.Heading), 0.8);
            Assert.Less(Math.Cos(a.Heading), 0.0);
            Assert.AreEqual(2, a.Rating);
            Assert.AreEqual(2, TornadoScale.RatingOf(a.PeakMs));

            // Its track passes near the aim.
            double best = double.MaxValue;
            for (double s = 0; s <= a.LengthM; s += 5)
            {
                (double x, double z) = a.At(s);
                best = Math.Min(best, Math.Sqrt((x - 100) * (x - 100) + (z + 200) * (z + 200)));
            }

            Assert.Less(best, a.WanderM * 2 + 10);
        }

        [Test]
        public void ItIsWarnedTouchesDownDamagesWhatItCrossesAndLifts()
        {
            Tornado t = Straight(4, 85f, 500f);
            // House 10 stands at the core's edge on its right, where the wind is strongest; 12 beyond the core on its weaker left.
            var sites = new List<TornadoSite> { House(10, t.CoreM, 0f), House(11, 5_000f, 0f), House(12, -(t.CoreM + 15f), 500f), House(13, 0f, 200f) };
            t.Form(0, 540);
            Assert.AreEqual(TornadoStage.Warned, t.Stage);
            Assert.AreEqual(540, t.TouchdownSeconds);
            Assert.IsTrue(t.Warned);

            var events = new List<TornadoEvent>();
            t.Step(539, () => sites, events);
            Assert.AreEqual(TornadoStage.Warned, t.Stage);
            Assert.AreEqual(0, events.Count);
            for (double now = 540; now <= 540 + t.DurationSeconds + 5; now += 1) t.Step(now, () => sites, events);

            Assert.AreEqual(TornadoStage.Over, t.Stage);
            Assert.AreEqual(TornadoEventKind.Touchdown, events[0].Kind);
            Assert.AreEqual(TornadoEventKind.Lifted, events[events.Count - 1].Kind);
            Assert.IsTrue(t.Damaged.ContainsKey(10), "the house on the track is hit");
            Assert.AreEqual(1000, t.Damaged[10], "an EF4 levels a house at its core's edge");
            Assert.IsTrue(t.Damaged.ContainsKey(12), "the house near the track is hit");
            Assert.Less(t.Damaged[12], 1000);
            Assert.IsTrue(t.Damaged.ContainsKey(13), "the house under the track is hit");
            Assert.IsFalse(t.Damaged.ContainsKey(11), "the house far away is not");
            Assert.AreEqual(1, t.Destroyed);
            Assert.AreEqual(0, t.Deaths, "the game takes the casualties from the households (issue #580)");
            t.CountCasualties(2, 9);
            Assert.AreEqual(2, t.Deaths);
            Assert.AreEqual(9, t.Injured);

            // Damage events never count a building's damage twice.
            int total = 0;
            foreach (TornadoEvent e in events)
            {
                if (e.Kind == TornadoEventKind.Damage && e.Building == 10) total += e.DamagePermille - e.BeforePermille;
            }

            Assert.AreEqual(1000, total);

            Assert.AreEqual(2, t.DamagedStanding);

            // The casualties are reported once (the damage model reports the buildings).
            DisasterToll toll = t.TakeToll();
            Assert.AreEqual((int)Math.Round(t.Deaths), toll.Deaths);
            Assert.AreEqual((int)Math.Round(t.Injured), toll.Injured);
            Assert.AreEqual(0, toll.Destroyed);
            Assert.IsTrue(t.TakeToll().IsZero);
        }

        [Test]
        public void AWarningSavesLives()
        {
            // One person's chances in a house it levels (issue #580: drawn per person from the households).
            double DeathWith(int warnedBp) => TornadoDamage.Chance(1000, warnedBp).Death;

            double unwarned = DeathWith(0), half = DeathWith(5000), warned = DeathWith(10_000);
            Assert.AreEqual(TornadoDamage.DeathsOfLost, unwarned, 1e-12);
            Assert.AreEqual(unwarned * TornadoDamage.WarnedShare, warned, unwarned * 1e-6);
            Assert.AreEqual((unwarned + warned) / 2, half, unwarned * 1e-6);
            Assert.AreEqual(unwarned * TornadoDamage.InjuredPerDeath, TornadoDamage.Chance(1000, 0).Injury, 1e-12);

            // A blow on a building already half lost draws only for what it adds: the two come to the whole.
            CasualtyChance first = TornadoDamage.Chance(500, 0), rest = TornadoDamage.ChanceBetween(500, 1000, 0);
            Assert.AreEqual(unwarned, 1 - (1 - first.Death) * (1 - rest.Death), 1e-12);
            Assert.IsTrue(TornadoDamage.ChanceBetween(800, 800, 0).None);

            // Each damage event carries the share warned there, for the game's draws.
            List<TornadoEvent> events = Run(Straight(), new List<TornadoSite> { House(1, 0f, 0f, 4, 5000) });
            bool hit = false;
            foreach (TornadoEvent e in events)
            {
                if (e.Kind != TornadoEventKind.Damage) continue;
                hit = true;
                Assert.AreEqual(5000, e.WarnedBp);
            }

            Assert.IsTrue(hit, "the house on the track is hit");

            // Who is warned: nobody on the national notice alone, everyone under a siren, the broadcasts' share elsewhere.
            Assert.AreEqual(0, TornadoDamage.WarnedBp(WarningRules.NoticeLeadSeconds(HazardKinds.Tornado), true, true));
            double sensed = WarningRules.SensedLeadSeconds(HazardKinds.Tornado);
            Assert.AreEqual(WarningRules.SirenBp, TornadoDamage.WarnedBp(sensed, true, false));
            Assert.AreEqual(WarningRules.BroadcastBp, TornadoDamage.WarnedBp(sensed, false, false));
            Assert.AreEqual(WarningRules.CentreBroadcastBp, TornadoDamage.WarnedBp(sensed, false, true));
        }

        [Test]
        public void TheWarningPathFollowsTheTrackInTime()
        {
            Tornado t = Straight();
            List<WarningPoint> path = t.WarningPath(500f);
            Assert.AreEqual(4, path.Count);
            Assert.AreEqual(1000f, path[path.Count - 1].Z, 1e-3f);
            Assert.AreEqual((long)(2000 / 14.0 * 1000), path[path.Count - 1].AfterMs);
            Assert.Greater(path[0].RadiusM, t.ReachM);
        }

        [Test]
        public void ItsFunnelComesDownBeforeTheTouchdownAndStandsWhereItIs()
        {
            Tornado t = Straight();
            var puffs = new List<FunnelPuff>();
            TornadoFunnel.Puffs(t, 0, puffs);
            Assert.AreEqual(0, puffs.Count, "not formed");

            t.Form(0, 300);
            TornadoFunnel.Puffs(t, 100, puffs);
            Assert.AreEqual(0, puffs.Count, "still in the cloud");
            TornadoFunnel.Puffs(t, 270, puffs);
            Assert.Greater(puffs.Count, 0, "coming down");
            float lowest = float.MaxValue;
            foreach (FunnelPuff p in puffs) lowest = Math.Min(lowest, p.Y);
            Assert.Greater(lowest, TornadoFunnel.CloudBaseM * 0.4f);

            puffs.Clear();
            t.Step(300 + 50, () => new List<TornadoSite>(), null);
            TornadoFunnel.Puffs(t, 350.5, puffs);
            (double x, double z) = t.At(TornadoFunnel.TravelledAt(t, 350.5));
            Assert.AreEqual(50.5 * 14, TornadoFunnel.TravelledAt(t, 350.5), 1e-6);
            FunnelPuff low = puffs[0];
            foreach (FunnelPuff p in puffs)
            {
                if (p.Y < low.Y) low = p;
            }

            Assert.Less(low.Y, 20f, "on the ground");
            Assert.Less(Math.Abs(low.X - x) + Math.Abs(low.Z - z), t.ReachM * 2);

            puffs.Clear();
            t.Lift(400, null);
            TornadoFunnel.Puffs(t, 400, puffs);
            Assert.AreEqual(0, puffs.Count, "lifted");
        }

        [Test]
        public void ItsSaveRoundTrips()
        {
            Tornado t = Straight();
            var sites = new List<TornadoSite> { House(10, 0f, 0f), House(12, 60f, 500f) };
            t.Form(0, 60);
            for (double now = 0; now < 60 + 70; now += 1) t.Step(now, () => sites, null);
            t.CountCasualties(1, 4);

            var ms = new MemoryStream();
            t.Write(new BinaryWriter(ms));
            ms.Position = 0;
            Tornado b = Tornado.Read(new BinaryReader(ms));

            Assert.AreEqual(t.Stage, b.Stage);
            Assert.AreEqual(t.TravelledM, b.TravelledM);
            Assert.AreEqual(t.PeakMs, b.PeakMs);
            Assert.AreEqual(t.Damaged.Count, b.Damaged.Count);
            Assert.AreEqual(t.Deaths, b.Deaths);

            // Both go on the same way.
            for (double now = 130; now < 300; now += 1)
            {
                t.Step(now, () => sites, null);
                b.Step(now, () => sites, null);
            }

            Assert.AreEqual(t.Deaths, b.Deaths);
            Assert.AreEqual(t.Damaged[12], b.Damaged[12]);
            Assert.AreEqual(t.Stage, b.Stage);
        }

        [Test]
        public void TheClimatologyScalesWithTheAreaAndTheFrequency()
        {
            double rate = TornadoClimatology.YearlyRate(400, 1);
            Assert.AreEqual(400 * TornadoClimatology.PerKm2Year, rate, 1e-12);
            Assert.AreEqual(rate * 2, TornadoClimatology.YearlyRate(400, 2), 1e-12);
            Assert.AreEqual(rate / 20, TornadoClimatology.ChancePerStormDay(400, 20, 1), 1e-12);
            Assert.AreEqual(rate / TornadoClimatology.MinThunderDays, TornadoClimatology.ChancePerStormDay(400, 0, 1), 1e-12);
            Assert.LessOrEqual(TornadoClimatology.ChancePerStormDay(1e9, 1, 5), 0.5);
        }

        // ------------------------------------------------------------------ as a disaster

        static DisasterScheduler Scheduler()
        {
            var registry = new DisasterRegistry();
            registry.Register(new TornadoKind());
            return new DisasterScheduler(registry, 1234u) { Site = new DisasterSite(-5000f, -5000f, 5000f, 5000f) };
        }

        [Test]
        public void TheKindRatesTheMapAndMapsSeverityToTheScale()
        {
            var kind = new TornadoKind();
            Assert.AreEqual(DisasterIds.Tornado, kind.Id);
            Assert.AreEqual(DisasterHazard.Wind, kind.Hazards);
            Assert.AreEqual(100 * TornadoClimatology.PerKm2Year, kind.RateAt(new DisasterSite(-5000f, -5000f, 5000f, 5000f)), 1e-12);
            Assert.AreEqual(0, kind.RateAt(null));
            Assert.AreEqual(0, TornadoKind.RatingOf(0.0));
            Assert.AreEqual(2, TornadoKind.RatingOf(0.4));
            Assert.AreEqual(5, TornadoKind.RatingOf(1.0));
            for (int r = 0; r <= TornadoScale.MaxRating; r++)
            {
                Assert.AreEqual(r, TornadoKind.RatingOf(TornadoKind.SeverityOf(r, 0.0)));
                Assert.AreEqual(r, TornadoKind.RatingOf(TornadoKind.SeverityOf(r, 1.0)));
            }

            // Drawn severities are mostly weak tornadoes.
            DisasterRandom random = DisasterRandom.For(1u, 2u, 3, 4ul);
            int weak = 0;
            for (int i = 0; i < 1000; i++)
            {
                if (TornadoKind.RatingOf(kind.DrawSeverity(ref random)) <= 1) weak++;
            }

            Assert.Greater(weak, 750);
        }

        [Test]
        public void ADisasterPlansItsTornadoStrikesAtOnceAndEndsWhenItLifts()
        {
            DisasterScheduler s = Scheduler();
            Disaster d = s.Start(DisasterIds.Tornado, TornadoKind.SeverityOf(3, 0.5), new DisasterPlace(200f, 300f), DisasterOrigin.ByHand, 1_000_000L, out string reason);
            Assert.IsNull(reason);
            Assert.IsNotNull(d);
            Assert.AreEqual(DisasterPhase.Impact, d.Phase, "its warning runs on the movement clock: the disaster strikes at once");
            var t = d.Data as Tornado;
            Assert.IsNotNull(t);
            Assert.AreEqual(3, t.Rating);
            Assert.AreEqual(d.Id, t.Id);
            Assert.AreEqual(0f, d.IntensityAt(200f, 300f, 1_000_000L), "not on the ground yet");

            // On the ground, half way along, the point at its core's edge on its right feels it.
            t.Form(0, 0);
            t.Step(t.DurationSeconds * 0.5, () => new List<TornadoSite>(), null);
            Assert.AreEqual(TornadoStage.OnGround, t.Stage);
            (double x, double z) = t.Now;
            double right = t.Heading;
            float ex = (float)(x + Math.Cos(right) * t.CoreM), ez = (float)(z - Math.Sin(right) * t.CoreM);
            Assert.Greater(d.IntensityAt(ex, ez, 1_000_000L), 0f);

            // The impact holds until it lifts, then the aftermath runs its days.
            s.Step(1_000_000L + DisasterTime.Day);
            Assert.AreEqual(DisasterPhase.Impact, d.Phase);
            t.Lift(10, null);
            TornadoKind.Lifted(d, 1_000_000L + DisasterTime.Day);
            s.Step(1_000_000L + DisasterTime.Day + 1);
            Assert.AreEqual(DisasterPhase.Aftermath, d.Phase);
            s.Step(1_000_000L + DisasterTime.Day + new TornadoKind().AftermathMs(d.Severity) + 1);
            Assert.AreEqual(DisasterPhase.Over, d.Phase);
        }

        [Test]
        public void ItsDataIsSavedWithTheScheduler()
        {
            DisasterScheduler s = Scheduler();
            Disaster d = s.Start(DisasterIds.Tornado, TornadoKind.SeverityOf(1, 0.2), new DisasterPlace(0f, 0f), DisasterOrigin.Natural, 0L, out _);
            var t = (Tornado)d.Data;
            t.Form(0, 30);
            t.Damaged[77] = 400;

            var ms = new MemoryStream();
            s.Write(new BinaryWriter(ms));
            ms.Position = 0;
            DisasterScheduler read = Scheduler();
            read.Read(new BinaryReader(ms));
            Disaster back = read.Get(d.Id);
            Assert.IsNotNull(back);
            var bt = back.Data as Tornado;
            Assert.IsNotNull(bt);
            Assert.AreEqual(TornadoStage.Warned, bt.Stage);
            Assert.AreEqual(t.Heading, bt.Heading);
            Assert.AreEqual(400, bt.Damaged[77]);
        }
    }
}
