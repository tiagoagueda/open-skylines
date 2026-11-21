using System.Collections.Generic;
using NUnit.Framework;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Geology;
using OpenSkylines.Core.Networks;
using OpenSkylines.Core.Utilities;

namespace OpenSkylines.Tests
{
    public class DrainageSolverTests
    {
        static readonly long Pipe300 = UtilityCatalog.GravityCapacityMlPerS(300);

        [Test]
        public void ManningCapacityOfCommonSewersIsRealistic()
        {
            // Full-bore on a 1 % fall, n = 0.013: about 97 L/s at 300 mm, 2.4 m³/s at 1 m.
            Assert.That(UtilityCatalog.GravityCapacityMlPerS(300), Is.InRange(90_000, 105_000));
            Assert.That(UtilityCatalog.GravityCapacityMlPerS(1000), Is.InRange(2_300_000, 2_500_000));
            Assert.That(UtilityCatalog.MinSlopePpm(200), Is.EqualTo(5_000));
            Assert.That(UtilityCatalog.MinSlopePpm(1500), Is.EqualTo(1_000));
        }

        [Test]
        public void SewageFlowsDownhillToTheTreatmentWorks()
        {
            var g = new DrainageGraph(UtilityKind.Sewage);
            int top = g.AddNode(20_000), mid = g.AddNode(15_000), works = g.AddNode(5_000);
            g.AddPipe(top, mid, 300, Pipe300, 500);
            g.AddPipe(mid, works, 300, Pipe300, 500);
            int a = g.AddInflow(top, 10_000);
            int b = g.AddInflow(mid, 5_000);
            int o = g.AddOutlet(works, DrainOutletKind.Treatment, 50_000, overflow: true);

            DrainageResult r = DrainageSolver.Solve(g);

            Assert.That(r.Inflow[a], Is.EqualTo(DrainService.Ok));
            Assert.That(r.Inflow[b], Is.EqualTo(DrainService.Ok));
            Assert.That(r.OutletFlow[o], Is.EqualTo(15_000));
            Assert.That(r.OutletOverflow[o], Is.Zero);
            Assert.That(r.PipeFlow[0], Is.EqualTo(10_000));
            Assert.That(r.PipeFlow[1], Is.EqualTo(15_000));
        }

        [Test]
        public void SewageCannotClimbAHillWithoutALiftStation()
        {
            var g = new DrainageGraph(UtilityKind.Sewage);
            int valley = g.AddNode(0), works = g.AddNode(10_000);   // the works stands 10 m higher
            g.AddPipe(valley, works, 300, Pipe300, 300);
            int a = g.AddInflow(valley, 5_000);
            g.AddOutlet(works, DrainOutletKind.Treatment, 50_000);

            DrainageResult r = DrainageSolver.Solve(g);
            Assert.That(r.Inflow[a], Is.EqualTo(DrainService.NoOutlet));
            Assert.That(r.PipeUsable[0], Is.True, "it still drains the other way");

            // A lift station from the valley up to the works fixes it.
            var direct = new DrainageGraph(UtilityKind.Sewage);
            valley = direct.AddNode(0);
            works = direct.AddNode(10_000);
            direct.AddPump(valley, works, 100_000);
            a = direct.AddInflow(valley, 5_000);
            direct.AddOutlet(works, DrainOutletKind.Treatment, 50_000);
            r = DrainageSolver.Solve(direct);
            Assert.That(r.Inflow[a], Is.EqualTo(DrainService.Ok));
        }

