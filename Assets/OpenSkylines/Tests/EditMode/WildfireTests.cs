using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using OpenSkylines.Core;
using OpenSkylines.Core.Disasters;
using OpenSkylines.Core.Services;
using OpenSkylines.Core.Terrain.Layers;

namespace OpenSkylines.Tests
{
    /// <summary>Wildfires (issue #347): spreading by fuel, wind and slope, firebreaks, burning out and growing back, buildings, fire engines, rain, saves, the disaster kind.</summary>
    public class WildfireTests
    {
        const ulong Second = SimConstants.TicksPerSecond;
        const ulong Step = WildfireRules.StepSeconds * Second;

        /// <summary>A 2000 m map's fuel layer (16 m cells, 126 a side), filled by <paramref name="fuelAt"/>.</summary>
        static NumberLayer Fuel(System.Func<float, float, float> fuelAt)
        {
            var set = new NumberLayerSet(0f, 0f, 2000f, 2000f, 8f);
            NumberLayer fuel = FireRisk.Fuel(set);
            fuel.Fill(fuelAt);
            return fuel;
        }

        static WildfireWeather Weather(float danger, float windFrom = 0f, float windSpeed = 0f, float rain = 0f) =>
            new WildfireWeather { Danger = danger, WindFrom = windFrom, WindSpeed = windSpeed, RainMmPerHour = rain };

        /// <summary>Runs the fires (and the dispatcher, when given) from one step to another; returns the events.</summary>
        static List<WildfireEvent> Run(Wildfires fires, NumberLayer fuel, WildfireWeather weather, ulong from, ulong to,
            IReadOnlyList<FireSite> sites = null, ServiceDispatcher dispatcher = null, System.Func<float, float, float> heightAt = null, long today = 0)
        {
            var events = new List<WildfireEvent>();
            for (ulong t = from; t <= to; t++)
            {
                dispatcher?.Update(t, null);
                fires.Step(t, today, fuel, heightAt, weather, sites, dispatcher, events);
            }

            return events;
        }

        /// <summary>The cells burnt or burning, as (min, max) column and row.</summary>
        static void Extent(List<WildfireEvent> events, out int minI, out int maxI, out int minJ, out int maxJ)
        {
            minI = minJ = int.MaxValue;
            maxI = maxJ = int.MinValue;
            foreach (WildfireEvent e in events)
            {
                if (e.Kind != WildfireEventKind.CellCaught) continue;
                minI = System.Math.Min(minI, e.I);
                maxI = System.Math.Max(maxI, e.I);
                minJ = System.Math.Min(minJ, e.J);
                maxJ = System.Math.Max(maxJ, e.J);
            }
        }

        [Test]
        public void WindHelpsDownwindAndHoldsBackUpwind()
        {
            // From the north (0°): it blows towards the south, -Z.
            Assert.That(WildfireRules.WindFactor(0f, -1f, 0f, 10f), Is.EqualTo(2.5f).Within(1e-4));
            Assert.That(WildfireRules.WindFactor(0f, 1f, 0f, 10f), Is.EqualTo(WildfireRules.MinWindFactor).Within(1e-4));
            Assert.That(WildfireRules.WindFactor(1f, 0f, 0f, 10f), Is.EqualTo(1f).Within(1e-4), "across the wind");
            // From the west (270°): towards the east, +X.
            Assert.That(WildfireRules.WindFactor(1f, 0f, 270f, 4f), Is.EqualTo(1.6f).Within(1e-4));
            Assert.That(WildfireRules.WindFactor(1f, 0f, 270f, 0f), Is.EqualTo(1f));
            Assert.That(WildfireRules.WindFactor(1f, 0f, 270f, 40f), Is.EqualTo(WildfireRules.MaxWindFactor));
        }

