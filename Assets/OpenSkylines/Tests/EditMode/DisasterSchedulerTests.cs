using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Disasters;

namespace OpenSkylines.Tests
{
    /// <summary>The disaster scheduler (issue #342) and god mode's trigger (issue #343): kinds and the registry, frequency, deterministic draws, phases and events, map features, saving.</summary>
    public class DisasterSchedulerTests
    {
        const long Start = 1_800_000_000_000L;   // a calendar time in 2027
        const long Year = (long)(DisasterTime.HoursPerYear * DisasterTime.Hour);

        [NotDiscovered]
        sealed class Often : DisasterKind
        {
            public override string Id => "test.often";
            public override string Name => "Often";
            public override double YearlyRate => Rate;
            public override int MaxActive => 5;
            public double Rate = 4;
            public override long ImpactMs(double severity) => DisasterTime.Hour;
            public override long AftermathMs(double severity) => DisasterTime.Hour;
        }

        [NotDiscovered]
        sealed class Coastal : DisasterKind
        {
            public override string Id => "test.coastal";
            public override string Name => "Coastal";
            public override double YearlyRate => 2;
            public override IReadOnlyList<string> Needs => new[] { DisasterFeatures.Coast };
        }

        [NotDiscovered]
        sealed class Monster : DisasterKind
        {
            public override string Id => "test.monster";
            public override string Name => "Monster";
            public override bool GodModeOnly => true;
            public override double YearlyRate => 100;
        }

        /// <summary>Warned two hours ahead, strikes an hour, an aftermath of a day; counts its callbacks and saves a number of its own.</summary>
        [NotDiscovered]
        sealed class Storm : DisasterKind
        {
            public override string Id => "test.storm";
            public override string Name => "Storm";
            public override DisasterHazard Hazards => DisasterHazard.Wind | DisasterHazard.Water;
            public override long LeadTimeMs(double severity) => 2 * DisasterTime.Hour;
            public override long ImpactMs(double severity) => DisasterTime.Hour;
            public override long AftermathMs(double severity) => DisasterTime.Day;
            public readonly List<string> Calls = new List<string>();
            public string ChainTo;

            public override void OnScheduled(Disaster d, DisasterContext ctx)
            {
                Calls.Add("scheduled");
                d.Data = 7;
            }

            public override void OnImpact(Disaster d, DisasterContext ctx)
            {
                Calls.Add("impact");
                if (ChainTo != null) ctx.Scheduler.StartChained(d, ChainTo, 0.5, d.Place, ctx.NowMs);
            }

            public override void OnStep(Disaster d, DisasterContext ctx) => Calls.Add("step");
            public override void OnAftermath(Disaster d, DisasterContext ctx) => Calls.Add("aftermath");
            public override void OnOver(Disaster d, DisasterContext ctx) => Calls.Add("over");
            public override void WriteData(Disaster d, BinaryWriter w) => w.Write((int)(d.Data ?? 0));
            public override void ReadData(Disaster d, BinaryReader r, int length) => d.Data = r.ReadInt32();
        }

        static DisasterRegistry Registry(params DisasterKind[] kinds)
        {
            var r = new DisasterRegistry();
            foreach (DisasterKind k in kinds) r.Register(k);
            return r;
        }

        static DisasterScheduler Scheduler(DisasterRegistry registry, bool on = true, double frequency = 1, uint seed = 42, bool god = false) =>
            new DisasterScheduler(registry, seed)
            {
                Settings = new DisasterSettings { Natural = on, Frequency = frequency, GodMode = god },
                Site = new DisasterSite(-5_000, -5_000, 5_000, 5_000),
            };

        /// <summary>Steps a scheduler every <paramref name="stepHours"/> game hours for <paramref name="years"/>; the natural disasters made, as (kind, scheduled ms).</summary>
        static List<(string kind, long at)> Run(DisasterScheduler s, double years, int stepHours = 1)
        {
            var made = new List<(string, long)>();
            void Seen(DisasterEvent e)
            {
                if (e.What == DisasterEventKind.Scheduled && e.Disaster.Origin == DisasterOrigin.Natural) made.Add((e.Disaster.KindId, e.Disaster.ScheduledMs));
            }

            s.Raised += Seen;
            long end = Start + (long)(years * Year);
            for (long t = Start; t <= end; t += stepHours * DisasterTime.Hour) s.Step(t);
            s.Raised -= Seen;
            return made;
        }

