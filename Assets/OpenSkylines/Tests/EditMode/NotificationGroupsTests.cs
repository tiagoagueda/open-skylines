using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Notifications;

namespace OpenSkylines.Tests
{
    /// <summary>Grouped, snoozable notifications, pure part (issue #679, <see cref="NotificationGrouping"/>).</summary>
    public class NotificationGroupsTests
    {
        const long Day = GameCalendar.MsPerDay;

        struct Note
        {
            public long At;
            public string Title;
        }

        static string Key(string title, string messageId = null, Importance importance = Importance.Warning,
            NotificationArea area = NotificationArea.Utilities, string source = "") =>
            NotificationGrouping.Key(area, importance, source, messageId, title);

        [Test]
        public void NumbersDoNotMakeAnotherAlert()
        {
            Assert.That(Key("12 buildings without water"), Is.EqualTo(Key("3 buildings without water")));
            Assert.That(Key("1,204 buildings without water"), Is.EqualTo(Key("1 204 buildings without water")));
            Assert.That(NotificationGrouping.Template("Line 3: 1.250,5 km, 2 stops"), Is.EqualTo("Line #: # km, # stops"));
            Assert.That(Key("12 buildings without water"), Is.Not.EqualTo(Key("12 buildings without power")));
            Assert.That(NotificationGrouping.Template(null), Is.Empty);
        }

        [Test]
        public void TheMessageIdNamesTheAlertWhateverItsValues()
        {
            Assert.That(Key("Harbour grant approved", "{0} approved"), Is.EqualTo(Key("School grant approved", "{0} approved")));
            Assert.That(Key("Blackout"), Is.Not.EqualTo(Key("Blackout", "Blackout")), "an id and a title are never mistaken");
        }

        [Test]
        public void AGraverAreaOrAdvisorsNoticeIsAnotherAlert()
        {
            Assert.That(Key("Blackout"), Is.Not.EqualTo(Key("Blackout", importance: Importance.Critical)));
            Assert.That(Key("Blackout"), Is.Not.EqualTo(Key("Blackout", area: NotificationArea.Finance)));
            Assert.That(Key("Blackout"), Is.Not.EqualTo(Key("Blackout", source: "advisor.utilities")));
        }

        [Test]
        public void GroupsComeInTheOrderOfTheirNewestAndSpanAMonth()
        {
            var newestFirst = new List<Note>
            {
                new Note { At = 100 * Day, Title = "12 buildings without water" },
                new Note { At = 99 * Day, Title = "Blackout" },
                new Note { At = 90 * Day, Title = "4 buildings without water" },
                new Note { At = 70 * Day, Title = "9 buildings without water" },
                new Note { At = 10 * Day, Title = "2 buildings without water" },
                new Note { At = 5 * Day, Title = "7 buildings without water" },
            };

            List<NotificationGroup<Note>> groups = NotificationGrouping.Group(newestFirst, n => Key(n.Title), n => n.At);
            Assert.That(groups.Count, Is.EqualTo(3));
            Assert.That(groups[0].Count, Is.EqualTo(3));
            Assert.That(groups[0].Head.Title, Is.EqualTo("12 buildings without water"));
            Assert.That(groups[1].Head.Title, Is.EqualTo("Blackout"));
            Assert.That(groups[2].Count, Is.EqualTo(2), "older than a month before the newest: its own group");
            Assert.That(groups[2].Key, Is.EqualTo(groups[0].Key), "snoozed together");
        }

        [Test]
        public void ASnoozeLastsAMonthAndCanBeEndedEarly()
        {
            var snoozes = new NotificationSnoozes();
            string key = Key("12 buildings without water");
            snoozes.Snooze(key, 50 * Day);
            Assert.That(snoozes.IsSnoozed(key, 50 * Day), Is.True);
            Assert.That(snoozes.IsSnoozed(key, 80 * Day - 1), Is.True);
            Assert.That(snoozes.IsSnoozed(key, 80 * Day), Is.False);
            Assert.That(snoozes.IsSnoozed(Key("Blackout"), 51 * Day), Is.False);
            snoozes.Wake(key);
            Assert.That(snoozes.IsSnoozed(key, 51 * Day), Is.False);
        }

        [Test]
        public void SnoozesAreSavedAndBounded()
        {
            var snoozes = new NotificationSnoozes();
            for (int i = 0; i <= NotificationSnoozes.Max; i++) snoozes.Snooze("alert " + i, i * Day);
            Assert.That(snoozes.Count, Is.EqualTo(NotificationSnoozes.Max));
            Assert.That(snoozes.Until("alert 0"), Is.Null, "the one ending first goes");

            var stream = new MemoryStream();
            using (var writer = new BinaryWriter(stream)) snoozes.Write(writer);
            var loaded = new NotificationSnoozes();
            using (var reader = new BinaryReader(new MemoryStream(stream.ToArray()))) loaded.Read(reader);
            Assert.That(loaded.Count, Is.EqualTo(NotificationSnoozes.Max));
            Assert.That(loaded.Until("alert 5"), Is.EqualTo(5 * Day + NotificationSnoozes.DurationMs));

            Assert.Throws<InvalidDataException>(() =>
            {
                using var reader = new BinaryReader(new MemoryStream(new byte[] { 255, 255, 255, 255 }));
                loaded.Read(reader);
            });
        }
    }
}
