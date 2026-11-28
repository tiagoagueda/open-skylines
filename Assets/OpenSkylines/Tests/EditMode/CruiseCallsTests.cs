using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.People;
using OpenSkylines.Core.Services;
using OpenSkylines.Core.Shipping;
using OpenSkylines.Core.Transport;
using Vector2 = System.Numerics.Vector2;

namespace OpenSkylines.Tests
{
    /// <summary>Cruise ships calling and their passengers' day ashore (issue #217): plain C#.</summary>
    public class CruiseCallsTests
    {
        const int Day = 20_000; // a Friday in October 2024
        static readonly MapPoint TerminalAt = new MapPoint(0, 0);

        static CruiseTerminal Terminal(int id, int berths = 2, int length = 400, int depthDm = 120, long fee = 800) =>
            new CruiseTerminal
            {
                Id = id, Position = new MapPoint(id * 10, 0),
                Spec = new CruiseBerthSpec { Berths = berths, LengthMetres = length, DepthDecimetres = depthDm, FeeCentsPerPassenger = fee },
            };

        static CruiseDay Draw(int day, IReadOnlyList<CruiseTerminal> terminals, int attraction = 1000, int season = 1000, int weather = 100, uint seed = 7)
        {
            var into = new CruiseDay();
            CruiseCalls.Draw(day, seed, new TerminalCruiseBerths(terminals), attraction, season, weather, into);
            return into;
        }

        static List<VisitorVenue> Venues() => new List<VisitorVenue>
        {
            new VisitorVenue { Kind = VenueKind.Eatery, FirmId = 10, Position = new MapPoint(500, 0), Hours = new OpeningHours(10 * 60, 23 * 60, OpeningHours.EveryDay), CapacityPerDay = 2000 },
            new VisitorVenue { Kind = VenueKind.Shop, FirmId = 11, Position = new MapPoint(300, 200), Hours = new OpeningHours(9 * 60, 20 * 60, OpeningHours.EveryDay), CapacityPerDay = 4000 },
        };

        static Attraction Sight(int id, int x, int capacity = 100_000) => new Attraction
        {
            Source = AttractionSource.Service, Id = id, Position = new MapPoint(x, 0),
            Spec = new AttractionSpec { Kind = AttractionKind.Museum, Points = 80, CapacityPerDay = capacity, StayMinutes = 90, TicketCents = 500 },
        };

        [Test]
        public void AShipTakesTheShortestBerthItFits()
        {
            CruiseShip large = CruiseCalls.Ship(CruiseShipClass.Large);
            CruiseShip small = CruiseCalls.Ship(CruiseShipClass.Small);
            var terminals = new[] { Terminal(1, berths: 1, length: 400), Terminal(2, berths: 1, length: 200), Terminal(3, berths: 1, length: 300, depthDm: 80) };
            Assert.That(TerminalCruiseBerths.Fits(large, terminals[0]), Is.True);
            Assert.That(TerminalCruiseBerths.Fits(large, terminals[1]), Is.False, "too short");
            Assert.That(TerminalCruiseBerths.Fits(large, terminals[2]), Is.False, "8.5 m draught and a metre under the keel need 9.5 m");

            var berths = new TerminalCruiseBerths(terminals);
            Assert.That(berths.TryBerth(small, 1, 0, 1, out CruiseBerthing b), Is.True);
            Assert.That(b.TerminalId, Is.EqualTo(2), "the small ship takes the shortest berth it fits");
            Assert.That(berths.TryBerth(large, 2, 0, 1, out b), Is.True);
            Assert.That(b.TerminalId, Is.EqualTo(1));
            Assert.That(b.FeeCentsPerPassenger, Is.EqualTo(800));
            Assert.That(berths.TryBerth(large, 3, 0, 1, out _), Is.False, "the only berth long and deep enough is taken");
            Assert.That(berths.TryBerth(small, 4, 0, 1, out b), Is.True);
            Assert.That(b.TerminalId, Is.EqualTo(3), "a small ship still fits the shallow one");
        }

