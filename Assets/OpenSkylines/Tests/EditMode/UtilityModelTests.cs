using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Networks;
using OpenSkylines.Core.Utilities;

namespace OpenSkylines.Tests
{
    public class FlowNetworkTests
    {
        [Test]
        public void MaxFlowIsLimitedByTheNarrowestCut()
        {
            var net = new FlowNetwork();
            int s = net.AddNode(), a = net.AddNode(), b = net.AddNode(), t = net.AddNode();
            net.AddArc(s, a, 10);
            net.AddArc(s, b, 5);
            net.AddArc(a, b, 15);
            net.AddArc(a, t, 4);
            net.AddArc(b, t, 9);
            Assert.That(net.Augment(s, t), Is.EqualTo(13));
        }

        [Test]
        public void AugmentingAgainAfterAddingAnArcAddsOnlyTheNewFlow()
        {
            var net = new FlowNetwork();
            int s = net.AddNode(), a = net.AddNode(), t = net.AddNode();
            net.AddArc(s, a, 10);
            int first = net.AddArc(a, t, 3);
            Assert.That(net.Augment(s, t), Is.EqualTo(3));
            net.AddArc(a, t, 4);
            Assert.That(net.Augment(s, t), Is.EqualTo(4));
            Assert.That(net.Flow(first), Is.EqualTo(3));
        }

        [Test]
        public void TwoWayArcsCarryFlowBackwards()
        {
            var net = new FlowNetwork();
            int s = net.AddNode(), a = net.AddNode(), t = net.AddNode();
            net.AddArc(s, a, 10);
            int both = net.AddArc(t, a, 6, 6);
            Assert.That(net.Augment(s, t), Is.EqualTo(6));
            Assert.That(net.Flow(both), Is.EqualTo(-6));
        }
    }

    public class PowerSolverTests
    {
        const long MW = 1_000_000;

        [Test]
        public void EnoughSupplyAndCapacityPowersEveryone()
        {
            var g = new UtilityGraph(UtilityKind.Power);
            int grid = g.AddNode(0), town = g.AddNode(0);
            int line = g.AddLine(grid, town, 8 * MW, 2000);
            g.AddSource(grid, 10 * MW);
            g.AddConsumer(town, 3 * MW);
            g.AddConsumer(town, 2 * MW);

            PowerResult r = PowerSolver.Solve(g);
            Assert.That(r.Consumer, Is.All.EqualTo(PowerService.On));
            Assert.That(r.LinkFlow[line], Is.EqualTo(5 * MW));
            Assert.That(r.LoadPermille(g, line), Is.EqualTo(625));
            Assert.That(r.TotalServed, Is.EqualTo(5 * MW));
        }

        [Test]
        public void AConsumerWithNoPathToSupplyIsNotConnected()
        {
            var g = new UtilityGraph(UtilityKind.Power);
            int grid = g.AddNode(0), island = g.AddNode(0);
            g.AddSource(grid, 10 * MW);
            int c = g.AddConsumer(island, MW);
            Assert.That(PowerSolver.Solve(g).Consumer[c], Is.EqualTo(PowerService.NotConnected));
        }

        [Test]
        public void AnOverloadedLineTripsAndDarkensOnlyWhatItFeeds()
        {
            // grid ── 8 MW ── east (3 MW, fine)
            //    └── 4 MW ── west (5 MW: too much for its line)
            var g = new UtilityGraph(UtilityKind.Power);
            int grid = g.AddNode(0), east = g.AddNode(0), west = g.AddNode(0);
            int eastLine = g.AddLine(grid, east, 8 * MW, 1000);
            int westLine = g.AddLine(grid, west, 4 * MW, 1000);
            g.AddSource(grid, 20 * MW);
            int e = g.AddConsumer(east, 3 * MW);
            int w = g.AddConsumer(west, 5 * MW);

            PowerResult r = PowerSolver.Solve(g);
            Assert.That(r.LinkTripped[westLine], Is.True);
            Assert.That(r.LinkTripped[eastLine], Is.False);
            Assert.That(r.Consumer[w], Is.EqualTo(PowerService.Tripped));
            Assert.That(r.Consumer[e], Is.EqualTo(PowerService.On));
        }

