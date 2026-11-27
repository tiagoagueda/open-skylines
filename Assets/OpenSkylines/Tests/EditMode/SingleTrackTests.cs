using System.Collections.Generic;
using NUnit.Framework;
using OpenSkylines.Core.Rail;

namespace OpenSkylines.Tests
{
    /// <summary>Single-track working (#204): sections between passing places, and what a train claims on them.</summary>
    public class SingleTrackTests
    {
        // Junctions 0..5 along a line: a single track 0-1, a passing loop 1-2 (blocks 11 and 12),
        // single track 2-3 and 3-4 (a halt at 3), and a station 4-5 with two tracks (blocks 41 and 42).
        static List<SingleTrack.Track> LoopLine() => new List<SingleTrack.Track>
        {
            new SingleTrack.Track(1, 0, 1, true),
            new SingleTrack.Track(1, 1, 0, true),
            new SingleTrack.Track(11, 1, 2, true),
            new SingleTrack.Track(12, 1, 2, true),
            new SingleTrack.Track(2, 2, 3, true),
            new SingleTrack.Track(3, 3, 4, true),
            new SingleTrack.Track(41, 4, 5, true),
            new SingleTrack.Track(42, 4, 5, true),
        };

        [Test]
        public void TwoWayTrackNoTrainCanGetRoundIsASection()
        {
            HashSet<long> sections = SingleTrack.Sections(LoopLine());
            Assert.That(sections, Is.EquivalentTo(new long[] { 1, 2, 3 }), "the single track between the loop and the station; not the loop's or the station's two tracks");
        }

        [Test]
        public void ADoubleTrackHasNoSections()
        {
            // One-way tracks each way between the same junctions: trains never face each other on them.
            var tracks = new List<SingleTrack.Track>
            {
                new SingleTrack.Track(1, 0, 1, false),
                new SingleTrack.Track(2, 1, 0, false),
                new SingleTrack.Track(3, 1, 2, false),
                new SingleTrack.Track(4, 2, 1, false),
            };
            Assert.That(SingleTrack.Sections(tracks), Is.Empty);

            // A one-way spur on its own is no section either: only two-way track is.
            Assert.That(SingleTrack.Sections(new[] { new SingleTrack.Track(7, 0, 1, false) }), Is.Empty);
        }

        [Test]
        public void ABlockSeenOnlyOneWayStillCountsTwoWayIfAnyOfItsLanesIs()
        {
            var tracks = new List<SingleTrack.Track>
            {
                new SingleTrack.Track(5, 0, 1, false),
                new SingleTrack.Track(5, 1, 0, true),
            };
            Assert.That(SingleTrack.Sections(tracks), Is.EquivalentTo(new long[] { 5 }));
        }

        [Test]
        public void SectionsAreFoundOnLongLinesWithoutRecursion()
        {
            var tracks = new List<SingleTrack.Track>();
            for (int i = 0; i < 20000; i++) tracks.Add(new SingleTrack.Track(i, i, i + 1, true));
            Assert.That(SingleTrack.Sections(tracks).Count, Is.EqualTo(20000));
        }

        [Test]
        public void ATrainStoppingInsideASectionClaimsItToTheNextPassingPlace()
        {
            var sections = new HashSet<long> { 1, 2, 3 };

            // From the loop to the halt at 3: the leg ends in the single track, so the rest of it to the station is claimed too.
            List<long> claim = SingleTrack.Claim(new long[] { 11, 2 }, new long[] { 2, 3, 41, 99 }, sections, out List<long> onward, out bool reached);
            Assert.That(claim, Is.EqualTo(new long[] { 11, 2, 3, 41 }));
            Assert.That(onward, Is.EqualTo(new long[] { 3, 41 }));
            Assert.That(reached, Is.True);

            // A leg ending at a passing place claims only its own.
            claim = SingleTrack.Claim(new long[] { 11, 2, 3, 41 }, new long[] { 41, 3 }, sections, out onward, out reached);
            Assert.That(claim, Is.EqualTo(new long[] { 11, 2, 3, 41 }));
            Assert.That(onward, Is.Empty);
            Assert.That(reached, Is.True);

            // No passing place on the way on (a single-track line with none): all of it, and it says so.
            claim = SingleTrack.Claim(new long[] { 1 }, new long[] { 1, 2, 3 }, sections, out onward, out reached);
            Assert.That(claim, Is.EqualTo(new long[] { 1, 2, 3 }));
            Assert.That(reached, Is.False);
        }

        [Test]
        public void AHeldTrainGoesOnToTheLastPassingPlaceBeforeTheSingleTrack()
        {
            var sections = new HashSet<long> { 1, 2, 3 };
            long[] way = { 1, 11, 2, 3, 41 };

            // The single track beyond the loop is taken: it runs into the loop and waits there.
            Assert.That(SingleTrack.HoldAt(way, sections, b => b != 2 && b != 3), Is.EqualTo(1));

            // The loop itself is taken: it stays where it is.
            Assert.That(SingleTrack.HoldAt(way, sections, b => b != 11), Is.EqualTo(-1));

            // Standing at the passing place already: nowhere nearer to go.
            Assert.That(SingleTrack.HoldAt(new long[] { 11, 2, 3 }, sections, b => b == 11), Is.EqualTo(-1));

            // On a double track (no sections) a held train waits where it stands, as before.
            Assert.That(SingleTrack.HoldAt(new long[] { 5, 6, 7 }, new HashSet<long>(), b => b != 7), Is.EqualTo(-1));
        }

        [Test]
        public void TheFirstToAskGoesFirstThenTheLowerLineThenTheLowerVehicle()
        {
            Assert.That(SingleTrack.Before(100, 9, 9, 200, 1, 0), Is.True, "asked first");
            Assert.That(SingleTrack.Before(200, 1, 0, 100, 9, 9), Is.False);
            Assert.That(SingleTrack.Before(100, 1, 5, 100, 2, 0), Is.True, "same time: lower line");
            Assert.That(SingleTrack.Before(100, 2, 0, 100, 2, 1), Is.True, "same line: lower vehicle");
            Assert.That(SingleTrack.Before(100, 2, 1, 100, 2, 1), Is.False, "not before itself");
        }
    }
}