        [Test]
        public void CallsFollowTheSightsAndTheSeason()
        {
            var terminals = new[] { Terminal(1, berths: 10) };
            int Year(int attraction, bool summerOnly)
            {
                int n = 0;
                for (int d = Day; d < Day + 365; d++)
                {
                    GameCalendar.CivilFromDays(d, out _, out int month, out _);
                    int season = CruiseCalls.SeasonPermille(d, null, false);
                    if (summerOnly && (month < 6 || month > 8)) continue;
                    n += Draw(d, terminals, attraction, season).Calls.Count;
                }

                return n;
            }

            int plain = Year(0, false), famous = Year(1000, false);
            Assert.That(plain, Is.InRange(25, 110), "about a ship a week with nothing to see");
            Assert.That(famous, Is.GreaterThan(plain * 3), "sights bring the cruise lines");
            Assert.That(CruiseCalls.SeasonPermille(Day + 270, null, false), Is.GreaterThan(CruiseCalls.SeasonPermille(Day + 90, null, false)),
                "July has more ships than January");
            Assert.That(CruiseCalls.SeasonPermille(Day + 90, null, true), Is.GreaterThan(CruiseCalls.SeasonPermille(Day + 270, null, true)),
                "south of the equator the season is the other way round");
            Assert.That(Year(1000, true) * 4, Is.GreaterThan(famous), "a summer quarter has more than a quarter of the year's ships");
        }

        [Test]
        public void ACallIsSoundAndTheSameEveryTime()
        {
            var terminals = new[] { Terminal(1, berths: 4) };
            int total = 0;
            for (int d = Day; d < Day + 60; d++)
            {
                CruiseDay a = Draw(d, terminals, 2000, 2000), b = Draw(d, terminals, 2000, 2000);
                total += a.Calls.Count;
                Assert.That(a.Calls.Count, Is.EqualTo(b.Calls.Count));
                for (int i = 0; i < a.Calls.Count; i++)
                {
                    CruiseCall c = a.Calls[i];
                    Assert.That(c.Vessel, Is.EqualTo(b.Calls[i].Vessel));
                    Assert.That(c.Passengers, Is.EqualTo(b.Calls[i].Passengers));
                    CruiseShip ship = CruiseCalls.Ship(c.Ship);
                    Assert.That(c.ArriveMinute, Is.InRange(7 * 60, 8 * 60 + 30));
                    Assert.That(c.AllAboardMinute, Is.GreaterThan(c.ArriveMinute + 6 * 60));
                    Assert.That(c.AllAboardMinute, Is.LessThanOrEqualTo(19 * 60));
                    Assert.That(c.Passengers, Is.InRange(ship.Passengers * 9 / 10, ship.Passengers * 105 / 100));
                    Assert.That(c.Ashore, Is.InRange(c.Passengers * 70 / 100, c.Passengers * 85 / 100));
                    Assert.That(c.FeeCents, Is.EqualTo(c.Passengers * 800L));
                    Assert.That(c.TerminalId, Is.EqualTo(1));
                }

                Assert.That(a.Calls.Select(c => c.Berth).Distinct().Count(), Is.EqualTo(a.Calls.Count), "one ship a berth");
                Assert.That(a.Calls.Count + a.TurnedAway, Is.LessThanOrEqualTo(CruiseCalls.MaxCallsPerDay));
            }

            Assert.That(total, Is.GreaterThan(30), "the checks above saw ships");
        }

        [Test]
        public void ShipsWithNoBerthOrNoWayInGoElsewhere()
        {
            int turned = 0, calls = 0;
            for (int d = Day; d < Day + 200; d++)
            {
                CruiseDay shallow = Draw(d, new[] { Terminal(1, berths: 3, length: 400, depthDm: 70) }, 2000, 2000);
                Assert.That(shallow.Calls.All(c => c.Ship == CruiseShipClass.Expedition || c.Ship == CruiseShipClass.Small), "only the small ships fit 7 m");
                turned += shallow.TurnedAway;
                calls += shallow.Calls.Count;

                var blocked = new CruiseDay();
                CruiseCalls.Draw(d, 7, new TerminalCruiseBerths(new[] { Terminal(1, berths: 3) }), 2000, 2000, 100, blocked,
                    (ship, berth) => ship.AirDraughtMetres <= 45);
                Assert.That(blocked.Calls.All(c => CruiseCalls.Ship(c.Ship).AirDraughtMetres <= 45), "the tall ships do not pass under the bridge");
            }

            Assert.That(turned, Is.GreaterThan(calls), "most of the fleet needs deeper water");
            Assert.That(calls, Is.GreaterThan(0));
            Assert.That(Draw(Day, System.Array.Empty<CruiseTerminal>(), 2000, 2000).Calls, Is.Empty);
        }

