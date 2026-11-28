using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Disasters;
using OpenSkylines.Core.Utilities;

namespace OpenSkylines.Tests
{
    /// <summary>Coastal floods and storm surges (issue #345): the surge climate, forecasts and warnings, the disaster's life against a world, the response, saving.</summary>
    public class CoastalFloodTests
    {
        const long Start = 1_800_000_000_000L;   // a calendar time in 2027
        const long Hour = DisasterTime.Hour;

        /// <summary>A coast with a tide of a metre either way, homes from 1.2 m above the sea, a levee crest at 2.5 m; records what was asked.</summary>
        sealed class FakeWorld : ICoastalFloodWorld
        {
            public SurgeClimate Climate { get; set; } = SurgeClimate.Atlantic;
            public float TideM = 1f, FloodFromM = 1.2f, CrestM = float.NaN;
            public readonly List<CoastalFloodNotice> Notices = new List<CoastalFloodNotice>();
            public readonly List<SurgeWarning> Levels = new List<SurgeWarning>();
            public int Raised, GatesClosedCalls, GatesOpened, Households = 10, People = 25;
            public long ShelterPaid;

            public float TideAtM(long calendarMs) => TideM;

            public void Thresholds(Disaster d, CoastalSurge s, out float floodFromM, out float defenceCrestM)
            {
                floodFromM = FloodFromM;
                defenceCrestM = CrestM;
            }

            public int RaiseSea(Disaster d, CoastalSurge s, long nowMs)
            {
                Raised++;
                return 42;
            }

            public float SeaNowM(CoastalSurge s, long nowMs) => TideM + s.SurgeM;
            public float FloodDepthM(float x, float z) => 1f;

            public void CloseGates(Disaster d, CoastalSurge s)
            {
                GatesClosedCalls++;
                s.ClosedGates.Add((3, 0));
            }

            public void OpenGates(CoastalSurge s)
            {
                GatesOpened += s.ClosedGates.Count;
                s.ClosedGates.Clear();
            }

            public void CountEvacuees(Disaster d, CoastalSurge s)
            {
                s.EvacuatedHouseholds = Households;
                s.EvacuatedPeople = People;
            }

            public void PayShelter(long cents) => ShelterPaid += cents;
            public DisasterToll Losses(Disaster d, CoastalSurge s) => new DisasterToll { Damaged = 4, CostCents = 1_000_00 };

            public void Notice(Disaster d, CoastalSurge s, CoastalFloodNotice what, long nowMs)
            {
                Notices.Add(what);
                if (what == CoastalFloodNotice.Forecast) Levels.Add(s.Level);
            }
        }

        FakeWorld m_World;

        [SetUp]
        public void SetUp()
        {
            m_World = new FakeWorld();
            CoastalFloodKind.World = m_World;
        }

        [TearDown]
        public void TearDown() => CoastalFloodKind.World = null;

        static DisasterScheduler Scheduler()
        {
            var registry = new DisasterRegistry();
            registry.Register(new CoastalFloodKind());
            var site = new DisasterSite(-5000, -5000, 5000, 5000);
            for (int k = -4; k <= 4; k++) site.Add(DisasterFeatures.Coast, k * 500f, 0f);
            return new DisasterScheduler(registry, 345) { Site = site };
        }

        static void StepTo(DisasterScheduler s, long from, long to)
        {
            for (long t = from; t <= to; t += Hour)
            {
                s.Step(t);
                CoastalFloodKind.StepComing(s, t);
            }
        }

        // ------------------------------------------------------------------ the climate

        [Test]
        public void TheAtlanticHasAboutOneStormWorthWatchingAYearAndAMetreOnceACentury()
        {
            SurgeClimate c = SurgeClimate.Atlantic;
            Assert.That(c.StormsPerYear, Is.EqualTo(1d).Within(0.01));
            Assert.That(c.ReturnLevelM(100), Is.InRange(0.9f, 1.1f));
            Assert.That(SurgeClimate.NorthSea.ReturnLevelM(100), Is.InRange(3.2f, 3.8f), "the German Bight's century surge");
            Assert.That(c.ReturnYears(c.ReturnLevelM(50)), Is.EqualTo(50d).Within(0.5));
            Assert.That(SurgeClimate.None.Active, Is.False);
            Assert.That(SurgeClimate.None.StormsPerYear, Is.EqualTo(0d));
        }