        [Test]
        public void ALineExactlyAtItsRatingStaysOn()
        {
            var g = new UtilityGraph(UtilityKind.Power);
            int grid = g.AddNode(0), a = g.AddNode(0), b = g.AddNode(0);
            int full = g.AddLine(grid, a, 4 * MW, 1000);
            int weak = g.AddLine(grid, b, 1 * MW, 1000);
            g.AddSource(grid, 20 * MW);
            g.AddConsumer(a, 4 * MW);
            g.AddConsumer(b, 2 * MW);

            PowerResult r = PowerSolver.Solve(g);
            Assert.That(r.LinkTripped[full], Is.False);
            Assert.That(r.LinkTripped[weak], Is.True);
        }

        [Test]
        public void ALoopFeedsAroundAWeakLine()
        {
            // Two routes of 3 MW each to the same town carry 5 MW together.
            var g = new UtilityGraph(UtilityKind.Power);
            int grid = g.AddNode(0), mid = g.AddNode(0), town = g.AddNode(0);
            g.AddLine(grid, town, 3 * MW, 1000);
            g.AddLine(grid, mid, 3 * MW, 1000);
            g.AddLine(mid, town, 3 * MW, 1000);
            g.AddSource(grid, 10 * MW);
            g.AddConsumer(town, 5 * MW);
            Assert.That(PowerSolver.Solve(g).Consumer[0], Is.EqualTo(PowerService.On));
        }

        [Test]
        public void ShortSupplyShedsConsumersInARotaThatMoves()
        {
            var g = new UtilityGraph(UtilityKind.Power);
            int grid = g.AddNode(0), town = g.AddNode(0);
            g.AddLine(grid, town, 100 * MW, 1000);
            g.AddSource(grid, 6 * MW);
            for (int i = 0; i < 10; i++)
            {
                g.AddConsumer(town, MW);
            }

            PowerResult a = PowerSolver.Solve(g, rotation: 1);
            PowerResult b = PowerSolver.Solve(g, rotation: 2);
            Assert.That(a.Count(PowerService.On), Is.EqualTo(6));
            Assert.That(a.Count(PowerService.Shed), Is.EqualTo(4));
            Assert.That(a.LinkTripped, Is.All.False);
            Assert.That(a.Consumer, Is.Not.EqualTo(b.Consumer), "a different period darkens different blocks");
            Assert.That(PowerSolver.Solve(g, rotation: 1).Consumer, Is.EqualTo(a.Consumer), "the same period always gives the same rota");
        }

        [Test]
        public void HighPriorityConsumersAreShedLast()
        {
            var g = new UtilityGraph(UtilityKind.Power);
            int grid = g.AddNode(0);
            g.AddSource(grid, 2 * MW);
            int hospital = g.AddConsumer(grid, MW, priority: 10);
            for (int i = 0; i < 4; i++)
            {
                g.AddConsumer(grid, MW);
            }

            for (int rotation = 0; rotation < 10; rotation++)
            {
                Assert.That(PowerSolver.Solve(g, rotation).Consumer[hospital], Is.EqualTo(PowerService.On));
            }
        }

        [Test]
        public void ATransformerLimitsWhatPassesBetweenVoltages()
        {
            var g = new UtilityGraph(UtilityKind.Power);
            int mv = g.AddNode(0), lv = g.AddNode(0);
            int tx = g.AddTransformer(mv, lv, 630_000);
            g.AddSource(mv, 10 * MW);
            g.AddConsumer(lv, 400_000);
            g.AddConsumer(lv, 400_000);

            PowerResult r = PowerSolver.Solve(g);
            Assert.That(r.LinkTripped[tx], Is.True);
            Assert.That(r.Count(PowerService.Tripped), Is.EqualTo(2));
        }
    }

    public class WaterSolverTests
    {
        const long Ls = 1000;   // one litre per second, in millilitres per second