        [Test]
        public void PassengersGoAshoreInPartiesWithTheirOwnIds()
        {
            var call = new CruiseCall { TerminalId = 4, Position = TerminalAt, Ashore = 2501, ArriveMinute = 8 * 60, AllAboardMinute = 17 * 60, Ship = CruiseShipClass.Large };
            var parties = new List<TouristParty>();
            CruiseCalls.Parties(Day, 7, 3, call, parties);
            Assert.That(parties.Sum(p => p.Guests), Is.EqualTo(2501));
            Assert.That(parties.All(p => p.Cruise && p.Guests >= 1 && p.Guests <= CruiseCalls.MaxPartyGuests));
            Assert.That(parties.All(p => p.AshoreMinute >= 8 * 60 + 30 && p.AshoreMinute <= 9 * 60 + 30));
            Assert.That(parties.Select(p => p.PartyId).Distinct().Count(), Is.EqualTo(parties.Count));
            ulong person = OutsideVisitors.CruiseId(Day, parties[0].PartyId);
            Assert.That(OutsideVisitors.IsOutsidePerson(person) && OutsideVisitors.IsCruisePassenger(person));
            Assert.That(OutsideVisitors.IsHotelGuest(person), Is.False, "not a hotel guest");
            Assert.That(OutsideVisitors.IsCruisePassenger(OutsideVisitors.GuestId(parties[0].PartyId)), Is.False);
            Assert.That(OutsideVisitors.IsCruisePassenger(OutsideVisitors.VisitorId(Day, 5, true)), Is.False, "nor a fan");
            Assert.That(OutsideVisitors.CruiseId(Day, CruiseCalls.PartyId(0, 1)), Is.Not.EqualTo(OutsideVisitors.CruiseId(Day, CruiseCalls.PartyId(1, 1))));
        }

        [Test]
        public void ADayAshoreEndsAboardBeforeTheShipSails()
        {
            var call = new CruiseCall { TerminalId = 4, Position = TerminalAt, Ashore = 600, ArriveMinute = 8 * 60, AllAboardMinute = 16 * 60 + 30, Ship = CruiseShipClass.Midsize };
            var parties = new List<TouristParty>
            {
                new TouristParty { PartyId = 1, HotelId = 3, Hotel = new MapPoint(800, 800), Guests = 2, Purpose = StayPurpose.Leisure },
            };
            CruiseCalls.Parties(Day, 7, 0, call, parties);
            var plan = new TourismPlan();
            Tourism.PlanDays(Day, 7, 1, parties, new[] { Sight(1, 1500), Sight(2, -2000), Sight(3, 60_000) }, Venues(), null, 100, plan);

            Assert.That(plan.Parties, Is.EqualTo(1), "the hotel party is counted as before");
            Assert.That(plan.CruiseParties, Is.EqualTo(parties.Count - 1));
            Assert.That(plan.CruisePartiesOut, Is.EqualTo(plan.CruiseParties), "everyone ashore goes somewhere");
            Assert.That(plan.CruiseVisits, Is.GreaterThan(0));
            Assert.That(plan.CruiseVisits, Is.LessThanOrEqualTo(plan.AttractionVisits));
            Assert.That(plan.Trips.Any(t => OutsideVisitors.IsCruisePassenger(t.PersonId) && t.To.Kind == TouristStopKind.Attraction && t.To.Id == 3), Is.False,
                "the sight 60 km off is too far for the day ashore");

            foreach (IGrouping<ulong, TouristTrip> person in plan.Trips.Where(t => OutsideVisitors.IsCruisePassenger(t.PersonId)).GroupBy(t => t.PersonId))
            {
                List<TouristTrip> trips = person.ToList();
                Assert.That(trips[0].From.Kind, Is.EqualTo(TouristStopKind.Ship), "off the ship");
                Assert.That(trips[0].DepartMinute, Is.GreaterThanOrEqualTo(8 * 60 + 30));
                TouristTrip last = trips[trips.Count - 1];
                Assert.That(last.To.Kind, Is.EqualTo(TouristStopKind.Ship), "back aboard");
                Assert.That(last.BackToHotel, Is.True);
                int travel = OutsideVisitors.TravelSeconds(last.From.Position.DistanceTo(TerminalAt), false) / 60;
                Assert.That(last.DepartMinute + travel, Is.LessThanOrEqualTo(call.AllAboardMinute), "in time for all aboard");
                for (int i = 1; i < trips.Count; i++) Assert.That(trips[i].From.Position, Is.EqualTo(trips[i - 1].To.Position));
            }
        }

