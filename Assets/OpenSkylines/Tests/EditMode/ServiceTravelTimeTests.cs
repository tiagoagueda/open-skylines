using System.Collections.Generic;
using NUnit.Framework;
using OpenSkylines.Core.Accessibility;
using OpenSkylines.Core.Services;
using OpenSkylines.Core.Terrain.Layers;

namespace OpenSkylines.Tests
{
    /// <summary>Service coverage by travel time over the networks (issue #280; docs/design/SERVICES.md, "Reach").</summary>
    public class ServiceTravelTimeTests
    {
        const float RoadSpeed = 10f;

        /// <summary>A straight two-way road along x from 0 to 3000 m, a node every 50 m, driven at 10 m/s.</summary>
        static TravelGraph Road()
        {
            var g = new TravelGraph();
            int previous = g.AddNode(0f, 0f);
            for (int k = 1; k <= 60; k++)
            {
                int n = g.AddNode(k * 50f, 0f);
                g.AddBothWays(previous, n, 50f / RoadSpeed);
                previous = n;
            }

            return g;
        }

        static ServiceRegistry Registry()
        {
            var r = new ServiceRegistry();
            r.Register(new ServiceCategory("health", "Healthcare"));
            r.Register(new ServiceType
            {
                Id = "health.clinic", CategoryId = "health", Capacity = 100, RangeMetres = 1000, Travel = ServiceTravel.Drive, TravelSeconds = 120,
                Effects = { new ServiceEffect(ServiceEffects.Healthcare, 80) },
            });
            return r;
        }

        static ServicePoint Point(ServiceRegistry r, int id, float x, float z) =>
            new ServicePoint { Id = id, TypeKey = r.Find("health.clinic").Key, X = x, Z = z, StaffingBp = 10_000, Open = true };

        [Test]
        public void TheNetworkDecidesWhatIsReached()
        {
            ServiceRegistry r = Registry();
            ServiceType clinic = r.Find("health.clinic");
            ServicePoint p = Point(r, 1, 0f, 10f);
            var reach = new TravelTimeReach(null, Road());

            Assert.That(reach.TryReach(clinic, p, 900f, 10f, out int alongRoad, out long order), Is.True, "900 m down the road: 90 s by car, 20 s on foot");
            Assert.That(order, Is.InRange(100_000L, 120_000L));
            Assert.That(alongRoad, Is.InRange(5_000, 9_999), "past half the budget, the effect fades");

            Assert.That(reach.TryReach(clinic, p, 0f, 500f, out _, out _), Is.False, "500 m away with no road there: too far to walk in 2 minutes");
            Assert.That(StraightLineReach.Instance.TryReach(clinic, p, 0f, 500f, out _, out _), Is.True, "the straight line would have reached it");

            Assert.That(reach.TryReach(clinic, p, 30f, 40f, out int nextDoor, out _), Is.True, "next door is reached on foot");
            Assert.That(nextDoor, Is.EqualTo(10_000));
        }

        [Test]
        public void WithoutANetworkItIsTheStraightLine()
        {
            ServiceRegistry r = Registry();
            ServiceType clinic = r.Find("health.clinic");
            ServicePoint p = Point(r, 1, 0f, 0f);
            var reach = new TravelTimeReach();
            foreach ((float x, float z) in new[] { (100f, 0f), (700f, 300f), (990f, 0f), (1200f, 0f) })
            {
                bool a = reach.TryReach(clinic, p, x, z, out int sa, out long oa);
                bool b = StraightLineReach.Instance.TryReach(clinic, p, x, z, out int sb, out long ob);
                Assert.That((a, sa, oa), Is.EqualTo((b, sb, ob)));
            }
        }

        [Test]
        public void HomesGoToTheBuildingTheyCanGetTo()
        {
            ServiceRegistry r = Registry();
            // B is nearer as the crow flies but stands far from any road.
            var points = new List<ServicePoint> { Point(r, 1, 0f, 10f), Point(r, 2, 900f, 700f) };
            var sites = new List<ServiceSite> { new ServiceSite { Key = ServiceSite.KeyOf(900f, 10f), X = 900f, Z = 10f, Residents = 3, Households = 1 } };

            ServiceCoverageMap straight = ServiceCoverageMap.Assign(r, sites, points, StraightLineReach.Instance);
            Assert.That(straight.ServedBy(900f, 10f, "health"), Is.EqualTo(2));

            ServiceCoverageMap byTime = ServiceCoverageMap.Assign(r, sites, points, new TravelTimeReach(null, Road()));
            Assert.That(byTime.ServedBy(900f, 10f, "health"), Is.EqualTo(1));
            Assert.That(byTime.Score(900f, 10f, ServiceEffects.Healthcare), Is.GreaterThan(0));
        }

