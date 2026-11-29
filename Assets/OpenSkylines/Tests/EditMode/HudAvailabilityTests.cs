using NUnit.Framework;
using OpenSkylines.UI;

namespace OpenSkylines.Tests
{
    /// <summary>The one rule for greyed HUD entries (issue #602): which reason an entry says.</summary>
    public class HudAvailabilityTests
    {
        [Test]
        public void AnEntryNothingStopsIsNotGreyed()
        {
            Assert.That(HudAvailability.Of(false, true, null, true, null), Is.EqualTo(HudBlock.None));
            Assert.That(HudAvailability.Of(false, true, null, true, "state.roads"), Is.EqualTo(HudBlock.None), "god mode holds the state's office");
        }

        [Test]
        public void ALockComesBeforeEveryOtherReason()
        {
            Assert.That(HudAvailability.Of(true, true, "date", false, "state.rail"), Is.EqualTo(HudBlock.Locked));
            Assert.That(HudAvailability.Of(false, false, "date", false, "state.rail"), Is.EqualTo(HudBlock.Locked));
        }

        [Test]
        public void TheEntrysOwnReasonComesBeforeWhoMay()
        {
            // Asking the state would not bring forward a track that is not built yet.
            Assert.That(HudAvailability.Of(false, true, "Not built anywhere yet in this year.", false, "state.rail"), Is.EqualTo(HudBlock.Refused));
        }

        [Test]
        public void TheStatesIsToldFromAnotherOffices()
        {
            Assert.That(HudAvailability.Of(false, true, null, false, "state.services"), Is.EqualTo(HudBlock.States));
            Assert.That(HudAvailability.Of(false, true, null, false, "transport.lines"), Is.EqualTo(HudBlock.OtherOffice));
            Assert.That(HudAvailability.Of(false, true, null, false, null), Is.EqualTo(HudBlock.OtherOffice));
        }
    }
}