        [Test]
        public void ContentDeclaresCruiseTerminals()
        {
            var root = new Dictionary<string, object>
            {
                ["categories"] = new List<object> { new Dictionary<string, object> { ["id"] = "transport", ["name"] = "Transport" } },
                ["services"] = new List<object>
                {
                    new Dictionary<string, object>
                    {
                        ["id"] = "transport.cruise-terminal", ["name"] = "Cruise terminal", ["category"] = "transport",
                        ["cruise"] = new Dictionary<string, object> { ["berths"] = 2.0, ["length"] = 340.0, ["depth"] = 10.5, ["fee"] = 6.5 },
                    },
                    new Dictionary<string, object>
                    {
                        ["id"] = "transport.pier", ["name"] = "Pier", ["category"] = "transport",
                        ["cruise"] = new Dictionary<string, object>(),
                    },
                },
            };
            var registry = new ServiceRegistry();
            ServiceContentReader.Read(registry, root, "test.lua");
            CruiseBerthSpec spec = registry.Find("transport.cruise-terminal").Cruise;
            Assert.That(spec.Berths, Is.EqualTo(2));
            Assert.That(spec.LengthMetres, Is.EqualTo(340));
            Assert.That(spec.DepthDecimetres, Is.EqualTo(105));
            Assert.That(spec.FeeCentsPerPassenger, Is.EqualTo(650));
            Assert.That(registry.Find("transport.cruise-terminal").Check(registry), Is.Null);
            CruiseBerthSpec plain = registry.Find("transport.pier").Cruise;
            Assert.That(plain.Berths, Is.EqualTo(1));
            Assert.That(plain.FeeCentsPerPassenger, Is.EqualTo(CruiseCalls.DefaultFeeCentsPerPassenger));
            Assert.That(registry.Find("culture.museum")?.Cruise, Is.Null);

            root["services"] = new List<object>
            {
                new Dictionary<string, object> { ["id"] = "transport.bad", ["category"] = "transport", ["cruise"] = new Dictionary<string, object> { ["depth"] = 50.0 } },
            };
            Assert.Throws<ServiceContentReader.ContentException>(() => ServiceContentReader.Read(new ServiceRegistry(), root, "bad.lua"));
            Assert.That(new CruiseBerthSpec { Berths = 0 }.Check("x"), Is.Not.Null);
        }

        [Test]
        public void PortBerthsThatHandleCruiseTakeShipsAndAreBooked()
        {
            PortSpec spec = PortSpec.Defaults(PortKind.Quay);
            spec.Handles = PortCargo.Cruise;
            spec.BerthLengthMetres = 320;
            spec.MaxDraughtMetres = 11;
            PortFacility deep = PortSiting.Measure(5, "test/cruise-quay", spec, 320, 30, 0, 0, 0, (x, z) => z > 10 ? 11f : 0f);
            PortFacility shallow = PortSiting.Measure(9, "test/cruise-quay", spec, 320, 30, 5000, 0, 0, (x, z) => z > 10 ? 6f : 0f);
            var ports = new PortFacilities();
            ports.SetFacilities(new[] { deep, shallow });
            long dayStart = (long)Day * GameCalendar.MsPerDay;

            var berths = new PortCruiseBerths(ports, Day, dayStart);
            CruiseShip large = CruiseCalls.Ship(CruiseShipClass.Large);
            Assert.That(berths.TryBerth(large, CruiseCalls.Vessel(Day, 0), dayStart + 1, dayStart + 2 * 3_600_000, out CruiseBerthing b), Is.True);
            Assert.That(b.TerminalId, Is.EqualTo(5), "only the deep quay takes an 8.5 m draught");
            Assert.That(b.FeeCentsPerPassenger, Is.EqualTo(CruiseCalls.DefaultFeeCentsPerPassenger));
            Assert.That(ports.IsFree(PortBerth.Of(5, 0), dayStart), Is.False, "booked for the ship");
            Assert.That(berths.TryBerth(large, CruiseCalls.Vessel(Day, 1), dayStart + 1, dayStart + 2 * 3_600_000, out _), Is.False, "no second deep berth");
            Assert.That(berths.TryBerth(CruiseCalls.Ship(CruiseShipClass.Expedition), CruiseCalls.Vessel(Day, 2), dayStart, dayStart + 1000, out b), Is.True);
            Assert.That(b.TerminalId, Is.EqualTo(9), "a small ship lies at the shallow quay");

            // Drawn again (a game loaded at midnight), the day's ships let go of their berths first and come out the same.
            var first = new CruiseDay();
            CruiseCalls.Draw(Day, 7, new PortCruiseBerths(ports, Day, dayStart), 2000, 2000, 100, first);
            var again = new CruiseDay();
            CruiseCalls.Draw(Day, 7, new PortCruiseBerths(ports, Day, dayStart), 2000, 2000, 100, again);
            Assert.That(again.Calls.Select(c => (c.Vessel, c.TerminalId)), Is.EqualTo(first.Calls.Select(c => (c.Vessel, c.TerminalId))));
            Assert.That(again.TurnedAway, Is.EqualTo(first.TurnedAway));
        }

