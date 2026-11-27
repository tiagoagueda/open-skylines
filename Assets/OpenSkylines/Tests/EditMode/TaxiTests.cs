using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core;
using OpenSkylines.Core.Transit;

namespace OpenSkylines.Tests
{
    /// <summary>Taxis: licences, the meter, the fleet's dispatch and saves, and taxis in mode choice (issue #184).</summary>
    public class TaxiTests
    {
        const ulong Second = SimConstants.TicksPerSecond;

        static TaxiFleet Fleet(int licences, params TaxiRank[] ranks)
        {
            var f = new TaxiFleet();
            f.SetRanks(ranks);
            f.SetLicences(licences);
            f.Update(0, null);
            return f;
        }

        static TaxiRank Rank(long id, float x, float z, int bays) => new TaxiRank { Id = id, X = x, Z = z, Bays = bays };

        static List<TaxiRideEnd> Run(TaxiFleet f, ulong from, ulong to, ITaxiRoads roads = null)
        {
            var ended = new List<TaxiRideEnd>();
            for (ulong t = from; t <= to; t++)
            {
                f.Update(t, roads);
                ended.AddRange(f.TakeEnded());
            }

            return ended;
        }

        sealed class FakeRoads : ITaxiRoads
        {
            public readonly List<(float toX, float toZ)> Drives = new List<(float, float)>();
            public int Drive(float fromX, float fromZ, float toX, float toZ, ulong tick)
            {
                Drives.Add((toX, toZ));
                return Drives.Count - 1;
            }
        }

        [Test]
        public void LicencesFollowThePopulationWithAFloorAndACap()
        {
            var r = new TaxiRules();
            Assert.That(r.LicencesFor(0), Is.EqualTo(0), "no residents, no taxis");
            Assert.That(r.LicencesFor(500), Is.EqualTo(2), "a village still has its two");
            Assert.That(r.LicencesFor(100_000), Is.EqualTo(130), "1.3 per thousand");
            r.MaxLicences = 50;
            Assert.That(r.LicencesFor(100_000), Is.EqualTo(50));
        }

        [Test]
        public void TheMeterChargesFlagFallDistanceAndSlowTime()
        {
            var r = new TaxiRules();
            Assert.That(r.FareCents(0f, 0f), Is.EqualTo(325));
            // 4 km at a good pace: distance only.
            Assert.That(r.FareCents(4000f, 400f), Is.EqualTo(325 + 200));
            // 4 km in a jam: the time beyond 4 km at the metered speed is charged by the hour.
            long jam = r.FareCents(4000f, 4000f / r.MeteredSpeed + 600f);
            Assert.That(jam, Is.EqualTo(325 + 200 + 250));
        }

        [Test]
        public void TaxisTakeTheRanksByTheirBays()
        {
            TaxiFleet f = Fleet(6, Rank(10, 0, 0, 4), Rank(20, 1000, 0, 2));
            Assert.That(f.Count, Is.EqualTo(6));
            Assert.That(f.Taxis.Count(t => t.Rank == 10), Is.EqualTo(4));
            Assert.That(f.Taxis.Count(t => t.Rank == 20), Is.EqualTo(2));
            Assert.That(f.Waiting, Is.EqualTo(6));

            TaxiFleet none = Fleet(6);
            Assert.That(none.Count, Is.EqualTo(0), "no ranks, no taxis");
        }

