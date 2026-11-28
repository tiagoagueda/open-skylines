using NUnit.Framework;
using OpenSkylines.UI;

namespace OpenSkylines.Tests
{
    /// <summary>The selected card's history (issue #458): back, forward and the trail.</summary>
    public class SelectionHistoryTests
    {
        static SelectionHistory<string> New(int capacity = 32) => new SelectionHistory<string>((a, b) => a == b, capacity);

        [Test]
        public void BackAndForwardWalkWhatWasOpened()
        {
            SelectionHistory<string> h = New();
            h.Open("school");
            h.Open("pupil");
            h.Open("household");
            Assert.That(h.Current, Is.EqualTo("household"));
            Assert.That(h.CanGoForward, Is.False);
            Assert.That(h.Back(), Is.True);
            Assert.That(h.Current, Is.EqualTo("pupil"));
            Assert.That(h.Back(), Is.True);
            Assert.That(h.Back(), Is.False, "at the start");
            Assert.That(h.Current, Is.EqualTo("school"));
            Assert.That(h.Forward(), Is.True);
            Assert.That(h.Current, Is.EqualTo("pupil"));
        }

        [Test]
        public void OpeningAfterGoingBackDropsWhatWasAhead()
        {
            SelectionHistory<string> h = New();
            h.Open("school");
            h.Open("pupil");
            h.Back();
            h.Open("teacher");
            Assert.That(h.Count, Is.EqualTo(2));
            Assert.That(h.CanGoForward, Is.False);
            Assert.That(h[0], Is.EqualTo("school"));
            Assert.That(h.Current, Is.EqualTo("teacher"));
        }

        [Test]
        public void OpeningWhatIsShownAddsNothing()
        {
            SelectionHistory<string> h = New();
            h.Open("school");
            h.Open("school");
            Assert.That(h.Count, Is.EqualTo(1));
            Assert.That(h.CanGoBack, Is.False);
        }

        [Test]
        public void TheOldestGoWhenFull()
        {
            SelectionHistory<string> h = New(3);
            foreach (string s in new[] { "a", "b", "c", "d" }) h.Open(s);
            Assert.That(h.Count, Is.EqualTo(3));
            Assert.That(h[0], Is.EqualTo("b"));
            Assert.That(h.Current, Is.EqualTo("d"));
        }

        [Test]
        public void TheTrailEndsAtThePlace()
        {
            SelectionHistory<string> h = New();
            foreach (string s in new[] { "street", "school", "pupil", "household" }) h.Open(s);
            Assert.That(h.Trail(3), Is.EqualTo(new[] { 1, 2, 3 }));
            h.Back();
            Assert.That(h.Trail(3), Is.EqualTo(new[] { 0, 1, 2 }));
            Assert.That(h.GoTo(0), Is.True);
            Assert.That(h.Trail(3), Is.EqualTo(new[] { 0 }));
            Assert.That(New().Trail(3), Is.Empty);
        }

        [Test]
        public void WhatIsGoneLeavesTheHistory()
        {
            SelectionHistory<string> h = New();
            foreach (string s in new[] { "school", "pupil", "household" }) h.Open(s);
            Assert.That(h.RemoveAll(s => s == "household"), Is.EqualTo(1));
            Assert.That(h.Current, Is.EqualTo("pupil"), "the place moves to the nearest earlier entry");
            h.Back();
            Assert.That(h.RemoveAll(s => s == "pupil"), Is.EqualTo(1));
            Assert.That(h.Current, Is.EqualTo("school"));
            Assert.That(h.RemoveAll(s => s == "school"), Is.EqualTo(1));
            Assert.That(h.HasCurrent, Is.False);
        }
    }
}
