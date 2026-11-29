using System.Collections.Generic;
using NUnit.Framework;
using OpenSkylines.Core.Services;
using OpenSkylines.Core.Transit;

namespace OpenSkylines.Tests.EditMode
{
    /// <summary>The walking catchments shown while a line is drawn (issue #724).</summary>
    public class StopCatchmentTests
    {
        static ServiceSite Home(float x, int households = 1, int residents = 2) =>
            new ServiceSite { Key = ServiceSite.KeyOf(x, 0f), X = x, Households = households, Residents = residents };

        [Test]
        public void HomesWithinAWalkAreCountedOnceAndNewOnesApart()
        {
            var sites = new List<ServiceSite> { Home(100f, 3, 7), Home(450f), Home(1_400f), Home(5_000f) };
            var stops = new List<(float x, float z)> { (0f, 0f), (200f, 0f), (1_000f, 0f) };
            var served = new List<StopCatchment.Served> { new StopCatchment.Served(600f, 0f, 200f) };

            var catchment = new StopCatchment();
            catchment.Count(stops, TransitModes.WalkReachMetres(TransitMode.Bus), served, sites);

            Assert.That(catchment.Households, Is.EqualTo(5), "the home near two stops counts once; the far one not at all");
            Assert.That(catchment.Residents, Is.EqualTo(11));
            Assert.That(catchment.NewHouseholds, Is.EqualTo(4), "an open line's stop reaches the home at 450 m");
            Assert.That(catchment.NewResidents, Is.EqualTo(9));
            Assert.That(catchment.Newly.Count, Is.EqualTo(2));
        }

        [Test]
        public void AFartherWalkReachesMoreAndNoStopsReachNobody()
        {
            var sites = new List<ServiceSite> { Home(800f) };
            var stops = new List<(float x, float z)> { (0f, 0f) };
            var catchment = new StopCatchment();
            catchment.Count(stops, TransitModes.WalkReachMetres(TransitMode.Bus), null, sites);
            Assert.That(catchment.Households, Is.Zero);
            catchment.Count(stops, TransitModes.WalkReachMetres(TransitMode.Metro), null, sites);
            Assert.That(catchment.NewHouseholds, Is.EqualTo(1));
            catchment.Count(new List<(float x, float z)>(), 900f, null, sites);
            Assert.That(catchment.Households, Is.Zero);
            Assert.That(catchment.Newly, Is.Empty);
        }
    }
}