        [Test]
        public void FireRunsUphillAndCreepsDown()
        {
            Assert.That(WildfireRules.SlopeFactor(0f, 16f), Is.EqualTo(1f));
            Assert.That(WildfireRules.SlopeFactor(4f, 16f), Is.EqualTo(1.75f).Within(1e-5));
            Assert.That(WildfireRules.SlopeFactor(-4f, 16f), Is.EqualTo(0.4f).Within(1e-5));
            Assert.That(WildfireRules.SlopeFactor(100f, 16f), Is.EqualTo(2.5f).Within(1e-5), "slopes count up to 50 %");
        }

        [Test]
        public void ChanceFollowsFuelAndDanger()
        {
            Assert.That(WildfireRules.SpreadChancePer10000(0.05f, 1f, 1f, 1f, false), Is.EqualTo(0), "too little to burn");
            Assert.That(WildfireRules.SpreadChancePer10000(1f, 0f, 1f, 1f, false), Is.EqualTo(0), "soaked");
            Assert.That(WildfireRules.SpreadChancePer10000(1f, 1f, 1f, 1f, false), Is.EqualTo(WildfireRules.BaseSpreadPer10000));
            Assert.That(WildfireRules.SpreadChancePer10000(1f, 0.5f, 1f, 1f, false), Is.EqualTo(WildfireRules.BaseSpreadPer10000 / 4));
            Assert.That(WildfireRules.SpreadChancePer10000(1f, 1f, 1f, 1f, true), Is.EqualTo(WildfireRules.BaseSpreadPer10000 * 70 / 100));
            Assert.That(WildfireRules.SpreadChancePer10000(1f, 1f, 4f, 3f, false), Is.EqualTo(9500), "never certain");
            Assert.That(WildfireRules.BurnSeconds(0f), Is.EqualTo(60));
            Assert.That(WildfireRules.BurnSeconds(1f), Is.EqualTo(360));
            Assert.That(WildfireRules.EnginesFor(0), Is.EqualTo(0));
            Assert.That(WildfireRules.EnginesFor(1), Is.EqualTo(1));
            Assert.That(WildfireRules.EnginesFor(25), Is.EqualTo(3));
            Assert.That(WildfireRules.EnginesFor(1000), Is.EqualTo(WildfireRules.MaxEngines));
        }

        [Test]
        public void NothingStartsWhereNothingBurns()
        {
            var fires = new Wildfires { Seed = 1 };
            NumberLayer fuel = Fuel((x, z) => x < 1000f ? 0.8f : 0f);
            Assert.That(fires.Start(fuel, 1500f, 1000f, 1, 0), Is.EqualTo(0));
            Assert.That(fires.Start(null, 500f, 1000f, 1, 0), Is.EqualTo(0));
            int id = fires.Start(fuel, 500f, 1000f, 1, 0, 2);
            Assert.That(id, Is.EqualTo(1));
            Assert.That(fires.BurningCount, Is.GreaterThan(1), "a fire two cells across");
            Assert.That(fires.Start(fuel, 500f, 1000f, 1, 0), Is.EqualTo(0), "that cell burns already");
            Assert.That(fires.Incident(id).Active);
        }

        [Test]
        public void TheWindDrivesTheFireDownwind()
        {
            var fires = new Wildfires { Seed = 7 };
            NumberLayer fuel = Fuel((x, z) => 0.8f);
            fires.Start(fuel, 1000f, 1000f, 1, 0);
            fires.Cell(63, 63);
            List<WildfireEvent> events = Run(fires, fuel, Weather(0.7f, 270f, 10f), 1, 600 * Second);
            Extent(events, out int minI, out int maxI, out int minJ, out int maxJ);
            int east = maxI - 63, west = 63 - minI;
            Assert.That(east, Is.GreaterThan(2), "it spread");
            Assert.That(east, Is.GreaterThan(west * 2), "a westerly drives it east");
        }

