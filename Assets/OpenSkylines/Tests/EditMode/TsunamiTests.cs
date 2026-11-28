using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Disasters;
using OpenSkylines.Core.Terrain;

namespace OpenSkylines.Tests
{
    /// <summary>Tsunamis (issue #352): heights, reach and timing, the coast and its stations, the waves in the play-time water, flood walls, the warning and the people, the disaster kind, saving.</summary>
    public class TsunamiTests
    {
        const int N = 201;
        const float Cell = 10f;

        // The sea in the west (10 m deep), a beach rising 10 cm a sample from i = 20: 4 m at i = 60, 13 m at i = 150.
        static float Beach(int i, int j) => i < 20 ? -10f : (i - 20) * 0.1f;

        static bool Sea(int i, int j) => Beach(i, j) < 0f;

        static TsunamiRequest FromWest(float mw = 8.8f, double km = 200) => new TsunamiRequest
        {
            Cause = TsunamiCause.Earthquake, StartMs = 0, SourceX = (float)(-km * 1000), SourceZ = N * Cell / 2, Magnitude = mw,
        };

        static Tsunami Plan(TsunamiRequest req, Func<int, int, bool> sea = null) =>
            TsunamiPlanner.Plan(req, N, N, 0f, 0f, Cell, sea ?? Sea, 0f, 1f);

        /// <summary>Steps the waves every 10 minutes up to a time.</summary>
        static void Run(Tsunami t, PlayWater water, long untilMs, ref long now, float tide = 0f)
        {
            while (now < untilMs)
            {
                now = Math.Min(untilMs, now + 600_000);
                t.Step(now, water, tide);
            }
        }

        [Test]
        public void HeightReachTravelAndPeriodFollowThePublishedRules()
        {
            // Abe (1981): log H = Mw - log Δ - 5.55.
            Assert.That(TsunamiPlanner.HeightFromMagnitude(8.5, 250), Is.EqualTo(Math.Pow(10, 8.5 - Math.Log10(250) - 5.55)).Within(1e-4));
            Assert.That(TsunamiPlanner.HeightFromMagnitude(7.0, 200), Is.LessThan(TsunamiPlanner.MinHeightM), "a magnitude 7 far away floods nothing");
            Assert.That(TsunamiPlanner.HeightFromMagnitude(8, 10), Is.EqualTo(TsunamiPlanner.HeightFromMagnitude(8, 50)), "closer than 50 km counts as 50");
            Assert.That(TsunamiPlanner.HeightFromMagnitude(9.5, 50), Is.EqualTo(TsunamiPlanner.MaxHeightM));

            // Hills and Mader (1997): X = 0.06 H^(4/3) / n².
            Assert.That(TsunamiPlanner.InlandReachM(10), Is.EqualTo(0.06 * Math.Pow(10, 4 / 3d) / (0.025 * 0.025)).Within(1));
            Assert.That(TsunamiPlanner.InlandReachM(5), Is.LessThan(TsunamiPlanner.InlandReachM(10)));
            Assert.That(TsunamiPlanner.InlandReachM(100), Is.EqualTo(TsunamiPlanner.MaxInlandM));

            // 200 m/s over the ocean, 25 m/s over the last 20 km: Lisbon's 1755 waves took about 40 minutes from some 200 km.
            Assert.That(TsunamiPlanner.TravelS(200_000), Is.EqualTo(180_000 / 200d + 20_000 / 25d).Within(1e-6));
            Assert.That(TsunamiPlanner.TravelS(250_000) / 60, Is.InRange(30, 45));
            Assert.That(TsunamiPlanner.PeriodFor(7), Is.EqualTo(600).Within(1e-6));
            Assert.That(TsunamiPlanner.PeriodFor(9), Is.GreaterThan(TsunamiPlanner.PeriodFor(8)));

            Assert.That(TsunamiPlanner.Generates(7.5, 20, atSea: true), Is.True);
            Assert.That(TsunamiPlanner.Generates(7.5, 20, atSea: false), Is.False, "a quake under land moves no sea");
            Assert.That(TsunamiPlanner.Generates(6.0, 20, atSea: true), Is.False);
            Assert.That(TsunamiPlanner.Generates(8.0, 150, atSea: true), Is.False, "too deep to lift the sea floor");
        }