        static UtilityGraph Valley(long townElevationMm, long sourceHeadMm, out int town)
        {
            var g = new UtilityGraph(UtilityKind.Water);
            int works = g.AddNode(10_000);
            town = g.AddNode(townElevationMm);
            LineType pipe = UtilityCatalog.Line("water.pipe_300");
            g.AddLine(works, town, pipe.Capacity, 2000, pipe.LossMmPerKmAtCapacity);
            g.AddSource(works, 200 * Ls, sourceHeadMm);
            return g;
        }

        [Test]
        public void PressureComesFromTheHeightOfTheWater()
        {
            UtilityGraph g = Valley(20_000, 70_000, out int town);
            g.AddConsumer(town, 10 * Ls, minPressureKpa: 180, maxPressureKpa: 600);
            WaterResult r = WaterSolver.Solve(g);
            Assert.That(r.Consumer[0], Is.EqualTo(WaterService.Ok));

            // 50 m of head less a little friction: just under 490 kPa.
            Assert.That(r.ConsumerPressureKpa[0], Is.InRange(470, 491));
        }

        [Test]
        public void HighGroundAboveTheHeadIsDry()
        {
            UtilityGraph g = Valley(80_000, 70_000, out int town);
            g.AddConsumer(town, 10 * Ls, minPressureKpa: 100, maxPressureKpa: 600);
            WaterResult r = WaterSolver.Solve(g);
            Assert.That(r.Consumer[0], Is.EqualTo(WaterService.Dry));
            Assert.That(r.ConsumerFlow[0], Is.EqualTo(0));
        }

        [Test]
        public void GroundJustBelowTheHeadHasLowPressure()
        {
            UtilityGraph g = Valley(60_000, 70_000, out int town);
            g.AddConsumer(town, 10 * Ls, minPressureKpa: 220, maxPressureKpa: 600);
            Assert.That(WaterSolver.Solve(g).Consumer[0], Is.EqualTo(WaterService.LowPressure));
        }

        [Test]
        public void APumpLiftsWaterUpTheHill()
        {
            var g = new UtilityGraph(UtilityKind.Water);
            int works = g.AddNode(10_000), foot = g.AddNode(12_000), top = g.AddNode(80_000), hill = g.AddNode(85_000);
            g.AddLine(works, foot, 100 * Ls, 500, 5000);
            g.AddPump(foot, top, 150 * Ls, 60_000);   // outlet at 12 m + 60 m... not enough for 80 m
            g.AddLine(top, hill, 100 * Ls, 500, 5000);
            g.AddSource(works, 200 * Ls, 60_000);
            g.AddConsumer(hill, 5 * Ls, minPressureKpa: 100, maxPressureKpa: 600);
            Assert.That(WaterSolver.Solve(g).Consumer[0], Is.EqualTo(WaterService.Dry));

            var g2 = new UtilityGraph(UtilityKind.Water);
            works = g2.AddNode(10_000);
            foot = g2.AddNode(12_000);
            top = g2.AddNode(12_000);
            hill = g2.AddNode(85_000);
            g2.AddLine(works, foot, 100 * Ls, 500, 5000);
            g2.AddPump(foot, top, 150 * Ls, 100_000);  // holds the outlet at 112 m
            g2.AddLine(top, hill, 100 * Ls, 500, 5000);
            g2.AddSource(works, 200 * Ls, 60_000);
            g2.AddConsumer(hill, 5 * Ls, minPressureKpa: 100, maxPressureKpa: 600);
            WaterResult r = WaterSolver.Solve(g2);
            Assert.That(r.Consumer[0], Is.EqualTo(WaterService.Ok));
            Assert.That(r.ConsumerPressureKpa[0], Is.InRange(200, 270));
        }

        [Test]
        public void ASmallPipeLimitsSupply()
        {
            var g = new UtilityGraph(UtilityKind.Water);
            int works = g.AddNode(0), town = g.AddNode(0);
            LineType pipe = UtilityCatalog.Line("water.pipe_100");
            g.AddLine(works, town, pipe.Capacity, 100, pipe.LossMmPerKmAtCapacity);
            g.AddSource(works, 200 * Ls, 50_000);
            g.AddConsumer(town, 20 * Ls, minPressureKpa: 100, maxPressureKpa: 600);
            WaterResult r = WaterSolver.Solve(g);
            Assert.That(r.Consumer[0], Is.EqualTo(WaterService.Short));
            Assert.That(r.ConsumerFlow[0], Is.EqualTo(pipe.Capacity));
        }

