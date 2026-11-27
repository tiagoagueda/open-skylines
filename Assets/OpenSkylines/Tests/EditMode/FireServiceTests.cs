using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using NUnit.Framework;
using OpenSkylines.Core;
using OpenSkylines.Core.Services;

namespace OpenSkylines.Tests
{
    /// <summary>Building fires and fire engines, pure part (issue #288, docs/design/SERVICES.md "Fire").</summary>
    public class FireServiceTests
    {
        const ulong Second = SimConstants.TicksPerSecond;

        static ServiceRegistry Registry(int engines = 1)
        {
            var r = new ServiceRegistry();
            r.Register(new ServiceCategory(FireRules.Category, "Fire and rescue"));
            r.Register(new ServiceType
            {
                Id = "fire.station", CategoryId = FireRules.Category, Capacity = 50000, RangeMetres = 3000,
                Effects = { new ServiceEffect(FireRules.Effect, 70) },
                Vehicles = new ServiceVehicles { Count = engines, Kind = "fire", LengthMetres = 8.5f, SpeedKmh = 36f, ServiceSeconds = 300 },
            });
            return r;
        }

        static ServiceDispatcher Dispatcher(CityFires fires, float stationX, int engines = 1)
        {
            ServiceRegistry r = Registry(engines);
            var d = new ServiceDispatcher();
            d.Handle(FireRules.Kind, fires);
            d.SetBuildings(new[] { new ServicePoint { Id = 1, TypeKey = r.Find("fire.station").Key, X = stationX, Z = 0, StaffingBp = 10_000, Open = true } }, r);
            return d;
        }

        /// <summary>Runs dispatcher and fires tick by tick, as the game does; returns the events.</summary>
        static List<FireEvent> Run(CityFires fires, ServiceDispatcher d, ulong from, ulong to, IReadOnlyList<FireSite> sites = null)
        {
            var events = new List<FireEvent>();
            for (ulong t = from; t <= to; t++)
            {
                d?.Update(t, null);
                fires.Step(t, d, () => sites ?? new FireSite[0], events);
            }

            return events;
        }

        static FireRiskCase House(int condition = 1000) => new FireRiskCase { ConditionPermille = condition, Floors = 2, HousingArea = 200 };

        [Test]
        public void RiskGrowsWithUseHeightAndDisrepairAndFallsWithCover()
        {
            int house = FireRules.DailyRiskPerMillion(House());
            Assert.That(house, Is.EqualTo(FireRules.BaseRiskPerMillionPerDay));
            FireRiskCase factory = House();
            factory.HousingArea = 0;
            factory.IndustryArea = 1000;
            Assert.That(FireRules.DailyRiskPerMillion(factory), Is.EqualTo(house * FireRules.IndustryRiskPercent / 100));
            FireRiskCase tower = House();
            tower.Floors = 12;
            Assert.That(FireRules.DailyRiskPerMillion(tower), Is.EqualTo(house * 180 / 100));
            Assert.That(FireRules.DailyRiskPerMillion(House(0)), Is.EqualTo(house * 3), "three times the risk falling down");
            FireRiskCase abandoned = House(0);
            abandoned.Abandoned = true;
            Assert.That(FireRules.DailyRiskPerMillion(abandoned), Is.GreaterThan(FireRules.DailyRiskPerMillion(House(0))));
            FireRiskCase covered = House();
            covered.Cover = 100;
            Assert.That(FireRules.DailyRiskPerMillion(covered), Is.EqualTo(house / 2));
        }

        [Test]
        public void RollsAreDeterministicAndSpread()
        {
            Assert.That(FireRules.Roll(7, 1, 100, 42), Is.EqualTo(FireRules.Roll(7, 1, 100, 42)));
            Assert.That(FireRules.Roll(7, 1, 100, 42), Is.Not.EqualTo(FireRules.Roll(7, 1, 101, 42)));
            int below = 0;
            for (ulong k = 1; k <= 10_000; k++)
            {
                if (FireRules.Roll(3, 9, 5, k) < FireRules.Whole / 10) below++;
            }

            Assert.That(below, Is.InRange(850, 1150), "about a tenth of rolls fall below a tenth");
        }