        [Test]
        public void LevelGroundIsFineWithinTheDeepeningAllowance()
        {
            var g = new DrainageGraph(UtilityKind.Sewage);
            int a = g.AddNode(10_000), b = g.AddNode(10_000), c = g.AddNode(10_500);
            g.AddPipe(a, b, 300, Pipe300, 200);   // level: 200 m at 1 in 300 needs 0.67 m deeper
            g.AddPipe(b, c, 300, Pipe300, 2000);  // rises 0.5 m over 2 km at 1 in 300: needs 7.2 m deeper, too much
            DrainageResult r = DrainageSolver.Solve(g);
            Assert.That(r.PipeUsable[0], Is.True);
            long level = DrainageSolver.Capacity(g.Pipes[0], 10_000, 10_000);
            Assert.That(level, Is.GreaterThan(0).And.LessThan(Pipe300), "level pipes run at their least fall, slower than on 1 %");
            Assert.That(DrainageSolver.Capacity(g.Pipes[1], 10_000, 10_500), Is.Zero);
            // Even downhill, 2 km at 1 in 4000 is flatter than 1 in 300: 6.2 m deeper at the end, a lift station's job.
            Assert.That(DrainageSolver.Capacity(g.Pipes[1], 10_500, 10_000), Is.Zero);
            var shorter = new DrainPipe { DiameterMm = 300, Capacity = Pipe300, LengthM = 500 };
            Assert.That(DrainageSolver.Capacity(shorter, 10_500, 10_000), Is.GreaterThan(0));
        }

        [Test]
        public void SteeperPipesCarryMore()
        {
            var pipe = new DrainPipe { DiameterMm = 300, Capacity = Pipe300, LengthM = 100 };
            long onePercent = DrainageSolver.Capacity(pipe, 1_000, 0);
            long fourPercent = DrainageSolver.Capacity(pipe, 4_000, 0);
            Assert.That(onePercent, Is.EqualTo(Pipe300));
            Assert.That(fourPercent, Is.EqualTo(Pipe300 * 2), "Manning: twice the flow on four times the fall");
        }

        [Test]
        public void FullTreatmentWorksOverflowUntreatedAndUndersizedPipesBackUp()
        {
            var g = new DrainageGraph(UtilityKind.Sewage);
            int town = g.AddNode(30_000), works = g.AddNode(0);
            g.AddPipe(town, works, 300, Pipe300, 1000);
            int homes = g.AddInflow(town, 60_000);
            int o = g.AddOutlet(works, DrainOutletKind.Treatment, 50_000, overflow: true);
            DrainageResult r = DrainageSolver.Solve(g);
            Assert.That(r.Inflow[homes], Is.EqualTo(DrainService.Ok));
            Assert.That(r.OutletFlow[o], Is.EqualTo(50_000));
            Assert.That(r.OutletOverflow[o], Is.EqualTo(10_000));
            Assert.That(r.TotalOverflow, Is.EqualTo(10_000));

            // A big storm in a combined sewer: more than the pipe takes.
            var storm = new DrainageGraph(UtilityKind.Sewage);
            town = storm.AddNode(10_000);
            works = storm.AddNode(0);
            storm.AddPipe(town, works, 300, Pipe300, 1000);
            homes = storm.AddInflow(town, 1_000_000);
            storm.AddOutlet(works, DrainOutletKind.Treatment, 50_000, overflow: true);
            r = DrainageSolver.Solve(storm);
            Assert.That(r.Inflow[homes], Is.EqualTo(DrainService.BackedUp));
            Assert.That(r.InflowServed[homes], Is.EqualTo(Pipe300));
            Assert.That(r.TotalBackedUp, Is.EqualTo(1_000_000 - Pipe300));
        }

        [Test]
        public void OutfallsTakeTheStormBeforeBasinsAndBasinsCatchTheRest()
        {
            var g = new DrainageGraph(UtilityKind.Storm);
            int streets = g.AddNode(20_000), river = g.AddNode(0), basin = g.AddNode(10_000);
            long small = UtilityCatalog.GravityCapacityMlPerS(300);
            g.AddPipe(streets, river, 300, small, 2000);   // 1 % fall
            g.AddPipe(streets, basin, 600, UtilityCatalog.GravityCapacityMlPerS(600), 1000);
            int rain = g.AddInflow(streets, 400_000);
            int outfall = g.AddOutlet(river, DrainOutletKind.Outfall, 0);
            int pond = g.AddOutlet(basin, DrainOutletKind.Storage, 1_000_000);
            DrainageResult r = DrainageSolver.Solve(g);
            Assert.That(r.Inflow[rain], Is.EqualTo(DrainService.Ok));
            Assert.That(r.OutletFlow[outfall], Is.EqualTo(small));
            Assert.That(r.OutletFlow[pond], Is.EqualTo(400_000 - small));
        }

