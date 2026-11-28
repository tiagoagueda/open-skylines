using System.Collections.Generic;
using NUnit.Framework;
using OpenSkylines.UI;

namespace OpenSkylines.Tests
{
    /// <summary>The HUD's named slots (issue #454) and the frame's pin (issue #455): one thing a slot, replaced or set aside.</summary>
    public class HudSlotsTests
    {
        sealed class Panel
        {
            public readonly string Id;
            public bool Open, Shown;
            public int Closes;
            readonly HudSlotBook m_Book;

            public Panel(HudSlotBook book, string id)
            {
                m_Book = book;
                Id = id;
            }

            public void Show(HudSlot slot)
            {
                Open = Shown = true;
                m_Book.Open(slot, Id, Close, shown => Shown = shown);
            }

            // As an owner does: hide, then tell the book (which may have asked).
            public void Close()
            {
                Closes++;
                Open = Shown = false;
                m_Book.Closed(Id);
            }
        }

        [Test]
        public void OpeningInAHeldSlotClosesWhatWasThere()
        {
            var book = new HudSlotBook();
            var stats = new Panel(book, "statistics");
            var feed = new Panel(book, "notifications");
            stats.Show(HudSlot.Manage);
            feed.Show(HudSlot.Manage);
            Assert.That(stats.Open, Is.False);
            Assert.That(stats.Closes, Is.EqualTo(1));
            Assert.That(feed.Open, Is.True);
            Assert.That(book.Occupant(HudSlot.Manage), Is.EqualTo("notifications"));
        }

        [Test]
        public void SlotsAreApart()
        {
            var book = new HudSlotBook();
            var card = new Panel(book, "inspect");
            var stats = new Panel(book, "statistics");
            card.Show(HudSlot.Selected);
            stats.Show(HudSlot.Manage);
            Assert.That(card.Open && stats.Open, Is.True);
            Assert.That(book.Occupant(HudSlot.Selected), Is.EqualTo("inspect"));
        }

        [Test]
        public void OpeningWhatIsShownChangesNothing()
        {
            var book = new HudSlotBook();
            var stats = new Panel(book, "statistics");
            stats.Show(HudSlot.Manage);
            stats.Show(HudSlot.Manage);
            Assert.That(stats.Closes, Is.EqualTo(0));
            Assert.That(stats.Open, Is.True);
        }

        [Test]
        public void APinnedPanelStepsAsideAndComesBack()
        {
            var book = new HudSlotBook();
            var stats = new Panel(book, "statistics");
            var feed = new Panel(book, "notifications");
            stats.Show(HudSlot.Manage);
            book.SetPinned("statistics", true);
            feed.Show(HudSlot.Manage);
            Assert.That(stats.Open, Is.True, "still open");
            Assert.That(stats.Shown, Is.False, "but hidden");
            Assert.That(book.SetAside(HudSlot.Manage), Is.EqualTo("statistics"));

            feed.Close();
            Assert.That(stats.Shown, Is.True);
            Assert.That(book.Occupant(HudSlot.Manage), Is.EqualTo("statistics"));
        }

        [Test]
        public void ClosingAPanelSetAsideForgetsIt()
        {
            var book = new HudSlotBook();
            var stats = new Panel(book, "statistics");
            var feed = new Panel(book, "notifications");
            stats.Show(HudSlot.Manage);
            book.SetPinned("statistics", true);
            feed.Show(HudSlot.Manage);
            stats.Close();
            feed.Close();
            Assert.That(book.Occupant(HudSlot.Manage), Is.Null);
            Assert.That(stats.Shown, Is.False);
        }

        [Test]
        public void EscClosesTheNewestUnpinnedFrameThenGivesUp()
        {
            var book = new HudSlotBook();
            var card = new Panel(book, "inspect");
            var stats = new Panel(book, "statistics");
            card.Show(HudSlot.Selected);
            stats.Show(HudSlot.Manage);
            Assert.That(book.CloseNewest(), Is.True);
            Assert.That(stats.Open, Is.False, "the newest first");
            Assert.That(card.Open, Is.True);

            book.SetPinned("inspect", true);
            Assert.That(book.CloseNewest(), Is.False, "a pinned card stays; Esc goes on to the pause menu");
            Assert.That(card.Open, Is.True);
        }

        [Test]
        public void EscBringsBackWhatWasSetAside()
        {
            var book = new HudSlotBook();
            var stats = new Panel(book, "statistics");
            var feed = new Panel(book, "notifications");
            stats.Show(HudSlot.Manage);
            book.SetPinned("statistics", true);
            feed.Show(HudSlot.Manage);
            Assert.That(book.CloseNewest(), Is.True);
            Assert.That(feed.Open, Is.False);
            Assert.That(stats.Shown, Is.True);
        }

        [Test]
        public void AClickOnNothingClosesTheCardUnlessPinned()
        {
            var book = new HudSlotBook();
            var card = new Panel(book, "inspect");
            card.Show(HudSlot.Selected);
            book.SetPinned("inspect", true);
            Assert.That(book.CloseUnpinned(HudSlot.Selected), Is.False);
            book.SetPinned("inspect", false);
            Assert.That(book.CloseUnpinned(HudSlot.Selected), Is.True);
            Assert.That(card.Open, Is.False);
            Assert.That(book.Occupant(HudSlot.Selected), Is.Null);
        }

        [Test]
        public void ThePinIsRememberedByName()
        {
            var book = new HudSlotBook();
            var stats = new Panel(book, "statistics");
            book.SetPinned("statistics", true);
            stats.Show(HudSlot.Manage);
            Assert.That(book.IsPinned("statistics"), Is.True);
            var changes = new List<string>();
            book.Changed += () => changes.Add(book.Occupant(HudSlot.Manage));
            stats.Close();
            Assert.That(changes, Has.Member(null));
        }
    }
}