        [Test]
        public void AnEngineArrivesFightsTheFireAndItGoesOutWithLittleDamage()
        {
            var fires = new CityFires();
            ServiceDispatcher d = Dispatcher(fires, 100f);
            Assert.That(fires.Ignite(5, 0, 0, 120, d, 1), Is.True);
            Assert.That(fires.Ignite(5, 0, 0, 120, d, 1), Is.False, "already burning");
            List<FireEvent> events = Run(fires, d, 1, 600 * Second);
            Assert.That(fires.IsBurning(5), Is.False);
            FireEvent outEvent = events.Find(e => e.Kind == FireEventKind.Out);
            Assert.That(outEvent.Building, Is.EqualTo(5UL));
            Assert.That(outEvent.Lost, Is.False);
            Assert.That(outEvent.DamagePermille, Is.InRange(1, 300), "100 m away: there within a minute");
            Assert.That(fires.Stats.Extinguished, Is.EqualTo(1));
            Assert.That(d.Stats.Completed, Is.EqualTo(1), "the crew finished the call");
        }

        [Test]
        public void WithNoFireStationTheNeighboursBrigadeComesTooLateAndTheBuildingIsLost()
        {
            var fires = new CityFires();
            var d = new ServiceDispatcher();
            d.Handle(FireRules.Kind, fires);
            d.SetBuildings(new ServicePoint[0], Registry());
            fires.Ignite(5, 0, 0, 120, d, 1);
            List<FireEvent> events = Run(fires, d, 1, (ulong)(FireRules.RegionalResponseSeconds + 200) * Second);
            Assert.That(fires.Stats.Regional, Is.EqualTo(1));
            Assert.That(events.Exists(e => e.Kind == FireEventKind.Lost && e.Building == 5), Is.True);
            FireEvent outEvent = events.Find(e => e.Kind == FireEventKind.Out);
            Assert.That(outEvent.Lost, Is.True);
            Assert.That(fires.Count, Is.Zero);
        }

        [Test]
        public void ALostBuildingUnfoughtBurnsOutOnItsOwn()
        {
            var fires = new CityFires();
            fires.Ignite(5, 0, 0, 120, null, 1);
            ulong lostBy = (ulong)(FireRules.GrowSeconds + FireRules.DestroySeconds) * Second;
            List<FireEvent> events = Run(fires, null, 1, lostBy);
            Assert.That(events.Exists(e => e.Kind == FireEventKind.Lost), Is.True);
        }

        [Test]
        public void AFierceFireSpreadsToCloseNeighboursOnly()
        {
            var sites = new List<FireSite>
            {
                new FireSite { Id = 1, X = 0, Z = 0, Radius = 5, FightSeconds = 120 },
                new FireSite { Id = 2, X = 11, Z = 0, Radius = 5, FightSeconds = 120 },   // wall to wall
                new FireSite { Id = 3, X = 200, Z = 0, Radius = 5, FightSeconds = 120 },  // far away
            };
            int caught = 0;
            for (uint seed = 1; seed <= 20; seed++)
            {
                var fires = new CityFires { Seed = seed };
                fires.Ignite(1, 0, 0, 120, null, 1);
                List<FireEvent> events = Run(fires, null, 1, 2000 * Second, sites);
                if (events.Exists(e => e.Kind == FireEventKind.Spread && e.Building == 2 && e.From == 1)) caught++;
                Assert.That(events.Exists(e => e.Building == 3), Is.False, "200 m away never catches");
                Assert.That(fires.Stats.Spread, Is.EqualTo(events.FindAll(e => e.Kind == FireEventKind.Spread).Count));
            }

            Assert.That(caught, Is.InRange(3, 19), "the next-door house often, but not always, catches from an unfought fire");
        }

        [Test]
        public void ARemovedBuildingsFireEndsAndItsEngineTurnsBack()
        {
            var fires = new CityFires();
            ServiceDispatcher d = Dispatcher(fires, 2000f);
            fires.Ignite(5, 0, 0, 120, d, 1);
            Run(fires, d, 1, 10 * Second);
            Assert.That(fires.Remove(5, d, 10 * Second), Is.True);
            Assert.That(fires.Count, Is.Zero);
            Run(fires, d, 10 * Second + 1, 600 * Second);
            Assert.That(d.Stats.Completed, Is.Zero);
            Assert.That(d.Stats.Cancelled, Is.EqualTo(1));
        }