        [Test]
        public void SameNetworksGiveTheSameAnswers()
        {
            ServiceRegistry r = Registry();
            ServiceType clinic = r.Find("health.clinic");
            ServicePoint p = Point(r, 7, 210f, 15f);
            var a = new TravelTimeReach(null, Road());
            var b = new TravelTimeReach(null, Road());
            for (int k = 0; k < 40; k++)
            {
                float x = k * 37.5f, z = (k % 5) * 20f;
                bool ra = a.TryReach(clinic, p, x, z, out int sa, out long oa);
                bool rb = b.TryReach(clinic, p, x, z, out int sb, out long ob);
                Assert.That((ra, sa, oa), Is.EqualTo((rb, sb, ob)));
            }

            a.Forget();
            Assert.That(a.CachedCount, Is.EqualTo(0));
            Assert.That(a.TravelMs(clinic, p, 1000f, 0f), Is.EqualTo(b.TravelMs(clinic, p, 1000f, 0f)));
        }

        [Test]
        public void BudgetComesFromTheRangeUnlessGiven()
        {
            var school = new ServiceType { Id = "education.school", Demand = ServiceDemand.Pupils, RangeMetres = 700 };
            Assert.That(school.TravelMode, Is.EqualTo(ServiceTravel.Walk));
            Assert.That(school.TravelBudgetSeconds, Is.EqualTo(TravelTimeReach.BudgetSecondsFor(700, ServiceTravel.Walk)));
            Assert.That(school.TravelBudgetSeconds, Is.EqualTo(700), "700 m times the 1.3 detour at 1.3 m/s");

            var clinic = new ServiceType { Id = "health.clinic", RangeMetres = 1600, TravelSeconds = 300 };
            Assert.That(clinic.TravelMode, Is.EqualTo(ServiceTravel.Drive));
            Assert.That(clinic.TravelBudgetSeconds, Is.EqualTo(300));
        }

        [Test]
        public void ContentReadsTravelAndMinutes()
        {
            var r = new ServiceRegistry();
            var root = new Dictionary<string, object>
            {
                ["categories"] = new List<object> { new Dictionary<string, object> { ["id"] = "fire", ["name"] = "Fire" } },
                ["services"] = new List<object>
                {
                    new Dictionary<string, object> { ["id"] = "fire.station", ["category"] = "fire", ["travel"] = "drive", ["minutes"] = 6.0 },
                    new Dictionary<string, object> { ["id"] = "fire.post", ["category"] = "fire", ["travel"] = "walk" },
                },
            };
            ServiceContentReader.Read(r, root, "fire.lua");
            Assert.That(r.Find("fire.station").TravelMode, Is.EqualTo(ServiceTravel.Drive));
            Assert.That(r.Find("fire.station").TravelBudgetSeconds, Is.EqualTo(360));
            Assert.That(r.Find("fire.post").TravelMode, Is.EqualTo(ServiceTravel.Walk));

            var bad = new Dictionary<string, object>
            {
                ["services"] = new List<object> { new Dictionary<string, object> { ["id"] = "fire.boat", ["category"] = "fire", ["travel"] = "swim" } },
            };
            Assert.Throws<ServiceContentReader.ContentException>(() => ServiceContentReader.Read(r, bad, "fire.lua"));
        }

        [Test]
        public void TheOverlayPaintsWhereTheBuildingReaches()
        {
            ServiceRegistry r = Registry();
            var points = new List<ServicePoint> { Point(r, 1, 0f, 10f) };
            ServiceCoverageMap map = ServiceCoverageMap.Empty(r, points, new TravelTimeReach(null, Road()));
            var layer = new NumberLayer(ServiceCoverageLayer.LayerName, NumberLayerKind.Derived, -200f, -1000f, 3400f, 2000f, 16f, 1, 0f, 0f, 100f);

            Assert.That(ServiceCoverageLayer.Paint(layer, map, "health"), Is.EqualTo(1));
            Assert.That(layer.Nearest(300f, 0f), Is.EqualTo(100f).Within(0.01f), "within half the budget: full effect");
            Assert.That(layer.Nearest(900f, 0f), Is.InRange(50f, 99f));
            Assert.That(layer.Nearest(0f, 600f), Is.EqualTo(0f), "off the network and too far to walk");
            Assert.That(layer.Nearest(2500f, 0f), Is.EqualTo(0f), "past the budget along the road");

            Assert.That(ServiceCoverageLayer.Paint(layer, map, "education"), Is.EqualTo(0));
            Assert.That(layer.IsEmpty, Is.True);
        }
    }
}