        [Test]
        public void AHailIsPickedUpCarriedPaidAndTheTaxiGoesBackToARank()
        {
            TaxiFleet f = Fleet(2, Rank(10, 0, 0, 2), Rank(20, 3000, 0, 2));
            Assert.That(f.Quote(2900, 0, out float wait), Is.True);
            Assert.That(wait, Is.GreaterThan(TaxiFleet.HailSeconds).And.LessThan(TaxiFleet.HailSeconds + 60f), "the taxi at the near rank comes");

            long ride = f.Hail(2900, 0, 2900, 2000, 1);
            List<TaxiRideEnd> ended = Run(f, 1, 600 * Second);
            Assert.That(ended.Count, Is.EqualTo(1));
            TaxiRideEnd e = ended[0];
            Assert.That(e.Ride, Is.EqualTo(ride));
            Assert.That(e.Arrived, Is.True);
            Assert.That(e.FareCents, Is.GreaterThan(f.Rules.FlagFallCents));
            Assert.That(e.WaitSeconds, Is.GreaterThan(0).And.LessThan(e.TravelSeconds));
            Assert.That(f.Stats.Rides, Is.EqualTo(1));
            Assert.That(f.Stats.FareCents, Is.EqualTo(e.FareCents));
            Assert.That(f.Ride(ride), Is.Null, "the ride is over");
            Assert.That(f.Waiting, Is.EqualTo(2), "both taxis wait at ranks again");
            Assert.That(f.Taxis.All(t => t.Status == TaxiStatus.AtRank), Is.True);
        }

        [Test]
        public void AHailNoTaxiReachesGivesUp()
        {
            TaxiFleet f = Fleet(1, Rank(10, 0, 0, 2));
            Assert.That(f.Quote(20_000, 0, out _), Is.False, "too far from any rank");
            long ride = f.Hail(20_000, 0, 21_000, 0, 1);
            ulong wait = (ulong)f.Rules.MaxWaitSeconds * Second;
            Assert.That(Run(f, 1, wait), Is.Empty);
            List<TaxiRideEnd> ended = Run(f, wait + 1, wait + 2);
            Assert.That(ended.Count, Is.EqualTo(1));
            Assert.That(ended[0].Ride, Is.EqualTo(ride));
            Assert.That(ended[0].Arrived, Is.False);
            Assert.That(f.Stats.GaveUp, Is.EqualTo(1));
        }

        [Test]
        public void QuotesCountTaxisAlreadyPromised()
        {
            TaxiFleet f = Fleet(1, Rank(10, 0, 0, 2));
            Assert.That(f.Quote(100, 0, out _), Is.True);
            f.Hail(100, 0, 500, 0, 1);
            Assert.That(f.Quote(100, 0, out _), Is.False, "the only taxi is taken by the first hail");
        }

        [Test]
        public void FewerLicencesTakeWaitingTaxisOffAndBusyOnesWhenTheyAreDone()
        {
            TaxiFleet f = Fleet(3, Rank(10, 0, 0, 4));
            f.Hail(100, 0, 1000, 0, 1);
            f.Update(1, null);
            f.SetLicences(1);
            f.Update(2, null);
            Assert.That(f.Count, Is.EqualTo(1), "the waiting ones go first");
            Assert.That(f.Taxis.Single().Status, Is.EqualTo(TaxiStatus.ToPickup));
            f.SetLicences(0);
            Run(f, 3, 600 * Second);
            Assert.That(f.Count, Is.EqualTo(0), "the busy one stops after its fare");
            Assert.That(f.Stats.Rides, Is.EqualTo(1));
        }

        [Test]
        public void LegsOnTrafficEndWhenTheAgentArrives()
        {
            var roads = new FakeRoads();
            TaxiFleet f = Fleet(1, Rank(10, 0, 0, 1));
            f.Hail(200, 0, 900, 0, 1);
            f.Update(1, roads);
            Assert.That(roads.Drives, Has.Count.EqualTo(1));
            Assert.That(f.TaxiOfAgent(0), Is.Not.Null);
            f.Update(500, roads);
            Assert.That(roads.Drives, Has.Count.EqualTo(1), "an agent's leg waits for traffic");
            f.DriveEnded(0, 600);
            f.Update(600, roads);
            Assert.That(roads.Drives, Has.Count.EqualTo(2));
            Assert.That(roads.Drives[1].toX, Is.EqualTo(900f), "now to the destination");
            f.DriveEnded(1, 900);
            f.Update(900, roads);
            Assert.That(f.TakeEnded().Single().Arrived, Is.True);
            Assert.That(roads.Drives[2].toX, Is.EqualTo(0f), "then back to the rank");
            f.LoseAgents(null, 901);
            f.Update(901, roads);
            Assert.That(f.Taxis.Single().Status, Is.EqualTo(TaxiStatus.AtRank), "a lost agent ends its leg at once");
        }