        [Test]
        public void StormsTimesTheirExceedanceGiveTheAnnualChance()
        {
            // Peaks over threshold and the Gumbel annual maximum agree: storms a year times the share over the T-year level is about 1/T.
            SurgeClimate c = SurgeClimate.Atlantic;
            const int draws = 200_000;
            float level = c.ReturnLevelM(20);
            var r = new DisasterRandom(12345);
            int over = 0;
            for (int k = 0; k < draws; k++)
            {
                if (c.SurgeFromDraw(r.NextDouble()) >= level) over++;
            }

            double perYear = c.StormsPerYear * over / draws;
            Assert.That(perYear, Is.EqualTo(-Math.Log(1 - 1d / 20)).Within(0.004));
        }

        [Test]
        public void SurgesAndSeveritiesMapBothWays()
        {
            SurgeClimate c = SurgeClimate.Atlantic;
            Assert.That(c.SurgeFromDraw(0), Is.EqualTo(c.ThresholdM));
            Assert.That(c.SurgeFromDraw(0.999_999_9), Is.LessThanOrEqualTo(c.MaxSurgeM));
            Assert.That(c.SurgeOf(0), Is.EqualTo(c.ThresholdM));
            Assert.That(c.SurgeOf(1), Is.EqualTo(c.MaxSurgeM).Within(1e-5));
            Assert.That(c.SurgeOf(c.SeverityOf(0.8f)), Is.EqualTo(0.8f).Within(1e-4));
        }

        // ------------------------------------------------------------------ forecasts and warnings

        [Test]
        public void TheWarningComparesThePeakWithTheLandAndTheDefences()
        {
            Assert.That(SurgeForecast.Level(0.5f, 1.2f, float.NaN), Is.EqualTo(SurgeWarning.None));
            Assert.That(SurgeForecast.Level(0.8f, 1.2f, float.NaN), Is.EqualTo(SurgeWarning.Watch));
            Assert.That(SurgeForecast.Level(1.3f, 1.2f, float.NaN), Is.EqualTo(SurgeWarning.Warning));
            Assert.That(SurgeForecast.Level(2.3f, 1.2f, float.NaN), Is.EqualTo(SurgeWarning.Severe));
            Assert.That(SurgeForecast.Level(1.6f, 1.2f, 2.5f), Is.EqualTo(SurgeWarning.None), "the levee keeps it out");
            Assert.That(SurgeForecast.Level(2.2f, 1.2f, 2.5f), Is.EqualTo(SurgeWarning.Watch), "close to the crest");
            Assert.That(SurgeForecast.Level(2.6f, 1.2f, 2.5f), Is.EqualTo(SurgeWarning.Severe), "over the crest");
            Assert.That(SurgeForecast.Level(3f, float.NaN, float.NaN), Is.EqualTo(SurgeWarning.None), "nobody lives near");
        }

        [Test]
        public void ThePeakIsTheHighestTideWhileTheSurgeStandsPlusTheSurge()
        {
            Func<long, float> tide = t => (float)Math.Cos(2 * Math.PI * (t - Start) / (12.42 * Hour));
            float peak = SurgeForecast.PeakLevelM(tide, Start + 3 * Hour, Start + 9 * Hour, 0.5f);
            Assert.That(peak, Is.LessThan(1.5f - 0.1f), "the surge stands at low water");
            Assert.That(SurgeForecast.PeakLevelM(tide, Start, Start + 2 * Hour, 0.5f), Is.EqualTo(1.5f).Within(1e-4), "at high water");
            Assert.That(SurgeForecast.PeakLevelM(null, Start, Start, 0.7f), Is.EqualTo(0.7f));
        }

        [Test]
        public void WarningsGivenEarlySaveMoreDamage()
        {
            Assert.That(SurgeForecast.SavedPermille(0, false), Is.EqualTo(0));
            Assert.That(SurgeForecast.SavedPermille(1, false), Is.EqualTo(20));
            Assert.That(SurgeForecast.SavedPermille(6, false), Is.EqualTo(85));
            Assert.That(SurgeForecast.SavedPermille(48, false), Is.EqualTo(120));
            Assert.That(SurgeForecast.SavedPermille(48, true), Is.EqualTo(120 + SurgeForecast.EvacuationSavedPermille));
        }