        [Test]
        public void TheRegistryKeepsKindsInIdOrderAndReplacesByIdButFindsNoTestKinds()
        {
            var a = new Often();
            DisasterRegistry r = Registry(new Storm(), a, new Coastal());
            Assert.That(r.All.Select(k => k.Id), Is.EqualTo(new[] { "test.coastal", "test.often", "test.storm" }));
            var b = new Often();
            r.Register(b);
            Assert.That(r.Get("test.often"), Is.SameAs(b));
            Assert.That(r.All.Count, Is.EqualTo(3));
            Assert.That(r.Unregister("test.often"), Is.True);
            Assert.That(r.Get("test.often"), Is.Null);
            Assert.That(DisasterRegistry.Discover().Select(k => k.Id), Has.No.Member("test.often"));
        }

        [Test]
        public void NothingHappensByItselfWhenDisastersAreOff()
        {
            DisasterScheduler s = Scheduler(Registry(new Often { Rate = 50 }), on: false);
            Assert.That(Run(s, 2, 6), Is.Empty);
            Assert.That(s.YearlyRate(s.Registry.Get("test.often")), Is.Zero);
        }

        [Test]
        public void DisastersHappenAtTheirYearlyRateTimesTheFrequency()
        {
            int Count(double frequency) => Run(Scheduler(Registry(new Often { Rate = 4 }), frequency: frequency), 40, 24).Count;
            int realistic = Count(1), twice = Count(2), tenth = Count(0.1);
            Assert.That(realistic, Is.InRange(110, 210), "about 4 a year for 40 years");
            Assert.That(twice, Is.InRange(250, 390), "about 8 a year");
            Assert.That(tenth, Is.InRange(5, 32), "about 0.4 a year");
        }

        [Test]
        public void TheRulesetsFactorScalesOrStopsAKind()
        {
            DisasterScheduler s = Scheduler(Registry(new Often { Rate = 4 }));
            s.Settings = new DisasterSettings { Natural = true, Frequency = 1.5, KindFactor = id => id == "test.often" ? 0 : 1 };
            Assert.That(Run(s, 5, 24), Is.Empty);
            s.Settings = new DisasterSettings { Natural = true, Frequency = 1.5, KindFactor = id => 2 };
            Assert.That(s.YearlyRate(s.Registry.Get("test.often")), Is.EqualTo(12).Within(1e-9));
        }

        [Test]
        public void TheDrawsAreTheSameForTheSameSeedWhateverTheStepAndDifferForAnother()
        {
            List<(string, long)> hourly = Run(Scheduler(Registry(new Often { Rate = 6 }, new Coastal())), 3, 1);
            List<(string, long)> daily = Run(Scheduler(Registry(new Often { Rate = 6 }, new Coastal())), 3, 24);
            Assert.That(hourly.Count, Is.GreaterThan(5));
            Assert.That(daily, Is.EqualTo(hourly));

            List<(string, long)> other = Run(Scheduler(Registry(new Often { Rate = 6 }), seed: 43), 3, 1);
            Assert.That(other, Is.Not.EqualTo(hourly));
        }

        [Test]
        public void AKindsDrawsDoNotDependOnWhichOtherKindsExist()
        {
            List<(string kind, long at)> alone = Run(Scheduler(Registry(new Often { Rate = 6 })), 3, 6);
            List<(string kind, long at)> together = Run(Scheduler(Registry(new Often { Rate = 6 }, new Storm(), new Coastal())), 3, 6);
            Assert.That(together.Where(x => x.kind == "test.often"), Is.EqualTo(alone));
        }