        [Test]
        public void TheCoastIsLandBesideTheOpenSeaNotALake()
        {
            // A lake below sea level inland (i 120 to 125) is not the open sea.
            bool sea(int i, int j) => Sea(i, j) || i >= 120 && i <= 125 && j >= 100 && j <= 105;
            List<TsunamiPlanner.CoastCell> coast = TsunamiPlanner.FindCoast(N, N, sea);
            Assert.That(coast.Count, Is.EqualTo(N), "one coast cell a row, along i = 20");
            Assert.That(coast.All(c => c.I == 20), Is.True);
            Assert.That(coast.All(c => c.SeaI == 19 && c.SeaJ == c.J), Is.True, "seeded in the sea beside it");
            Assert.That(coast.All(c => c.Nx < -0.8f), Is.True, "facing west, out to sea");
            Assert.That(TsunamiPlanner.SeawardOf(coast).x, Is.LessThan(-0.99f));

            Assert.That(TsunamiPlanner.FindCoast(N, N, (i, j) => false), Is.Empty, "an inland map has no coast");
            Assert.That(Plan(FromWest(), (i, j) => false).Stations, Is.Empty, "and no tsunami floods it");
        }

        [Test]
        public void StationsAlongTheCoastGetHeightReachAndArrival()
        {
            Tsunami t = Plan(FromWest());
            Assert.That(t.Stations.Count, Is.InRange(2, TsunamiPlanner.MaxStations));
            foreach (TsunamiStation s in t.Stations)
            {
                Assert.That(s.I, Is.EqualTo(19), "the body gathers from the sea");
                Assert.That(t.Stations.Where(o => o != s).All(o => Math.Max(Math.Abs(o.I - s.I), Math.Abs(o.J - s.J)) > s.Radius), Is.True,
                    "no station's sea sample in another's extent");
                float abe = TsunamiPlanner.HeightFromMagnitude(8.8, Math.Sqrt(Math.Pow(s.X + 200_000, 2) + Math.Pow(s.Z - N * Cell / 2, 2)) / 1000);
                Assert.That(s.HeightM, Is.InRange(0.85f * abe, abe + 0.01f), "Abe's height, a little less where the coast turns");
                Assert.That(s.InlandM, Is.EqualTo(TsunamiPlanner.InlandReachM(s.HeightM)).Within(0.01f));
                Assert.That(s.Radius * Cell, Is.GreaterThanOrEqualTo(s.InlandM));
                Assert.That(s.ArrivalS, Is.EqualTo(TsunamiPlanner.TravelS(Math.Sqrt(Math.Pow(s.X + 200_000, 2) + Math.Pow(s.Z - N * Cell / 2, 2)))).Within(1e-3));
            }

            Assert.That(t.HeightM, Is.InRange(8f, 10f), "Mw 8.8 at 200 km: about 9 m");
            Assert.That(t.FirstArrivalS, Is.EqualTo(TsunamiPlanner.TravelS(200_000)).Within(5));
            Assert.That(t.Waves, Is.EqualTo(3));
            Assert.That(t.PeriodS, Is.EqualTo(TsunamiPlanner.PeriodFor(8.8)).Within(1e-3));
            Assert.That(t.Felt, Is.True, "a great quake 200 km out is felt on the coast");

            // The coast facing away from the source gets less: the same quake from the east (behind the land).
            TsunamiRequest east = FromWest();
            east.SourceX = 200_000 + N * Cell;
            Tsunami lee = Plan(east);
            Assert.That(lee.HeightM, Is.LessThan(t.HeightM * 0.5f));

            // Without a magnitude, a height at the nearest coast.
            TsunamiRequest given = FromWest(float.NaN);
            given.HeightM = 4f;
            Assert.That(Plan(given).HeightM, Is.EqualTo(4f).Within(0.01f));

            // The same request plans the same tsunami.
            Tsunami again = Plan(FromWest());
            Assert.That(again.Stations.Select(s => (s.I, s.J, s.HeightM, s.ArrivalS)), Is.EqualTo(t.Stations.Select(s => (s.I, s.J, s.HeightM, s.ArrivalS))));
        }