        [Test]
        public void ForecastsComeAtTheirLeadsAndGetCloser()
        {
            var errors = new double[SurgeForecast.LeadsHours.Length];
            for (int run = 0; run < 400; run++)
            {
                CoastalSurge s = CoastalSurge.Of(1f, Start + 72 * Hour, 24);
                s.FloodFromM = 1.2f;
                var r = new DisasterRandom((ulong)run + 1);
                for (int k = 0; k < SurgeForecast.LeadsHours.Length; k++)
                {
                    long due = s.ArriveMs - (long)(SurgeForecast.LeadsHours[k] * Hour);
                    s.UpdateForecast(due - 1, t => 1f, ref r);
                    Assert.That(s.Forecasts, Is.EqualTo(k), "not before its time");
                    s.UpdateForecast(due, t => 1f, ref r);
                    Assert.That(s.Forecasts, Is.EqualTo(k + 1));
                    errors[k] += Math.Abs(s.ForecastM - s.SurgeM);
                }
            }

            Assert.That(errors[0], Is.GreaterThan(errors[errors.Length - 1] * 3), "three days out is far rougher than three hours");
        }

        [Test]
        public void ShelterIsPaidByTheHourUntilThePeopleGoHome()
        {
            CoastalSurge s = CoastalSurge.Of(1f, Start, 24);
            s.Evacuated = true;
            s.EvacuatedPeople = 48;
            s.ShelteredToMs = Start;
            Assert.That(s.TakeShelterDue(Start + Hour / 2, Start + 100 * Hour), Is.EqualTo(0), "not a whole hour yet");
            Assert.That(s.TakeShelterDue(Start + 24 * Hour, Start + 100 * Hour), Is.EqualTo(48 * CoastalSurge.ShelterCentsPerPersonDay));
            Assert.That(s.TakeShelterDue(Start + 200 * Hour, Start + 36 * Hour), Is.EqualTo(48 * CoastalSurge.ShelterCentsPerPersonDay / 2), "home after 36 hours");
            Assert.That(s.TakeShelterDue(Start + 300 * Hour, Start + 36 * Hour), Is.EqualTo(0));
        }

        [Test]
        public void StationsAreTheNearestCoastSpacedApart()
        {
            var coast = new List<DisasterSpot>();
            for (int k = 0; k < 20; k++) coast.Add(new DisasterSpot(k * 250f, 0f));
            List<(float x, float z)> picked = CoastStations.Pick(coast, 0f, 0f, 2_600f, 1_000f, 12);
            Assert.That(picked.Select(p => p.x).ToArray(), Is.EqualTo(new[] { 0f, 1000f, 2000f }));
            List<(float x, float z)> far = CoastStations.Pick(coast, 0f, 50_000f, 1_000f, 1_000f, 12);
            Assert.That(far.Count, Is.EqualTo(1), "the nearest alone when none is in reach");
            Assert.That(CoastStations.Pick(null, 0, 0, 1, 1, 1), Is.Empty);
        }

        [Test]
        public void AWarnedBuildingIsChargedLess()
        {
            var plain = new FloodDamageRecord();
            var warned = new FloodDamageRecord();
            FloodCharge a = FloodDamage.Step(ref plain, DamageUse.Homes, 100, 1000, Start);
            FloodCharge b = FloodDamage.Step(ref warned, DamageUse.Homes, 100, 1000, Start, savedPermille: 120);
            Assert.That(b.DamageCents, Is.EqualTo(a.DamageCents * 880 / 1000));
            var road = new FloodDamageRecord();
            var road2 = new FloodDamageRecord();
            Assert.That(FloodDamage.Step(ref road, DamageUse.Road, 100, 500, Start, savedPermille: 120).DamageCents,
                Is.EqualTo(FloodDamage.Step(ref road2, DamageUse.Road, 100, 500, Start).DamageCents), "streets cannot be carried upstairs");
        }

        // ------------------------------------------------------------------ the disaster

