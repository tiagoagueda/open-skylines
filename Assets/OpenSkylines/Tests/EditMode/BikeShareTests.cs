using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core;
using OpenSkylines.Core.Transit;

namespace OpenSkylines.Tests
{
    /// <summary>Bike and scooter sharing: stations, rides moving vehicles, rebalancing, money, saves and mode choice (issue #175).</summary>
    public class BikeShareTests
    {
        const ulong Second = SimConstants.TicksPerSecond;

        static BikeShareSite Dock(long id, float x, float z, int docks = 10) => new BikeShareSite { Id = id, X = x, Z = z, Docks = docks };

        static BikeShareFleet TwoStations(BikeShareRules rules = null)
        {
            var f = new BikeShareFleet { Rules = rules ?? new BikeShareRules() };
            f.SetStations(new[] { Dock(1, 0, 0), Dock(2, 2000, 0) });
            return f;
        }

        [Test]
        public void NewStationsAreStockedToTheTargetFill()
        {
            BikeShareFleet f = TwoStations();
            Assert.That(f.Station(1).Bikes, Is.EqualTo(6));
            Assert.That(f.Station(1).Scooters, Is.EqualTo(4));
            Assert.That(f.Total(ShareVehicleKind.Bike), Is.EqualTo(12));
        }

        [Test]
        public void ARideMovesTheBikeAndKeepsItsDock()
        {
            BikeShareFleet f = TwoStations();
            BikeShareQuote q = f.Quote(50, 0, 1950, 0, ShareVehicleKind.Bike);
            Assert.That(q.Ok, Is.True);
            Assert.That(q.FromStation, Is.EqualTo(1));
            Assert.That(q.ToStation, Is.EqualTo(2));
            Assert.That(q.WalkMetres, Is.EqualTo(100f).Within(0.01f));
            Assert.That(f.Take(q, 1, 0), Is.EqualTo(1));
            Assert.That(f.Station(1).Bikes, Is.EqualTo(5));
            Assert.That(f.Station(2).Incoming, Is.EqualTo(1));
            Assert.That(f.Station(2).FreeDocks, Is.EqualTo(3));
            Assert.That(f.Total(ShareVehicleKind.Bike), Is.EqualTo(12), "the bike is on its way, not lost");

            ulong end = (ulong)System.Math.Ceiling(q.RideSeconds * Second);
            f.Update(end - 1);
            Assert.That(f.Station(2).Bikes, Is.EqualTo(6));
            f.Update(end);
            Assert.That(f.Station(2).Bikes, Is.EqualTo(7));
            Assert.That(f.Station(2).Incoming, Is.EqualTo(0));
            Assert.That(f.Stats.BikeRides, Is.EqualTo(1));
        }

        [Test]
        public void NoVehicleInReachOrNoDockFreeMeansNoQuote()
        {
            BikeShareFleet f = TwoStations();
            Assert.That(f.Quote(1000, 0, 1950, 0, ShareVehicleKind.Bike).Ok, Is.False, "the first station is too far to walk to");
            Assert.That(f.Quote(0, 0, 1000, 0, ShareVehicleKind.Bike).Ok, Is.False, "no station near the end");

            // Empty station 1, and fill station 2's docks.
            for (int i = 0; i < 4; i++) f.Take(f.Quote(0, 0, 2000, 0, ShareVehicleKind.Bike), 1, 0);
            Assert.That(f.Station(2).FreeDocks, Is.EqualTo(0));
            Assert.That(f.Quote(0, 0, 2000, 0, ShareVehicleKind.Bike).Ok, Is.False, "every dock at the end is full or kept");
            Assert.That(f.Take(new BikeShareQuote { Ok = true, Kind = ShareVehicleKind.Bike, FromStation = 1, ToStation = 2, RideSeconds = 60 }, 1, 0), Is.EqualTo(0));
            Assert.That(f.Quote(0, 0, 2000, 0, ShareVehicleKind.Scooter).Ok, Is.True, "scooters need no dock");
        }

        [Test]
        public void ScootersAreForShortRidesAndCostMore()
        {
            var rules = new BikeShareRules();
            var f = new BikeShareFleet { Rules = rules };
            f.SetStations(new[] { Dock(1, 0, 0), Dock(2, 6000, 0), Dock(3, 1000, 0) });
            Assert.That(f.Quote(0, 0, 6000, 0, ShareVehicleKind.Scooter).Ok, Is.False);
            Assert.That(f.Quote(0, 0, 6000, 0, ShareVehicleKind.Bike).Ok, Is.True);
            Assert.That(rules.FareCents(ShareVehicleKind.Bike, 61), Is.EqualTo(20));
            Assert.That(rules.FareCents(ShareVehicleKind.Scooter, 61), Is.EqualTo(80));
        }

        [Test]
        public void RebalancingMovesVehiclesBackTowardsTheTarget()
        {
            var rules = new BikeShareRules { ScootersPerStation = 0 };
            BikeShareFleet f = TwoStations(rules);
            f.Update(0);
            for (int i = 0; i < 4; i++) f.Take(f.Quote(0, 0, 2000, 0, ShareVehicleKind.Bike), 1, 0);
            f.Update(30 * 60 * Second);
            Assert.That(f.Station(1).Bikes, Is.EqualTo(2));
            Assert.That(f.Station(2).Bikes, Is.EqualTo(10));

            f.Update(60 * 60 * Second);
            Assert.That(f.Station(1).Bikes, Is.EqualTo(6));
            Assert.That(f.Station(2).Bikes, Is.EqualTo(6));
            Assert.That(f.Stats.Rebalanced, Is.EqualTo(4));
        }