        [Test]
        public void AnUnpoweredLiftStationLeavesItsAreaWithoutAnOutlet()
        {
            var g = new DrainageGraph(UtilityKind.Sewage);
            int low = g.AddNode(0), works = g.AddNode(10_000);
            g.AddPump(low, works, 0);
            int a = g.AddInflow(low, 1_000);
            g.AddOutlet(works, DrainOutletKind.Treatment, 50_000);
            Assert.That(DrainageSolver.Solve(g).Inflow[a], Is.EqualTo(DrainService.NoOutlet));
        }

        [Test]
        public void RunoffAndWastewaterAreInRealUnits()
        {
            // 10 mm/h on a hectare is 100 m³/h, 27.8 L/s.
            Assert.That(DrainageSolver.Runoff(100, 10_000), Is.EqualTo(27_777));
            Assert.That(DrainageSolver.Wastewater(1_000), Is.EqualTo(800));
            Assert.That(DrainageSolver.ISqrt(1_000_000), Is.EqualTo(1000));
            Assert.That(DrainageSolver.ISqrt(999_999), Is.EqualTo(999));
        }

        [Test]
        public void TheSameNetworkSolvesTheSameWayEveryTime()
        {
            DrainageGraph Build()
            {
                var g = new DrainageGraph(UtilityKind.Sewage);
                for (int i = 0; i < 30; i++)
                {
                    g.AddNode(30_000 - i * 700 + (i % 3) * 400);
                }

                for (int i = 0; i + 1 < 30; i++)
                {
                    g.AddPipe(i, i + 1, i < 15 ? 200 : 400, UtilityCatalog.GravityCapacityMlPerS(i < 15 ? 200 : 400), 120 + i * 7);
                    if (i + 5 < 30)
                    {
                        g.AddPipe(i, i + 5, 300, Pipe300, 400);
                    }

                    g.AddInflow(i, 2_000 + i * 900);
                }

                g.AddOutlet(29, DrainOutletKind.Treatment, 80_000, overflow: true);
                return g;
            }

            DrainageResult a = DrainageSolver.Solve(Build()), b = DrainageSolver.Solve(Build());
            Assert.That(a.PipeFlow, Is.EqualTo(b.PipeFlow));
            Assert.That(a.InflowServed, Is.EqualTo(b.InflowServed));
            Assert.That(a.OutletOverflow, Is.EqualTo(b.OutletOverflow));
        }
    }

    public class GroundwaterTests
    {
        sealed class FlatGround : IGroundwaterGeology
        {
            public long Ground = 50_000, Table = 45_000, Yield = 15_000;
            public int Recharge = 250;
            public long GroundMm(float x, float z) => Ground;
            public long NaturalTableMm(float x, float z) => Table;
            public long BoreholeYieldMlPerS(float x, float z, int depthM) => Yield;
            public int RechargePermille(float x, float z) => Recharge;
        }

        const long TenMinutes = 600;

        [Test]
        public void TheStandInTableFollowsTheGroundSubdued()
        {
            var geo = new StandInGroundwater((x, z) => 100f);
            Assert.That(geo.NaturalTableMm(0, 0), Is.EqualTo(93_000));
            var coast = new StandInGroundwater((x, z) => 1f);
            Assert.That(coast.NaturalTableMm(0, 0), Is.EqualTo(0), "never below the sea where the ground is above it");
        }

        [Test]
        public void AFieldStartsAtTheNaturalTableAndCoversTheMap()
        {
            GroundwaterField f = GroundwaterField.Create(-2000, -1500, 4000, 3000, new FlatGround());
            Assert.That(f.Width, Is.EqualTo(8));
            Assert.That(f.Height, Is.EqualTo(6));
            Assert.That(f.TableMm(f.CellOf(0, 0)), Is.EqualTo(45_000));
            Assert.That(f.DepthMm(0), Is.EqualTo(5_000));
            Assert.That(f.CellOf(-99_999, 99_999), Is.EqualTo(5 * 8), "outside points clamp to the edge");
        }