        [Test]
        public void ASavedFleetGoesOnAsTheRunningOne()
        {
            TaxiRank[] ranks = { Rank(10, 0, 0, 2), Rank(20, 2000, 500, 3) };
            TaxiFleet a = Fleet(4, ranks);
            a.Hail(100, 50, 1800, 400, 1);
            a.Hail(1900, 500, 0, 0, 1);
            a.Hail(50_000, 0, 0, 0, 1);
            Run(a, 1, 40 * Second);

            var stream = new MemoryStream();
            using (var w = new BinaryWriter(stream, System.Text.Encoding.UTF8, true)) a.Write(w);
            stream.Position = 0;
            var b = new TaxiFleet();
            b.SetRanks(ranks);
            using (var r = new BinaryReader(stream)) b.Read(r, TaxiFleet.SaveVersion);

            List<TaxiRideEnd> ea = Run(a, 40 * Second + 1, 2000 * Second);
            List<TaxiRideEnd> eb = Run(b, 40 * Second + 1, 2000 * Second);
            Assert.That(eb.Select(e => (e.Ride, e.Arrived, e.Tick, e.FareCents)), Is.EqualTo(ea.Select(e => (e.Ride, e.Arrived, e.Tick, e.FareCents))));
            Assert.That(ea.Count, Is.EqualTo(3));
            Assert.That(b.Stats.Rides, Is.EqualTo(a.Stats.Rides));
            Assert.That(b.Taxis.Select(t => (t.Id, t.Status, t.Rank)), Is.EqualTo(a.Taxis.Select(t => (t.Id, t.Status, t.Rank))));
        }

        [Test]
        public void WithoutATaxiModeChoiceIsAsBefore()
        {
            var p = new ModeChoiceParams();
            var o = new TripOptions { Metres = 4000, CarAvailable = true };
            for (double draw = 0.01; draw < 1.0; draw += 0.07)
            {
                ModeChoiceResult r = ModeChoice.Choose(o, p, draw);
                Assert.That(r.PTaxi, Is.EqualTo(0f));
                Assert.That(r.Mode, Is.Not.EqualTo(TripMode.Taxi));
            }
        }

        [Test]
        public void ATaxiWinsSomeTripsAndDearerFaresWinFewer()
        {
            var p = new ModeChoiceParams();
            var o = new TripOptions { Metres = 6000, CarAvailable = false, TaxiAvailable = true, TaxiWaitSeconds = 180, TaxiFareCents = 900 };
            ModeChoiceResult r = ModeChoice.Choose(o, p, 0.5);
            Assert.That(r.PTaxi, Is.GreaterThan(0f));
            Assert.That(r.PWalk + r.PBike + r.PCar + r.PTransit + r.PTaxi, Is.EqualTo(1f).Within(1e-4f));
            Assert.That(ModeChoice.Choose(o, p, 0.9999).Mode, Is.EqualTo(TripMode.Taxi), "the top of the draw falls on the last mode");

            TripOptions dear = o;
            dear.TaxiFareCents = 3000;
            Assert.That(ModeChoice.Choose(dear, p, 0.5).PTaxi, Is.LessThan(r.PTaxi));

            var split = new ModeSplit();
            split.Add(TripMode.Taxi, 2);
            split.Add(TripMode.Car, 8);
            Assert.That(split.ShareBp(TripMode.Taxi), Is.EqualTo(2_000));
        }
    }
}