        [Test]
        public void ItStopsAtAGapWithNothingToBurn()
        {
            var fires = new Wildfires { Seed = 3 };
            // A firebreak two cells wide round x = 1200 (columns 75 and 76).
            NumberLayer fuel = Fuel((x, z) => x > 1190f && x < 1220f ? 0f : 0.9f);
            fires.Start(fuel, 1100f, 1000f, 1, 0, 2);
            List<WildfireEvent> events = Run(fires, fuel, Weather(0.9f, 270f, 12f), 1, 1800 * Second);
            Extent(events, out _, out int maxI, out _, out _);
            Assert.That(maxI, Is.GreaterThanOrEqualTo(73), "it reached the break");
            Assert.That(maxI, Is.LessThan(75), "and did not cross it");
        }

        [Test]
        public void ADampDayLetsItDieOutAndItLeavesBurntGroundThatGrowsBack()
        {
            var fires = new Wildfires { Seed = 11 };
            NumberLayer fuel = Fuel((x, z) => 0.5f);
            int id = fires.Start(fuel, 1000f, 1000f, 1, 0);
            List<WildfireEvent> events = Run(fires, fuel, Weather(0.08f), 1, 3600 * Second);
            Assert.That(fires.ActiveCount, Is.EqualTo(0), "out");
            Assert.That(events.Exists(e => e.Kind == WildfireEventKind.Out && e.Incident == id));
            WildfireIncident fire = fires.Incident(id);
            Assert.That(fire, Is.Not.Null, "kept in the history");
            Assert.That(fire.Active, Is.False);
            Assert.That(fire.CellsBurnt, Is.GreaterThanOrEqualTo(1).And.LessThan(30), "a small fire");
            Assert.That(fire.Hectares, Is.EqualTo(fire.CellsBurnt * 0.0256f).Within(1e-4));

            Assert.That(fires.FuelLeft(63, 63, 0), Is.EqualTo(0f), "burnt");
            Assert.That(fires.FuelLeft(63, 63, WildfireRules.RegrowDays / 2), Is.EqualTo(0.5f).Within(1e-3));
            Assert.That(fires.FuelAt(fuel, 63, 63, 0), Is.EqualTo(0f));
            Assert.That(fires.Start(fuel, 1000f, 1000f, 2, 0), Is.EqualTo(0), "nothing left there to burn");
            Assert.That(fires.Regrow(WildfireRules.RegrowDays - 1), Is.False);
            Assert.That(fires.Regrow(WildfireRules.RegrowDays), Is.True);
            Assert.That(fires.ScarCount, Is.EqualTo(0));
            Assert.That(fires.FuelLeft(63, 63, WildfireRules.RegrowDays), Is.EqualTo(1f));
        }

        [Test]
        public void ItSetsBuildingsItTouchesAlight()
        {
            var fires = new Wildfires { Seed = 5 };
            NumberLayer fuel = Fuel((x, z) => x < 1100f ? 0.9f : 0f);
            var sites = new[]
            {
                // Its footprint's edge 2 m from the last wooded cell's (centre 1088, edge 1096).
                new FireSite { Id = 42, X = 1104f, Z = 1000f, Radius = 6f, FightSeconds = 300 },
                new FireSite { Id = 44, X = 1120f, Z = 1000f, Radius = 6f, FightSeconds = 300 },
                new FireSite { Id = 43, X = 1600f, Z = 1000f, Radius = 6f, FightSeconds = 300 },
            };
            int id = fires.Start(fuel, 1000f, 1000f, 1, 0, 2);
            List<WildfireEvent> events = Run(fires, fuel, Weather(0.9f, 270f, 10f), 1, 1200 * Second, sites);
            Extent(events, out int dMinI, out int dMaxI, out int dMinJ, out int dMaxJ);
            Assert.That(events.Exists(e => e.Kind == WildfireEventKind.BuildingCaught && e.Building == 42),
                $"the house at the wood's edge (fire reached columns {dMinI}..{dMaxI}, rows {dMinJ}..{dMaxJ}; {events.Count} events)");
            Assert.That(events.Exists(e => e.Kind == WildfireEventKind.BuildingCaught && e.Building == 43), Is.False, "the one across the fields");
            Assert.That(events.Exists(e => e.Kind == WildfireEventKind.BuildingCaught && e.Building == 44), Is.False, "18 m from the wood: too far (its neighbour's fire may still reach it)");
            Assert.That(events.FindAll(e => e.Kind == WildfireEventKind.ReachedCity).Count, Is.EqualTo(1));
            Assert.That(fires.Incident(id).Buildings, Has.Member(42UL));
            Assert.That(fires.Incident(id).Buildings.Count, Is.EqualTo(1), "each building once");
        }