        /// <summary>The sea at the map's edge, a channel in to a berth, and a fixed bridge 55 m high over it.</summary>
        static WaterwayNetwork Harbour()
        {
            var net = new WaterwayNetwork();
            int edge = net.AddNode(new Vector2(0f, -3000f), 20f, atEdge: true);
            int mid = net.AddNode(new Vector2(0f, 0f), 20f);
            int berth = net.AddNode(new Vector2(0f, 1000f), 20f);
            net.AddLane(edge, mid, WaterwayKind.Open, 500f, 20f);
            net.AddLane(mid, berth, WaterwayKind.Open, 500f, 20f);
            net.AddCrossing(new WaterwayCrossing(77, new Vector2(-300f, 500f), new Vector2(300f, 500f), 55f));
            return net;
        }

        [Test]
        public void ShipsSailInUnderTheBridgesLieAlongsideAndSailOut()
        {
            WaterwayNetwork net = Harbour();
            var berthAt = new MapPoint(0, 1000);
            Assert.That(CruiseFleet.CanReach(net, net.EdgeNodes(), CruiseCalls.Ship(CruiseShipClass.Midsize), berthAt, null), Is.True);
            Assert.That(CruiseFleet.CanReach(net, net.EdgeNodes(), CruiseCalls.Ship(CruiseShipClass.Large), berthAt, null), Is.False, "60 m does not pass under 55 m");
            Assert.That(CruiseFleet.CanReach(net, net.EdgeNodes(), CruiseCalls.Ship(CruiseShipClass.Small), new MapPoint(20_000, 20_000), null), Is.False, "no water near the berth");
            Assert.That(CruiseFleet.BoatTypeOf(CruiseShipClass.Large).Id, Is.EqualTo("cruise-ship"), "the boats' own cruise ship");
            Assert.That(CruiseFleet.BoatTypeOf(CruiseShipClass.Mega).LengthM, Is.EqualTo(360f));

            var traffic = new BoatTraffic(net);
            var fleet = new CruiseFleet();
            long vessel = CruiseCalls.Vessel(Day, 0);
            var calls = new[] { new CruiseCall { Vessel = vessel, Ship = CruiseShipClass.Midsize, ArriveMinute = 8 * 60, AllAboardMinute = 17 * 60, ShipAt = berthAt, Position = berthAt } };
            long dayStart = (long)Day * GameCalendar.MsPerDay;
            fleet.Step(traffic, calls, Day, dayStart + 5 * 60 * GameCalendar.MsPerMinute);
            Assert.That(traffic.Count, Is.Zero, "not yet");
            fleet.Step(traffic, calls, Day, dayStart + 6 * 60 * GameCalendar.MsPerMinute + 30 * GameCalendar.MsPerMinute);
            Assert.That(traffic.Count, Is.EqualTo(1), traffic.LastRefusal);
            Boat ship = traffic.Boats[0];
            Assert.That(ship.Owner, Is.EqualTo(CruiseFleet.Owner));
            Assert.That(ship.Tag, Is.EqualTo(vessel));
            for (int s = 0; s < 3000 && ship.State != BoatState.Docked; s++) traffic.Step(1f);
            Assert.That(ship.State, Is.EqualTo(BoatState.Docked), "alongside");
            fleet.Step(traffic, calls, Day, dayStart + 12 * 60 * GameCalendar.MsPerMinute);
            Assert.That(traffic.Count, Is.EqualTo(1), "one ship a call");
            Assert.That(ship.State, Is.EqualTo(BoatState.Docked));
            fleet.Step(traffic, calls, Day, dayStart + 17 * 60 * GameCalendar.MsPerMinute + 31 * GameCalendar.MsPerMinute);
            Assert.That(ship.State, Is.EqualTo(BoatState.Sailing), "sails when all are aboard");
            for (int s = 0; s < 3000 && traffic.Count > 0; s++) traffic.Step(1f);
            Assert.That(traffic.Count, Is.Zero, "gone out to sea");
        }