        [Test]
        public void ACoastalFloodIsForecastWarnedStrikesAndRecedes()
        {
            DisasterScheduler s = Scheduler();
            m_World.FloodFromM = 0.9f;
            double severity = SurgeClimate.Atlantic.SeverityOf(1.2f);   // 1.2 m on a metre of tide: 1.3 m over doorsteps at 0.9 m
            Disaster d = s.Start(CoastalFloodKind.KindId, severity, null, DisasterOrigin.ByHand, Start, out string reason);
            Assert.That(d, Is.Not.Null, reason);
            CoastalSurge surge = CoastalFloodKind.SurgeOf(d);
            Assert.That(surge, Is.Not.Null);
            Assert.That(surge.SurgeM, Is.EqualTo(1.2f).Within(1e-4));
            Assert.That(surge.Stations.Count, Is.GreaterThan(1), "along the coast");
            Assert.That(surge.Forecasts, Is.EqualTo(1), "seen three days out");
            Assert.That(d.ImpactMs - Start, Is.EqualTo(72 * Hour));

            StepTo(s, Start, d.ImpactMs - Hour);
            Assert.That(surge.Forecasts, Is.EqualTo(SurgeForecast.LeadsHours.Length));
            Assert.That(surge.Level, Is.EqualTo(SurgeWarning.Severe), "the last forecast is over a metre above the doorsteps");
            Assert.That(d.Warned, Is.True);
            Assert.That(m_World.GatesClosedCalls, Is.EqualTo(1), "the gates are closed once");
            Assert.That(m_World.Levels, Has.Member(SurgeWarning.Severe));
            Assert.That(m_World.Raised, Is.EqualTo(0));

            Assert.That(CoastalFloodKind.Evacuate(d, d.ImpactMs - Hour), Is.True);
            Assert.That(CoastalFloodKind.Evacuate(d, d.ImpactMs - Hour), Is.False, "once");

            StepTo(s, d.ImpactMs, d.ImpactMs + Hour);
            Assert.That(d.Phase, Is.EqualTo(DisasterPhase.Impact));
            Assert.That(m_World.Raised, Is.EqualTo(1));
            Assert.That(surge.HighWaterId, Is.EqualTo(42));
            Assert.That(m_World.Notices, Has.Member(CoastalFloodNotice.Arrives));
            Assert.That(CoastalFloodKind.SavedPermille(s.Active), Is.EqualTo(120 + SurgeForecast.EvacuationSavedPermille), "warned days ahead, and evacuated");
            Assert.That(d.IntensityAt(d.Place.X, d.Place.Z, d.ImpactMs + Hour), Is.EqualTo(0.5f).Within(1e-5), "a metre of the two");

            StepTo(s, d.ImpactMs + 2 * Hour, d.AftermathMs + Hour);
            Assert.That(d.Phase, Is.EqualTo(DisasterPhase.Aftermath));
            Assert.That(m_World.GatesOpened, Is.EqualTo(1), "opened again");
            Assert.That(d.Toll.Damaged, Is.EqualTo(4));
            Assert.That(d.Toll.Evacuated, Is.EqualTo(25));
            Assert.That(m_World.ShelterPaid, Is.GreaterThan(0));
            Assert.That(d.Toll.CostCents, Is.EqualTo(1_000_00 + surge.ShelterCents));
            Assert.That(surge.PeakSeenM, Is.EqualTo(2.2f).Within(1e-4));
            Assert.That(m_World.Notices.Last(), Is.EqualTo(CoastalFloodNotice.Receded));
            Assert.That(CoastalFloodKind.SavedPermille(s.Active), Is.EqualTo(0), "only while it strikes");
        }

        [Test]
        public void ASmallSurgeBehindAHighLeveeWarnsNobody()
        {
            m_World.CrestM = 4f;
            m_World.TideM = 0f;
            DisasterScheduler s = Scheduler();
            Disaster d = s.Start(CoastalFloodKind.KindId, 0.05, null, DisasterOrigin.ByHand, Start, out _);
            StepTo(s, Start, d.AftermathMs);
            CoastalSurge surge = CoastalFloodKind.SurgeOf(d);
            Assert.That(surge.Level, Is.EqualTo(SurgeWarning.None));
            Assert.That(d.Warned, Is.False);
            Assert.That(m_World.GatesClosedCalls, Is.EqualTo(0));
            Assert.That(CoastalFloodKind.SavedPermille(new[] { d }), Is.EqualTo(0));
        }