        [Test]
        public void TheSecondWaveIsTheLargestAndEachStandsLongEnoughToBeSeen()
        {
            Tsunami t = Plan(FromWest());
            TsunamiStation s = t.Stations[0];
            long At(double seconds) => (long)((s.ArrivalS + seconds) * 1000);
            Assert.That(t.ShareAt(s, At(-1)), Is.Zero);
            Assert.That(t.ShareAt(s, At(t.RiseS + 1)), Is.EqualTo(Tsunami.WaveShares[0]).Within(1e-6));
            Assert.That(t.ShareAt(s, At(t.PeriodS + t.RiseS + 1)), Is.EqualTo(1).Within(1e-6), "the second wave, full height");
            Assert.That(t.ShareAt(s, At(2 * t.PeriodS + t.RiseS + 1)), Is.EqualTo(Tsunami.WaveShares[2]).Within(1e-6), "the third, lower");
            Assert.That(t.HoldS, Is.GreaterThanOrEqualTo(600), "at the top longer than a utility solve");
            Assert.That(t.ShareAt(s, (long)(t.EndS * 1000) + 1), Is.Zero);
            Assert.That(t.LevelAt(s, At(t.PeriodS + t.RiseS + 1), 0.5f), Is.EqualTo(0.5f + s.HeightM).Within(1e-4f), "on top of the tide");
            Assert.That(t.LevelAt(s, At(-1), 0.5f), Is.EqualTo(0f), "no wave: the mean sea level");
            Assert.That(t.PeakLevel(s), Is.EqualTo(1f + s.HeightM).Within(1e-4f), "the worst at the highest tide");
        }

        [Test]
        public void TheWavesFloodTheLowCoastAFloodWallHoldsThemAndTheyGo()
        {
            var water = new PlayWater(N, N, 0f, 0f, Cell, Beach);
            Tsunami t = Plan(FromWest());
            TsunamiStation s = t.Stations.OrderBy(x => Math.Abs(x.J - N / 2)).First();
            long now = 0;

            Run(t, water, (long)(s.ArrivalS * 1000) - 1, ref now);
            Assert.That(water.Count, Is.Zero, "nothing before the first wave");

            // The second wave at its top.
            Run(t, water, (long)((s.ArrivalS + t.PeriodS + t.RiseS + 60) * 1000), ref now);
            Assert.That(s.BodyId, Is.GreaterThan(0));
            Assert.That(t.Arrived, Is.True);
            List<TsunamiEvent> events = t.TakeEvents();
            Assert.That(events.Count(e => e.Kind == TsunamiEventKind.FirstWave), Is.EqualTo(1));
            Assert.That(events.Count(e => e.Kind == TsunamiEventKind.Reached), Is.EqualTo(t.Stations.Count));
            WaterBody body = water.Get(s.BodyId);
            Assert.That(body.Kind, Is.EqualTo(WaterBodyKind.Flood));
            Assert.That(body.Level, Is.EqualTo(s.HeightM).Within(1e-3f));
            int dryFrom = 20 + (int)Math.Ceiling(s.HeightM / 0.1f);
            Assert.That(water.BodyAt(60, s.J), Is.Not.Zero, "4 m up the beach is under the wave");
            Assert.That(DamSafetyWorks.WaveSurfaceAt(water, 60, s.J), Is.EqualTo(body.Level).Within(1e-4f), "flood damage reads it as any flood");
            Assert.That(water.BodyAt(dryFrom + 2, s.J), Is.Zero, "above the run-up it stays dry");

            // Between the waves the land drains.
            Run(t, water, (long)((s.ArrivalS + t.PeriodS * 2 - 1) * 1000), ref now);
            Assert.That(water.BodyAt(60, s.J), Is.Zero);

            // After the last wave the water goes.
            Run(t, water, (long)(t.EndS * 1000) + 600_000, ref now);
            Assert.That(t.HasWater, Is.False);
            Assert.That(t.Over(now), Is.True);
            Assert.That(water.Count, Is.Zero);
            Assert.That(t.TakeEvents().Any(e => e.Kind == TsunamiEventKind.Over), Is.True);

            // A flood wall 12 m high along i = 40 holds the same waves.
            var walled = new PlayWater(N, N, 0f, 0f, Cell, Beach);
            walled.SetCrests(Enumerable.Range(0, N).Select(j => (40, j, 12f)));
            Tsunami u = Plan(FromWest());
            TsunamiStation us = u.Stations.OrderBy(x => Math.Abs(x.J - N / 2)).First();
            long then = 0;
            Run(u, walled, (long)((us.ArrivalS + u.PeriodS + u.RiseS + 60) * 1000), ref then);
            Assert.That(walled.BodyAt(30, us.J), Is.Not.Zero, "before the wall it floods");
            Assert.That(walled.BodyAt(60, us.J), Is.Zero, "behind the wall it stays dry");
        }