        [Test]
        public void PumpingDrawsTheTableDownAndItRecoversWhenPumpingStops()
        {
            var geo = new FlatGround();
            GroundwaterField f = GroundwaterField.Create(-2500, -2500, 5000, 5000, geo);
            int cell = f.CellOf(0, 0);
            var pumping = new List<GroundwaterFlux> { new GroundwaterFlux(0, 0, 60_000) };
            for (int i = 0; i < 6 * 24 * 30; i++)
            {
                f.Step(TenMinutes, 0, pumping, null, null);
            }

            long drawn = f.ChangeMm(cell);
            Assert.That(drawn, Is.LessThan(-500), "a month of 60 L/s lowers the table");
            Assert.That(f.ChangeMm(f.CellOf(500, 0)), Is.LessThan(0).And.GreaterThan(drawn), "the cone spreads, weaker further away");

            for (int i = 0; i < 6 * 24 * 365; i++)
            {
                f.Step(TenMinutes, 0, null, null, null);
            }

            Assert.That(f.ChangeMm(cell), Is.GreaterThan(drawn / 10), "a year later most of it has come back");
        }

        [Test]
        public void RainRechargesUnsealedGroundOnly()
        {
            var geo = new FlatGround { Table = 40_000 };
            GroundwaterField open = GroundwaterField.Create(0, 0, 500, 500, geo);
            GroundwaterField sealedOver = GroundwaterField.Create(0, 0, 500, 500, geo);
            var paved = new List<GroundwaterFlux> { new GroundwaterFlux(250, 250, GroundwaterField.CellAreaM2) };
            for (int i = 0; i < 6 * 6; i++)
            {
                open.Step(TenMinutes, 100, null, null, null);       // 10 mm/h for 6 hours
                sealedOver.Step(TenMinutes, 100, null, null, paved);
            }

            // 60 mm of rain, a quarter recharges, specific yield 15 %: about 100 mm higher, a little already draining away.
            Assert.That(open.ChangeMm(0), Is.InRange(90, 101));
            Assert.That(sealedOver.ChangeMm(0), Is.Zero);
        }

        [Test]
        public void TheTableNeverRisesAboveTheGround()
        {
            var geo = new FlatGround { Table = 49_900 };
            GroundwaterField f = GroundwaterField.Create(0, 0, 500, 500, geo);
            for (int i = 0; i < 100; i++)
            {
                f.Step(TenMinutes, 500, null, null, null);
            }

            Assert.That(f.TableMm(0), Is.EqualTo(50_000));
            Assert.That(f.DepthMm(0), Is.Zero);
        }

        [Test]
        public void WellsGiveLessAsTheTableFallsAndStopWhenItIsBelowThePump()
        {
            var geo = new FlatGround { Ground = 50_000, Table = 45_000 };
            GroundwaterField f = GroundwaterField.Create(0, 0, 500, 500, geo);
            long full = f.WellCapacity(geo, 250, 250, 30, 1, 15_000, out WellState ok);
            Assert.That(full, Is.EqualTo(15_000));
            Assert.That(ok, Is.EqualTo(WellState.Ok));

            // A 30 m borehole has its pump 20 m down, at 30 m above the sea: the table is 15 m above it.
            var pumping = new List<GroundwaterFlux> { new GroundwaterFlux(250, 250, 200_000) };
            for (int i = 0; i < 6 * 24 * 40; i++)
            {
                f.Step(TenMinutes, 0, pumping, null, null);
            }

            long less = f.WellCapacity(geo, 250, 250, 30, 1, 15_000, out WellState low);
            Assert.That(less, Is.LessThan(full));
            Assert.That(f.TableMm(0), Is.LessThan(45_000));
            if (f.TableMm(0) <= 30_000)
            {
                Assert.That(low, Is.EqualTo(WellState.Dry));
                Assert.That(less, Is.Zero);
            }
        }