        [Test]
        public void AReservoirCoversThePeakAndRefillsFromSpareSupply()
        {
            var g = new UtilityGraph(UtilityKind.Water);
            int works = g.AddNode(0), tank = g.AddNode(40_000), town = g.AddNode(10_000);
            g.AddLine(works, tank, 1000 * Ls, 1000, 3000);
            g.AddLine(tank, town, 1000 * Ls, 1000, 3000);
            g.AddSource(works, 10 * Ls, 50_000);
            g.AddReservoir(tank, 45_000, drawCapacity: 50 * Ls, fillCapacity: 50 * Ls, hasWater: true);
            int peak = g.AddConsumer(town, 25 * Ls, minPressureKpa: 100, maxPressureKpa: 600);

            WaterResult r = WaterSolver.Solve(g);
            Assert.That(r.Consumer[peak], Is.EqualTo(WaterService.Ok));
            Assert.That(r.ReservoirFlow[0], Is.EqualTo(15 * Ls));

            var night = new UtilityGraph(UtilityKind.Water);
            works = night.AddNode(0);
            tank = night.AddNode(40_000);
            town = night.AddNode(10_000);
            night.AddLine(works, tank, 1000 * Ls, 1000, 3000);
            night.AddLine(tank, town, 1000 * Ls, 1000, 3000);
            night.AddSource(works, 10 * Ls, 50_000);
            night.AddReservoir(tank, 45_000, 50 * Ls, 50 * Ls, true);
            night.AddConsumer(town, 2 * Ls, minPressureKpa: 100, maxPressureKpa: 600);
            WaterResult n = WaterSolver.Solve(night);
            Assert.That(n.ReservoirFlow[0], Is.EqualTo(-8 * Ls), "the 8 L/s left over goes into the tank");
            Assert.That(n.ConsumerFlow[0], Is.EqualTo(2 * Ls));
        }

        [Test]
        public void PressureAboveTheLimitIsReported()
        {
            UtilityGraph g = Valley(0, 90_000, out int town);
            g.AddConsumer(town, Ls, minPressureKpa: 100, maxPressureKpa: 600);
            Assert.That(WaterSolver.Solve(g).Consumer[0], Is.EqualTo(WaterService.HighPressure));
        }

        [Test]
        public void FrictionGrowsWithTheSquareOfTheFlow()
        {
            var pipe = new UtilityGraphLink { Capacity = 100_000, LengthM = 1000, LossMmPerKmAtCapacity = 8000 };
            Assert.That(WaterSolver.Loss(pipe, 100_000), Is.EqualTo(8000));
            Assert.That(WaterSolver.Loss(pipe, 50_000), Is.EqualTo(2000));
            Assert.That(WaterSolver.Loss(pipe, -50_000), Is.EqualTo(2000));
        }

        [Test]
        public void KilopascalsAndHeadConvert()
        {
            Assert.That(WaterSolver.KpaFromHeadMm(10_000), Is.EqualTo(98));
            Assert.That(WaterSolver.HeadMmFromKpa(100), Is.InRange(10_190, 10_200));
        }
    }

    public class UtilityCatalogTests
    {
        [Test]
        public void PipeCapacitiesAndLossesAreRealistic()
        {
            // A 100 mm main at 1.5 m/s carries about 11.8 L/s and loses about 25 m per km.
            Assert.That(UtilityCatalog.PipeCapacityMlPerS(100), Is.InRange(11_700, 11_900));
            Assert.That(UtilityCatalog.PipeLossMmPerKm(100), Is.InRange(23_000, 28_000));

            // Bigger pipes lose less at the same velocity.
            Assert.That(UtilityCatalog.PipeLossMmPerKm(600), Is.LessThan(UtilityCatalog.PipeLossMmPerKm(300)));
        }

        [Test]
        public void IdsAreUnique()
        {
            Assert.That(UtilityCatalog.Lines.Select(l => l.Id), Is.Unique);
            Assert.That(UtilityCatalog.Facilities.Select(f => f.Id), Is.Unique);
        }