        [Test]
        public void AKindThatNeedsAFeatureHappensOnlyWhereTheMapHasItAndThere()
        {
            DisasterScheduler s = Scheduler(Registry(new Coastal()), frequency: 5);
            DisasterKind coastal = s.Registry.Get("test.coastal");
            Assert.That(s.YearlyRate(coastal), Is.Zero);
            Assert.That(Run(s, 2, 24), Is.Empty);
            Assert.That(s.Start("test.coastal", 0.5, null, DisasterOrigin.ByHand, Start, out string reason), Is.Null);
            Assert.That(reason, Is.Not.Null);

            s.Site.Add(DisasterFeatures.Coast, 1_200, -800, 3);
            Assert.That(s.YearlyRate(coastal), Is.EqualTo(10).Within(1e-9));
            Disaster d = s.Start("test.coastal", 0.5, null, DisasterOrigin.ByHand, Start, out _);
            Assert.That(d.Place.X, Is.EqualTo(1_200f));
            Assert.That(d.Place.Z, Is.EqualTo(-800f));
            Assert.That(d.RadiusM, Is.EqualTo(coastal.RadiusM(0.5)));
        }

        [Test]
        public void GodModeOnlyKindsNeverHappenByThemselvesAndTheTriggerNeedsGodMode()
        {
            DisasterScheduler s = Scheduler(Registry(new Monster()), frequency: 5);
            Assert.That(Run(s, 1, 24), Is.Empty);
            Assert.That(s.CannotTrigger("test.monster"), Is.Not.Null);
            Assert.That(s.CannotTrigger("nothing"), Is.Not.Null);
            s.Settings = new DisasterSettings { Natural = false, GodMode = true };
            Assert.That(s.CannotTrigger("test.monster"), Is.Null);
            Disaster d = s.Start("test.monster", 1, new DisasterPlace(10, 20), DisasterOrigin.ByHand, Start, out _);
            Assert.That(d.Origin, Is.EqualTo(DisasterOrigin.ByHand));
            Assert.That(d.Phase, Is.EqualTo(DisasterPhase.Impact), "no lead time: it strikes at once");
        }

        [Test]
        public void ADisasterGoesThroughItsPhasesWithItsCallbacksAndEventsInOrder()
        {
            var storm = new Storm();
            DisasterScheduler s = Scheduler(Registry(storm), on: false);
            var events = new List<DisasterEventKind>();
            s.Raised += e => events.Add(e.What);

            Disaster d = s.Start("test.storm", 0.3, new DisasterPlace(0, 0, 500), DisasterOrigin.ByHand, Start, out _);
            Assert.That(d.Phase, Is.EqualTo(DisasterPhase.Warning));
            Assert.That(d.ImpactMs - Start, Is.EqualTo(2 * DisasterTime.Hour));
            Assert.That(d.IntensityAt(0, 0, Start), Is.Zero, "nothing hits before it strikes");

            s.Step(Start + DisasterTime.Hour);
            Assert.That(d.Phase, Is.EqualTo(DisasterPhase.Warning));
            s.Warn(d, Start + DisasterTime.Hour);
            s.Warn(d, Start + DisasterTime.Hour + 5);
            Assert.That(d.WarnedMs, Is.EqualTo(Start + DisasterTime.Hour));

            s.Step(Start + 2 * DisasterTime.Hour);
            Assert.That(d.Phase, Is.EqualTo(DisasterPhase.Impact));
            Assert.That(d.IntensityAt(0, 0, Start + 2 * DisasterTime.Hour), Is.EqualTo(0.3f).Within(1e-6));
            Assert.That(d.IntensityAt(400, 0, Start), Is.LessThan(0.3f));
            Assert.That(d.IntensityAt(600, 0, Start), Is.Zero);

            s.Report(d, new DisasterToll { Damaged = 3, CostCents = 500 }, Start + 2 * DisasterTime.Hour);
            s.Report(d, new DisasterToll { Damaged = 1, Deaths = 1 }, Start + 2 * DisasterTime.Hour);
            Assert.That(d.Toll.Damaged, Is.EqualTo(4));
            Assert.That(d.Toll.Deaths, Is.EqualTo(1));

            s.Step(Start + 3 * DisasterTime.Hour);
            Assert.That(d.Phase, Is.EqualTo(DisasterPhase.Aftermath));
            s.Step(Start + 3 * DisasterTime.Hour + DisasterTime.Day);
            Assert.That(d.Phase, Is.EqualTo(DisasterPhase.Over));
            Assert.That(s.Active, Is.Empty);
            Assert.That(s.History, Has.Member(d));

            Assert.That(events, Is.EqualTo(new[]
            {
                DisasterEventKind.Scheduled, DisasterEventKind.Warned, DisasterEventKind.Impact, DisasterEventKind.Toll, DisasterEventKind.Toll,
                DisasterEventKind.Aftermath, DisasterEventKind.Over,
            }));
            Assert.That(storm.Calls, Is.EqualTo(new[] { "scheduled", "impact", "step", "aftermath", "step", "over" }));
        }