        [Test]
        public void WarningsAndTheFeltQuakeGetPeopleOutAndTheDepthCountsTheRest()
        {
            Tsunami t = Plan(FromWest());
            TsunamiStation s = t.Stations[0];
            t.Felt = false;
            Assert.That(TsunamiResponse.EvacuatedShare(t, s, 0, 0, false), Is.Zero, "no warning, nothing felt: nobody leaves");
            double alerts = TsunamiResponse.EvacuatedShare(t, s, 0.4, 1800, false);
            double sirens = TsunamiResponse.EvacuatedShare(t, s, 1, 1800, true);
            double late = TsunamiResponse.EvacuatedShare(t, s, 1, 300, true);
            Assert.That(sirens, Is.EqualTo(0.9).Within(1e-9));
            Assert.That(alerts, Is.LessThan(sirens));
            Assert.That(late, Is.LessThan(sirens), "five minutes is too little to get everyone out");
            t.Felt = true;
            Assert.That(TsunamiResponse.EvacuatedShare(t, s, 0, 0, false), Is.GreaterThan(0), "those who felt the quake leave by themselves");

            Assert.That(TsunamiResponse.ForcePermille(0.4), Is.Zero);
            Assert.That(TsunamiResponse.ForcePermille(1), Is.InRange(50, 399), "a metre damages");
            Assert.That(TsunamiResponse.ForcePermille(3.5), Is.InRange(400, 899), "3.5 m makes a building unusable");
            Assert.That(TsunamiResponse.ForcePermille(6.5), Is.GreaterThanOrEqualTo(900), "6 m and more destroys it");

            Assert.That(TsunamiResponse.FatalShare(0.3), Is.Zero);
            Assert.That(TsunamiResponse.FatalShare(2), Is.LessThan(TsunamiResponse.FatalShare(6)));
            DisasterToll none = TsunamiResponse.Toll(new[] { (100, 4f), (50, 0f) }, 0);
            DisasterToll most = TsunamiResponse.Toll(new[] { (100, 4f), (50, 0f) }, 0.9);
            Assert.That(none.Deaths, Is.EqualTo((int)Math.Round(100 * TsunamiResponse.FatalShare(4))));
            Assert.That(none.Evacuated, Is.Zero);
            Assert.That(most.Deaths, Is.LessThan(none.Deaths));
            Assert.That(most.Evacuated, Is.EqualTo(90), "dry homes do not count");
            Assert.That(TsunamiResponse.FeltAt(t, 1000), Is.False, "too far to feel");
        }

