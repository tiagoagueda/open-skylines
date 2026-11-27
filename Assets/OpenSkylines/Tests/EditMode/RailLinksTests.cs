using System.Collections.Generic;
using NUnit.Framework;
using OpenSkylines.Core.Economy;
using OpenSkylines.Core.Rail;
using OpenSkylines.Core.Transit;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// Rail links at the map edge (issue #211): which lines may leave the map
    /// and how long they are away, the passengers they carry to and from the
    /// outside world, and what a railway leaving the map carries for the economy.
    /// </summary>
    public class RailLinksTests
    {
        [Test]
        public void CoachesAndMainLineTrainsLeaveTheMapButNotMetrosOrBuses()
        {
            foreach (TransitMode mode in new[] { TransitMode.Coach, TransitMode.CommuterRail, TransitMode.HeavyRail, TransitMode.HighSpeedRail })
            {
                Assert.That(OutsideLinks.CanLeaveMap(mode), Is.True, mode.ToString());
            }

            foreach (TransitMode mode in new[] { TransitMode.Bus, TransitMode.Tram, TransitMode.Metro, TransitMode.LightRail, TransitMode.Trolleybus })
            {
                Assert.That(OutsideLinks.CanLeaveMap(mode), Is.False, mode.ToString());
            }

            Assert.That(OutsideLinks.ByRail(TransitMode.HeavyRail), Is.True);
            Assert.That(OutsideLinks.ByRail(TransitMode.Coach), Is.False);
        }

        [Test]
        public void TrainsAreAwayForTheRunThereAndBackAndTheirRest()
        {
            // 150 km each way at 110 km/h, rounded up, and half an hour at the far town.
            Assert.That(OutsideLinks.OutsideSeconds(TransitMode.HeavyRail, 150), Is.EqualTo((2 * 150 * 3600 + 109) / 110 + 30 * 60));
            Assert.That(OutsideLinks.OutsideSeconds(TransitMode.HighSpeedRail, 300), Is.LessThan(OutsideLinks.OutsideSeconds(TransitMode.HeavyRail, 300)));
            Assert.That(OutsideLinks.OutsideMetres(TransitMode.HeavyRail, 150), Is.EqualTo(300_000f));

            // Coaches keep their own rules (#185).
            Assert.That(OutsideLinks.OutsideSeconds(TransitMode.Coach, 60), Is.EqualTo(CoachLinks.OutsideSeconds(60)));
            Assert.That(OutsideLinks.ClampKm(TransitMode.Coach, 5000), Is.EqualTo(CoachLinks.MaxDistanceKm));
            Assert.That(OutsideLinks.ClampKm(TransitMode.HeavyRail, 5000), Is.EqualTo(1500));
            Assert.That(OutsideLinks.ClampKm(TransitMode.CommuterRail, 1), Is.EqualTo(OutsideLinks.MinDistanceKm(TransitMode.CommuterRail)));
            Assert.That(OutsideLinks.DefaultDistanceKm(TransitMode.HighSpeedRail), Is.GreaterThan(OutsideLinks.DefaultDistanceKm(TransitMode.CommuterRail)));
        }

        [Test]
        public void TrainsComeInFullInTheMorningAndGoOutFullInTheEvening()
        {
            const int places = 600;
            int inMorning = OutsideLinks.Passengers(TransitMode.CommuterRail, places, 8, intoTown: true);
            int outMorning = OutsideLinks.Passengers(TransitMode.CommuterRail, places, 8, intoTown: false);
            int inEvening = OutsideLinks.Passengers(TransitMode.CommuterRail, places, 17, intoTown: true);
            int outEvening = OutsideLinks.Passengers(TransitMode.CommuterRail, places, 17, intoTown: false);
            Assert.That(inMorning, Is.GreaterThan(outMorning));
            Assert.That(outEvening, Is.GreaterThan(inEvening));
            Assert.That(inMorning, Is.LessThanOrEqualTo(places));
            Assert.That(OutsideLinks.Passengers(TransitMode.HeavyRail, places, 3, intoTown: true), Is.LessThan(OutsideLinks.Passengers(TransitMode.HeavyRail, places, 12, intoTown: true)));
            Assert.That(OutsideLinks.Passengers(TransitMode.HeavyRail, places, 12, intoTown: true), Is.EqualTo(OutsideLinks.Passengers(TransitMode.HeavyRail, places, 12 + 24, intoTown: true)));
        }

        [Test]
        public void PassengersAreSpreadOverTheStopsWithNoneLost()
        {
            int[] shares = OutsideLinks.Spread(10, 3);
            Assert.That(shares, Is.EqualTo(new[] { 4, 3, 3 }));
            Assert.That(OutsideLinks.Spread(5, 0), Is.Empty);
            Assert.That(OutsideLinks.Spread(-3, 2), Is.EqualTo(new[] { 0, 0 }));
        }

        [Test]
        public void OutboundGetOnBeforeTheEdgeAndInboundGetOffAfterIt()
        {
            // s0 s1 s2 edge s2 s1: a two-way line of three stops out to the edge.
            Assert.That(OutsideLinks.TownPlaces(6, 3, beforeEdge: true), Is.EqualTo(new[] { 0, 1, 2 }));
            Assert.That(OutsideLinks.TownPlaces(6, 3, beforeEdge: false), Is.EqualTo(new[] { 4, 5, 0 }));
            Assert.That(OutsideLinks.TownPlaces(6, -1, beforeEdge: false), Is.Empty);
        }

        [Test]
        public void TicketsCostMoreFurtherAndFaster()
        {
            Assert.That(OutsideLinks.FareCents(TransitMode.HeavyRail, 300), Is.GreaterThan(OutsideLinks.FareCents(TransitMode.HeavyRail, 100)));
            Assert.That(OutsideLinks.FareCents(TransitMode.HighSpeedRail, 300), Is.GreaterThan(OutsideLinks.FareCents(TransitMode.HeavyRail, 300)));
        }

        [Test]
        public void OutsideRidersAreTaggedAndBoardBehindThoseWaiting()
        {
            Rider local = new Rider { TripId = 42, Count = 3 };
            local.Legs.Add(new TransitLeg(7, 0, 2));
            Rider outside = OutsideLinks.MakeRider(7, 0, 3, 5, 99);
            Assert.That(OutsideLinks.IsOutsideRider(outside), Is.True);
            Assert.That(OutsideLinks.IsOutsideRider(local), Is.False);
            Assert.That(outside.Count, Is.EqualTo(5));
            Assert.That(outside.Leg.AlightAt, Is.EqualTo(3));

            // Six places: the three from town get on, the five for beyond the map do not fit and are taken off the stop.
            var queues = new StopQueues();
            queues.Enqueue(local, 10);
            queues.Enqueue(outside, 10);
            var type = new TransitVehicleType { Id = "test.train", Mode = TransitMode.HeavyRail, Capacity = 6, ComfortCapacity = 6 };
            var load = new VehicleLoad();
            var alighted = new List<Rider>();
            var boarded = new List<Rider>();
            StopCall call = Boarding.Serve(type, load, queues, 7, 0, 20, alighted, boarded);
            Assert.That(call.Boarded, Is.EqualTo(3));
            Assert.That(call.Denied, Is.EqualTo(5));
            Assert.That(queues.RemoveWhere(7, 0, OutsideLinks.IsOutsideRider), Is.EqualTo(5));
            Assert.That(queues.Waiting(7, 0), Is.EqualTo(0));
            Assert.That(queues.RemoveWhere(7, 0, OutsideLinks.IsOutsideRider), Is.EqualTo(0));
        }

        [Test]
        public void ARailwayCarriesFreightByItsTracksButHighSpeedTrackNone()
        {
            Assert.That(RailLinkCapacity.FreightKgPerDay(RailKind.Heavy, 2), Is.EqualTo(2L * 30 * RailLinkCapacity.KgPerFreightTrain));
            Assert.That(RailLinkCapacity.FreightKgPerDay(RailKind.Commuter, 2), Is.LessThan(RailLinkCapacity.FreightKgPerDay(RailKind.Heavy, 2)));
            Assert.That(RailLinkCapacity.FreightKgPerDay(RailKind.HighSpeed, 2), Is.EqualTo(0));
            Assert.That(RailLinkCapacity.IsLink(RailKind.Metro), Is.False);
            Assert.That(RailLinkCapacity.IsLink(RailKind.LightRail), Is.False);
            Assert.That(RailLinkCapacity.IsLink(RailKind.HighSpeed), Is.True);

            var view = new ExternalLinkView { Id = 1, Mode = TransportMode.Rail };
            RailLinkCapacity.Apply(ref view, RailKind.HighSpeed, 2, null);
            Assert.That(view.CapacityKgPerDay, Is.LessThan(0), "no freight, not no limit");
            Assert.That(view.CommutersPerDay, Is.LessThan(0), "no passenger line: no in-commuters");
            var link = new ExternalLink { View = view };
            Assert.That(link.RoomKg, Is.EqualTo(0));
            Assert.That(link.HasRoom(1), Is.False);
            Assert.That(link.CarriesCommuters, Is.False);

            // A limit of 0 still means none at all.
            Assert.That(new ExternalLink { View = new ExternalLinkView { CapacityKgPerDay = 0 } }.RoomKg, Is.EqualTo(long.MaxValue));
        }

        [Test]
        public void InCommutersComeByTheMorningTrainsThatLeaveTheMapThere()
        {
            // An intercity timetable: a train an hour from 6, so four leave in the morning (6, 7, 8, 9).
            var lines = new List<(Timetable timetable, int places)> { (LineKinds.Intercity(), 500) };
            Assert.That(RailLinkCapacity.CommutersPerDay(lines), Is.EqualTo(4 * 500));
            lines.Add((LineKinds.Intercity(), 300));
            Assert.That(RailLinkCapacity.CommutersPerDay(lines), Is.EqualTo(4 * 800));
            Assert.That(RailLinkCapacity.CommutersPerDay(new List<(Timetable, int)>()), Is.EqualTo(-1));

            var view = new ExternalLinkView { Mode = TransportMode.Rail };
            RailLinkCapacity.Apply(ref view, RailKind.Heavy, 2, lines);
            var link = new ExternalLink { View = view };
            Assert.That(link.CarriesCommuters, Is.True);
            Assert.That(link.HasRoom(1000), Is.True);
        }
    }
}