        [Test]
        public void ModulesFindTheirLineType()
        {
            Assert.That(UtilityCatalog.ForModule(UtilityKind.Power, 4).Id, Is.EqualTo("power.lv_cable"));
            Assert.That(UtilityCatalog.ForModule(UtilityKind.Power, 150).Id, Is.EqualTo("power.mv_cable"));
            Assert.That(UtilityCatalog.ForModule(UtilityKind.Water, 150).Id, Is.EqualTo("water.pipe_150"));
            Assert.That(UtilityCatalog.ForModule(UtilityKind.Water, 120).Id, Is.EqualTo("water.pipe_150"));
            Assert.That(UtilityCatalog.Voltage(150), Is.EqualTo("15 kV"));
            Assert.That(UtilityCatalog.Voltage(4), Is.EqualTo("400 V"));
        }
    }

    public class DemandTests
    {
        static long At(int year, int month, int day, int hour, int minute = 0) => GameCalendar.ToMilliseconds(year, month, day, hour, minute);

        [Test]
        public void HomesUseMostPowerInTheEvening()
        {
            var mild = new WeatherSample(180, 300);
            long night = DemandModel.Demand(UtilityKind.Power, ConsumerCategory.Residential, 100, At(2027, 4, 14, 3), mild);
            long evening = DemandModel.Demand(UtilityKind.Power, ConsumerCategory.Residential, 100, At(2027, 4, 14, 20), mild);
            Assert.That(evening, Is.GreaterThan(night * 2));
        }

        [Test]
        public void AWeekAveragesTheYearlyMeanInMildWeather()
        {
            var mild = new WeatherSample(200, 300);
            long sum = 0;
            const int samples = 7 * 1440 / 5;
            for (int i = 0; i < samples; i++)
            {
                sum += DemandModel.Demand(UtilityKind.Water, ConsumerCategory.Residential, 1000, At(2027, 4, 12, 0) + i * 5 * GameCalendar.MsPerMinute, mild);
            }

            long mean = sum / samples;
            Assert.That(mean, Is.InRange(5_200 * 98 / 100, 5_200 * 102 / 100), "1000 households use about 5.2 L/s");
        }

        [Test]
        public void ColdRaisesPowerAndHeatRaisesWater()
        {
            long noon = At(2027, 1, 13, 12);
            long mildPower = DemandModel.Demand(UtilityKind.Power, ConsumerCategory.Residential, 100, noon, new WeatherSample(180, 0));
            long coldPower = DemandModel.Demand(UtilityKind.Power, ConsumerCategory.Residential, 100, noon, new WeatherSample(20, 0));
            long mildWater = DemandModel.Demand(UtilityKind.Water, ConsumerCategory.Residential, 100, noon, new WeatherSample(200, 0));
            long hotWater = DemandModel.Demand(UtilityKind.Water, ConsumerCategory.Residential, 100, noon, new WeatherSample(380, 0));
            Assert.That(coldPower, Is.GreaterThan(mildPower * 13 / 10));
            Assert.That(hotWater, Is.GreaterThan(mildWater * 12 / 10));
        }

        [Test]
        public void OfficesAreQuietAtTheWeekend()
        {
            var mild = new WeatherSample(200, 300);
            Assert.That(DemandModel.DayOfWeek(At(2027, 4, 17, 11)), Is.EqualTo(5), "17 April 2027 is a Saturday");
            long weekday = DemandModel.Demand(UtilityKind.Power, ConsumerCategory.Commercial, 100, At(2027, 4, 14, 11), mild);
            long saturday = DemandModel.Demand(UtilityKind.Power, ConsumerCategory.Commercial, 100, At(2027, 4, 17, 11), mild);
            Assert.That(saturday, Is.LessThan(weekday * 7 / 10));
        }
    }

    public class ClimateTests
    {
        [Test]
        public void SummerAfternoonsAreWarmerThanWinterNights()
        {
            long july = GameCalendar.ToMilliseconds(2027, 7, 20, 15);
            long january = GameCalendar.ToMilliseconds(2027, 1, 20, 5);
            Assert.That(StandInClimate.Sample(1, july).TemperatureDeci, Is.GreaterThan(StandInClimate.Sample(1, january).TemperatureDeci + 80));
        }