        [Test]
        public void ATsunamiSavesAndReadsBack()
        {
            var water = new PlayWater(N, N, 0f, 0f, Cell, Beach);
            Tsunami t = Plan(FromWest());
            long now = 0;
            Run(t, water, (long)((t.FirstArrivalS + 60) * 1000), ref now);
            t.WarningS = 300;
            using var ms = new MemoryStream();
            using (var w = new BinaryWriter(ms, System.Text.Encoding.UTF8, true)) t.Write(w);
            ms.Position = 0;
            Tsunami back = Tsunami.Read(new BinaryReader(ms));
            Assert.That(back.Stations.Count, Is.EqualTo(t.Stations.Count));
            Assert.That(back.Stations.Select(s => (s.X, s.Z, s.I, s.J, s.HeightM, s.ArrivalS, s.Radius, s.BodyId)),
                Is.EqualTo(t.Stations.Select(s => (s.X, s.Z, s.I, s.J, s.HeightM, s.ArrivalS, s.Radius, s.BodyId))));
            Assert.That((back.Cause, back.Magnitude, back.PeriodS, back.Waves, back.WarningS, back.Felt, back.Arrived, back.SeaLevel, back.TideRiseM),
                Is.EqualTo((t.Cause, t.Magnitude, t.PeriodS, t.Waves, t.WarningS, t.Felt, t.Arrived, t.SeaLevel, t.TideRiseM)));
            Assert.That(back.EndS, Is.EqualTo(t.EndS).Within(1e-9));
        }

        // ------------------------------------------------------------------ the disaster

        sealed class World : ITsunamiWorld
        {
            public PlayWater Water { get; } = new PlayWater(N, N, 0f, 0f, Cell, Beach);
            public bool IsSea(int i, int j) => Sea(i, j);
            public float SeaLevel => 0f;
            public float TideRiseM => 1f;
            public float TideAtM(long calendarMs) => 0f;
            public WarningReach Reach;
            public int Announced;
            public readonly List<TsunamiNotice> Notices = new List<TsunamiNotice>();

            /// <summary>Homes: (sample i, j, people).</summary>
            public readonly List<(int i, int j, int people)> Homes = new List<(int i, int j, int people)>();

            public void Announce(Disaster d, Tsunami t, long nowMs) => Announced++;
            public WarningReach ReachAt(float x, float z) => Reach;

            public void PeopleUnder(int bodyId, float level, List<(int people, float depthM)> into)
            {
                foreach ((int i, int j, int people) in Homes)
                {
                    float fill = Water.FillLevelAt(i, j, out int owner);
                    if (owner == bodyId && fill < level) into.Add((people, level - Beach(i, j)));
                }
            }

            /// <summary>Each home under the water is a building struck by its depth.</summary>
            public DisasterToll Damage(Disaster d, TsunamiStation s, float level)
            {
                var toll = new DisasterToll();
                foreach ((int i, int j, int _) in Homes)
                {
                    float fill = Water.FillLevelAt(i, j, out int owner);
                    if (owner == s.BodyId && fill < level && TsunamiResponse.ForcePermille(level - Beach(i, j)) >= 50) toll.Damaged++;
                }

                return toll;
            }

            public float FloodDepthM(float x, float z)
            {
                int i = Water.CellX(x), j = Water.CellZ(z);
                float s = Water.SurfaceAt(i, j);
                return float.IsNaN(s) ? 0f : Math.Max(0f, s - Beach(i, j));
            }

            public void Notice(Disaster d, Tsunami t, TsunamiNotice what, long nowMs) => Notices.Add(what);
        }

        static DisasterScheduler Scheduler()
        {
            var registry = new DisasterRegistry();
            registry.Register(new TsunamiKind());
            return new DisasterScheduler(registry, 2026) { Site = new DisasterSite(0, 0, (N - 1) * Cell, (N - 1) * Cell) };
        }

        /// <summary>Runs a scheduler every 10 minutes up to a time.</summary>
        static void Run(DisasterScheduler s, ref long now, long untilMs)
        {
            while (now < untilMs)
            {
                now = Math.Min(untilMs, now + 600_000);
                s.Step(now);
            }
        }

        [TearDown]
        public void TearDown() => TsunamiKind.World = null;