        [Test]
        public void AJumpPastEveryPhaseRunsThemAllAndEndStopsOneEarly()
        {
            var storm = new Storm();
            DisasterScheduler s = Scheduler(Registry(storm), on: false);
            Disaster d = s.Start("test.storm", 0.3, new DisasterPlace(0, 0), DisasterOrigin.ByHand, Start, out _);
            s.Step(Start + 10 * DisasterTime.Day);
            Assert.That(d.Phase, Is.EqualTo(DisasterPhase.Over));
            Assert.That(storm.Calls, Is.EqualTo(new[] { "scheduled", "impact", "aftermath", "over" }));

            Disaster e = s.Start("test.storm", 0.3, new DisasterPlace(0, 0), DisasterOrigin.ByHand, Start, out _);
            Assert.That(s.End(e.Id, Start + DisasterTime.Minute), Is.True);
            Assert.That(e.Phase, Is.EqualTo(DisasterPhase.Over));
            Assert.That(s.End(e.Id, Start), Is.False);
        }

        [Test]
        public void AKindCanBringOnAnotherAndSubscribersGetItsEventsAfterTheCurrentOnes()
        {
            var storm = new Storm { ChainTo = "test.often" };
            DisasterScheduler s = Scheduler(Registry(storm, new Often()), on: false);
            var events = new List<string>();
            void Seen(DisasterEvent e) => events.Add(e.Disaster.KindId + ":" + e.What);
            DisasterEvents.Raised += Seen;
            try
            {
                Disaster d = s.Start("test.storm", 0.3, new DisasterPlace(0, 0), DisasterOrigin.ByHand, Start, out _);
                s.Step(Start + 2 * DisasterTime.Hour);
                Disaster chained = s.Active.Single(x => x.KindId == "test.often");
                Assert.That(chained.Origin, Is.EqualTo(DisasterOrigin.Chained));
                Assert.That(chained.CauseId, Is.EqualTo(d.Id));
            }
            finally
            {
                DisasterEvents.Raised -= Seen;
            }

            Assert.That(events, Is.EqualTo(new[] { "test.storm:Scheduled", "test.storm:Impact", "test.often:Scheduled", "test.often:Impact" }));
        }

        [Test]
        public void NaturalDisastersAreLimitedByKindAndInAll()
        {
            var r = Registry(new Coastal());
            DisasterScheduler s = Scheduler(r, frequency: 5);
            s.Site.Add(DisasterFeatures.Coast, 0, 0);
            Run(s, 0.5, 24);
            Assert.That(s.CountActive("test.coastal"), Is.LessThanOrEqualTo(1));

            DisasterScheduler all = Scheduler(Registry(new Often { Rate = 2_000 }));
            Run(all, 0.05, 1);
            Assert.That(all.Active.Count, Is.LessThanOrEqualTo(DisasterScheduler.MaxNaturalAtOnce));
            Assert.That(all.History.Count, Is.GreaterThan(0));
        }