        static ServiceRegistry Registry(int engines)
        {
            var r = new ServiceRegistry();
            r.Register(new ServiceCategory(FireRules.Category, "Fire and rescue"));
            r.Register(new ServiceType
            {
                Id = "fire.station", CategoryId = FireRules.Category, Capacity = 50000, RangeMetres = 3000,
                Effects = { new ServiceEffect(FireRules.Effect, 70) },
                Vehicles = new ServiceVehicles { Count = engines, Kind = "fire", LengthMetres = 8.5f, SpeedKmh = 60f, ServiceSeconds = 300 },
            });
            return r;
        }

        static ServiceDispatcher Dispatcher(Wildfires fires, int engines)
        {
            ServiceRegistry r = Registry(engines);
            var d = new ServiceDispatcher();
            d.Handle(WildfireRules.Kind, fires);
            d.SetBuildings(new[] { new ServicePoint { Id = 1, TypeKey = r.Find("fire.station").Key, X = 900f, Z = 900f, StaffingBp = 10_000, Open = true } }, r);
            return d;
        }

        [Test]
        public void FireEnginesComeAndPutItOut()
        {
            NumberLayer fuel = Fuel((x, z) => 0.7f);
            WildfireWeather weather = Weather(0.55f, 270f, 4f);

            var unfought = new Wildfires { Seed = 21 };
            unfought.Start(fuel, 1000f, 1000f, 1, 0, 1);
            Run(unfought, fuel, weather, 1, 1500 * Second);

            var fought = new Wildfires { Seed = 21 };
            ServiceDispatcher d = Dispatcher(fought, 6);
            int id = fought.Start(fuel, 1000f, 1000f, 1, 0, 1);
            Run(fought, fuel, weather, 1, 1500 * Second, null, d);
            Assert.That(fought.Stats.CellsFought, Is.GreaterThan(0), "crews put cells out");
            Assert.That(d.Stats.Calls, Is.GreaterThan(0));
            Assert.That(fought.Stats.CellsBurnt + fought.BurningCount, Is.LessThan(unfought.Stats.CellsBurnt + unfought.BurningCount), "a smaller fire");
            WildfireIncident fire = fought.Incident(id);
            Assert.That(fire.Crews.Count, Is.LessThanOrEqualTo(WildfireRules.MaxEngines));
        }

        [Test]
        public void WithNoEnginesTheRegionComesAfterHalfAnHour()
        {
            NumberLayer fuel = Fuel((x, z) => 0.8f);
            var fires = new Wildfires { Seed = 2 };
            var none = new ServiceDispatcher();
            none.SetBuildings(new ServicePoint[0], Registry(1));
            int id = fires.Start(fuel, 1000f, 1000f, 1, 0, 2);
            Run(fires, fuel, Weather(0.6f), 1, (ulong)(WildfireRules.RegionalResponseSeconds - 10) * Second, null, none);
            Assert.That(fires.Incident(id).RegionalCells, Is.EqualTo(0));
            Assert.That(none.Stats.Calls, Is.EqualTo(0), "no engine to call");
            Run(fires, fuel, Weather(0.6f), (ulong)(WildfireRules.RegionalResponseSeconds - 10) * Second + 1, (ulong)(WildfireRules.RegionalResponseSeconds + 60) * Second, null, none);
            Assert.That(fires.Stats.RegionalCells, Is.GreaterThan(0));
        }