        [Test]
        public void TheDisasterStrikesWhenTheFirstWaveComesAndCountsThePeople()
        {
            var world = new World();
            world.Homes.Add((40, N / 2, 120));    // 2 m up the beach
            world.Homes.Add((190, N / 2, 80));    // 17 m up: dry
            TsunamiKind.World = world;
            DisasterScheduler s = Scheduler();
            long now = 0;
            s.Step(now);

            // Set off on land (a coast spot): the earthquake is far out to sea, west (Mw 8.7: waves of 4 to 12 m).
            Disaster d = s.Start(DisasterIds.Tsunami, 0.8, new DisasterPlace(1000, 1000), DisasterOrigin.ByHand, now, out string reason);
            Assert.That(reason, Is.Null);
            var t = d.Data as Tsunami;
            Assert.That(t, Is.Not.Null);
            Assert.That(t.SourceX, Is.LessThan(-100_000f), "out to sea");
            Assert.That(t.Magnitude, Is.EqualTo((float)TsunamiKind.MagnitudeOf(0.8)).Within(1e-4f));
            Assert.That(t.Stations, Is.Not.Empty);
            Assert.That(d.Phase, Is.EqualTo(DisasterPhase.Warning), "the waves are travelling");
            Assert.That(d.ImpactMs, Is.EqualTo((long)Math.Ceiling(t.FirstArrivalS * 1000)));
            Assert.That(d.AftermathMs, Is.EqualTo((long)Math.Ceiling(t.EndS * 1000)));
            Assert.That(world.Announced, Is.EqualTo(1), "the city's warnings hear of it");
            Assert.That(world.Notices, Is.EqualTo(new[] { TsunamiNotice.Coming }));

            Run(s, ref now, d.ImpactMs + 600_000);
            Assert.That(d.Phase, Is.EqualTo(DisasterPhase.Impact));
            Assert.That(world.Notices, Has.Member(TsunamiNotice.FirstWave));
            Assert.That(TsunamiKind.AnyWater(s), Is.True);
            Assert.That(d.Toll.IsZero, Is.True, "counted at the largest wave, the second");

            // The second wave: the intensity reads the water's depth; the people and what the water broke are counted.
            TsunamiStation mid = t.Stations.OrderBy(x => Math.Abs(x.J - N / 2)).First();
            Run(s, ref now, (long)((mid.ArrivalS + t.PeriodS + t.RiseS + 60) * 1000));
            Assert.That(d.IntensityAt(40 * Cell, mid.Z, now), Is.GreaterThan(0.3f));
            Assert.That(d.IntensityAt(190 * Cell, mid.Z, now), Is.Zero);
            Assert.That(mid.Counted, Is.True);
            Assert.That(d.Toll.Deaths + d.Toll.Injured + d.Toll.Evacuated, Is.GreaterThan(0), "the beach's people were counted");
            Assert.That(d.Toll.Deaths + d.Toll.Injured + d.Toll.Evacuated, Is.LessThanOrEqualTo(120), "only those under the water");
            Assert.That(d.Toll.Damaged, Is.EqualTo(1), "the home on the beach was struck, the one up the hill not");

            Run(s, ref now, d.AftermathMs + 600_000);
            Assert.That(d.Phase, Is.EqualTo(DisasterPhase.Aftermath));
            Assert.That(TsunamiKind.AnyWater(s), Is.False);
            Assert.That(world.Water.Count, Is.Zero, "the water has gone");
            Assert.That(world.Notices.Last(), Is.EqualTo(TsunamiNotice.Over));
            Run(s, ref now, d.OverMs + 1);
            Assert.That(s.Active, Is.Empty);
        }

        static DisasterToll TollWith(WarningReach reach)
        {
            var world = new World { Reach = reach };
            for (int j = 0; j < N; j += 10) world.Homes.Add((50, j, 100));
            TsunamiKind.World = world;
            DisasterScheduler s = Scheduler();
            long now = 0;
            s.Step(now);
            Disaster d = s.Start(DisasterIds.Tsunami, 0.9, new DisasterPlace(1000, 1000), DisasterOrigin.ByHand, now, out _);
            Run(s, ref now, d.AftermathMs + 600_000);
            return d.Toll;
        }

        [Test]
        public void AWarningWithSirensSavesLives()
        {
            DisasterToll unwarned = TollWith(default);
            DisasterToll warned = TollWith(new WarningReach(1, DisasterIds.Tsunami, 10_000, true, 0, 30 * 60_000));
            Assert.That(unwarned.Deaths, Is.GreaterThan(0));
            Assert.That(warned.Deaths, Is.LessThan(unwarned.Deaths));
            Assert.That(warned.Evacuated, Is.GreaterThan(unwarned.Evacuated));
            Assert.That(TollWith(default).Deaths, Is.EqualTo(unwarned.Deaths), "the same game, the same toll");
        }