        [Test]
        public void TheGeologyLimitsWhatAWellYields()
        {
            var clay = new FlatGround { Yield = 500 };
            GroundwaterField f = GroundwaterField.Create(0, 0, 500, 500, clay);
            Assert.That(f.WellCapacity(clay, 0, 0, 80, 4, 60_000, out _), Is.EqualTo(2_000));
        }

        [Test]
        public void LeakingSewagePollutesWellsUntilTheyClose()
        {
            var geo = new FlatGround();
            GroundwaterField f = GroundwaterField.Create(0, 0, 500, 500, geo);
            var leak = new List<GroundwaterFlux> { new GroundwaterFlux(250, 250, 1_000) };   // 1 L/s soaking in
            WellState state = WellState.Ok;
            int days = 0;
            while (state != WellState.Polluted && days < 3650)
            {
                for (int i = 0; i < 6 * 24; i++)
                {
                    f.Step(TenMinutes, 0, null, leak, null);
                }

                days++;
                f.WellCapacity(geo, 250, 250, 80, 1, 15_000, out state);
            }

            // 0.2 % of 1.25 million m³ is 2 500 m³: about a month of 1 L/s.
            Assert.That(state, Is.EqualTo(WellState.Polluted));
            Assert.That(days, Is.InRange(25, 40));

            for (int d = 0; d < 365 * 2; d++)
            {
                for (int i = 0; i < 6 * 24; i++)
                {
                    f.Step(TenMinutes, 0, null, leak, null);
                }
            }

            Assert.That(f.WellCapacity(geo, 250, 250, 80, 1, 15_000, out state), Is.Zero);
            Assert.That(state, Is.EqualTo(WellState.Closed));
        }

        [Test]
        public void PollutionFadesOnceTheLeakStops()
        {
            var geo = new FlatGround();
            GroundwaterField f = GroundwaterField.Create(0, 0, 500, 500, geo);
            f.Step(TenMinutes, 0, null, new[] { new GroundwaterFlux(0, 0, 10_000_000) }, null);
            long start = f.PollutionPpb(0);
            Assert.That(start, Is.GreaterThan(0));
            for (int d = 0; d < 730; d++)
            {
                f.Step(86_400, 0, null, null, null);
            }

            Assert.That(f.PollutionPpb(0), Is.InRange(start * 4 / 10, start * 6 / 10), "about half left after two years");
        }

        [Test]
        public void WellsInGravelYieldFarMoreThanWellsInGranite()
        {
            GeologyGroundwater Ground(GeologyUnit unit) =>
                new GeologyGroundwater(new GeologyModel(1, 0f, (x, z) => unit, (x, z) => 20f));

            GeologyGroundwater gravel = Ground(GeologyUnit.Alluvium);
            GeologyGroundwater granite = Ground(GeologyUnit.Granite);
            long fromGravel = gravel.BoreholeYieldMlPerS(100, 100, 40);
            long fromGranite = granite.BoreholeYieldMlPerS(100, 100, 40);
            Assert.That(fromGravel, Is.GreaterThan(fromGranite * 5));
            Assert.That(gravel.GroundMm(100, 100), Is.EqualTo(20_000));
            Assert.That(gravel.NaturalTableMm(100, 100), Is.LessThan(20_000));
            Assert.That(gravel.RechargePermille(100, 100), Is.InRange(0, 1000));

            GroundwaterField f = GroundwaterField.Create(0, 0, 1000, 1000, granite);
            Assert.That(f.WellCapacity(granite, 100, 100, 40, 1, 15_000, out _), Is.LessThanOrEqualTo(fromGranite));
        }