        [Test]
        public void HeavyRainPutsItOut()
        {
            NumberLayer fuel = Fuel((x, z) => 0.9f);
            var fires = new Wildfires { Seed = 9 };
            fires.Start(fuel, 1000f, 1000f, 1, 0, 3);
            Run(fires, fuel, Weather(0.9f), 1, 120 * Second);
            Assert.That(fires.BurningCount, Is.GreaterThan(10));
            Run(fires, fuel, Weather(0.05f, 0f, 0f, 8f), 120 * Second + 1, 600 * Second);
            Assert.That(fires.ActiveCount, Is.EqualTo(0));
        }

        [Test]
        public void ItRunsUphill()
        {
            NumberLayer fuel = Fuel((x, z) => 0.7f);
            var fires = new Wildfires { Seed = 13 };
            fires.Start(fuel, 1000f, 1000f, 1, 0);
            // The ground rises to the north, 30 %.
            List<WildfireEvent> events = Run(fires, fuel, Weather(0.6f), 1, 900 * Second, null, null, (x, z) => 0.3f * z);
            Extent(events, out _, out _, out int minJ, out int maxJ);
            Assert.That(maxJ - 63, Is.GreaterThan((63 - minJ) * 2), "up the slope");
        }

        [Test]
        public void SameSeedSameFireAndASavedFireGoesOnTheSame()
        {
            NumberLayer fuel = Fuel((x, z) => 0.3f + 0.5f * ((int)(x / 50f) % 2));
            WildfireWeather weather = Weather(0.75f, 200f, 7f);
            var a = new Wildfires { Seed = 99 };
            var b = new Wildfires { Seed = 99 };
            ServiceDispatcher da = Dispatcher(a, 2);
            ServiceDispatcher db = Dispatcher(b, 2);
            a.Start(fuel, 1000f, 1000f, 1, 0, 1);
            b.Start(fuel, 1000f, 1000f, 1, 0, 1);
            Run(a, fuel, weather, 1, 400 * Second, null, da);
            Run(b, fuel, weather, 1, 400 * Second, null, db);
            Assert.That(Bytes(a), Is.EqualTo(Bytes(b)));

            // Save b (and its dispatcher) mid-fire, load into c, and go on with both.
            var c = new Wildfires { Seed = 99 };
            using (var r = new BinaryReader(new MemoryStream(Bytes(b)))) c.Read(r, Wildfires.SaveVersion);
            Assert.That(Bytes(c), Is.EqualTo(Bytes(b)));
            ServiceDispatcher dc = Dispatcher(c, 2);
            using (var r = new BinaryReader(new MemoryStream(DispatchBytes(db)))) dc.Read(r, ServiceDispatcher.SaveVersion);
            Run(b, fuel, weather, 400 * Second + 1, 900 * Second, null, db);
            Run(c, fuel, weather, 400 * Second + 1, 900 * Second, null, dc);
            Assert.That(Bytes(c), Is.EqualTo(Bytes(b)));
            Assert.That(c.Stats.CellsBurnt, Is.GreaterThan(0));
        }

        static byte[] Bytes(Wildfires f)
        {
            using var s = new MemoryStream();
            using (var w = new BinaryWriter(s)) f.Write(w);
            return s.ToArray();
        }

        static byte[] DispatchBytes(ServiceDispatcher d)
        {
            using var s = new MemoryStream();
            using (var w = new BinaryWriter(s)) d.Write(w);
            return s.ToArray();
        }

        [Test]
        public void IgnitionsArePickedWhereThereIsMostFuel()
        {
            NumberLayer fuel = Fuel((x, z) => x < 400f ? 0.9f : x < 800f ? 0.2f : 0f);
            var fires = new Wildfires();
            Assert.That(fires.PickIgnition(fuel, 0, 0.5, out float x, out float z), Is.True);
            Assert.That(x, Is.LessThan(400f), "only where the fuel is at least 0.3");
            Assert.That(fires.PickIgnition(fuel, 0, 0.5, out float x2, out float z2), Is.True);
            Assert.That(x2, Is.EqualTo(x));
            Assert.That(z2, Is.EqualTo(z), "the same roll, the same cell");
            Assert.That(fires.PickIgnition(fuel, 0, 0.5, out _, out _, 1500f, 1500f, 200f), Is.False, "nothing near there");
            Assert.That(fires.PickIgnition(Fuel((p, q) => 0f), 0, 0.5, out _, out _), Is.False);
        }

