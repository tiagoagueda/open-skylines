using NUnit.Framework;
using OpenSkylines.Core.Air;

namespace OpenSkylines.Tests
{
    /// <summary>An airport being built is drawn as a site until its opening day (issue #570): earthworks, then the paved airfield with cranes.</summary>
    public class AirportWorksTests
    {
        [Test]
        public void TheWorksGoFromEarthworksToBuildingToOpen()
        {
            const long opens = 1000;
            const int days = 500;
            Assert.That(AirportWorks.StageOn(500, opens, days), Is.EqualTo(AirportSiteStage.Earthworks), "the first day of the works");
            Assert.That(AirportWorks.StageOn(500 + 199, opens, days), Is.EqualTo(AirportSiteStage.Earthworks), "under 40 % done");
            Assert.That(AirportWorks.StageOn(500 + 200, opens, days), Is.EqualTo(AirportSiteStage.Building));
            Assert.That(AirportWorks.StageOn(999, opens, days), Is.EqualTo(AirportSiteStage.Building));
            Assert.That(AirportWorks.StageOn(1000, opens, days), Is.EqualTo(AirportSiteStage.Open), "open on its opening day");
            Assert.That(AirportWorks.Progress(750, opens, days), Is.EqualTo(0.5).Within(1e-9));
        }

        [Test]
        public void AnAirportOpenFromTheStartIsNeverASite()
        {
            Assert.That(AirportWorks.StageOn(5, long.MinValue, 540), Is.EqualTo(AirportSiteStage.Open), "the scenario editor's, and older saves'");
            Assert.That(AirportWorks.StageOn(long.MinValue, 1000, 540), Is.EqualTo(AirportSiteStage.Open), "no calendar yet");
            Assert.That(AirportWorks.Progress(5, long.MinValue, 540), Is.EqualTo(1.0));
        }

        [Test]
        public void EachStageShowsItsPieces()
        {
            Assert.That(AirportWorks.Shows(AirportSiteStage.Earthworks, AirportPieceKind.RunwaySection), Is.False, "no paving during earthworks");
            Assert.That(AirportWorks.Shows(AirportSiteStage.Building, AirportPieceKind.RunwaySection), Is.True);
            Assert.That(AirportWorks.Shows(AirportSiteStage.Building, AirportPieceKind.Terminal), Is.False);
            Assert.That(AirportWorks.IsSiteOf(AirportSiteStage.Building, AirportPieceKind.Terminal), Is.True, "a crane where the terminal rises");
            Assert.That(AirportWorks.IsSiteOf(AirportSiteStage.Building, AirportPieceKind.Windsock), Is.False);
            Assert.That(AirportWorks.IsSiteOf(AirportSiteStage.Open, AirportPieceKind.Terminal), Is.False);
            Assert.That(AirportWorks.Shows(AirportSiteStage.Open, AirportPieceKind.Hangar), Is.True);
        }
    }
}