        [Test]
        public void SavedStateComesBackExactly()
        {
            var geo = new FlatGround();
            GroundwaterField f = GroundwaterField.Create(0, 0, 1500, 1000, geo);
            f.Step(TenMinutes, 50, new[] { new GroundwaterFlux(100, 100, 30_000) }, new[] { new GroundwaterFlux(1200, 800, 500) }, null);
            f.Export(out long[] table, out long[] pollution);

            GroundwaterField g = GroundwaterField.Create(0, 0, 1500, 1000, geo);
            Assert.That(g.Import(table, pollution), Is.True);
            for (int i = 0; i < f.Cells; i++)
            {
                Assert.That(g.TableMm(i), Is.EqualTo(f.TableMm(i)));
                Assert.That(g.PollutionPpb(i), Is.EqualTo(f.PollutionPpb(i)));
            }

            Assert.That(GroundwaterField.Create(0, 0, 500, 500, geo).Import(table, pollution), Is.False, "another grid");
        }
    }

    public class DrainageCatalogTests
    {
        [Test]
        public void SewersAndStormDrainsAreInTheCatalogueWithTheirLayers()
        {
            LineType sewer = UtilityCatalog.Line("sewage.pipe_300");
            Assert.That(sewer.Kind, Is.EqualTo(UtilityKind.Sewage));
            Assert.That(sewer.Layer, Is.EqualTo(UtilityLayer.SewageCollection));
            Assert.That(sewer.ServiceConnections, Is.True);
            Assert.That(UtilityCatalog.Line("sewage.pipe_1000").Layer, Is.EqualTo(UtilityLayer.SewageTreatment));
            Assert.That(UtilityCatalog.Line("storm.pipe_1500").ServiceConnections, Is.False);
            Assert.That(UtilityCatalog.ForModule(UtilityKind.Storm, 500).Rating, Is.EqualTo(600));
            Assert.That(UtilityCatalog.ForModule(UtilityKind.Sewage, 200).Id, Is.EqualTo("sewage.pipe_200"));

            Assert.That(UtilityCatalog.Facility("sewage.treatment_small").Role, Is.EqualTo(FacilityRole.Treatment));
            Assert.That(UtilityCatalog.Facility("sewage.treatment_small").Site, Is.EqualTo(SiteRequirement.AnyWater));
            Assert.That(UtilityCatalog.Facility("storm.basin").Role, Is.EqualTo(FacilityRole.Basin));
            Assert.That(UtilityCatalog.Facility("water.wellfield").WellDepthM, Is.GreaterThan(0));
        }

        [Test]
        public void SewageLayersMapToTheRulesetsNetworksTable()
        {
            Assert.That(UtilityRules.RulesetPart(UtilityLayer.SewageCollection), Is.EqualTo(("sewage", "collection")));
            Assert.That(UtilityRules.RulesetPart(UtilityLayer.SewageTreatment), Is.EqualTo(("sewage", "treatment")));
            Assert.That(UtilityRules.RulesetPart(UtilityLayer.StormDrainage), Is.EqualTo(("sewage", "storm")));

            UtilityRules rules = UtilityRules.FromOwners((network, part) => network == "sewage" && part == "treatment" ? UtilityOwner.Regional : UtilityOwner.Municipal);
            Assert.That(rules.PlayerMayBuild(UtilityLayer.SewageCollection), Is.True);
            Assert.That(rules.Layer(UtilityLayer.SewageTreatment).Owner, Is.EqualTo(UtilityOwner.Regional));
        }

        [Test]
        public void TheStandInClimateRainsAsOftenAsLisbon()
        {
            int wetHours = 0, julyWet = 0;
            long start = GameCalendar.ToMilliseconds(2026, 1, 1);
            for (int h = 0; h < 365 * 24; h++)
            {
                WeatherSample w = StandInClimate.Sample(42, start + h * GameCalendar.MsPerHour);
                if (w.RainDeciMmPerHour > 0)
                {
                    wetHours++;
                    if (GameCalendar.ToDate(start + h * GameCalendar.MsPerHour).Month == 7)
                    {
                        julyWet++;
                    }
                }
            }

            // About 85 wet days a year at 6 hours each; almost none in July.
            Assert.That(wetHours, Is.InRange(300, 700));
            Assert.That(julyWet, Is.LessThan(30));
        }
    }
}