        [Test]
        public void PaintShowsBurningAndBurntGround()
        {
            NumberLayer fuel = Fuel((x, z) => 0.8f);
            var fires = new Wildfires { Seed = 4 };
            fires.Start(fuel, 1000f, 1000f, 1, 0, 2);
            Run(fires, fuel, Weather(0.4f), 1, 400 * Second);
            var display = new NumberLayer("wildfire", NumberLayerKind.Derived, 0f, 0f, 2000f, 2000f, 8f, 1, 0f, 0f, 1f);
            fires.Paint(display, 0);
            bool burning = false, burnt = false;
            for (int j = 50; j < 80; j++)
            {
                for (int i = 50; i < 80; i++)
                {
                    float v = display.Get(i, j);
                    burning |= v == 1f;
                    burnt |= v > 0f && v < 1f;
                }
            }

            Assert.That(burning || burnt);
            if (fires.ScarCount > 0) Assert.That(burnt, "scars at half");
            Assert.That(display.Get(5, 5), Is.EqualTo(0f));
        }

        // ---------- The disaster kind ----------

        sealed class Host : IWildfireHost
        {
            public NumberLayer Fuel;
            public float DangerNow = 0.5f;
            public int Started;

            public float Danger => DangerNow;

            public int Start(float x, float z, float searchMetres, int radiusCells, int disasterId)
            {
                Started++;
                return WildfireSession.Current.Start(Fuel, x, z, 1, 0, radiusCells, disasterId);
            }

            public DisasterToll TollOf(int incident) => new DisasterToll { Damaged = 1 };
        }

        [Test]
        public void TheKindHappensWhereThereIsFuelInFireWeather()
        {
            var kind = new WildfireKind();
            Assert.That(kind.Id, Is.EqualTo(DisasterIds.Wildfire));
            Assert.That(kind.Hazards, Is.EqualTo(DisasterHazard.Fire));
            Assert.That(WildfireKind.DangerWeight(0.1f), Is.EqualTo(0d));
            Assert.That(WildfireKind.DangerWeight(0.4f), Is.EqualTo(1d).Within(1e-6));
            Assert.That(WildfireKind.DangerWeight(1f), Is.EqualTo(4d));

            var site = new DisasterSite(0f, 0f, 2000f, 2000f);
            IWildfireHost before = WildfireSession.Host;
            try
            {
                var host = new Host { DangerNow = 0.4f };
                WildfireSession.Host = host;
                Assert.That(kind.RateAt(site), Is.EqualTo(0d), "no vegetation");
                site.Add(DisasterFeatures.Vegetation, 500f, 500f, 1000f);
                Assert.That(kind.RateAt(site), Is.EqualTo(kind.YearlyRate * 0.5).Within(1e-6), "half the reference fuel, average weather");
                host.DangerNow = 0.05f;
                Assert.That(kind.RateAt(site), Is.EqualTo(0d), "soaked");
            }
            finally
            {
                WildfireSession.Host = before;
            }
        }

