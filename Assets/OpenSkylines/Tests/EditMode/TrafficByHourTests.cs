using System.Collections.Generic;
using System.IO;
using System.Text;
using NUnit.Framework;
using OpenSkylines.Core.Traffic;

namespace OpenSkylines.Tests
{
    /// <summary>Each road's traffic by hour of the day (issue #731).</summary>
    public class TrafficByHourTests
    {
        /// <summary>One calendar hour of <paramref name="samples"/> samples with <paramref name="vehicles"/> on road 1 at <paramref name="share"/> of free speed.</summary>
        static void Hour(TrafficByHour<int> hours, long calendarHour, int vehicles, float share = 1f, int samples = 4)
        {
            for (int i = 0; i < samples; i++)
            {
                hours.Sample(calendarHour);
                hours.Add(1, vehicles, vehicles * share);
            }
        }

        [Test]
        public void AnHourIsItsMeanFoldedInWhenTheNextBegins()
        {
            var hours = new TrafficByHour<int>();
            hours.Sample(8);
            hours.Add(1, 4, 2f);
            hours.Sample(8);
            hours.Add(1, 8, 4f);
            Assert.That(hours.DayOf(1), Is.Null, "not until the hour is over");
            hours.Sample(9);
            Assert.That(hours.DayOf(1).Vehicles[8], Is.EqualTo(6f).Within(0.001f));
            Assert.That(hours.DayOf(1).Share[8], Is.EqualTo(0.5f).Within(0.001f));
            Assert.That(hours.Seen(8), Is.True);
            Assert.That(hours.Seen(9), Is.False);
        }

        [Test]
        public void LaterDaysBlendIntoATypicalOne()
        {
            var hours = new TrafficByHour<int>();
            Hour(hours, 8, 10);
            Hour(hours, 9, 1);
            Hour(hours, 24 + 8, 20);
            Hour(hours, 24 + 9, 1);
            Assert.That(hours.DayOf(1).Vehicles[8], Is.EqualTo(10f + 10f * TrafficByHour<int>.Blend).Within(0.001f));
        }

        [Test]
        public void ARoadFirstDrivenOnAtAWatchedHourHadNoneBeforeAndQuietRoadsAreForgotten()
        {
            var hours = new TrafficByHour<int>();
            hours.Sample(8);
            hours.Add(1, 5, 5f);
            hours.Sample(9);
            hours.Sample(24 + 8);
            hours.Add(2, 10, 10f);
            hours.Add(1, 5, 5f);
            hours.Sample(24 + 9);
            Assert.That(hours.DayOf(2).Vehicles[8], Is.EqualTo(10f * TrafficByHour<int>.Blend).Within(0.001f));
            hours.Keep(road => road != 2);
            Assert.That(hours.DayOf(2), Is.Null);
            for (int day = 2; day < 40; day++)
            {
                hours.Sample(day * 24 + 8);
                hours.Sample(day * 24 + 9);
            }

            Assert.That(hours.DayOf(1), Is.Null, "a road nobody drives on any more takes no room");
        }

        [Test]
        public void TheRushHoursAreTheStretchesNearTheBusiestHour()
        {
            var day = new RoadDay();
            day.Vehicles[7] = 8f;
            day.Vehicles[8] = 10f;
            day.Vehicles[12] = 5f;
            day.Vehicles[17] = 9f;
            Assert.That(TrafficByHour<int>.RushHours(day), Is.EqualTo(new List<(int, int)> { (7, 9), (17, 18) }));
            var flat = new RoadDay();
            for (int h = 0; h < 24; h++) flat.Vehicles[h] = 4f;
            Assert.That(TrafficByHour<int>.RushHours(flat), Is.Empty, "as heavy all day");
            var quiet = new RoadDay();
            quiet.Vehicles[8] = 0.2f;
            Assert.That(TrafficByHour<int>.RushHours(quiet), Is.Empty);
        }

        [Test]
        public void ItReadsBackAsItWasAndGoesOnTheSame()
        {
            var hours = new TrafficByHour<int>();
            Hour(hours, 7, 3, 0.9f);
            Hour(hours, 8, 12, 0.4f);
            var copy = new TrafficByHour<int>();
            using (var stream = new MemoryStream())
            {
                using (var w = new BinaryWriter(stream, Encoding.UTF8, true)) hours.Write(w, new List<int> { 1 }, key => w.Write(key));
                stream.Position = 0;
                using var r = new BinaryReader(stream);
                copy.Read(r, () => (true, r.ReadInt32()));
            }

            Hour(hours, 9, 2);
            Hour(copy, 9, 2);
            hours.Sample(10);
            copy.Sample(10);
            for (int h = 0; h < 24; h++)
            {
                Assert.That(copy.DayOf(1).Vehicles[h], Is.EqualTo(hours.DayOf(1).Vehicles[h]), "hour " + h);
                Assert.That(copy.DayOf(1).Share[h], Is.EqualTo(hours.DayOf(1).Share[h]), "hour " + h);
            }

            Assert.That(copy.PeakOf(1).Hour, Is.EqualTo(8));
            Assert.That(copy.HoursSeen, Is.EqualTo(hours.HoursSeen));
        }
    }
}
