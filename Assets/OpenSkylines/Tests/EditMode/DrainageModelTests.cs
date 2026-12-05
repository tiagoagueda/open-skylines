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

        /// <summary>A level chain of 300 mm sewers, 200 m each (0.67 m deeper per pipe at 1 in 300), ending at the works.</summary>
        static DrainageGraph LevelChain(int pipes, int liftAfter = -1)
        {
            var g = new DrainageGraph(UtilityKind.Sewage);
            int node = g.AddNode(10_000);
            for (int i = 0; i < pipes; i++)
            {
                int next = g.AddNode(10_000);
                g.AddPipe(node, next, 300, Pipe300, 200);
                node = next;
                if (i == liftAfter)
                {
                    next = g.AddNode(10_000);
                    g.AddPump(node, next, 100_000, headMm: 15_000);
                    node = next;
                }
            }

            g.AddOutlet(node, DrainOutletKind.Treatment, 50_000);
            return g;
        }

        [Test]
        public void ALevelChainKeepsGettingDeeperUntilItNeedsALiftStation()
        {
            // Four pipes: 2.67 m deeper at the works, within the 3 m allowed.
            DrainageGraph four = LevelChain(4);
            int head = four.AddInflow(0, 5_000);
            DrainageResult r = DrainageSolver.Solve(four);
            Assert.That(r.Inflow[head], Is.EqualTo(DrainService.Ok));
            Assert.That(r.DepthBudget[0], Is.EqualTo(DrainageSolver.MaxDeepeningMm - 4 * 666));

            // Six pipes: each fine on its own, but 4 m deeper at the end. The first two manholes are cut off.
            DrainageGraph six = LevelChain(6);
            int top = six.AddInflow(0, 5_000), second = six.AddInflow(1, 5_000), third = six.AddInflow(2, 5_000);
            r = DrainageSolver.Solve(six);
            Assert.That(r.Inflow[top], Is.EqualTo(DrainService.NoOutlet));
            Assert.That(r.Inflow[second], Is.EqualTo(DrainService.NoOutlet));
            Assert.That(r.Inflow[third], Is.EqualTo(DrainService.Ok));
            Assert.That(r.DepthBudget[1], Is.EqualTo(DrainageSolver.NoRoute));
            Assert.That(r.PipeFlow[1], Is.Zero);
            Assert.That(r.PipeUsable[1], Is.False, "too deep: shows red");
            Assert.That(r.PipeUsable[2], Is.True);

            // A lift station halfway brings it back up: the whole chain drains.
            DrainageGraph lifted = LevelChain(6, liftAfter: 2);
            top = lifted.AddInflow(0, 5_000);
            r = DrainageSolver.Solve(lifted);
            Assert.That(r.Inflow[top], Is.EqualTo(DrainService.Ok));
        }

        [Test]
        public void GroundFallingAwayBringsTheSewerBackUp()
        {
            // Level for 600 m (2 m deep), then down a 5 % slope (back to its usual depth), then level again for 600 m.
            var g = new DrainageGraph(UtilityKind.Sewage);
            int a = g.AddNode(20_000), b = g.AddNode(20_000), c = g.AddNode(20_000), d = g.AddNode(20_000);
            int e = g.AddNode(10_000), f = g.AddNode(10_000), h = g.AddNode(10_000), works = g.AddNode(10_000);
            g.AddPipe(a, b, 300, Pipe300, 200);
            g.AddPipe(b, c, 300, Pipe300, 200);
            g.AddPipe(c, d, 300, Pipe300, 200);
            g.AddPipe(d, e, 300, Pipe300, 200);
            g.AddPipe(e, f, 300, Pipe300, 200);
            g.AddPipe(f, h, 300, Pipe300, 200);
            g.AddPipe(h, works, 300, Pipe300, 200);
            int top = g.AddInflow(a, 5_000);
            g.AddOutlet(works, DrainOutletKind.Treatment, 50_000);
            Assert.That(DrainageSolver.Solve(g).Inflow[top], Is.EqualTo(DrainService.Ok));
        }

        [Test]
        public void RisingMainsCarrySewageUpFromTheirLiftStation()
        {
            // A valley at 0 m, the works on a hill at 9 m, 800 m away.
            var g = new DrainageGraph(UtilityKind.Sewage);
            int valley = g.AddNode(2_000), wetWell = g.AddNode(0), outlet = g.AddNode(0), crest = g.AddNode(12_000), works = g.AddNode(9_000);
            g.AddPipe(valley, wetWell, 300, Pipe300, 100);
            g.AddPump(wetWell, outlet, 100_000, headMm: 15_000);
            long main = UtilityCatalog.Line("sewage.rising_250").Capacity;
            int rising = g.AddRisingMain(crest, outlet, 250, main, 600);   // drawn from the hill down: direction comes from the station
            g.AddPipe(crest, works, 300, Pipe300, 200);
            int homes = g.AddInflow(valley, 120_000);
            int o = g.AddOutlet(works, DrainOutletKind.Treatment, 400_000);

            DrainageResult r = DrainageSolver.Solve(g);
            Assert.That(r.Inflow[homes], Is.EqualTo(DrainService.BackedUp), "more than the rising main takes");
            Assert.That(r.OutletFlow[o], Is.EqualTo(main));
            Assert.That(r.PipeFlow[rising], Is.EqualTo(-main), "from the station (B) up to the crest (A)");

            // Sewage on the hill cannot run back down the rising main.
            var back = new DrainageGraph(UtilityKind.Sewage);
            valley = back.AddNode(0);
            outlet = back.AddNode(0);
            crest = back.AddNode(12_000);
            back.AddPump(valley, outlet, 100_000, headMm: 15_000);
            back.AddRisingMain(outlet, crest, 250, main, 600);
            int hill = back.AddInflow(crest, 1_000);
            back.AddOutlet(valley, DrainOutletKind.Treatment, 50_000);
            Assert.That(DrainageSolver.Solve(back).Inflow[hill], Is.EqualTo(DrainService.NoOutlet));
        }

        [Test]
        public void ARisingMainNeedsALiftStationThatCanReachItsEnd()
        {
            var g = new DrainageGraph(UtilityKind.Sewage);
            int low = g.AddNode(0), high = g.AddNode(20_000), works = g.AddNode(20_000);
            int main = g.AddRisingMain(low, high, 150, UtilityCatalog.Line("sewage.rising_150").Capacity, 400);
            g.AddPipe(high, works, 300, Pipe300, 50);
            int a = g.AddInflow(low, 1_000);
            g.AddOutlet(works, DrainOutletKind.Treatment, 50_000);
            DrainageResult r = DrainageSolver.Solve(g);
            Assert.That(r.Inflow[a], Is.EqualTo(DrainService.NoOutlet), "no lift station feeds it");
            Assert.That(r.PipeUsable[main], Is.False);

            // A 15 m lift station cannot push it 20 m up.
            int well = g.AddNode(0);
            g.Pipes[main] = new DrainPipe { A = well, B = high, DiameterMm = 150, Capacity = 26_000, LengthM = 400, Rising = true };
            g.AddPump(low, well, 100_000, headMm: 15_000);
            r = DrainageSolver.Solve(g);
            Assert.That(r.Inflow[a], Is.EqualTo(DrainService.NoOutlet), "too high for the pump");

            // A stronger pump can.
            g.Pipes[g.Pipes.Count - 1] = new DrainPipe { A = low, B = well, Capacity = 100_000, LengthM = 1, Pump = true, HeadMm = 25_000 };
            Assert.That(DrainageSolver.Solve(g).Inflow[a], Is.EqualTo(DrainService.Ok));
        }

        [Test]
        public void RisingMainsAreInTheCatalogueButNeverUnderRoads()
        {
            LineType main = UtilityCatalog.Line("sewage.rising_150");
            Assert.That(main.RisingMain, Is.True);
            Assert.That(main.ServiceConnections, Is.False);
            Assert.That(main.Kind, Is.EqualTo(UtilityKind.Sewage));
            Assert.That(main.Capacity, Is.InRange(25_000, 28_000));
            Assert.That(UtilityCatalog.ForModule(UtilityKind.Sewage, 150).RisingMain, Is.False);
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
            public int Samples;
            public long GroundMm(float x, float z) { Samples++; return Ground; }
            public long NaturalTableMm(float x, float z) => Table;
            public long BoreholeYieldMlPerS(float x, float z, int depthM) => Yield;
            public int RechargePermille(float x, float z) => Recharge;
        }

        const long TenMinutes = 600;

        static List<GroundwaterFlux> PaveAll(GroundwaterField f)
        {
            var paved = new List<GroundwaterFlux>();
            for (int i = 0; i < f.Cells; i++)
            {
                (float x, float z) = f.CentreOf(i);
                paved.Add(new GroundwaterFlux(x, z, f.CellAreaM2));
            }

            return paved;
        }

        static long TotalPollution(GroundwaterField f)
        {
            long total = 0;
            foreach (int i in f.ChangedCells)
            {
                total += f.PollutionPpb(i);
            }

            return total;
        }

        [Test]
        public void TheStandInTableFollowsTheGroundSubdued()
        {
            var geo = new StandInGroundwater((x, z) => 100f);
            Assert.That(geo.NaturalTableMm(0, 0), Is.EqualTo(93_000));
            var coast = new StandInGroundwater((x, z) => 1f);
            Assert.That(coast.NaturalTableMm(0, 0), Is.EqualTo(0), "never below the sea where the ground is above it");
        }

        [Test]
        public void AFieldStartsAtTheNaturalTableAndCoversTheMapIn64MetreCells()
        {
            GroundwaterField f = GroundwaterField.Create(-2000, -1500, 4000, 3000, new FlatGround());
            Assert.That(f.CellSizeM, Is.EqualTo(64));
            // Cells centred from one edge to the other, as the geology layer's: ceil(4000 / 64) + 1.
            Assert.That(f.Width, Is.EqualTo(64));
            Assert.That(f.Height, Is.EqualTo(48));
            Assert.That(f.TableMm(f.CellOf(0, 0)), Is.EqualTo(45_000));
            Assert.That(f.DepthMm(0), Is.EqualTo(5_000));
            Assert.That(f.CellOf(-99_999, 99_999), Is.EqualTo((f.Height - 1) * f.Width), "outside points clamp to the edge");
            Assert.That(f.ActiveTiles, Is.Zero, "nothing is stored until play changes something");
        }

        [Test]
        public void CellsLineUpWithTheGeologyLayer()
        {
            GroundwaterField f = GroundwaterField.Create(-1000, -1000, 2000, 2000, new FlatGround());
            Assert.That(f.CentreOf(0), Is.EqualTo((-1000f, -1000f)), "cell 0 is centred on the map's corner");
            Assert.That(f.CentreOf(f.CellOf(64, 0)), Is.EqualTo((-1000f + 17 * 64, -1000f + 16 * 64)));
            Assert.That(f.CellOf(-1000 + 64 * 3 + 31, -1000 + 64 * 2 - 31), Is.EqualTo(2 * f.Width + 3), "a point belongs to the nearest centre");
            (float x, float z) = f.CentreOf(f.Cells - 1);
            Assert.That(x, Is.EqualTo(1000f), "the last centre is kept on the map");
            Assert.That(z, Is.EqualTo(1000f));
            Assert.That(GroundwaterField.Create(0, 0, 1000, 1000, new FlatGround(), 500).Width, Is.EqualTo(3));
        }

        [Test]
        public void TheSpreadingIsPerMetreNotPerCell()
        {
            GroundwaterField fine = GroundwaterField.Create(0, 0, 1000, 1000, new FlatGround());
            GroundwaterField coarse = GroundwaterField.Create(0, 0, 1000, 1000, new FlatGround(), 500);
            Assert.That(coarse.LateralSeconds, Is.EqualTo(GroundwaterField.ReferenceLateralSeconds));
            Assert.That(fine.LateralSeconds, Is.EqualTo(GroundwaterField.ReferenceLateralSeconds * 64 * 64 / (500 * 500)));
            Assert.That(fine.CellWaterLitres, Is.EqualTo(64L * 64 * GroundwaterField.WaterLitresPerM2));
        }

        [Test]
        [Timeout(TestTimeouts.Slow)]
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
            long near = f.ChangeMm(f.CellOf(500, 0));
            Assert.That(near, Is.LessThan(0).And.GreaterThan(drawn), "the cone spreads, weaker further away");
            Assert.That(f.ChangeMm(f.CellOf(1000, 0)), Is.GreaterThan(near));

            for (int i = 0; i < 6 * 24 * 365; i++)
            {
                f.Step(TenMinutes, 0, null, null, null);
            }

            Assert.That(f.ChangeMm(cell), Is.GreaterThan(drawn / 10), "a year later most of it has come back");
        }

        [Test]
        public void AWellOnABigMapStoresOnlyTheTilesAroundIt()
        {
            var geo = new FlatGround();
            GroundwaterField f = GroundwaterField.Create(-50_000, -50_000, 100_000, 100_000, geo);
            Assert.That(f.Cells, Is.GreaterThan(2_000_000), "a 100 km map in 64 m cells");
            var pumping = new List<GroundwaterFlux> { new GroundwaterFlux(10_000, -20_000, 60_000) };
            for (int i = 0; i < 6 * 24 * 30; i++)
            {
                f.Step(TenMinutes, 0, pumping, null, null);
            }

            Assert.That(f.ActiveTiles, Is.InRange(1, 9), "the cone of depression stays within a few 2 km tiles");
            Assert.That(f.ChangeMm(f.CellOf(10_000, -20_000)), Is.LessThan(-500));
            Assert.That(f.ChangeMm(f.CellOf(-30_000, 30_000)), Is.Zero, "far away nothing changed");
            Assert.That(f.IsStored(f.CellOf(-30_000, 30_000)), Is.False);
        }

        [Test]
        public void RainRechargesUnsealedGroundOnly()
        {
            var geo = new FlatGround { Table = 40_000 };
            GroundwaterField open = GroundwaterField.Create(0, 0, 500, 500, geo);
            GroundwaterField sealedOver = GroundwaterField.Create(0, 0, 500, 500, geo);
            List<GroundwaterFlux> paved = PaveAll(sealedOver);
            for (int i = 0; i < 6 * 6; i++)
            {
                open.Step(TenMinutes, 100, null, null, null);       // 10 mm/h for 6 hours
                sealedOver.Step(TenMinutes, 100, null, null, paved);
            }

            // 60 mm of rain, a quarter recharges, specific yield 15 %: about 100 mm higher, a little already draining away.
            Assert.That(open.ChangeMm(open.CellOf(250, 250)), Is.InRange(90, 101));
            Assert.That(open.ActiveTiles, Is.Zero, "rain on open ground needs no stored tiles");
            Assert.That(sealedOver.ChangeMm(sealedOver.CellOf(250, 250)), Is.Zero);
        }

        [Test]
        public void ASealedPatchGetsLessRechargeButWaterFlowsInFromAround()
        {
            var geo = new FlatGround { Table = 40_000 };
            GroundwaterField f = GroundwaterField.Create(0, 0, 2000, 2000, geo);
            var paved = new List<GroundwaterFlux> { new GroundwaterFlux(1000, 1000, f.CellAreaM2) };
            for (int i = 0; i < 6 * 6; i++)
            {
                f.Step(TenMinutes, 100, null, null, paved);
            }

            long open = f.ChangeMm(f.CellOf(200, 200));
            long under = f.ChangeMm(f.CellOf(1000, 1000));
            Assert.That(under, Is.GreaterThan(0).And.LessThan(open));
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
            Assert.That(f.LayerClass(0), Is.EqualTo(GroundwaterClass.Waterlogged));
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

            int cell = f.CellOf(250, 250);
            long less = f.WellCapacity(geo, 250, 250, 30, 1, 15_000, out WellState low);
            Assert.That(less, Is.LessThan(full));
            Assert.That(f.TableMm(cell), Is.LessThan(45_000));
            if (f.TableMm(cell) <= 30_000)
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
        [Timeout(TestTimeouts.Slow)]
        public void LeakingSewagePollutesWellsUntilTheyClose()
        {
            var geo = new FlatGround();
            GroundwaterField f = GroundwaterField.Create(0, 0, 2000, 2000, geo);
            var leak = new List<GroundwaterFlux> { new GroundwaterFlux(1000, 1000, 1_000) };   // 1 L/s soaking in
            WellState state = WellState.Ok;
            int days = 0;
            while (state != WellState.Polluted && days < 3650)
            {
                for (int i = 0; i < 6 * 24; i++)
                {
                    f.Step(TenMinutes, 0, null, leak, null);
                }

                days++;
                f.WellCapacity(geo, 1000, 1000, 80, 1, 15_000, out state);
            }

            // 0.2 % of the 20 000 m³ under a 64 m cell is 41 m³: half a day of 1 L/s, slowed as it spreads.
            Assert.That(state, Is.EqualTo(WellState.Polluted));
            Assert.That(days, Is.InRange(1, 3));
            Assert.That(f.PollutionPpb(f.CellOf(1500, 1000)), Is.LessThan(f.PollutionPpb(f.CellOf(1000, 1000)) / 10), "it stays near the leak");

            // Two years of 5 L/s (a street of cesspits): spreading no longer keeps up and the well shuts.
            var leaks = new List<GroundwaterFlux> { new GroundwaterFlux(1000, 1000, 5_000) };
            for (int d = 0; d < 365 * 2; d++)
            {
                for (int i = 0; i < 6 * 24; i++)
                {
                    f.Step(TenMinutes, 0, null, leaks, null);
                }
            }

            Assert.That(f.WellCapacity(geo, 1000, 1000, 80, 1, 15_000, out state), Is.Zero);
            Assert.That(state, Is.EqualTo(WellState.Closed));
            Assert.That(f.LayerClass(f.CellOf(1000, 1000)), Is.EqualTo(GroundwaterClass.Unfit));
        }

        [Test]
        public void PollutionFadesOnceTheLeakStops()
        {
            var geo = new FlatGround();
            GroundwaterField f = GroundwaterField.Create(0, 0, 500, 500, geo);
            f.Step(TenMinutes, 0, null, new[] { new GroundwaterFlux(0, 0, 10_000_000) }, null);
            long start = TotalPollution(f);
            Assert.That(start, Is.GreaterThan(0));
            for (int d = 0; d < 730; d++)
            {
                f.Step(86_400, 0, null, null, null);
            }

            Assert.That(TotalPollution(f), Is.InRange(start * 4 / 10, start * 6 / 10), "about half left after two years");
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
        public void TheLayerShowsDepthUnlessPlayLoweredOrPollutedIt()
        {
            Assert.That(GroundwaterField.Classify(50_000, 49_500, 49_500, 0), Is.EqualTo(GroundwaterClass.Waterlogged));
            Assert.That(GroundwaterField.Classify(50_000, 48_000, 48_000, 0), Is.EqualTo(GroundwaterClass.Shallow));
            Assert.That(GroundwaterField.Classify(50_000, 45_000, 45_000, 0), Is.EqualTo(GroundwaterClass.Medium));
            Assert.That(GroundwaterField.Classify(50_000, 30_000, 30_000, 0), Is.EqualTo(GroundwaterClass.Deep));
            Assert.That(GroundwaterField.Classify(50_000, 10_000, 10_000, 0), Is.EqualTo(GroundwaterClass.VeryDeep));
            Assert.That(GroundwaterField.Classify(50_000, 45_000, 42_000, 0), Is.EqualTo(GroundwaterClass.Lowered));
            Assert.That(GroundwaterField.Classify(50_000, 45_000, 30_000, 0), Is.EqualTo(GroundwaterClass.Unfit));
            Assert.That(GroundwaterField.Classify(50_000, 45_000, 45_000, GroundwaterField.PollutionLimitPpb * 3 / 4), Is.EqualTo(GroundwaterClass.Polluted));
            Assert.That(GroundwaterField.Classify(50_000, 45_000, 45_000, GroundwaterField.PollutionLimitPpb + 1), Is.EqualTo(GroundwaterClass.Unfit));
            Assert.That(GroundwaterField.Classify(-5_000, -5_000, -5_000, 0), Is.EqualTo(GroundwaterClass.None), "under the sea");

            var geo = new FlatGround();
            GroundwaterField f = GroundwaterField.Create(0, 0, 1000, 1000, geo);
            Assert.That(f.NaturalClass(0), Is.EqualTo(GroundwaterClass.Medium));
            Assert.That(f.LayerClass(0), Is.EqualTo(GroundwaterClass.Medium));
        }

        [Test]
        public void SavedStateComesBackExactly()
        {
            var geo = new FlatGround();
            GroundwaterField f = GroundwaterField.Create(0, 0, 3000, 2000, geo);
            f.Step(TenMinutes, 50, new[] { new GroundwaterFlux(100, 100, 30_000) }, new[] { new GroundwaterFlux(2900, 1800, 500) },
                new[] { new GroundwaterFlux(1500, 1000, 2_000) });
            var stream = new System.IO.MemoryStream();
            using (var w = new System.IO.BinaryWriter(stream, System.Text.Encoding.UTF8, true))
            {
                f.Write(w);
            }

            stream.Position = 0;
            GroundwaterField g = GroundwaterField.Create(0, 0, 3000, 2000, geo);
            using (var r = new System.IO.BinaryReader(stream, System.Text.Encoding.UTF8, true))
            {
                Assert.That(g.Read(r), Is.True);
                Assert.That(stream.Position, Is.EqualTo(stream.Length));
            }

            Assert.That(g.ActiveTiles, Is.EqualTo(f.ActiveTiles));
            for (int i = 0; i < f.Cells; i++)
            {
                Assert.That(g.TableMm(i), Is.EqualTo(f.TableMm(i)));
                Assert.That(g.PollutionPpb(i), Is.EqualTo(f.PollutionPpb(i)));
            }

            stream.Position = 0;
            GroundwaterField other = GroundwaterField.Create(0, 0, 500, 500, geo);
            using (var r = new System.IO.BinaryReader(stream, System.Text.Encoding.UTF8, true))
            {
                Assert.That(other.Read(r), Is.False, "another grid");
                Assert.That(stream.Position, Is.EqualTo(stream.Length), "read to its end anyway");
            }

            Assert.That(other.ActiveTiles, Is.Zero);
        }

        [Test]
        public void AnOldCoarseGridComesAcrossOntoTheFineCells()
        {
            var geo = new FlatGround();
            GroundwaterField f = GroundwaterField.Create(0, 0, 1000, 1000, geo);
            // Version 1: 2 x 2 cells of 500 m, from the corner; one lowered 3 m, one polluted, one raised by rain.
            var table = new long[] { 42_000_000, 45_000_000, 45_200_000, 45_000_000 };
            var pollution = new long[] { 0, 0, 0, 5_000_000 };
            f.ImportCoarse(0, 0, 500, 2, 2, table, pollution);

            Assert.That(f.ChangeMm(f.CellOf(100, 100)), Is.EqualTo(-3_000));
            Assert.That(f.ChangeMm(f.CellOf(400, 400)), Is.EqualTo(-3_000));
            Assert.That(f.ChangeMm(f.CellOf(700, 100)), Is.Zero);
            Assert.That(f.ChangeMm(f.CellOf(100, 700)), Is.Zero, "the rise from rain is let go");
            Assert.That(f.PollutionPpb(f.CellOf(800, 800)), Is.EqualTo(5_000_000));
            Assert.That(f.PollutionPpb(f.CellOf(100, 100)), Is.Zero);
        }

        [Test]
        public void SteppingIsTheSameEveryTime()
        {
            GroundwaterField Run()
            {
                GroundwaterField f = GroundwaterField.Create(0, 0, 6000, 6000, new FlatGround());
                for (int i = 0; i < 200; i++)
                {
                    f.Step(3_600, i % 7 == 0 ? 40 : 0, new[] { new GroundwaterFlux(1900, 2100, 40_000), new GroundwaterFlux(4100, 3900, 20_000) },
                        new[] { new GroundwaterFlux(2050, 1950, 800) }, new[] { new GroundwaterFlux(3000, 3000, 3_000) });
                }

                return f;
            }

            GroundwaterField a = Run(), b = Run();
            Assert.That(b.ActiveTiles, Is.EqualTo(a.ActiveTiles));
            for (int i = 0; i < a.Cells; i++)
            {
                Assert.That(b.TableMm(i), Is.EqualTo(a.TableMm(i)));
                Assert.That(b.PollutionPpb(i), Is.EqualTo(a.PollutionPpb(i)));
            }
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