        [Test]
        public void TheDisasterLightsTheFireStrikesUntilItIsOutAndReportsItsToll()
        {
            IWildfireHost before = WildfireSession.Host;
            Wildfires keep = WildfireSession.Current;
            try
            {
                var registry = new DisasterRegistry();
                registry.Register(new WildfireKind());
                var scheduler = new DisasterScheduler(registry, 5) { Site = new DisasterSite(0f, 0f, 2000f, 2000f) };
                var fires = new Wildfires { Seed = 5 };
                WildfireSession.Set(fires);
                NumberLayer fuel = Fuel((x, z) => 0.5f);
                var host = new Host { Fuel = fuel };
                WildfireSession.Host = host;
                var tolls = new List<DisasterToll>();
                scheduler.Raised += e =>
                {
                    if (e.What == DisasterEventKind.Toll) tolls.Add(e.Toll);
                };

                long now = 10 * DisasterTime.Day;
                Disaster d = scheduler.Start(DisasterIds.Wildfire, 0.5, new DisasterPlace(1000f, 1000f), DisasterOrigin.ByHand, now, out string reason);
                Assert.That(d, Is.Not.Null, reason);
                Assert.That(d.Phase, Is.EqualTo(DisasterPhase.Impact), "no warning phase: it is lit at once");
                Assert.That(host.Started, Is.EqualTo(1));
                int incident = WildfireKind.IncidentOf(d);
                Assert.That(incident, Is.GreaterThan(0));
                Assert.That(d.IntensityAt(1000f, 1000f, now), Is.GreaterThan(0f), "where it burns");
                Assert.That(d.IntensityAt(1800f, 1800f, now), Is.EqualTo(0f));

                scheduler.Step(now);
                Assert.That(d.Phase, Is.EqualTo(DisasterPhase.Impact), "still burning");

                // A damp day: it dies out; the next steps start the aftermath, then it is over.
                Run(fires, fuel, Weather(0.05f), 1, 3600 * Second);
                Assert.That(fires.Incident(incident).Active, Is.False);
                scheduler.Step(now + DisasterTime.Hour);
                scheduler.Step(now + DisasterTime.Hour + DisasterTime.Minute);
                Assert.That(d.Phase, Is.EqualTo(DisasterPhase.Aftermath));
                scheduler.Step(now + DisasterTime.Hour + (WildfireKind.AftermathDays + 1) * DisasterTime.Day);
                Assert.That(d.Phase, Is.EqualTo(DisasterPhase.Over));
                Assert.That(tolls.Count, Is.EqualTo(1));
                Assert.That(d.Toll.Damaged, Is.EqualTo(1));

                // Saved and read back, the disaster still knows its fire.
                Disaster again = scheduler.Start(DisasterIds.Wildfire, 0.2, new DisasterPlace(300f, 300f), DisasterOrigin.ByHand, now + 20 * DisasterTime.Day, out _);
                var s = new MemoryStream();
                using (var w = new BinaryWriter(s, System.Text.Encoding.UTF8, true)) scheduler.Write(w);
                s.Position = 0;
                var loaded = new DisasterScheduler(registry, 5);
                using (var r = new BinaryReader(s)) loaded.Read(r);
                Assert.That(WildfireKind.IncidentOf(loaded.Get(again.Id)), Is.EqualTo(WildfireKind.IncidentOf(again)));
            }
            finally
            {
                WildfireSession.Host = before;
                WildfireSession.Set(keep);
            }
        }

        [Test]
        public void ADisasterWhereNothingBurnsFizzlesOut()
        {
            IWildfireHost before = WildfireSession.Host;
            Wildfires keep = WildfireSession.Current;
            try
            {
                var registry = new DisasterRegistry();
                registry.Register(new WildfireKind());
                var scheduler = new DisasterScheduler(registry, 5) { Site = new DisasterSite(0f, 0f, 2000f, 2000f) };
                WildfireSession.Set(new Wildfires());
                WildfireSession.Host = new Host { Fuel = Fuel((x, z) => 0f) };
                long now = DisasterTime.Day;
                Disaster d = scheduler.Start(DisasterIds.Wildfire, 0.5, new DisasterPlace(1000f, 1000f), DisasterOrigin.ByHand, now, out _);
                Assert.That(WildfireKind.IncidentOf(d), Is.EqualTo(0));
                scheduler.Step(now + DisasterTime.Minute);
                Assert.That(d.Phase, Is.EqualTo(DisasterPhase.Aftermath));
            }
            finally
            {
                WildfireSession.Host = before;
                WildfireSession.Set(keep);
            }
        }
    }
}