        [Test]
        public void AnEarthquakeUnderTheSeaSetsOneOffAndOneUnderLandDoesNot()
        {
            var world = new World();
            TsunamiKind.World = world;
            DisasterScheduler s = Scheduler();
            s.Step(0);
            var offshore = new Earthquake { Id = 7, TimeMs = 0, X = -60_000, Z = 1000, DepthKm = 20, Magnitude = 8.2 };
            Disaster d = TsunamiKind.FromEarthquake(s, offshore, null, 0);
            Assert.That(d, Is.Not.Null);
            Assert.That(d.Origin, Is.EqualTo(DisasterOrigin.Chained));
            var t = (Tsunami)d.Data;
            Assert.That((t.SourceX, t.SourceZ), Is.EqualTo((-60_000f, 1000f)), "from the epicentre");
            Assert.That(t.Magnitude, Is.EqualTo(8.2f).Within(1e-4f));
            Assert.That(t.Felt, Is.True);
            Assert.That(t.FirstArrivalS, Is.EqualTo(TsunamiPlanner.TravelS(60_000)).Within(30));

            var inland = new Earthquake { Id = 8, X = 1500, Z = 1000, DepthKm = 10, Magnitude = 8.2 };
            Assert.That(TsunamiKind.FromEarthquake(s, inland, null, 0), Is.Null);
            var small = new Earthquake { Id = 9, X = -60_000, Z = 1000, DepthKm = 10, Magnitude = 6.0 };
            Assert.That(TsunamiKind.FromEarthquake(s, small, null, 0), Is.Null);
        }

        [Test]
        public void TheDisasterSavesWithItsWavesAndGoesOnAfterLoading()
        {
            var world = new World();
            TsunamiKind.World = world;
            DisasterScheduler s = Scheduler();
            long now = 0;
            s.Step(now);
            Disaster d = s.Start(DisasterIds.Tsunami, 0.8, new DisasterPlace(1000, 1000), DisasterOrigin.ByHand, now, out _);
            Run(s, ref now, d.ImpactMs + 600_000);
            var t = (Tsunami)d.Data;

            using var ms = new MemoryStream();
            using (var w = new BinaryWriter(ms, System.Text.Encoding.UTF8, true)) s.Write(w);
            ms.Position = 0;
            DisasterScheduler loaded = Scheduler();
            loaded.Read(new BinaryReader(ms));
            Disaster back = loaded.Get(d.Id);
            Assert.That(back.Data, Is.InstanceOf<Tsunami>());
            var bt = (Tsunami)back.Data;
            Assert.That(bt.Stations.Select(x => x.BodyId), Is.EqualTo(t.Stations.Select(x => x.BodyId)), "its flood bodies, saved by the play-time water");
            Assert.That(bt.Arrived, Is.True);

            // The loaded game ends the same: the water goes.
            Run(loaded, ref now, back.AftermathMs + 600_000);
            Assert.That(world.Water.Count, Is.Zero);
        }

        [Test]
        public void ItsNoticesAreWorded()
        {
            Tsunami t = Plan(FromWest());
            Assert.That(TsunamiReadout.Body(t, TsunamiNotice.Coming, default, false), Does.Contain("magnitude"));
            Assert.That(TsunamiReadout.Body(t, TsunamiNotice.Over, new DisasterToll { Deaths = 3 }, false), Does.Contain("No warning"));
            Assert.That(TsunamiReadout.Body(t, TsunamiNotice.Over, new DisasterToll { Deaths = 3 }, true), Does.Not.Contain("No warning"));
            Assert.That(TsunamiReadout.Minutes(1800), Is.EqualTo("30 minutes"));
            Assert.That(TsunamiReadout.Describe(t), Does.Contain("Waves up to"));
            Assert.That(TsunamiReadout.Describe(Plan(FromWest(), (i, j) => false)), Does.Contain("floods nothing"));
            Assert.That(TsunamiReadout.Title(TsunamiNotice.FirstWave), Is.Not.Empty);
        }
    }
}
