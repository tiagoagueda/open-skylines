using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Transit;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// Robotaxi service areas (issue #423): drawn as polygons and with a brush,
    /// or the whole municipality; rides starting or ending outside are refused;
    /// saved with the fleets.
    /// </summary>
    public class ServiceAreaTests
    {
        static readonly long Y2035 = GameCalendar.ToMilliseconds(2035, 3, 1, 8);

        static MobilityServiceType Robotaxi() => new MobilityServiceType
        {
            Id = "t.robo", Name = "Robo", Kind = MobilityKind.Robotaxi, AvailableYear = 2030, PerKmCents = 50, FleetPer10k = 10, Electric = true,
        };

        static MobilityServiceType RideHail() => new MobilityServiceType
        {
            Id = "t.ride", Name = "Ride", Kind = MobilityKind.RideHail, AvailableYear = 2010, PerKmCents = 70, DriversPer10k = 20,
        };

        static readonly List<(float x, float z)> Square = new List<(float, float)> { (0f, 0f), (1_000f, 0f), (1_000f, 1_000f), (0f, 1_000f) };

        static OnDemandPolicy Open => OnDemandPolicy.Of(new OnDemandRules { Autonomous = AutonomousPermit.Driverless });

        [Test]
        public void APolygonAndABrushMakeTheArea()
        {
            var area = new ServiceArea();
            Assert.That(area.Polygon(Square), Is.EqualTo(100), "a square km of 100 m cells");
            Assert.That(area.Contains(500f, 500f), Is.True);
            Assert.That(area.Contains(1_500f, 500f), Is.False);
            Assert.That(area.Contains(-1f, 500f), Is.False);
            Assert.That(area.SquareKm, Is.EqualTo(1.0).Within(1e-9));
            Assert.That(area.Polygon(Square), Is.EqualTo(0), "the same cells again change nothing");

            List<(float x0, float z0, float x1, float z1)> edge = area.Outline();
            Assert.That(edge.Count, Is.EqualTo(4), "a square's edge is four runs");
            Assert.That(edge, Has.Member((0f, 0f, 1_000f, 0f)));

            uint before = area.Version;
            int erased = area.Brush(500f, 500f, 150f, false);
            Assert.That(erased, Is.GreaterThan(0));
            Assert.That(area.Version, Is.Not.EqualTo(before));
            Assert.That(area.Contains(550f, 550f), Is.False, "erased in the middle");
            Assert.That(area.Brush(500f, 500f, 150f, true), Is.EqualTo(erased), "painted back");

            // A triangle: half the square's cells or so.
            var tri = new ServiceArea();
            int cells = tri.Polygon(new List<(float, float)> { (0f, 0f), (1_000f, 0f), (0f, 1_000f) });
            Assert.That(cells, Is.InRange(40, 60));
            Assert.That(tri.Contains(100f, 100f), Is.True);
            Assert.That(tri.Contains(900f, 900f), Is.False);
            Assert.That(tri.Polygon(new List<(float, float)> { (0f, 0f), (1f, 1f) }), Is.EqualTo(0), "two corners are no polygon");
        }

        [Test]
        public void RidesOutsideTheAreaAreRefused()
        {
            var m = new OnDemandMobility();
            var types = new List<MobilityServiceType> { Robotaxi(), RideHail() };
            m.Update(Y2035, 100_000, types, Open, false);
            var rules = new OnDemandRules();
            var robotaxiOnly = new List<MobilityServiceType> { Robotaxi() };

            Assert.That(m.QuoteRide(3_000, 400, Open, rules, robotaxiOnly, 1_000, 500f, 500f, 5_000f, 5_000f).Ok, Is.True, "the whole municipality at first");
            Assert.That(m.EditArea("t.ride", ServiceAreaEdit.AddPolygon, Square, 0f, types, out string why), Is.EqualTo(0));
            Assert.That(why, Is.Not.Null, "only robotaxis have a service area");
            Assert.That(m.EditArea("t.none", ServiceAreaEdit.AddPolygon, Square, 0f, types, out why), Is.EqualTo(0));
            Assert.That(why, Is.Not.Null);

            Assert.That(m.EditArea("t.robo", ServiceAreaEdit.AddPolygon, Square, 0f, types, out why), Is.EqualTo(100), why);
            Assert.That(m.QuoteRide(800, 120, Open, rules, robotaxiOnly, 1_000, 200f, 200f, 800f, 800f).Ok, Is.True, "both ends in the area");
            Assert.That(m.QuoteRide(3_000, 400, Open, rules, robotaxiOnly, 1_000, 500f, 500f, 5_000f, 5_000f).Ok, Is.False, "ending outside");
            Assert.That(m.QuoteRide(3_000, 400, Open, rules, robotaxiOnly, 1_000, 5_000f, 5_000f, 500f, 500f).Ok, Is.False, "starting outside");
            RideQuote other = m.QuoteRide(3_000, 400, Open, rules, types, 1_000, 5_000f, 5_000f, 500f, 500f);
            Assert.That(other.Ok, Is.True);
            Assert.That(other.TypeId, Is.EqualTo("t.ride"), "ride-hailing still serves the trip");
            Assert.That(m.Service("t.robo").Stats.OutsideArea, Is.EqualTo(3), "three rides refused for an end outside");

            Assert.That(m.EditArea("t.robo", ServiceAreaEdit.Paint, new List<(float, float)> { (5_000f, 5_000f) }, 300f, types, out why), Is.GreaterThan(0), why);
            Assert.That(m.QuoteRide(3_000, 400, Open, rules, robotaxiOnly, 1_000, 500f, 500f, 5_000f, 5_000f).Ok, Is.True, "the brush added the far end");
            Assert.That(m.EditArea("t.robo", ServiceAreaEdit.Paint, new List<(float, float)> { (5_000f, 5_000f) }, 1f, types, out why), Is.EqualTo(0), "too small a brush");
            Assert.That(why, Is.Not.Null);

            Assert.That(m.EditArea("t.robo", ServiceAreaEdit.WholeMunicipality, null, 0f, types, out why), Is.GreaterThan(0), why);
            Assert.That(m.Area("t.robo"), Is.Null);
            Assert.That(m.QuoteRide(3_000, 400, Open, rules, robotaxiOnly, 1_000, -9_000f, 0f, 9_000f, 0f).Ok, Is.True, "everywhere again");
        }

        [Test]
        public void TheAreaIsSavedWithTheFleets()
        {
            var m = new OnDemandMobility();
            var types = new List<MobilityServiceType> { Robotaxi() };
            m.Update(Y2035, 50_000, types, Open, false);
            m.EditArea("t.robo", ServiceAreaEdit.AddPolygon, Square, 0f, types, out _);
            m.EditArea("t.robo", ServiceAreaEdit.Erase, new List<(float, float)> { (0f, 0f) }, 120f, types, out _);
            Assert.That(m.QuoteRide(3_000, 400, Open, new OnDemandRules(), types, 1_000, 500f, 500f, 9_000f, 0f).Ok, Is.False);
            var ms = new MemoryStream();
            m.Write(new BinaryWriter(ms));
            var back = new OnDemandMobility();
            back.Read(new BinaryReader(new MemoryStream(ms.ToArray())));
            Assert.That(back.Area("t.robo").Count, Is.EqualTo(m.Area("t.robo").Count));
            Assert.That(back.Area("t.robo").Contains(500f, 500f), Is.True);
            Assert.That(back.Area("t.robo").Contains(10f, 10f), Is.False, "the erased corner");
            Assert.That(back.Service("t.robo").Stats.OutsideArea, Is.EqualTo(1), "the refused ride is counted in the save");
            var again = new MemoryStream();
            back.Write(new BinaryWriter(again));
            Assert.That(again.ToArray(), Is.EqualTo(ms.ToArray()));

            back.Clear();
            Assert.That(back.Area("t.robo"), Is.Null, "a new game: the whole municipality");
        }
    }
}