        [Test]
        public void TheLogKeepsTheShipsAndReadsOlderSaves()
        {
            var plan = new TourismPlan { CruiseParties = 30, CruisePartiesOut = 29, CruiseVisits = 40 };
            CruiseCalls.Draw(Day, 7, new TerminalCruiseBerths(new[] { Terminal(1, berths: 5) }), 2000, 2500, 100, plan.Cruise);
            Assert.That(plan.Cruise.Calls.Count, Is.GreaterThan(0), "ships to keep");
            var log = new TourismLog();
            log.Add(Day, plan);
            Assert.That(log.Cruise.Calls, Is.EqualTo(plan.Cruise.Calls.Count));
            Assert.That(log.Cruise.FeeCents, Is.EqualTo(plan.Cruise.FeeCents));

            var stream = new MemoryStream();
            using (var o = new BinaryWriter(stream, System.Text.Encoding.UTF8, true)) log.Write(o);
            stream.Position = 0;
            TourismLog back;
            using (var i = new BinaryReader(stream)) back = TourismLog.Read(i);
            Assert.That(back.TodayCruiseParties, Is.EqualTo(30));
            Assert.That(back.TodayCruiseOut, Is.EqualTo(29));
            Assert.That(back.TodayCruiseVisits, Is.EqualTo(40));
            Assert.That(back.Cruise.Calls, Is.EqualTo(log.Cruise.Calls));
            Assert.That(back.Cruise.Passengers, Is.EqualTo(log.Cruise.Passengers));
            Assert.That(back.Cruise.TurnedAway, Is.EqualTo(log.Cruise.TurnedAway));
            Assert.That(back.Cruise.Today.Count, Is.EqualTo(plan.Cruise.Calls.Count));
            for (int k = 0; k < back.Cruise.Today.Count; k++)
            {
                CruiseCall a = plan.Cruise.Calls[k], c = back.Cruise.Today[k];
                Assert.That((c.Vessel, c.TerminalId, c.Berth, c.Ship, c.Passengers, c.Ashore, c.ArriveMinute, c.AllAboardMinute, c.FeeCents, c.Position, c.ShipAt),
                    Is.EqualTo((a.Vessel, a.TerminalId, a.Berth, a.Ship, a.Passengers, a.Ashore, a.ArriveMinute, a.AllAboardMinute, a.FeeCents, a.Position, a.ShipAt)));
            }

            // A version 2 log (before the cruise ships) reads with none.
            var old = new MemoryStream();
            using (var o = new BinaryWriter(old, System.Text.Encoding.UTF8, true))
            {
                o.Write(2);
                o.Write(Day);
                o.Write(150);
                o.Write(Day);
                for (int k = 0; k < 5; k++) o.Write(10L);
                for (int k = 0; k < 5; k++) o.Write(3);
                o.Write(100L);
                o.Write(1200);
                o.Write(900);
                o.Write(Day);
                o.Write(0);
            }

            old.Position = 0;
            using (var i = new BinaryReader(old)) back = TourismLog.Read(i);
            Assert.That(back.LastDay, Is.EqualTo(Day));
            Assert.That(back.SeasonPermille, Is.EqualTo(1200));
            Assert.That(back.Cruise.Calls, Is.Zero);
            Assert.That(back.Cruise.Today, Is.Empty);
        }
    }
}
