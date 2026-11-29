using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Chronicle;

namespace OpenSkylines.Tests
{
    /// <summary>The summary shown on loading (issue #804).</summary>
    public class SessionRecapTests
    {
        static readonly long Day0 = GameCalendar.ToMilliseconds(2027, 3, 1);

        static SessionMark At(int day, int residents = 100, long cents = 5_000) => new SessionMark
        {
            Set = true, CalendarMs = Day0 + day * (long)GameCalendar.MsPerDay, Residents = residents, BalanceCents = cents, ApprovalBp = -1,
        };

        static ChronicleEvent Event(int day, string name) => new ChronicleEvent
        {
            CalendarMs = Day0 + day * (long)GameCalendar.MsPerDay, Kind = ChronicleKind.Disaster, Name = name, Place = string.Empty,
        };

        [Test]
        public void TellsWhatChangedAndOnlyThatSessionsEvents()
        {
            var events = new List<ChronicleEvent> { Event(-1, "before"), Event(3, "during"), Event(10, "at the end"), Event(11, "after") };
            SessionRecap recap = SessionRecap.Build(At(0, 100, 5_000), At(10, 140, 3_000), events);

            Assert.That(recap.Days, Is.EqualTo(10));
            Assert.That(recap.ResidentsChange, Is.EqualTo(40));
            Assert.That(recap.HasMoney, Is.True);
            Assert.That(recap.BalanceChangeCents, Is.EqualTo(-2_000));
            Assert.That(recap.HasApproval, Is.False);
            Assert.That(recap.Events.Select(e => e.Name), Is.EqualTo(new[] { "during", "at the end" }));
        }

        [Test]
        public void NothingToTellWithoutAMarkOrWithoutPlay()
        {
            Assert.That(SessionRecap.Build(default, At(10), null), Is.Null);
            Assert.That(SessionRecap.Build(At(10), At(10), null), Is.Null);
            Assert.That(SessionRecap.Build(At(10), At(5), null), Is.Null);
        }

        [Test]
        public void UnlimitedMoneyIsNotCompared()
        {
            SessionMark to = At(2);
            to.UnlimitedMoney = true;
            Assert.That(SessionRecap.Build(At(0), to, null).HasMoney, Is.False);
        }

        [Test]
        public void ASaveKeepsTheLastSessionThatPlayed()
        {
            var log = new SessionLog();
            Assert.That(log.ToSave(Day0).Set, Is.False, "a new city");

            log.Begin(At(0));
            Assert.That(log.ToSave(At(0).CalendarMs).Set, Is.False, "nothing played yet");
            SessionMark saved = log.ToSave(At(20).CalendarMs);
            Assert.That(saved.CalendarMs, Is.EqualTo(At(0).CalendarMs));

            // Loaded and saved straight back: the summary survives.
            log.Load(saved);
            log.Begin(At(20));
            Assert.That(log.ToSave(At(20).CalendarMs).CalendarMs, Is.EqualTo(At(0).CalendarMs));
            // Once played on, the new session's start.
            Assert.That(log.ToSave(At(21).CalendarMs).CalendarMs, Is.EqualTo(At(20).CalendarMs));
        }

        [Test]
        public void ACityPutBackFromMemoryGoesOnWithItsSession()
        {
            var log = new SessionLog();
            log.Begin(At(0));
            log.Load(log.ToSave(At(5).CalendarMs));
            log.Resume();
            Assert.That(log.Start.CalendarMs, Is.EqualTo(At(0).CalendarMs));
        }

        [Test]
        public void AMarkIsSavedWhole()
        {
            SessionMark mark = At(7, 12_345, -99);
            mark.ApprovalBp = 6_100;
            mark.UnlimitedMoney = true;
            var stream = new MemoryStream();
            mark.Write(new BinaryWriter(stream));
            stream.Position = 0;
            Assert.That(SessionMark.Read(new BinaryReader(stream)), Is.EqualTo(mark));
        }
    }
}