        [Test]
        public void SavingKeepsTheDisastersTheirDataAndTheDrawsThatFollow()
        {
            DisasterScheduler Make() => Scheduler(Registry(new Often { Rate = 6 }, new Storm()));
            DisasterScheduler a = Make();
            Run(a, 0.5, 6);
            Disaster storm = a.Start("test.storm", 0.7, new DisasterPlace(5, 6, 700, 12), DisasterOrigin.ByHand, Start + Year / 2, out _);
            a.Warn(storm, Start + Year / 2);
            a.Report(storm, new DisasterToll { Destroyed = 2, Evacuated = 30, CostCents = 9_000 }, Start + Year / 2);
            storm.Data = 99;

            var ms = new MemoryStream();
            using (var w = new BinaryWriter(ms, System.Text.Encoding.UTF8, true)) a.Write(w);
            DisasterScheduler b = Make();
            ms.Position = 0;
            using (var r = new BinaryReader(ms)) b.Read(r);

            Disaster back = b.Get(storm.Id);
            Assert.That(back, Is.Not.Null);
            Assert.That(back.Kind, Is.SameAs(b.Registry.Get("test.storm")));
            Assert.That(back.Data, Is.EqualTo(99));
            Assert.That(back.Place, Is.EqualTo(storm.Place));
            Assert.That(back.Severity, Is.EqualTo(0.7));
            Assert.That(back.WarnedMs, Is.EqualTo(storm.WarnedMs));
            Assert.That(back.Toll.Evacuated, Is.EqualTo(30));
            Assert.That(back.ImpactMs, Is.EqualTo(storm.ImpactMs));
            Assert.That(b.History.Count, Is.EqualTo(a.History.Count));
            Assert.That(b.Active.Count, Is.EqualTo(a.Active.Count));

            // Both go on to draw the same disasters.
            var next = new List<(string, long)>[2];
            int i = 0;
            foreach (DisasterScheduler s in new[] { a, b })
            {
                var made = new List<(string, long)>();
                s.Raised += e => { if (e.What == DisasterEventKind.Scheduled) made.Add((e.Disaster.KindId, e.Disaster.ScheduledMs)); };
                for (long t = Start + Year / 2; t <= Start + Year; t += 6 * DisasterTime.Hour) s.Step(t);
                next[i++] = made;
            }

            Assert.That(next[0].Count, Is.GreaterThan(0));
            Assert.That(next[1], Is.EqualTo(next[0]));
        }

        [Test]
        public void ADisasterOfAKindThatIsGoneIsReadAndRunsOut()
        {
            DisasterScheduler a = Scheduler(Registry(new Storm()), on: false);
            a.Start("test.storm", 0.2, new DisasterPlace(0, 0), DisasterOrigin.ByHand, Start, out _);
            var ms = new MemoryStream();
            using (var w = new BinaryWriter(ms, System.Text.Encoding.UTF8, true)) a.Write(w);

            DisasterScheduler b = Scheduler(Registry(), on: false);
            ms.Position = 0;
            using (var r = new BinaryReader(ms)) b.Read(r);
            Disaster d = b.Active.Single();
            Assert.That(d.Kind, Is.Null);
            Assert.That(d.Name, Is.EqualTo("test.storm"));
            Assert.That(d.IntensityAt(0, 0, Start), Is.Zero);
            b.Step(Start + 5 * DisasterTime.Day);
            Assert.That(b.Active, Is.Empty);
        }

        [Test]
        public void TheSitePicksSpotsByWeightTheSameWayEveryTime()
        {
            var site = new DisasterSite(0, 0, 100, 100);
            site.Add(DisasterFeatures.River, 10, 10, 1);
            site.Add(DisasterFeatures.River, 90, 90, 9);
            site.Add(DisasterFeatures.River, 50, 50, 0);   // no weight: left out
            Assert.That(site.SpotsOf(DisasterFeatures.River).Count, Is.EqualTo(2));
            Assert.That(site.Amount(DisasterFeatures.River), Is.EqualTo(10));

            int far = 0;
            var random = new DisasterRandom(5);
            for (int k = 0; k < 1_000; k++)
            {
                Assert.That(site.TryPick(DisasterFeatures.River, ref random, out DisasterSpot spot), Is.True);
                if (spot.X == 90) far++;
            }

            Assert.That(far, Is.InRange(850, 950));
            Assert.That(site.TryPick(DisasterFeatures.Coast, ref random, out _), Is.False);

            DisasterRandom x = DisasterRandom.For(1, 2, 3, 4), y = DisasterRandom.For(1, 2, 3, 4);
            Assert.That(x.NextULong(), Is.EqualTo(y.NextULong()));
            Assert.That(DisasterRandom.HashId("earthquake"), Is.EqualTo(DisasterRandom.HashId("earthquake")));
        }