        [Test]
        public void ASurgeAStormSetsOffComesWithinHours()
        {
            DisasterScheduler s = Scheduler();
            Disaster d = s.StartChained(null, CoastalFloodKind.KindId, 0.5, null, Start);
            Assert.That(d, Is.Not.Null);
            Assert.That(d.ImpactMs - Start, Is.EqualTo(CoastalFloodKind.ChainedLeadMs));
            Assert.That(d.OverMs - d.AftermathMs, Is.EqualTo(2 * DisasterTime.Day));
            CoastalSurge surge = CoastalFloodKind.SurgeOf(d);
            Assert.That(surge.ArriveMs, Is.EqualTo(d.ImpactMs));
            Assert.That(surge.Forecasts, Is.EqualTo(5), "the forecasts up to six hours out at once");
        }

        [Test]
        public void ItHappensOnlyOnACoastAndAboutOnceAYear()
        {
            var kind = new CoastalFloodKind();
            Assert.That(kind.Id, Is.EqualTo("flood.coastal"));
            Assert.That(kind.RateAt(new DisasterSite(0, 0, 1, 1)), Is.EqualTo(0d), "no coast");
            DisasterScheduler s = Scheduler();
            Assert.That(kind.RateAt(s.Site), Is.EqualTo(1d).Within(0.01));
            m_World.Climate = SurgeClimate.None;
            Assert.That(kind.RateAt(s.Site), Is.EqualTo(0d), "a sea without surges");
        }

        [Test]
        public void ForecastsAreTheSameEveryRun()
        {
            float[] Run()
            {
                SetUp();
                DisasterScheduler s = Scheduler();
                Disaster d = s.Start(CoastalFloodKind.KindId, 0.4, null, DisasterOrigin.ByHand, Start, out _);
                var seen = new List<float>();
                for (long t = Start; t < d.ImpactMs; t += Hour)
                {
                    s.Step(t);
                    CoastalFloodKind.StepComing(s, t);
                    seen.Add(CoastalFloodKind.SurgeOf(d).ForecastM);
                }

                return seen.ToArray();
            }

            Assert.That(Run(), Is.EqualTo(Run()));
        }

        [Test]
        public void ItsStateIsSavedWithTheDisaster()
        {
            DisasterScheduler s = Scheduler();
            Disaster d = s.Start(CoastalFloodKind.KindId, 0.5, null, DisasterOrigin.ByHand, Start, out _);
            StepTo(s, Start, d.ImpactMs - 2 * Hour);
            CoastalFloodKind.Evacuate(d, d.ImpactMs - 2 * Hour);
            CoastalSurge before = CoastalFloodKind.SurgeOf(d);

            var ms = new MemoryStream();
            using (var w = new BinaryWriter(ms, System.Text.Encoding.UTF8, true)) s.Write(w);
            ms.Position = 0;
            DisasterScheduler loaded = Scheduler();
            using (var r = new BinaryReader(ms)) loaded.Read(r);

            CoastalSurge after = CoastalFloodKind.SurgeOf(loaded.Get(d.Id));
            Assert.That(after, Is.Not.Null);
            Assert.That(after.SurgeM, Is.EqualTo(before.SurgeM));
            Assert.That(after.ArriveMs, Is.EqualTo(before.ArriveMs));
            Assert.That(after.ForecastM, Is.EqualTo(before.ForecastM));
            Assert.That(after.Level, Is.EqualTo(before.Level));
            Assert.That(after.Forecasts, Is.EqualTo(before.Forecasts));
            Assert.That(after.WarnedAtMs, Is.EqualTo(before.WarnedAtMs));
            Assert.That(after.Stations, Is.EqualTo(before.Stations));
            Assert.That(after.ClosedGates, Is.EqualTo(before.ClosedGates));
            Assert.That(after.GatesClosed, Is.EqualTo(before.GatesClosed));
            Assert.That(after.Evacuated, Is.True);
            Assert.That(after.EvacuatedPeople, Is.EqualTo(25));
            Assert.That(after.ShelteredToMs, Is.EqualTo(before.ShelteredToMs));
        }
    }
}
