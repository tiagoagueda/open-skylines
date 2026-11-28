using System.IO;
using NUnit.Framework;
using OpenSkylines.Core.Utilities;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// Issue #590: the monthly history of traffic and the utilities behind the
    /// statistics window's charts, and its save. Plain C#; runs in Unity and
    /// with <c>dotnet test DotNet/OpenSkylines.Pure.sln</c>.
    /// </summary>
    public class NetworkHistoryTests
    {
        static TrafficTotals Totals(long arrived, long bikes = 0, long riders = 0, long givenUp = 0, long gridlocks = 0, double seconds = 0) =>
            new TrafficTotals { Arrived = arrived, Bikes = bikes, Riders = riders, GivenUp = givenUp, Gridlocks = gridlocks, TripSeconds = seconds };

        static UtilitySample Sample(long powerDemand, long powerServed, int tripped = 0) => new UtilitySample
        {
            Demand = new[] { powerDemand, 0L, 0L, 0L, 0L, 0L },
            Served = new[] { powerServed, 0L, 0L, 0L, 0L, 0L },
            Tripped = tripped,
        };

        [Test]
        public void AMonthHoldsWhatTheTotalsGrewBy()
        {
            var h = new NetworkHistory();
            h.ObserveTraffic(Totals(100, 10, 5, 2, 1, 6000));
            h.CloseMonth(600);
            h.ObserveTraffic(Totals(250, 30, 15, 3, 1, 15000));
            h.CloseMonth(601);

            Assert.That(h.Traffic.Count, Is.EqualTo(2));
            TrafficMonth second = h.Traffic[1];
            Assert.That(second.Month, Is.EqualTo(601));
            Assert.That(second.Arrived, Is.EqualTo(150));
            Assert.That(second.Bikes, Is.EqualTo(20));
            Assert.That(second.Driven, Is.EqualTo(130));
            Assert.That(second.Riders, Is.EqualTo(10));
            Assert.That(second.GivenUp, Is.EqualTo(1));
            Assert.That(second.Gridlocks, Is.EqualTo(0));
            Assert.That(second.AverageTripSeconds, Is.EqualTo(60.0).Within(1e-9));
        }

        [Test]
        public void TotalsThatStartAgainCountFromZero()
        {
            var h = new NetworkHistory();
            h.ObserveTraffic(Totals(1000));
            h.CloseMonth(600);
            h.ObserveTraffic(Totals(40)); // the traffic restarted its counts (a load)
            h.ObserveTraffic(Totals(70));
            h.CloseMonth(601);
            Assert.That(h.Traffic[1].Arrived, Is.EqualTo(70));
        }

        [Test]
        public void UtilitiesAreAveragedAndOutagesKeptAtTheirWorst()
        {
            var h = new NetworkHistory();
            h.ObserveUtilities(Sample(100, 100));
            h.ObserveUtilities(Sample(100, 50, tripped: 3));
            h.ObserveUtilities(Sample(100, 90, tripped: 1));
            h.CloseMonth(600);

            UtilityMonth m = h.Utilities[0];
            Assert.That(m.Demand[0], Is.EqualTo(100));
            Assert.That(m.Served[0], Is.EqualTo(80));
            Assert.That(m.Met(0), Is.EqualTo(0.8).Within(1e-9));
            Assert.That(double.IsNaN(m.Met(1)), Is.True, "nothing asked for water");
            Assert.That(m.Tripped, Is.EqualTo(3));

            h.CloseMonth(601);
            Assert.That(h.Utilities.Count, Is.EqualTo(1), "a month with no solve adds no utility record");
            Assert.That(h.Traffic.Count, Is.EqualTo(2));
        }

        [Test]
        public void TenYearsAreKept()
        {
            var h = new NetworkHistory();
            for (int m = 0; m < NetworkHistory.Kept + 30; m++)
            {
                h.ObserveUtilities(Sample(1, 1));
                h.CloseMonth(m);
            }

            Assert.That(h.Traffic.Count, Is.EqualTo(NetworkHistory.Kept));
            Assert.That(h.Utilities.Count, Is.EqualTo(NetworkHistory.Kept));
            Assert.That(h.Traffic[0].Month, Is.EqualTo(30));
        }

        [Test]
        public void ASaveReadsBackWithTheMonthInProgress()
        {
            var h = new NetworkHistory();
            h.ObserveTraffic(Totals(100, 10, 5, 2, 1, 6000));
            h.ObserveUtilities(Sample(100, 75, tripped: 2));
            h.CloseMonth(600);
            h.ObserveTraffic(Totals(130, 12, 6, 2, 1, 7800));
            h.ObserveUtilities(Sample(200, 200));

            var stream = new MemoryStream();
            h.Write(new BinaryWriter(stream));
            stream.Position = 0;
            var loaded = new NetworkHistory();
            loaded.Read(new BinaryReader(stream));

            Assert.That(loaded.Traffic.Count, Is.EqualTo(1));
            Assert.That(loaded.Traffic[0].Arrived, Is.EqualTo(100));
            Assert.That(loaded.Utilities[0].Served[0], Is.EqualTo(75));
            Assert.That(loaded.TrafficSoFar.Arrived, Is.EqualTo(30));
            Assert.That(loaded.UtilitySamples, Is.EqualTo(1));

            // Both close the month alike.
            h.CloseMonth(601);
            loaded.CloseMonth(601);
            Assert.That(loaded.Traffic[1].Arrived, Is.EqualTo(h.Traffic[1].Arrived));
            Assert.That(loaded.Utilities[1].Served[0], Is.EqualTo(h.Utilities[1].Served[0]));
        }

        [Test]
        public void SpeedAgainstTheLimitIsAveragedOverTheMonth()
        {
            var h = new NetworkHistory();
            h.ObserveTraffic(new TrafficTotals { SpeedShareSum = 40, SpeedSamples = 50 });
            h.CloseMonth(600);
            h.ObserveTraffic(new TrafficTotals { SpeedShareSum = 100, SpeedSamples = 150 }); // 60 over 100 more samples
            h.CloseMonth(601);
            h.CloseMonth(602); // no sample
            Assert.That(h.Traffic[0].AverageSpeedShare, Is.EqualTo(0.8).Within(1e-9));
            Assert.That(h.Traffic[1].AverageSpeedShare, Is.EqualTo(0.6).Within(1e-9));
            Assert.That(double.IsNaN(h.Traffic[2].AverageSpeedShare), Is.True, "a month without samples has no average");

            // The traffic's counts start again (a load): from zero.
            h.ObserveTraffic(new TrafficTotals { SpeedShareSum = 9, SpeedSamples = 10 });
            h.CloseMonth(603);
            Assert.That(h.Traffic[3].AverageSpeedShare, Is.EqualTo(0.9).Within(1e-9));

            // Saved and read back, the months and the totals seen keep it.
            h.ObserveTraffic(new TrafficTotals { SpeedShareSum = 14, SpeedSamples = 20 });
            var stream = new MemoryStream();
            h.Write(new BinaryWriter(stream));
            stream.Position = 0;
            var loaded = new NetworkHistory();
            loaded.Read(new BinaryReader(stream));
            Assert.That(loaded.Traffic[1].AverageSpeedShare, Is.EqualTo(0.6).Within(1e-9));
            Assert.That(loaded.TrafficSoFar.SpeedSamples, Is.EqualTo(10));
            Assert.That(loaded.TrafficSoFar.SpeedShareSum, Is.EqualTo(5.0).Within(1e-9));
        }

        [Test]
        public void AVersion1SaveReadsWithNoSpeeds()
        {
            var stream = new MemoryStream();
            var w = new BinaryWriter(stream);
            w.Write(1);
            for (int i = 0; i < 2; i++)
            {
                w.Write(7L);
                for (int f = 0; f < 4; f++) w.Write(0L);
                w.Write(0.0);
            }

            w.Write(0);
            for (int k = 0; k < UtilitySample.Kinds * 2; k++) w.Write(0L);
            for (int f = 0; f < 4; f++) w.Write(0);
            w.Write(1); // one month of traffic, in the version 1 layout
            w.Write(600);
            w.Write(5L); w.Write(0L); w.Write(0L); w.Write(0L); w.Write(0L);
            w.Write(30.0);
            w.Write(0); // no month of utilities
            stream.Position = 0;

            var h = new NetworkHistory();
            h.Read(new BinaryReader(stream));
            Assert.That(h.Traffic.Count, Is.EqualTo(1));
            Assert.That(h.Traffic[0].Arrived, Is.EqualTo(5));
            Assert.That(double.IsNaN(h.Traffic[0].AverageSpeedShare), Is.True);
            Assert.That(h.TrafficSoFar.Arrived, Is.EqualTo(7));
            Assert.That(h.Traffic[0].Walks, Is.EqualTo(-1), "a month from before trips on foot were kept");
            Assert.That(h.Traffic[0].Driven, Is.EqualTo(5));
        }

        [Test]
        public void TripsOnFootAreCountedAndSaved()
        {
            var h = new NetworkHistory();
            TrafficTotals first = Totals(100, bikes: 10);
            first.Walks = 30;
            h.ObserveTraffic(first);
            h.CloseMonth(600);
            TrafficTotals second = Totals(250, bikes: 30);
            second.Walks = 70;
            h.ObserveTraffic(second);
            h.CloseMonth(601);
            TrafficTotals restarted = Totals(260, bikes: 30); // the trips on foot counted again from nought (an older save)
            restarted.Walks = 5;
            h.ObserveTraffic(restarted);

            TrafficMonth m = h.Traffic[1];
            Assert.That(m.Walks, Is.EqualTo(40));
            Assert.That(m.Driven, Is.EqualTo(150 - 20 - 40), "trips on foot are not driven");
            Assert.That(h.TrafficSoFar.Walks, Is.EqualTo(5));

            var stream = new MemoryStream();
            h.Write(new BinaryWriter(stream));
            stream.Position = 0;
            var back = new NetworkHistory();
            back.Read(new BinaryReader(stream));
            Assert.That(back.Traffic[0].Walks, Is.EqualTo(30));
            Assert.That(back.Traffic[1].Walks, Is.EqualTo(40));
            Assert.That(back.TrafficSoFar.Walks, Is.EqualTo(5));

            TrafficTotals later = Totals(270, bikes: 30);
            later.Walks = 9;
            back.ObserveTraffic(later);
            Assert.That(back.TrafficSoFar.Walks, Is.EqualTo(9), "the last totals seen came back with the save");
        }

        [Test]
        public void AVersion2SaveReadsWithNoTripsOnFoot()
        {
            var stream = new MemoryStream();
            var w = new BinaryWriter(stream);
            w.Write(2);
            for (int i = 0; i < 2; i++)
            {
                w.Write(7L);
                for (int f = 0; f < 4; f++) w.Write(0L);
                w.Write(0.0);
                w.Write(1.5); // speed share sum
                w.Write(3L); // speed samples
            }

            w.Write(0);
            for (int k = 0; k < UtilitySample.Kinds * 2; k++) w.Write(0L);
            for (int f = 0; f < 4; f++) w.Write(0);
            w.Write(1); // one month of traffic, in the version 2 layout
            w.Write(600);
            w.Write(5L); w.Write(1L); w.Write(0L); w.Write(0L); w.Write(0L);
            w.Write(30.0);
            w.Write(0.75);
            w.Write(0); // no month of utilities
            stream.Position = 0;

            var h = new NetworkHistory();
            h.Read(new BinaryReader(stream));
            Assert.That(stream.Position, Is.EqualTo(stream.Length));
            Assert.That(h.Traffic[0].AverageSpeedShare, Is.EqualTo(0.75));
            Assert.That(h.Traffic[0].Walks, Is.EqualTo(-1));
            Assert.That(h.Traffic[0].Driven, Is.EqualTo(4));
            Assert.That(h.TrafficSoFar.Walks, Is.EqualTo(0));
            Assert.That(h.TrafficSoFar.SpeedSamples, Is.EqualTo(3));
        }

        [Test]
        public void AHostileSaveIsRefused()
        {
            var stream = new MemoryStream();
            var w = new BinaryWriter(stream);
            w.Write(1); // the version 1 layout written below
            for (int i = 0; i < 2; i++)
            {
                for (int f = 0; f < 5; f++) w.Write(0L);
                w.Write(0.0);
            }

            w.Write(0);
            for (int k = 0; k < UtilitySample.Kinds * 2; k++) w.Write(0L);
            for (int f = 0; f < 4; f++) w.Write(0);
            w.Write(int.MaxValue); // months of traffic
            stream.Position = 0;
            Assert.Throws<InvalidDataException>(() => new NetworkHistory().Read(new BinaryReader(stream)));

            var newer = new MemoryStream();
            new BinaryWriter(newer).Write(NetworkHistory.Version + 1);
            newer.Position = 0;
            Assert.Throws<InvalidDataException>(() => new NetworkHistory().Read(new BinaryReader(newer)));
        }
    }
}