        [Test]
        public void SiteBuildersRunInNameOrderAndOneThatFailsIsSkipped()
        {
            var order = new List<string>();
            DisasterSite.RegisterBuilder("test.b", s => { order.Add("b"); s.Add(DisasterFeatures.Fault, 1, 1); });
            DisasterSite.RegisterBuilder("test.a", s => { order.Add("a"); throw new InvalidOperationException(); });
            try
            {
                var site = new DisasterSite(0, 0, 10, 10);
                var failed = new List<string>();
                site.Rebuild((name, e) => failed.Add(name));
                Assert.That(order.IndexOf("a"), Is.LessThan(order.IndexOf("b")));
                Assert.That(failed, Has.Member("test.a"));
                Assert.That(site.Has(DisasterFeatures.Fault), Is.True);
            }
            finally
            {
                DisasterSite.UnregisterBuilder("test.a");
                DisasterSite.UnregisterBuilder("test.b");
            }
        }

        [Test]
        public void TheSiteIsSavedAndReadBackSpotForSpot()
        {
            // Issue #537: a game loaded mid-day goes on with the day's site, not one built from that moment's map.
            var site = new DisasterSite(-1024f, -900f, 1024f, 900f);
            site.Add(DisasterFeatures.Dam, 10f, 20f, 3.5f, 7);
            site.Add(DisasterFeatures.Coast, -5f, 6f);
            site.Add(DisasterFeatures.Dam, 30f, 40f, 1f, 8);
            byte[] saved = SaveSite(site);
            DisasterSite back;
            using (var r = new BinaryReader(new MemoryStream(saved))) back = DisasterSite.Read(r);
            Assert.That(SaveSite(back), Is.EqualTo(saved));
            Assert.That(back.MinX, Is.EqualTo(-1024f));
            Assert.That(back.MaxZ, Is.EqualTo(900f));
            Assert.That(back.SpotsOf(DisasterFeatures.Dam).Select(s => s.TargetId), Is.EqualTo(new[] { 7, 8 }));
            Assert.That(back.Amount(DisasterFeatures.Dam), Is.EqualTo(4.5).Within(1e-6));

            // The same picks from either.
            var a = DisasterRandom.For(5, 1, 2, 3);
            var b = DisasterRandom.For(5, 1, 2, 3);
            for (int i = 0; i < 20; i++)
            {
                site.TryPick(DisasterFeatures.Dam, ref a, out DisasterSpot x);
                back.TryPick(DisasterFeatures.Dam, ref b, out DisasterSpot y);
                Assert.That(y.TargetId, Is.EqualTo(x.TargetId));
            }
        }

        [Test]
        public void ADamagedSavedSiteIsRefused()
        {
            var ms = new MemoryStream();
            using (var w = new BinaryWriter(ms, System.Text.Encoding.UTF8, true))
            {
                w.Write(0f);
                w.Write(0f);
                w.Write(1f);
                w.Write(1f);
                w.Write(1);
                w.Write("coast");
                w.Write(int.MaxValue);   // spots: far more than a site holds
            }

            ms.Position = 0;
            using var r = new BinaryReader(ms);
            Assert.Throws<InvalidDataException>(() => DisasterSite.Read(r));
        }

