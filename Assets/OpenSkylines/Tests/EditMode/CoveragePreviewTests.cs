using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Services;

namespace OpenSkylines.Tests
{
    /// <summary>Who a service building would newly reach, shown while it is placed (issue #677).</summary>
    public class CoveragePreviewTests
    {
        static ServiceRegistry Registry()
        {
            var r = new ServiceRegistry();
            r.Register(new ServiceCategory("health", "Healthcare"));
            r.Register(new ServiceCategory("education", "Education"));
            r.Register(new ServiceType { Id = "health.clinic", CategoryId = "health", Capacity = 100, RangeMetres = 500 });
            r.Register(new ServiceType { Id = "education.basic", CategoryId = "education", Demand = ServiceDemand.PrimaryPupils, Capacity = 100, RangeMetres = 500 });
            r.Register(new ServiceType { Id = "education.secondary", CategoryId = "education", Demand = ServiceDemand.SecondaryPupils, Capacity = 100, RangeMetres = 500 });
            r.Register(new ServiceType { Id = "health.cemetery", CategoryId = "health", Demand = ServiceDemand.Graves, Capacity = 100, RangeMetres = 500 });
            return r;
        }

        static ServicePoint Point(ServiceRegistry r, int id, string type, float x, bool open = true) =>
            new ServicePoint { Id = id, TypeKey = r.Find(type).Key, X = x, Z = 0f, StaffingBp = 10_000, Open = open };

        static ServiceSite Home(float x, int households = 1, int residents = 3, int primary = 0, int secondary = 0) => new ServiceSite
        {
            Key = ServiceSite.KeyOf(x, 0f), X = x, Households = households, Residents = residents,
            Pupils = primary + secondary, PrimaryPupils = primary, SecondaryPupils = secondary,
        };

        [Test]
        public void HomesNoOtherBuildingReachesAreNew()
        {
            ServiceRegistry r = Registry();
            var sites = new List<ServiceSite> { Home(100f, 2, 5), Home(700f, 3, 7), Home(2000f) };
            var existing = new List<ServicePoint> { Point(r, 1, "health.clinic", 0f) };
            ServiceCoverageMap map = ServiceCoverageMap.Assign(r, sites, existing);
            var preview = new CoveragePreview();

            preview.Count(r.Find("health.clinic"), Point(r, int.MinValue, "health.clinic", 400f), map, sites);

            Assert.That(preview.CityWide, Is.False);
            Assert.That((preview.Households, preview.Clients), Is.EqualTo((5, 12L)), "the two homes within 500 m");
            Assert.That((preview.NewHouseholds, preview.NewClients), Is.EqualTo((3, 7L)), "the old clinic has the first one");
            Assert.That(preview.Newly.Select(s => s.X).ToArray(), Is.EqualTo(new[] { 700f }));
            Assert.That(preview.WaitingHouseholds, Is.EqualTo(0));
        }

        [Test]
        public void AClosedBuildingCoversNobodyAndAFullOneLeavesHomesWaiting()
        {
            ServiceRegistry r = Registry();
            ServiceType clinic = r.Find("health.clinic");
            ServicePoint here = Point(r, int.MinValue, "health.clinic", 200f);
            var sites = new List<ServiceSite> { Home(100f, 1, 90), Home(110f, 2, 90) };
            var preview = new CoveragePreview();

            preview.Count(clinic, here, ServiceCoverageMap.Assign(r, sites, new List<ServicePoint> { Point(r, 1, "health.clinic", 0f, open: false) }), sites);
            Assert.That(preview.NewHouseholds, Is.EqualTo(3));

            preview.Count(clinic, here, ServiceCoverageMap.Assign(r, sites, new List<ServicePoint> { Point(r, 1, "health.clinic", 0f) }), sites);
            Assert.That(preview.NewHouseholds, Is.EqualTo(0), "both are within the old clinic's reach");
            Assert.That(preview.WaitingHouseholds, Is.EqualTo(2), "but it has room for one of them only");
        }

        [Test]
        public void OnlyTheSameClientsCount()
        {
            ServiceRegistry r = Registry();
            var sites = new List<ServiceSite> { Home(100f, primary: 2, secondary: 1), Home(150f) };
            ServiceCoverageMap map = ServiceCoverageMap.Assign(r, sites, new List<ServicePoint> { Point(r, 1, "education.basic", 0f) });
            var preview = new CoveragePreview();

            preview.Count(r.Find("education.secondary"), Point(r, int.MinValue, "education.secondary", 0f), map, sites);
            Assert.That((preview.Households, preview.NewHouseholds, preview.NewClients), Is.EqualTo((1, 1, 1L)),
                "a basic school does not take upper secondary pupils, and the home without any is not counted");

            preview.Count(r.Find("education.basic"), Point(r, int.MinValue, "education.basic", 0f), map, sites);
            Assert.That((preview.Households, preview.NewHouseholds, preview.Clients), Is.EqualTo((1, 0, 2L)));
        }

        [Test]
        public void CityWideServicesAreNotCountedByHomes()
        {
            ServiceRegistry r = Registry();
            var sites = new List<ServiceSite> { Home(100f) };
            var preview = new CoveragePreview();
            preview.Count(r.Find("health.cemetery"), Point(r, int.MinValue, "health.cemetery", 0f), ServiceCoverageMap.Empty(r), sites);
            Assert.That(preview.CityWide, Is.True);
            Assert.That(preview.Households, Is.EqualTo(0));
            Assert.That(CoveragePreview.ComesFromHomes(ServiceDemand.Residents), Is.True);
            Assert.That(CoveragePreview.ComesFromHomes(ServiceDemand.Mail), Is.False);
            Assert.That(CoveragePreview.SameClients(ServiceDemand.Pupils, ServiceDemand.SecondaryPupils), Is.True);
            Assert.That(CoveragePreview.SameClients(ServiceDemand.PrimaryPupils, ServiceDemand.SecondaryPupils), Is.False);
        }
    }
}