        [Test]
        public void FiresSurviveSaveAndLoadAndGoOnTheSame()
        {
            var a = new CityFires { Seed = 4 };
            ServiceDispatcher da = Dispatcher(a, 1500f);
            a.Ignite(5, 0, 0, 200, da, 1);
            a.Ignite(9, 40, 0, 200, da, 1);
            Run(a, da, 1, 30 * Second);

            byte[] firesBytes, dispatchBytes;
            using (var ms = new MemoryStream())
            using (var w = new BinaryWriter(ms))
            {
                a.Write(w);
                firesBytes = ms.ToArray();
            }

            using (var ms = new MemoryStream())
            using (var w = new BinaryWriter(ms))
            {
                da.Write(w);
                dispatchBytes = ms.ToArray();
            }

            var b = new CityFires { Seed = 4 };
            using (var r = new BinaryReader(new MemoryStream(firesBytes))) b.Read(r, CityFires.SaveVersion);
            ServiceDispatcher db = Dispatcher(b, 1500f);
            using (var r = new BinaryReader(new MemoryStream(dispatchBytes))) db.Read(r, ServiceDispatcher.SaveVersion);

            List<FireEvent> ea = Run(a, da, 30 * Second + 1, 900 * Second);
            List<FireEvent> eb = Run(b, db, 30 * Second + 1, 900 * Second);
            Assert.That(eb.Count, Is.EqualTo(ea.Count));
            for (int i = 0; i < ea.Count; i++)
            {
                Assert.That(eb[i].Kind, Is.EqualTo(ea[i].Kind));
                Assert.That(eb[i].Building, Is.EqualTo(ea[i].Building));
                Assert.That(eb[i].DamagePermille, Is.EqualTo(ea[i].DamagePermille));
            }

            Assert.That(b.Stats.Started, Is.EqualTo(a.Stats.Started));
        }

        [Test]
        public void FightTimeAndConditionAfterAreBounded()
        {
            Assert.That(FireRules.FightSeconds(0), Is.EqualTo(FireRules.MinFightSeconds));
            Assert.That(FireRules.FightSeconds(1e7f), Is.EqualTo(FireRules.MaxFightSeconds));
            Assert.That(FireRules.ConditionAfter(800, 300), Is.EqualTo(500));
            Assert.That(FireRules.ConditionAfter(200, 900), Is.Zero);
        }

        [Test]
        public void TheBasePackageDeclaresFireStationsWithEngines()
        {
            string packages = null;
            foreach (string start in new[] { TestContext.CurrentContext.TestDirectory, Directory.GetCurrentDirectory() })
            {
                for (string dir = Path.GetFullPath(start); dir != null && packages == null; dir = Path.GetDirectoryName(dir))
                {
                    string candidate = Path.Combine(dir, "Assets", "StreamingAssets", "Packages");
                    if (Directory.Exists(Path.Combine(candidate, "core.europe-services"))) packages = candidate;
                }
            }

            Assert.That(packages, Is.Not.Null, "packages folder");
            string pack = Path.Combine(packages, "core.europe-services");
            Assert.That(File.ReadAllText(Path.Combine(pack, "manifest.toml")), Does.Contain("\"services/fire.lua\""));
            string lua = File.ReadAllText(Path.Combine(pack, "services", "fire.lua"));
            Assert.That(lua, Does.Contain("category = \"fire\""));
            Assert.That(Regex.Matches(lua, "kind = \"fire\"").Count, Is.EqualTo(3), "every station has engines");
            Assert.That(Regex.Matches(lua, "fire = \\d+").Count, Is.EqualTo(3), "and the fire effect");
            foreach (Match m in Regex.Matches(lua, "\"(core\\.[a-z-]+)/([a-z0-9-]+)\""))
            {
                Assert.That(Directory.Exists(Path.Combine(packages, m.Groups[1].Value, "assets", m.Groups[2].Value)), Is.True, m.Value);
            }
        }
    }
}
