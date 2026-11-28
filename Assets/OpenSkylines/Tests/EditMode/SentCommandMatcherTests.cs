using NUnit.Framework;
using OpenSkylines.Core.Multiplayer;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// Issue #544: a tool's command sent in a multiplayer game is matched to
    /// the decoded copy that applied, so the tool reads the copy's result.
    /// Plain C#; runs in Unity and with <c>dotnet test DotNet/OpenSkylines.Pure.sln</c>.
    /// </summary>
    public class SentCommandMatcherTests
    {
        sealed class Place
        {
            public readonly byte Key;
            public Place(byte key) => Key = key;
        }

        sealed class Remove
        {
            public readonly byte Key;
            public Remove(byte key) => Key = key;
        }

        static byte[] Bytes(object o) => o switch
        {
            Place p => new byte[] { 1, p.Key },
            Remove r => new byte[] { 2, r.Key },
            _ => null,
        };

        [Test]
        public void TheDecodedCopyIsMatchedToTheCommandSent()
        {
            var m = new SentCommandMatcher();
            var sent = new Place(7);
            m.Track(sent, Bytes(sent));

            var copy = new Place(7); // what the turn decoded: another object, the same bytes
            Assert.That(m.Match(copy, Bytes), Is.SameAs(sent));
            Assert.That(m.WaitingCount, Is.EqualTo(0));
        }

        [Test]
        public void ACommandAppliedAsQueuedMatchesItself()
        {
            var m = new SentCommandMatcher();
            var sent = new Place(7);
            m.Track(sent, Bytes(sent));
            Assert.That(m.Match(sent, Bytes), Is.SameAs(sent));
            Assert.That(m.WaitingCount, Is.EqualTo(0));
        }

        [Test]
        public void TwoOfTheSameTypeAreToldApartByTheirBytes()
        {
            var m = new SentCommandMatcher();
            var a = new Place(1);
            var b = new Place(2);
            m.Track(a, Bytes(a));
            m.Track(b, Bytes(b));

            Assert.That(m.Match(new Place(1), Bytes), Is.SameAs(a));
            Assert.That(m.Match(new Place(2), Bytes), Is.SameAs(b));
        }

        [Test]
        public void ACommandNotTrackedMatchesNothing()
        {
            var m = new SentCommandMatcher();
            var sent = new Place(1);
            m.Track(sent, Bytes(sent));

            Assert.That(m.Match(new Place(9), Bytes), Is.Null, "another tool's command of the same type");
            Assert.That(m.Match(new Remove(1), Bytes), Is.Null, "another type with the same key");
            Assert.That(m.WaitingCount, Is.EqualTo(1));
            Assert.That(m.Match(new Place(1), Bytes), Is.SameAs(sent));
        }

        [Test]
        public void OlderCommandsOfTheTypeThatNeverArrivedAreDropped()
        {
            var m = new SentCommandMatcher();
            var lost = new Place(1); // could not be sent
            var other = new Remove(1);
            var sent = new Place(2);
            m.Track(lost, Bytes(lost));
            m.Track(other, Bytes(other));
            m.Track(sent, Bytes(sent));

            Assert.That(m.Match(new Place(2), Bytes), Is.SameAs(sent));
            Assert.That(m.WaitingCount, Is.EqualTo(1), "the lost Place goes; the Remove still waits");
            Assert.That(m.Waits(typeof(Remove)), Is.True);
            Assert.That(m.Waits(typeof(Place)), Is.False);
        }

        [Test]
        public void WaitingIsBounded()
        {
            var m = new SentCommandMatcher();
            for (int i = 0; i < SentCommandMatcher.MaxWaiting * 3; i++)
            {
                var p = new Place((byte)i);
                m.Track(p, Bytes(p));
            }

            Assert.That(m.WaitingCount, Is.EqualTo(SentCommandMatcher.MaxWaiting));
        }

        [Test]
        public void AnUnencodableCopyMatchesOnlyByReference()
        {
            var m = new SentCommandMatcher();
            var sent = new Place(1);
            m.Track(sent, null);
            Assert.That(m.Match(new Place(1), Bytes), Is.Null);
            Assert.That(m.Match(sent, _ => null), Is.SameAs(sent));
        }
    }
}
