using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Assets;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Modding;
using OpenSkylines.Core.Transit;
using OpenSkylines.Core.Transport;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// The Unity-free transit model shared by every mode: vehicles against
    /// their models, timetables and fleet sizing, boarding and dwell, journey
    /// planning, mode choice, fares and operators, statistics, and freight
    /// loading at bays.
    /// </summary>
    public class TransitModelTests
    {
        static string PackageFolder(string id)
        {
            foreach (string start in new[] { TestContext.CurrentContext.TestDirectory, Directory.GetCurrentDirectory() })
            {
                for (string d = Path.GetFullPath(start); d != null; d = Path.GetDirectoryName(d))
                {
                    string candidate = Path.Combine(d, "Assets", "StreamingAssets", "Packages", id);
                    if (Directory.Exists(candidate))
                    {
                        return candidate;
                    }
                }
            }

            Assert.Fail($"{id} not found");
            return null;
        }

        [Test]
        public void VehicleCapacitiesMatchTheirModels()
        {
            using ModPackage package = ModPackage.Open(PackageFolder(TransitVehicleCatalog.VehiclesPack));
            var errors = new List<string>();
            Dictionary<string, AssetDefinition> assets = AssetDefinition.ReadAll(package, errors).ToDictionary(a => AssetDefinition.FullId(package.Id, a.Id));
            Assert.That(errors, Is.Empty);
            foreach (TransitVehicleType t in TransitVehicleCatalog.BaseTypes)
            {
                Assert.That(assets.ContainsKey(t.AssetId), Is.True, $"{t.Id}: no model {t.AssetId}");
                if (t.Cars > 1)
                {
                    // A train: its end cars (two, or a locomotive) and the rest between, of their own model or the same.
                    string middle = t.MiddleAssetId ?? t.AssetId;
                    Assert.That(assets.ContainsKey(middle), Is.True, $"{t.Id}: no model {middle}");
                    // Coupled units (#209) have their end cars at each unit's ends.
                    int ends = System.Math.Min(t.EndCars, t.CarsPerUnit) * t.Units;
                    Assert.That(t.Capacity, Is.EqualTo(ends * assets[t.AssetId].Passengers + (t.Cars - ends) * assets[middle].Passengers), $"{t.Id} capacity of its cars");
                    continue;
                }

                Assert.That(t.Capacity, Is.EqualTo(assets[t.AssetId].Passengers), $"{t.Id} capacity");
                TransitVehicleType fromPack = TransitVehicleCatalog.FromAsset(t.Id, t.Name, t.Mode, t.AssetId, assets[t.AssetId]);
                foreach (System.Reflection.FieldInfo field in typeof(TransitVehicleType).GetFields())
                {
                    Assert.That(field.GetValue(t), Is.EqualTo(field.GetValue(fromPack)), $"{t.Id}.{field.Name} as in the pack");
                }

                Assert.That(t.Seats, Is.LessThanOrEqualTo(t.ComfortCapacity));
                Assert.That(t.ComfortCapacity, Is.LessThanOrEqualTo(t.Capacity));
            }

            foreach (DeliveryVehicle v in new[] { DeliveryVehicle.Van, DeliveryVehicle.RigidLorry, DeliveryVehicle.ArticulatedLorry })
            {
                AssetDefinition a = assets[Deliveries.AssetId(v)];
                Assert.That(Deliveries.PayloadKg(v), Is.EqualTo((long)System.Math.Round(a.CargoTonnes * 1000)), $"{v} payload");
            }
        }

        [Test]
        public void TimetablesGiveHeadwaysByDayAndHour()
        {
            Timetable t = Timetable.UrbanDefault();
            Assert.That(t.HeadwayAt(ServiceDay.Weekday, 8 * 60), Is.EqualTo(480), "morning peak every 8 minutes");
            Assert.That(t.HeadwayAt(ServiceDay.Weekday, 12 * 60), Is.EqualTo(720));
            Assert.That(t.HeadwayAt(ServiceDay.Weekday, 3 * 60), Is.EqualTo(0), "no night service");
            Assert.That(t.HeadwayAt(ServiceDay.Sunday, 12 * 60), Is.EqualTo(1200));
            Assert.That(t.PeakHeadwaySeconds, Is.EqualTo(480));
            Assert.That(t.DepartureMinutes(ServiceDay.Weekday).Take(5), Is.EqualTo(new[] { 360, 375, 390, 405, 420 }));
            Assert.Throws<System.ArgumentException>(() => t.SetPeriods(ServiceDay.Weekday, new[] { new ServicePeriod(60, 120, 60), new ServicePeriod(100, 200, 60) }));

            Assert.That(Timetable.DayOf(0), Is.EqualTo(ServiceDay.Weekday), "1 January 1970 was a Thursday");
            Assert.That(Timetable.DayOf(2), Is.EqualTo(ServiceDay.Saturday));
            Assert.That(Timetable.DayOf(3), Is.EqualTo(ServiceDay.Sunday));
            Assert.That(Timetable.DayOf(4), Is.EqualTo(ServiceDay.Weekday));
            Assert.That(Timetable.DayOf(4, publicHoliday: true), Is.EqualTo(ServiceDay.Sunday));
        }

        [Test]
        public void FleetsAreSizedFromTheCycleAndHeadway()
        {
            var line = new TransitLine { Mode = TransitMode.Bus, Shape = LineShape.TwoWay };
            line.Outbound.AddRange(new long[] { 1, 2, 3, 4 });
            Assert.That(line.RoundStops(), Is.EqualTo(new long[] { 1, 2, 3, 4, 3, 2 }), "each terminus called at once");
            Assert.That(line.TerminusIndices(), Is.EqualTo(new[] { 0, 3 }));
            Assert.That(line.SegmentEnds(), Is.EqualTo(new[] { 3, 3, 3, 6, 6, 6 }), "out to the far terminus, back to the first (6 is 0 again)");

            // A return on the other side of the street: the far terminus is where the return starts.
            var other = new TransitLine { Mode = TransitMode.Bus, Shape = LineShape.TwoWay };
            other.Outbound.AddRange(new long[] { 1, 2, 3 });
            other.Return.AddRange(new long[] { 13, 12, 11 });
            Assert.That(other.RoundStops(), Is.EqualTo(new long[] { 1, 2, 3, 13, 12, 11 }));
            Assert.That(other.TerminusIndices(), Is.EqualTo(new[] { 0, 3 }));
            Assert.That(other.SegmentEnds(), Is.EqualTo(new[] { 2, 2, 2, 5, 5, 5 }), "riders get off at 3 and at 11");

            // 40 minutes of running there and back: 12 % recovery shared by two termini, at least 3 minutes each.
            var plan = new ServicePlan(TransitMode.Bus, 2400f, 2);
            Assert.That(plan.LayoverSeconds, Is.EqualTo(180), "max(3 min, 12 % of 40 min / 2 = 144 s)");
            Assert.That(plan.CycleSeconds, Is.EqualTo(2760f));
            Assert.That(plan.VehiclesFor(480), Is.EqualTo(6), "46 minutes every 8 minutes");
            Assert.That(plan.VehiclesFor(1200), Is.EqualTo(3));
            Assert.That(plan.HeadwayWith(3, 480), Is.EqualTo(920), "three buses can only come every 15 1/3 minutes");
            Assert.That(plan.HeadwayWith(10, 480), Is.EqualTo(480));
            Assert.That(ServicePlan.Spares(6), Is.EqualTo(1));
            Assert.That(ServicePlan.Spares(25), Is.EqualTo(3));

            var loop = new TransitLine { Mode = TransitMode.Bus, Shape = LineShape.Loop };
            loop.Outbound.AddRange(new long[] { 1, 2, 3 });
            Assert.That(loop.RoundStops(), Is.EqualTo(new long[] { 1, 2, 3 }));
            Assert.That(loop.TerminusIndices(), Is.EqualTo(new[] { 0 }));
            Assert.That(loop.SegmentEnds(), Is.EqualTo(new[] { 2, 3, 4 }), "round the loop but one stop");
        }

        static StopQueues QueueAt(int line, int index, int people, ulong tick = 0)
        {
            var q = new StopQueues();
            for (int i = 0; i < people; i++)
            {
                var r = new Rider { TripId = (ulong)i };
                r.Legs.Add(new TransitLeg(line, index, index + 2));
                q.Enqueue(r, tick);
            }

            return q;
        }

        [Test]
        public void VehiclesLetPeopleOffThenBoardUpToCapacity()
        {
            TransitVehicleType bus = TransitVehicleCatalog.Type("bus.city");
            var load = new VehicleLoad();
            for (int i = 0; i < 80; i++)
            {
                var r = new Rider();
                r.Legs.Add(new TransitLeg(1, 0, i < 10 ? 3 : 5));
                load.Riders.Add(r);
            }

            StopQueues q = QueueAt(1, 3, 25);
            var off = new List<Rider>();
            StopCall call = Boarding.Serve(bus, load, q, 1, 3, 600, off);
            Assert.That(call.Alighted, Is.EqualTo(10));
            Assert.That(off.Count, Is.EqualTo(10));
            Assert.That(call.Boarded, Is.EqualTo(20), "90 places, 70 still on board");
            Assert.That(call.Denied, Is.EqualTo(5));
            Assert.That(call.Load, Is.EqualTo(90));
            Assert.That(q.Waiting(1, 3), Is.EqualTo(5), "the rest wait for the next bus");
            Assert.That(q.Queue(1, 3)[0].Denied, Is.EqualTo(1));
            Assert.That(load.Riders.Count(r => r.Leg.AlightAt == 5), Is.EqualTo(90), "70 stayed on, 20 got on, all for two stops on");

            // Front-door boarding: 20 people through 2 channels at 2 s, half as long again when crowded (80 > 70 on board).
            Assert.That(call.DwellSeconds, Is.EqualTo(6f + 20 * 2f / 2 * 1.5f).Within(1e-3));
            Assert.That(DwellModel.Seconds(bus, 0, 0, 0), Is.EqualTo(bus.DoorSeconds));
            Assert.That(DwellModel.Seconds(TransitVehicleCatalog.Type("tram.lowfloor"), 0, 20, 0), Is.EqualTo(8f + 20 * 1.5f / 10).Within(1e-3), "trams board at every door");
        }

        [Test]
        public void RidersGiveUpAfterTheLongestWait()
        {
            StopQueues q = QueueAt(1, 0, 3, tick: 100);
            Assert.That(q.GiveUp(150, 60), Is.Empty);
            Assert.That(q.GiveUp(200, 60).Count, Is.EqualTo(3));
            Assert.That(q.WaitingFor(1), Is.EqualTo(0));
        }

        // Two lines crossing at stop 3: line 1 runs west to east along z = 0, line 2 south to north along x = 1000.
        static TransitGraph CrossGraph(int headway1 = 600, int headway2 = 600)
        {
            var g = new TransitGraph();
            g.AddStop(1, 0, 0);
            g.AddStop(2, 500, 0);
            g.AddStop(3, 1000, 0);
            g.AddStop(4, 1000, 500);
            g.AddStop(5, 1000, 1000);
            g.AddStop(6, 1500, 0);
            g.AddLine(TwoWay(1, headway1, 1, 2, 3, 6));
            g.AddLine(TwoWay(2, headway2, 3, 4, 5));
            return g;
        }

        static TransitGraph.Line TwoWay(int id, int headway, params long[] stops)
        {
            var def = new TransitLine { Id = id, Mode = TransitMode.Bus, Shape = LineShape.TwoWay };
            def.Outbound.AddRange(stops);
            int n = def.RoundStops().Count;
            return TransitGraph.Line.Of(def, Enumerable.Repeat(90f, n).ToList(), Enumerable.Repeat(500f, n).ToList(), headway);
        }

        [Test]
        public void JourneysRideChangeAndWalk()
        {
            var planner = new JourneyPlanner(CrossGraph());
            Journey direct = planner.Plan(0, 0, 1500, 0);
            Assert.That(direct, Is.Not.Null);
            Assert.That(direct.Legs.Count, Is.EqualTo(1));
            Assert.That(direct.Legs[0].Line, Is.EqualTo(1));
            Assert.That(direct.Legs[0].BoardAt, Is.EqualTo(0));
            Assert.That(direct.Legs[0].AlightAt, Is.EqualTo(3));
            Assert.That(direct.InVehicleSeconds, Is.EqualTo(270f));
            Assert.That(direct.WaitSeconds, Is.EqualTo(300f), "half the headway");
            Assert.That(direct.InVehicleMetres, Is.EqualTo(1500f));

            Journey back = planner.Plan(1500, 0, 0, 0);
            Assert.That(back.Legs[0].BoardAt, Is.EqualTo(3), "the return direction, from the far terminus");
            Assert.That(back.Legs[0].AlightAt, Is.EqualTo(0), "back at the first stop");
            Assert.That(back.InVehicleSeconds, Is.EqualTo(270f));

            // Origin far from stop 1's reach on line 2's side: change at stop 3.
            Journey change = planner.Plan(0, 0, 1000, 1000);
            Assert.That(change.Legs.Select(l => l.Line), Is.EqualTo(new[] { 1, 2 }));
            Assert.That(change.Transfers, Is.EqualTo(1));
            Assert.That(change.BoardStops, Is.EqualTo(new long[] { 1, 3 }));
            Assert.That(change.AlightStops, Is.EqualTo(new long[] { 3, 5 }));
            Assert.That(change.GeneralisedSeconds, Is.GreaterThan(change.TotalSeconds), "waits and changes weigh more");

            Assert.That(planner.Plan(0, 0, 9000, 9000), Is.Null, "no stop near the destination");
            Assert.That(new JourneyPlanner(CrossGraph(headway2: 0)).Plan(0, 0, 1000, 1000)?.Legs.Count ?? 0, Is.LessThan(2), "line 2 is not running");
        }

        [Test]
        public void ModeChoiceFollowsTimeAndMoney()
        {
            var p = new ModeChoiceParams();
            var planner = new JourneyPlanner(CrossGraph(headway1: 300));
            Journey j = planner.Plan(0, 0, 1500, 0);

            ModeChoiceResult shortWalk = ModeChoice.Choose(new TripOptions { Metres = 300, CarAvailable = true, Transit = j }, p, 0.5);
            Assert.That(shortWalk.Mode, Is.EqualTo(TripMode.Walk), "300 m: people walk");
            Assert.That(shortWalk.PWalk, Is.GreaterThan(0.5f));

            var noCar = new TripOptions { Metres = 1500, CarAvailable = false, Transit = j, FareCents = 180 };
            ModeChoiceResult r = ModeChoice.Choose(noCar, p, 0.5);
            Assert.That(r.PCar, Is.EqualTo(0f));
            Assert.That(r.PWalk + r.PBike + r.PTransit, Is.EqualTo(1f).Within(1e-4));

            var dearFare = noCar;
            dearFare.FareCents = 2_000;
            Assert.That(ModeChoice.Choose(dearFare, p, 0.5).PTransit, Is.LessThan(r.PTransit), "dearer fares, fewer riders");

            var longTrip = new TripOptions { Metres = 8000, CarAvailable = false };
            ModeChoiceResult far = ModeChoice.Choose(longTrip, p, 0.99);
            Assert.That(far.PWalk, Is.EqualTo(0f), "nobody walks 8 km by choice");
            Assert.That(far.Mode, Is.EqualTo(TripMode.Bike));

            Assert.That(ModeChoice.Choose(noCar, p, 0.123).Mode, Is.EqualTo(ModeChoice.Choose(noCar, p, 0.123).Mode), "the same draw, the same choice");
            Assert.That(ModeChoice.Choose(noCar, ModeChoiceParams.CyclingCountry(), 0.5).PBike, Is.GreaterThan(r.PBike));
        }

        [Test]
        public void FaresHonourIntegrationPassesAndConcessions()
        {
            var f = new FareRules();
            var j = new Journey { InVehicleSeconds = 1200, InVehicleMetres = 6000 };
            j.Legs.Add(new TransitLeg(1, 0, 3));
            j.Legs.Add(new TransitLeg(2, 0, 2));
            Assert.That(f.FareFor(j, FareGroup.Adult, commute: false), Is.EqualTo(180), "one integrated ticket");
            Assert.That(f.FareFor(j, FareGroup.Adult, commute: true), Is.EqualTo(4_000 / 44), "a pass spread over a month of commutes");
            Assert.That(f.FareFor(j, FareGroup.Senior, commute: false), Is.EqualTo(90));
            Assert.That(f.FareFor(j, FareGroup.Child, commute: false), Is.EqualTo(0));
            Assert.That(f.GroupOf(8, false), Is.EqualTo(FareGroup.Child));
            Assert.That(f.GroupOf(19, true), Is.EqualTo(FareGroup.Student));
            Assert.That(f.GroupOf(70, false), Is.EqualTo(FareGroup.Senior));

            f.Integrated = false;
            Assert.That(f.FareFor(j, FareGroup.Adult, false), Is.EqualTo(360), "a ticket per line");

            var coach = new FareRules { Kind = FareKind.Distance, SingleCents = 150, PerKmCents = 10, MaxSingleCents = 500, MonthlyPassCents = 0 };
            Assert.That(coach.SingleFor(10_000), Is.EqualTo(250));
            Assert.That(coach.SingleFor(100_000), Is.EqualTo(500), "capped");
            Assert.That(new FareRules { Kind = FareKind.Free }.FareFor(j, FareGroup.Adult, false), Is.EqualTo(0));
        }

        [Test]
        public void OperatorsSplitCostsAndFaresByTheirTerms()
        {
            TransitRules rules = TransitRules.Default();
            TransitVehicleType bus = TransitVehicleCatalog.Type("bus.city");
            var month = new LineMonth { VehicleKm = 10_000, VehicleHours = 700, Fleet = 6, FaresCents = 2_000_000 };
            long cost = bus.CostPerKmCents * 10_000 + 2_800L * 700 + bus.CostPerYearCents * 6 / 12;
            Assert.That(TransitAccounting.OperatorCost(bus, month), Is.EqualTo(cost));

            LineAccounts own = TransitAccounting.Settle(rules.Operator(TransitOperator.MunicipalId), bus, month);
            Assert.That(own.FareIncomeCents, Is.EqualTo(2_000_000));
            Assert.That(own.OperatingCostCents, Is.EqualTo(cost));
            Assert.That(own.ConcessionPaymentCents, Is.EqualTo(0));
            Assert.That(own.FareboxRatioBp(month.FaresCents), Is.EqualTo((int)(2_000_000L * 10_000 / cost)));

            LineAccounts gross = TransitAccounting.Settle(rules.Operator("concession"), bus, month);
            Assert.That(gross.FareIncomeCents, Is.EqualTo(2_000_000), "gross cost: the municipality keeps the fares");
            Assert.That(gross.ConcessionPaymentCents, Is.EqualTo(320L * 10_000));
            Assert.That(gross.OperatingCostCents, Is.EqualTo(0));

            var net = new TransitOperator { Id = "net", Kind = OperatorKind.Concession, Contract = ConcessionContract.NetCost, PricePerKmCents = 100 };
            LineAccounts n = TransitAccounting.Settle(net, bus, month);
            Assert.That(n.FareIncomeCents, Is.EqualTo(0), "net cost: the operator keeps the fares");
            Assert.That(n.NetCents, Is.EqualTo(-1_000_000));

            Assert.That(TransitAccounting.Settle(new TransitOperator { Kind = OperatorKind.Authority }, bus, month).NetCents, Is.EqualTo(0));
            Assert.That(rules.DefaultOperatorFor(TransitMode.Bus).Id, Is.EqualTo(TransitOperator.MunicipalId));
            rules.SetDefaultOperator(TransitMode.Bus, "concession");
            Assert.That(rules.DefaultOperatorFor(TransitMode.Bus).Id, Is.EqualTo("concession"));
        }

        [Test]
        public void StatisticsShowLoadsPeaksAndModeShares()
        {
            var book = new TransitStatsBook();
            book.Roll(100);
            book.RecordCall(1, 8, new StopCall { Boarded = 30, Load = 80 }, 30 * 240f, 70, 90, 1000f);
            book.RecordCall(1, 8, new StopCall { Alighted = 40, Load = 40, Denied = 5 }, 0f, 70, 90, 1000f);
            book.RecordCall(1, 13, new StopCall { Boarded = 5, Load = 10 }, 5 * 360f, 70, 90, 500f);
            LineDayStats s = book.Line(1);
            Assert.That(s.TotalBoardings, Is.EqualTo(35));
            Assert.That(s.TotalDenied, Is.EqualTo(5));
            Assert.That(s.PeakHour, Is.EqualTo(8));
            Assert.That(s.MaxLoad[8], Is.EqualTo(80));
            Assert.That(s.CrowdedCalls[8], Is.EqualTo(1));
            Assert.That(s.LoadFactorBpAt(8), Is.EqualTo(6667), "120 passenger-km of 180 place-km");
            Assert.That(s.AverageWaitSeconds, Is.EqualTo((30 * 240.0 + 5 * 360.0) / 35).Within(1e-6));

            book.Modes.Add(TripMode.Car, 6);
            book.Modes.Add(TripMode.PublicTransport, 3);
            book.Modes.Add(TripMode.Walk, 1);
            Assert.That(book.Modes.ShareBp(TripMode.PublicTransport), Is.EqualTo(3_000));

            book.Roll(101);
            Assert.That(book.Yesterday[1].TotalBoardings, Is.EqualTo(35));
            Assert.That(book.Today.Count, Is.EqualTo(0));
            Assert.That(book.ModesYesterday.Total, Is.EqualTo(10));
        }

        [Test]
        public void SamplingKeepsPerVehicleLoadsRealistic()
        {
            Assert.That(TransitSampling.Factor(800, 1), Is.EqualTo(24), "a day an hour");
            Assert.That(TransitSampling.Factor(5_600, 7), Is.EqualTo(24), "a week an hour, one trip in seven planned");
            Assert.That(TransitSampling.Factor(24_000, 30), Is.EqualTo(24));
            Assert.That(TransitSampling.Factor(10, 1), Is.EqualTo(1));

            int rides = 0;
            for (ulong t = 0; t < 24_000; t++)
            {
                if (TransitSampling.Rides(t, t * 7 + 3, 24)) rides++;
            }

            Assert.That(rides, Is.InRange(850, 1150), "about one in 24");
            Assert.That(TransitSampling.Rides(5, 9, 24), Is.EqualTo(TransitSampling.Rides(5, 9, 24)));
        }

        [Test]
        public void ShipmentsSplitIntoVehiclesAndQueueAtBays()
        {
            Assert.That(Deliveries.Split(800).Select(l => l.Vehicle), Is.EqualTo(new[] { DeliveryVehicle.Van }));
            Assert.That(Deliveries.Split(5_000).Select(l => l.Vehicle), Is.EqualTo(new[] { DeliveryVehicle.RigidLorry }));
            List<DeliveryLoad> big = Deliveries.Split(55_000);
            Assert.That(big.Select(l => l.Vehicle), Is.EqualTo(new[] { DeliveryVehicle.ArticulatedLorry, DeliveryVehicle.ArticulatedLorry, DeliveryVehicle.RigidLorry }));
            Assert.That(big.Sum(l => l.MassKg), Is.EqualTo(55_000));
            Assert.That(Deliveries.Split(60_000).Last().Vehicle, Is.EqualTo(DeliveryVehicle.ArticulatedLorry), "10 t left is too much for a rigid lorry");

            // 9 t of pallets: 6 minutes plus 9 000 / 1 500 at a dock, 9 000 / 100 by hand at the kerb.
            var rigid = new DeliveryLoad { Vehicle = DeliveryVehicle.RigidLorry, MassKg = 9_000 };
            Assert.That(Deliveries.HandlingSeconds(rigid, CargoClass.General, BayKind.Dock), Is.EqualTo(12 * 60f).Within(1e-3));
            Assert.That(Deliveries.HandlingSeconds(rigid, CargoClass.General, BayKind.Kerbside), Is.EqualTo(96 * 60f).Within(1e-3));
            Assert.That(Deliveries.HandlingSeconds(rigid, CargoClass.Bulk, BayKind.Dock), Is.LessThan(Deliveries.HandlingSeconds(rigid, CargoClass.General, BayKind.Dock)));

            Assert.That(Deliveries.BaysFor(IndustryKind.Producer, 5_000), Is.EqualTo((BayKind.Dock, 2)));
            Assert.That(Deliveries.BaysFor(IndustryKind.Retail, 600), Is.EqualTo((BayKind.Kerbside, 1)), "a small shop unloads at the kerb");
            Assert.That(Deliveries.BaysFor(IndustryKind.Retail, 6_000), Is.EqualTo((BayKind.Yard, 2)));

            var dock = new BaySchedule(BayKind.Dock, 1);
            Assert.That(dock.Book(100, 50, out ulong w1, out bool d1), Is.EqualTo(150));
            Assert.That(dock.Book(120, 50, out ulong w2, out bool d2), Is.EqualTo(200), "the second lorry queues");
            Assert.That(w2, Is.EqualTo(30));
            Assert.That(d1 || d2, Is.False);

            var kerb = new BaySchedule(BayKind.Kerbside, 1);
            kerb.Book(100, 50, out _, out _);
            Assert.That(kerb.Book(110, 50, out ulong w3, out bool dp), Is.EqualTo(160));
            Assert.That(dp, Is.True, "the loading zone is taken: it double-parks");
            Assert.That(w3, Is.EqualTo(0));
        }

        /// <summary>
        /// The modes compare as the design intends (#429, docs/TRANSIT.md "How the modes
        /// compare"), from the shipped figures. Maintenance per vehicle (train) kilometre,
        /// with the upkeep of the wires and track a mode needs spread over a reference
        /// service (both ways, one every 10 minutes for 18 hours a day): bus, then the
        /// high-capacity bus, then the trolleybus with its wires, the tram with its track
        /// and wires, and the metro train; the metro is medium per place-kilometre, below
        /// the tram. Electric modes emit nothing; the high-capacity bus slightly more than
        /// a bus. Coaches are seated only, the double-deck coach below a high-capacity bus.
        /// </summary>
        [Test]
        public void TheModesCompareAsTheDesignIntends()
        {
            TransitVehicleType Type(string id)
            {
                TransitVehicleType t = TransitVehicleCatalog.Type(id);
                Assert.That(t, Is.Not.Null, id);
                return t;
            }

            Core.Roads.RoadCostRules roads = Core.Roads.RoadCostRules.Default();
            const double vehicleKmPerRouteKmYear = 2 * 6 * 18 * 365.0;
            // Euros a vehicle-km of the upkeep of one line kilometre, laid both ways.
            double Way(long centsPerMetre, int upkeepBp) => 2 * 1000.0 * centsPerMetre * upkeepBp / 10_000.0 / 100.0 / vehicleKmPerRouteKmYear;
            double Maintenance(string id) => Type(id).Spec.MaintenanceEurosPerKm;

            double wires = Way(roads.TrolleybusWirePerMetreCents, roads.WiresUpkeepBp);
            double tramWay = Way(roads.TramTrackPerMetreCents, roads.TrackUpkeepBp) + Way(roads.TramWirePerMetreCents, roads.WiresUpkeepBp);
            double bus = Maintenance("bus.city"), brt = Maintenance("bus.articulated");
            double trolleybus = Maintenance("trolleybus.standard") + wires, bigTrolleybus = Maintenance("trolleybus.articulated") + wires;
            double tram = Maintenance("tram.lowfloor") + tramWay, metro = Maintenance("metro.4car");
            Assert.That(bus, Is.LessThan(brt), "a high-capacity bus costs more to maintain than a bus");
            Assert.That(brt, Is.LessThan(trolleybus), "a trolleybus with its wires more than a high-capacity bus");
            Assert.That(brt, Is.LessThan(bigTrolleybus));
            Assert.That(Maintenance("trolleybus.standard"), Is.LessThanOrEqualTo(bus * 1.2), "the trolleybus itself near a diesel bus: its wires make the difference");
            Assert.That(trolleybus, Is.LessThan(tram), "a tram with its track more than a trolleybus");
            Assert.That(tram, Is.LessThan(metro), "a metro train more than a tram");
            Assert.That(metro / Type("metro.4car").Capacity, Is.LessThan(tram / Type("tram.lowfloor").Capacity), "the metro medium per place");

            Assert.That(Type("bus.articulated").Co2GramsPerKm, Is.GreaterThan(Type("bus.city").Co2GramsPerKm));
            foreach (string id in new[] { "trolleybus.standard", "trolleybus.articulated", "tram.lowfloor", "metro.4car" })
            {
                Assert.That(Type(id).Co2GramsPerKm, Is.Zero, id);
                Assert.That(Type(id).IsElectric, Is.True, id);
            }

            Assert.That(Type("trolleybus.articulated").Capacity, Is.GreaterThanOrEqualTo(Type("bus.articulated").Capacity), "a high-capacity trolleybus");
            Assert.That(TransitVehicleCatalog.DefaultFor(TransitMode.Trolleybus).Id, Is.EqualTo("trolleybus.articulated"), "new trolleybus lines get the articulated one");
            Assert.That(Type("tram.lowfloor").Capacity, Is.GreaterThan(Type("trolleybus.articulated").Capacity));
            Assert.That(Type("coach.doubledeck").Capacity, Is.GreaterThan(Type("coach.standard").Capacity));
            Assert.That(Type("coach.doubledeck").Capacity, Is.LessThan(Type("bus.articulated").Capacity), "below a high-capacity bus");
            foreach (TransitVehicleType coach in TransitVehicleCatalog.ChoicesFor(TransitMode.Coach))
            {
                Assert.That(coach.Seats, Is.EqualTo(coach.Capacity), $"{coach.Id}: seated only");
            }
        }

        /// <summary>Under a budget cut the lines run that much of their service, by longer headways, never below a quarter (#567).</summary>
        [Test]
        public void ABudgetCutStretchesTheHeadwaysInProportion()
        {
            Assert.That(ServiceCuts.Headway(600, ServiceCuts.FullBp), Is.EqualTo(600));
            Assert.That(ServiceCuts.Headway(600, 12_000), Is.EqualTo(600), "more than paid for: the timetable");
            Assert.That(ServiceCuts.Headway(600, 8_000), Is.EqualTo(750), "80 %: every 12.5 minutes");
            Assert.That(ServiceCuts.Headway(600, 7_000), Is.EqualTo(858), "rounded up to the second");
            Assert.That(ServiceCuts.Headway(600, 0), Is.EqualTo(2_400), "never below a quarter");
            Assert.That(ServiceCuts.Headway(0, 5_000), Is.EqualTo(0), "no service stays none");
            Assert.That(ServiceCuts.Cuts(9_999), Is.True);
            Assert.That(ServiceCuts.Cuts(10_000), Is.False);
            Assert.That(ServiceCuts.LevelBp(-5), Is.EqualTo(ServiceCuts.FloorBp));
        }

        /// <summary>The lines' and the mode split's daily statistics come back from a save as they were, and a broken one is refused (#567).</summary>
        [Test]
        public void TheDailyStatisticsComeBackFromASave()
        {
            var book = new TransitStatsBook();
            book.Roll(100);
            book.TripsPerRider = 24;
            book.RecordCall(3, 8, new StopCall { Boarded = 5, Alighted = 2, Denied = 1, Load = 40 }, 90f, 30, 90, 800f);
            book.Line(3).VehicleKm = 12.5;
            book.Line(3).FaresCents = 1234;
            book.Modes.Add(TripMode.Car, 7);
            book.Modes.GaveUp = 2;
            book.Roll(101);
            book.RecordCall(7, 17, new StopCall { Boarded = 9, Load = 9 }, 30f, 30, 90, 500f);
            book.Modes.Add(TripMode.Walk, 3);

            var stream = new MemoryStream();
            using (var w = new BinaryWriter(stream, System.Text.Encoding.UTF8, true)) book.Write(w);
            byte[] bytes = stream.ToArray();
            var back = new TransitStatsBook();
            back.Line(99).Calls[0] = 5; // what the book held before is replaced
            using (var r = new BinaryReader(new MemoryStream(bytes))) back.Read(r);

            Assert.That(back.Day, Is.EqualTo(101));
            Assert.That(back.TripsPerRider, Is.EqualTo(24));
            Assert.That(back.Today.Keys, Is.EqualTo(new[] { 7 }));
            Assert.That(back.Yesterday.Keys, Is.EqualTo(new[] { 3 }));
            LineDayStats y = back.Yesterday[3];
            Assert.That(y.Boardings[8], Is.EqualTo(5));
            Assert.That(y.Denied[8], Is.EqualTo(1));
            Assert.That(y.MaxLoad[8], Is.EqualTo(40));
            Assert.That(y.CrowdedCalls[8], Is.EqualTo(1));
            Assert.That(y.PassengerKm[8], Is.EqualTo(book.Yesterday[3].PassengerKm[8]));
            Assert.That(y.VehicleKm, Is.EqualTo(12.5));
            Assert.That(y.FaresCents, Is.EqualTo(1234));
            Assert.That(back.ModesYesterday.Car, Is.EqualTo(7));
            Assert.That(back.ModesYesterday.GaveUp, Is.EqualTo(2));
            Assert.That(back.Modes.Walk, Is.EqualTo(3));
            var again = new MemoryStream();
            using (var w = new BinaryWriter(again, System.Text.Encoding.UTF8, true)) back.Write(w);
            Assert.That(again.ToArray(), Is.EqualTo(bytes), "written again, the same bytes");

            // Hostile: a huge line count is refused, not allocated.
            byte[] hostile = (byte[])bytes.Clone();
            int linesAt = 1 + 4 + 4 + 2 * (4 + 13 * 8);
            System.BitConverter.GetBytes(int.MaxValue).CopyTo(hostile, linesAt);
            Assert.Throws<InvalidDataException>(() => new TransitStatsBook().Read(new BinaryReader(new MemoryStream(hostile))));
            hostile[0] = 99;
            Assert.Throws<InvalidDataException>(() => new TransitStatsBook().Read(new BinaryReader(new MemoryStream(hostile))), "a newer format");
        }

        /// <summary>A lorry that books a bay and then cannot set off (#541) gives the bay back, so the next one does not queue behind it.</summary>
        [Test]
        public void ABayBookedForALorryThatDoesNotComeIsGivenBack()
        {
            var dock = new BaySchedule(BayKind.Dock, 1);
            dock.Book(100, 50, out _, out _, out BayBooking first);
            Assert.That(dock.Cancel(first), Is.True);
            Assert.That(dock.Book(120, 50, out ulong waited, out _), Is.EqualTo(170), "the bay is free again");
            Assert.That(waited, Is.EqualTo(0));

            // Not once a later booking took the bay after it, nor for a lorry that stood in the street.
            dock.Book(170, 50, out _, out _, out BayBooking second);
            dock.Book(180, 50, out _, out _);
            Assert.That(dock.Cancel(second), Is.False);
            Assert.That(dock.FreeAt(0), Is.EqualTo(270));
            var kerb = new BaySchedule(BayKind.Kerbside, 1);
            kerb.Book(100, 50, out _, out _);
            kerb.Book(110, 50, out _, out bool doubleParked, out BayBooking street);
            Assert.That(doubleParked, Is.True);
            Assert.That(kerb.Cancel(street), Is.False);
            Assert.That(kerb.FreeAt(0), Is.EqualTo(150));
        }

        [Test]
        public void TramsKeepToTheirGaugeAndSlopes()
        {
            TransitVehicleType modern = TransitVehicleCatalog.Type("tram.lowfloor");
            TransitVehicleType hill = TransitVehicleCatalog.Type("tram.hill");
            Assert.That(modern.GaugeMm, Is.EqualTo(1435));
            Assert.That(hill.GaugeMm, Is.EqualTo(1000), "the hill tram is metre gauge");
            Assert.That(Traction.GaugeFits(modern.GaugeMm, 0), Is.True, "a road with no gauge set has standard gauge");
            Assert.That(Traction.GaugeFits(hill.GaugeMm, 0), Is.False);
            Assert.That(Traction.GaugeFits(hill.GaugeMm, 1000), Is.True);
            Assert.That(Traction.GaugeFits(modern.GaugeMm, 1000), Is.False);

            // A 10 % street: the hill tram climbs it (13.5 %), the low-floor tram (8 %) does not.
            Assert.That(Traction.Climbs(hill, 100), Is.True);
            Assert.That(Traction.Climbs(modern, 100), Is.False);
            Assert.That(Traction.Climbs(modern, -80), Is.True, "8 % down is 8 %");
            Assert.That(TransitVehicleCatalog.Types.Where(t => t.Mode == TransitMode.Tram).All(t => t.UsesWire && t.NeedsWire), Is.True);
            Assert.That(TransitVehicleCatalog.Type("bus.city").GaugeMm, Is.EqualTo(0), "road vehicles have no gauge");
        }

        [Test]
        public void TrolleybusesBridgeGapsInTheWiresOnTheirBattery()
        {
            TransitVehicleType t = TransitVehicleCatalog.Type("trolleybus.standard");
            Assert.That(t.UsesWire, Is.True);
            Assert.That(t.NeedsWire, Is.False, "the base trolleybus is dual-mode");
            Assert.That(t.BatteryRangeMetres, Is.EqualTo(20_000));

            TrolleyBattery b = TrolleyBattery.Full(t);
            Assert.That(b.Run(15_000, wired: false), Is.True);
            Assert.That(b.ChargeMetres, Is.EqualTo(5_000));
            Assert.That(b.CanRun(new[] { (6_000, false) }), Is.False, "6 km off the wire is too far now");
            Assert.That(b.CanRun(new[] { (4_000, true), (6_000, false) }), Is.True, "4 km under the wire puts back 2 km");
            Assert.That(b.ChargeMetres, Is.EqualTo(5_000), "CanRun does not spend the charge");
            Assert.That(b.Run(100_000, wired: true), Is.True);
            Assert.That(b.ChargeMetres, Is.EqualTo(20_000), "never more than full");
            Assert.That(b.Run(25_000, wired: false), Is.False);
            Assert.That(b.ChargeMetres, Is.EqualTo(0));
            b.Recharge();
            Assert.That(b.ChargeMetres, Is.EqualTo(20_000));

            Assert.That(TrolleyBattery.Full(TransitVehicleCatalog.Type("tram.lowfloor")).HasBattery, Is.False);
        }

        [Test]
        public void ElectricLinesDrawPowerWhileTheyRun()
        {
            // 3.5 kWh/km at 18 km/h is 63 kW a tram; four out, 252 kW.
            Assert.That(Traction.LineWatts(TransitVehicleCatalog.Type("tram.lowfloor"), 4), Is.EqualTo(252_000));
            Assert.That(Traction.LineWatts(TransitVehicleCatalog.Type("trolleybus.standard"), 1), Is.EqualTo(32_400));
            Assert.That(Traction.LineWatts(TransitVehicleCatalog.Type("bus.city"), 10), Is.EqualTo(0), "diesel buses draw nothing");
            Assert.That(Traction.LineWatts(TransitVehicleCatalog.Type("tram.lowfloor"), 0), Is.EqualTo(0));
        }

        [Test]
        public void IslandTramStopsStandOnTheMedianOrBesideTheTrack()
        {
            var d = Core.Roads.Lanes.LaneType.Driving;
            var r = Core.Roads.Lanes.LaneType.LightRail;
            var m = Core.Roads.Lanes.LaneType.Median;
            var w = Core.Roads.Lanes.LaneType.Sidewalk;

            // Street with tram: pavement 3, lane 3.25, two 3 m tracks, lane 3.25, pavement 3 (18.5 m).
            var types = new[] { w, d, r, r, d, w };
            var widths = new[] { 3f, 3.25f, 3f, 3f, 3.25f, 3f };
            Assert.That(TramStops.Island(types, widths, 2f, out float offset, out float facing), Is.True, "over the track");
            Assert.That(offset, Is.EqualTo(3f + TramStops.IslandWidthMetres * 0.5f).Within(1e-4f), "beside the right-hand track");
            Assert.That(facing, Is.EqualTo(-1f), "facing the track");
            Assert.That(TramStops.Island(types, widths, -4f, out offset, out facing), Is.True);
            Assert.That(offset, Is.EqualTo(-3f - TramStops.IslandWidthMetres * 0.5f).Within(1e-4f), "beside the left-hand track");
            Assert.That(facing, Is.EqualTo(1f));
            Assert.That(TramStops.Island(types, widths, 8f, out _, out _), Is.False, "the pavement: a kerbside stop");
            Assert.That(TramStops.InTheStreet(4.25f, 9.25f), Is.True);
            Assert.That(TramStops.InTheStreet(10f, 9.25f), Is.False);

            // A 3 m median between the tracks takes a central platform both tracks serve.
            var avenue = new[] { w, d, r, m, r, d, w };
            var avenueWidths = new[] { 3f, 3.25f, 3f, 3f, 3f, 3.25f, 3f };
            Assert.That(TramStops.Island(avenue, avenueWidths, 3.5f, out offset, out _), Is.True);
            Assert.That(offset, Is.EqualTo(0f).Within(1e-4f));

            Assert.That(TramStops.Island(new[] { w, d, d, w }, new[] { 3f, 3.5f, 3.5f, 3f }, 0f, out _, out _), Is.False, "no track: no island");
        }

        [Test]
        public void DoubleEndedTramsChangeEndsAtTheTerminusWhenItIsQuicker()
        {
            Assert.That(TransitVehicleCatalog.Type("tram.lowfloor").DoubleEnded, Is.True, "rail vehicles have two cabs unless their file says one");
            Assert.That(TransitVehicleCatalog.Type("bus.city").DoubleEnded, Is.False);
            var single = new VehicleSpec { Seats = 40, Standing = 100, Doors = 4, Primary = EnergySource.OverheadWire, GaugeMm = 1435, Cabs = 1 };
            Assert.That(TransitVehicleCatalog.FromSpec("tram.single", "Single-ended tram", TransitMode.Tram, "tram", single).DoubleEnded, Is.False);

            Assert.That(TramStops.ChangesEnds(forwardSeconds: 300f, backSeconds: 120f), Is.True, "the crossover saves the run round the loop");
            Assert.That(TramStops.ChangesEnds(forwardSeconds: 150f, backSeconds: 120f), Is.False, "changing ends takes longer than the loop");
            Assert.That(TramStops.ChangesEnds(forwardSeconds: -1f, backSeconds: 500f), Is.True, "no loop: only back");
            Assert.That(TramStops.ChangesEnds(forwardSeconds: 100f, backSeconds: -1f), Is.False, "no way back");
        }
    }
}