        [Test]
        public void ChoicesPerKindKeepOnlyWhatDiffersAndOldGamesHaveEveryKindAsUsual()
        {
            Assert.That(new Core.Setup.GameSetup().DisasterKinds, Is.Empty);
            Assert.That(DisasterChoices.PercentOf(null, DisasterIds.Storm), Is.EqualTo(100));
            Assert.That(DisasterChoices.PercentOf(new string[0], DisasterIds.Storm), Is.EqualTo(100));

            string[] lines = DisasterChoices.With(null, "test.storm", 200);
            lines = DisasterChoices.With(lines, "test.often", 0);
            Assert.That(lines, Is.EqualTo(new[] { "test.often=0", "test.storm=200" }));
            Assert.That(DisasterChoices.PercentOf(lines, "test.often"), Is.EqualTo(0));
            Assert.That(DisasterChoices.PercentOf(lines, "test.storm"), Is.EqualTo(200));
            Assert.That(DisasterChoices.PercentOf(lines, "test.stor"), Is.EqualTo(100), "an id is not its prefix's");
            Assert.That(DisasterChoices.With(lines, "test.often", 100), Is.EqualTo(new[] { "test.storm=200" }));
            Assert.That(DisasterChoices.With(null, "test.storm", 9000), Is.EqualTo(new[] { "test.storm=400" }));
            Assert.That(DisasterChoices.PercentOf(new[] { "test.storm=lots" }, "test.storm"), Is.EqualTo(100));

            var setup = new Core.Setup.GameSetup { DisasterKinds = lines };
            Assert.That(DisasterChoices.Allows(setup, "test.often"), Is.False);
            Assert.That(DisasterChoices.Allows(setup, "test.storm"), Is.True);
            Assert.That(new DisasterRules().SettingsFor(setup).Chosen, Is.EqualTo(lines));
            Core.Setup.GameSetup copy = setup.Clone();
            Assert.That(copy.DisasterKinds, Is.Not.SameAs(setup.DisasterKinds));
        }

        [Test]
        public void AKindSwitchedOffNeverHappensByItselfAndItsChoiceScalesHowOften()
        {
            var often = new Often();
            DisasterScheduler s = Scheduler(Registry(often));
            double usual = s.YearlyRate(often);
            Assert.That(usual, Is.GreaterThan(0));

            DisasterSettings settings = s.Settings;
            settings.Chosen = new[] { "test.often=200" };
            s.Settings = settings;
            Assert.That(s.YearlyRate(often), Is.EqualTo(usual * 2).Within(1e-9));

            settings.Chosen = new[] { "test.often=0" };
            s.Settings = settings;
            Assert.That(s.Allows("test.often"), Is.False);
            Assert.That(s.YearlyRate(often), Is.EqualTo(0));
            Assert.That(Run(s, 2, 6), Is.Empty);

            DisasterScheduler on = Scheduler(Registry(new Often()));
            Assert.That(Run(on, 2, 6), Is.Not.Empty, "the same two years do make some when it is on");
        }

        [Test]
        public void SwitchingOneKindOffLeavesTheOthersDrawsAlone()
        {
            List<(string kind, long at)> both = Run(Scheduler(Registry(new Often(), new Coastal())), 2, 6);
            DisasterScheduler s = Scheduler(Registry(new Often(), new Coastal()));
            DisasterSettings settings = s.Settings;
            settings.Chosen = new[] { "test.coastal=0" };
            s.Settings = settings;
            Assert.That(Run(s, 2, 6), Is.EqualTo(both.Where(d => d.kind == "test.often").ToList()));
        }

        [Test]
        public void AKindSwitchedOffIsNotBroughtOnByAnotherButCanStillBeSetOffByHand()
        {
            var storm = new Storm { ChainTo = "test.often" };
            DisasterScheduler s = Scheduler(Registry(storm, new Often()), god: true);
            DisasterSettings settings = s.Settings;
            settings.Chosen = new[] { "test.often=0" };
            s.Settings = settings;

            Disaster cause = s.Start("test.storm", 0.5, new DisasterPlace(0, 0), DisasterOrigin.ByHand, Start, out _);
            s.Step(Start + 3 * DisasterTime.Hour);
            Assert.That(storm.Calls, Has.Member("impact"));
            Assert.That(s.CountActive("test.often"), Is.EqualTo(0));
            Assert.That(s.StartChained(cause, "test.often", 0.5, new DisasterPlace(0, 0), Start), Is.Null);
            Assert.That(s.Start("test.often", 0.5, new DisasterPlace(0, 0), DisasterOrigin.ByHand, Start, out string reason), Is.Not.Null, reason);
        }

        static byte[] SaveSite(DisasterSite site)
        {
            var ms = new MemoryStream();
            using (var w = new BinaryWriter(ms)) site.Write(w);
            return ms.ToArray();
        }
    }
}