        [Test]
        public void AMunicipalSchemeGetsTheFaresAndPaysTheCostsAPrivateOneNeither()
        {
            BikeShareFleet f = TwoStations();
            f.Update(0);
            f.Take(f.Quote(0, 0, 2000, 0, ShareVehicleKind.Bike), 3, 0);
            f.Update(24 * 3600 * Second);
            f.TakeMoney(out long income, out long cost);
            Assert.That(income, Is.GreaterThan(0));
            Assert.That(cost, Is.GreaterThanOrEqualTo(20 * 150), "a day of 20 vehicles");

            BikeShareFleet p = TwoStations(new BikeShareRules { Operator = OperatorKind.Concession });
            p.Update(0);
            p.Take(p.Quote(0, 0, 2000, 0, ShareVehicleKind.Bike), 1, 0);
            p.Update(24 * 3600 * Second);
            p.TakeMoney(out income, out cost);
            Assert.That(income, Is.EqualTo(0));
            Assert.That(cost, Is.EqualTo(0));
            Assert.That(p.Stats.FareCents, Is.GreaterThan(0), "the operator still earns");
        }

        [Test]
        public void AStationRemovedHandsItsBikesToTheNearestWithRoom()
        {
            var f = new BikeShareFleet();
            f.SetStations(new[] { Dock(1, 0, 0), Dock(2, 100, 0), Dock(3, 5000, 0) });
            f.SetStations(new[] { Dock(2, 100, 0), Dock(3, 5000, 0) });
            Assert.That(f.Station(1), Is.Null);
            Assert.That(f.Station(2).Bikes, Is.EqualTo(10));
            Assert.That(f.Station(3).Bikes, Is.EqualTo(8));
            Assert.That(f.Total(ShareVehicleKind.Bike), Is.EqualTo(18));
        }

        [Test]
        public void SavesRoundTripAndReplayTheSame()
        {
            BikeShareFleet a = TwoStations();
            a.Update(0);
            a.Take(a.Quote(0, 0, 2000, 0, ShareVehicleKind.Bike), 2, 10);
            a.Take(a.Quote(0, 0, 2000, 0, ShareVehicleKind.Scooter), 1, 20);
            var ms = new MemoryStream();
            a.Write(new BinaryWriter(ms));
            var b = new BikeShareFleet();
            ms.Position = 0;
            b.Read(new BinaryReader(ms));
            Assert.That(b.RidingNow, Is.EqualTo(2));
            Assert.That(b.Station(2).Incoming, Is.EqualTo(2));

            for (ulong t = 0; t <= 2 * 3600 * Second; t += 600 * Second)
            {
                a.Update(t);
                b.Update(t);
            }

            Assert.That(b.Stations.Select(s => (s.Id, s.Bikes, s.Scooters)), Is.EqualTo(a.Stations.Select(s => (s.Id, s.Bikes, s.Scooters))));
            Assert.That(b.Stats.CostCents, Is.EqualTo(a.Stats.CostCents));
            Assert.That(b.Stats.Rebalanced, Is.EqualTo(a.Stats.Rebalanced));
        }

        [Test]
        public void BikeOwnershipIsAFixedDrawPerPerson()
        {
            int owners = 0;
            for (ulong id = 1; id <= 10_000; id++)
            {
                bool owns = BikeShareFleet.OwnsBike(id, 0.5f);
                Assert.That(BikeShareFleet.OwnsBike(id, 0.5f), Is.EqualTo(owns));
                if (owns) owners++;
            }

            Assert.That(owners, Is.InRange(4_700, 5_300));
            Assert.That(BikeShareFleet.OwnsBike(7, 1f), Is.True);
            Assert.That(BikeShareFleet.OwnsBike(7, 0f), Is.False);
        }

        [Test]
        public void ModeChoiceOffersASharedBikeToPeopleWithoutTheirOwn()
        {
            var p = new ModeChoiceParams();
            var o = new TripOptions { Metres = 2500f, NoOwnBike = true };
            ModeChoiceResult none = ModeChoice.Choose(o, p, 0.5);
            Assert.That(none.PBike, Is.EqualTo(0f));
            Assert.That(none.PShared, Is.EqualTo(0f));

            o.SharedAvailable = true;
            o.SharedWalkMetres = 200f;
            o.SharedRideSeconds = 2500f * BikeShareFleet.DetourFactor / 4.5f + BikeShareFleet.HandlingSeconds;
            o.SharedFareCents = 110;
            ModeChoiceResult with = ModeChoice.Choose(o, p, 0.5);
            Assert.That(with.PShared, Is.GreaterThan(0.01f));
            Assert.That(with.PBike, Is.EqualTo(0f));
            Assert.That(ModeChoice.Choose(o, p, 0.999999).Mode, Is.EqualTo(TripMode.SharedBike));
        }

        [Test]
        public void WithoutASharedBikeEveryDrawFallsAsBefore()
        {
            var p = new ModeChoiceParams();
            var o = new TripOptions { Metres = 2000f, CarAvailable = true, TaxiAvailable = true, TaxiWaitSeconds = 300, TaxiFareCents = 900 };
            for (int i = 0; i < 100; i++)
            {
                double draw = i / 100.0;
                ModeChoiceResult r = ModeChoice.Choose(o, p, draw);
                Assert.That(r.PShared, Is.EqualTo(0f));
                Assert.That(r.Mode, Is.Not.EqualTo(TripMode.SharedBike));
            }
        }

        [Test]
        public void SharedTripsCountInTheModeSplit()
        {
            var m = new ModeSplit();
            m.Add(TripMode.SharedBike, 3);
            m.Add(TripMode.Walk, 1);
            Assert.That(m.SharedBike, Is.EqualTo(3));
            Assert.That(m.PublicTransport, Is.EqualTo(0));
            Assert.That(m.ShareBp(TripMode.SharedBike), Is.EqualTo(7_500));
        }
    }
}