        [Test]
        public void WeatherIsTheSameForTheSameSeedAndTime()
        {
            long t = GameCalendar.ToMilliseconds(2027, 3, 3, 9, 41);
            Assert.That(StandInClimate.Sample(42, t).TemperatureDeci, Is.EqualTo(StandInClimate.Sample(42, t).TemperatureDeci));
            Assert.That(StandInClimate.Sample(42, t).CloudPermille, Is.EqualTo(StandInClimate.Sample(42, t).CloudPermille));
        }

        [Test]
        public void WeatherChangesGraduallyFromHourToHour()
        {
            long t = GameCalendar.ToMilliseconds(2027, 5, 1, 0);
            int last = StandInClimate.Sample(7, t).TemperatureDeci;
            for (int h = 1; h < 24 * 30; h++)
            {
                int now = StandInClimate.Sample(7, t + h * GameCalendar.MsPerHour).TemperatureDeci;
                Assert.That(System.Math.Abs(now - last), Is.LessThanOrEqualTo(15), $"hour {h}");
                last = now;
            }
        }

        [Test]
        public void TheSunShinesOnlyByDay()
        {
            Assert.That(StandInClimate.SolarFactorPermille(1, GameCalendar.ToMilliseconds(2027, 6, 21, 2)), Is.EqualTo(0));
            Assert.That(StandInClimate.SolarFactorPermille(1, GameCalendar.ToMilliseconds(2027, 6, 21, 13, 30)), Is.GreaterThan(400));
            Assert.That(StandInClimate.SolarFactorPermille(1, GameCalendar.ToMilliseconds(2027, 12, 21, 13, 30)),
                Is.LessThan(StandInClimate.SolarFactorPermille(1, GameCalendar.ToMilliseconds(2027, 6, 21, 13, 30)) + 1));
        }

        [Test]
        public void RiversRunLowInLateSummer()
        {
            Assert.That(StandInClimate.RiverFlowPermille(GameCalendar.ToMilliseconds(2027, 8, 15)),
                Is.LessThan(StandInClimate.RiverFlowPermille(GameCalendar.ToMilliseconds(2027, 2, 15)) / 2));
        }
    }

    public class UtilityRulesTests
    {
        [Test]
        public void ByDefaultTheMunicipalityRunsEverything()
        {
            UtilityRules r = UtilityRules.Default();
            Assert.That(r.Layers.All(l => l.Owner == UtilityOwner.Municipal && l.PlayerMayBuild));
            Assert.That(r.Layer(UtilityLayer.WaterDistribution).DefaultOperator, Is.EqualTo(UtilityOperator.Direct));
        }

        [Test]
        public void StateLayersAreOutsideSupplyExceptMunicipalGeneration()
        {
            // As the Portugal ruleset: the state owns everything but low voltage and street mains.
            UtilityRules r = UtilityRules.FromOwners((network, part) =>
                part == "low" || part == "distribution" ? UtilityOwner.Municipal : UtilityOwner.State);
            Assert.That(r.PlayerMayBuild(UtilityLayer.PowerMediumVoltage), Is.False);
            Assert.That(r.PlayerMayBuild(UtilityLayer.PowerLowVoltage), Is.True);
            Assert.That(r.PlayerMayBuild(UtilityLayer.PowerGeneration), Is.True, "municipal solar is allowed");
            Assert.That(r.PlayerMayBuild(UtilityLayer.WaterSources), Is.True, "a town well is allowed");
            Assert.That(r.PlayerMayBuild(UtilityLayer.WaterBulk), Is.False);
            Assert.That(r.Layer(UtilityLayer.PowerLowVoltage).ConcessionAllowed, Is.True);
            Assert.That(r.Layer(UtilityLayer.PowerTransmission).ConcessionAllowed, Is.False);
        }

        [Test]
        public void MinimumPressureGrowsWithFloors()
        {
            UtilityRules r = UtilityRules.Default();
            Assert.That(r.MinPressureKpa(1), Is.EqualTo(100));
            Assert.That(r.MinPressureKpa(5), Is.EqualTo(260));
        }
    }
}
