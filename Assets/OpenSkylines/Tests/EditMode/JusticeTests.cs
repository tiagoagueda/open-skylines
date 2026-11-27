using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using OpenSkylines.Core.Services;

namespace OpenSkylines.Tests
{
    /// <summary>Courts and prisons (issue #286): the path from arrest to sentence, capacity, deterrence, saving. Pure.</summary>
    public class JusticeTests
    {
        static ServiceRegistry Registry()
        {
            var r = new ServiceRegistry();
            r.Register(new ServiceCategory("courts", "Courts"));
            r.Register(new ServiceCategory("prisons", "Prisons"));
            r.Register(new ServiceType { Id = "courts.courthouse", CategoryId = "courts", Demand = ServiceDemand.Cases, Capacity = 100, Staff = 10 });
            r.Register(new ServiceType { Id = "prisons.prison", CategoryId = "prisons", Demand = ServiceDemand.Inmates, Capacity = 200, Staff = 10 });
            return r;
        }

        static ServicePoint Point(ServiceRegistry r, int id, string type, bool open = true, int staffingBp = 10_000) =>
            new ServicePoint { Id = id, TypeKey = r.Find(type).Key, Open = open, StaffingBp = staffingBp };

        [Test]
        public void CapacityComesFromOpenStaffedBuildingsOrTheStandIn()
        {
            ServiceRegistry r = Registry();
            JusticeCapacity none = JusticeCapacity.Of(r, new List<ServicePoint>(), 50_000);
            Assert.That(none.CourtStandIn && none.PrisonStandIn, Is.True);
            Assert.That(none.CourtCases, Is.EqualTo(50_000 * JusticeRules.StandInCourtCasesPer10k / 10_000));
            Assert.That(none.PrisonPlaces, Is.EqualTo(50_000 * JusticeRules.StandInPrisonPlacesPer10k / 10_000));

            var points = new List<ServicePoint>
            {
                Point(r, 1, "courts.courthouse", staffingBp: 5_000),
                Point(r, 2, "courts.courthouse", open: false),
                Point(r, 3, "prisons.prison"),
            };
            JusticeCapacity city = JusticeCapacity.Of(r, points, 50_000);
            Assert.That(city.CourtStandIn || city.PrisonStandIn, Is.False);
            Assert.That(city.CourtCases, Is.EqualTo(50), "half staffed; the closed one hears nothing");
            Assert.That(city.PrisonPlaces, Is.EqualTo(200));

            JusticeCapacity closed = JusticeCapacity.Of(r, new List<ServicePoint> { Point(r, 2, "courts.courthouse", open: false) }, 50_000);
            Assert.That(closed.CourtStandIn, Is.False, "a city with a closed court does not get the district's");
            Assert.That(closed.CourtCases, Is.EqualTo(0));
        }

        [Test]
        public void CourtAndPrisonDemandsServeNoHome()
        {
            var site = new ServiceSite { Residents = 10, Households = 3 };
            Assert.That(site.DemandFor(ServiceDemand.Cases), Is.EqualTo(0));
            Assert.That(site.DemandFor(ServiceDemand.Inmates), Is.EqualTo(0));
        }

        [Test]
        public void CasesAreHeardSentencedImprisonedAndReleased()
        {
            var j = new JusticeLedger();
            j.FileCases(100);
            var cap = new JusticeCapacity { CourtCases = 60, PrisonPlaces = 1_000 };
            JusticeMonth m = j.RunMonth(cap, 0);
            Assert.That(m.Filed, Is.EqualTo(100));
            Assert.That(m.Heard, Is.EqualTo(60));
            Assert.That(j.Backlog, Is.EqualTo(40));
            Assert.That(m.Sentenced, Is.EqualTo(60 * JusticeRules.CustodialPercent / 100));
            Assert.That(j.Inmates, Is.EqualTo(m.Sentenced));
            Assert.That(m.Suspended, Is.EqualTo(0));

            int sentenced = m.Sentenced;
            int released = 0;
            for (int i = 0; i < 61; i++) released += j.RunMonth(cap, 0).Released;
            // The first month's convicts are all out after the longest sentence; the second month's 40 cases add their own.
            Assert.That(j.Inmates, Is.EqualTo(0));
            Assert.That(released, Is.EqualTo(j.TotalImprisoned));
            Assert.That(j.TotalImprisoned, Is.EqualTo(sentenced + 40 * JusticeRules.CustodialPercent / 100));
        }

        [Test]
        public void BaselineCasesComeFromResidentsWithRemaindersCarried()
        {
            var j = new JusticeLedger();
            var cap = new JusticeCapacity { CourtCases = 0, PrisonPlaces = 100 };
            for (int i = 0; i < 10; i++) j.RunMonth(cap, 1_000);
            Assert.That(j.TotalFiled, Is.EqualTo(1_000L * JusticeRules.BaselineCasesPer10k * 10 / 10_000), "0.3 a month adds up to 3 in ten months");
        }

        [Test]
        public void BacklogAndOvercrowdingLowerDeterrence()
        {
            var j = new JusticeLedger();
            Assert.That(j.Deterrence, Is.EqualTo(100));
            j.FileCases(20);
            j.RunMonth(new JusticeCapacity { CourtCases = 10, PrisonPlaces = 100 }, 0);
            Assert.That(j.Deterrence, Is.EqualTo(100), "a month's backlog is normal");

            var slow = new JusticeLedger();
            slow.FileCases(1_000);
            slow.RunMonth(new JusticeCapacity { CourtCases = 10, PrisonPlaces = 100 }, 0);
            Assert.That(slow.BacklogMonthsTenths, Is.EqualTo(990));
            Assert.That(slow.Deterrence, Is.EqualTo(100 - JusticeRules.MaxBacklogPenalty));

            // Full prisons: sentences beyond 150 % are suspended.
            var full = new JusticeLedger();
            full.FileCases(100);
            JusticeMonth m = full.RunMonth(new JusticeCapacity { CourtCases = 100, PrisonPlaces = 10 }, 0);
            Assert.That(m.Sentenced, Is.EqualTo(20));
            Assert.That(full.Inmates, Is.EqualTo(15));
            Assert.That(m.Suspended, Is.EqualTo(5));
            Assert.That(full.OccupancyPercent, Is.EqualTo(150));
            Assert.That(full.Deterrence, Is.EqualTo(100 - 25 - 5 * JusticeRules.MaxSuspendedPenalty / 20));
        }

        [Test]
        public void ShareOutSplitsByRoomAndGivesEveryCase()
        {
            int[] s = JusticeLedger.ShareOut(10, new[] { 1, 0, 2 });
            Assert.That(s[0] + s[1] + s[2], Is.EqualTo(10));
            Assert.That(s[1], Is.EqualTo(0));
            Assert.That(s[2], Is.GreaterThan(s[0]));
            Assert.That(JusticeLedger.ShareOut(5, new[] { 0, 0 }), Is.EqualTo(new[] { 0, 0 }));
        }

        [Test]
        public void SavedLedgerGoesOnTheSame()
        {
            var a = new JusticeLedger();
            var cap = new JusticeCapacity { CourtCases = 7, PrisonPlaces = 30 };
            a.FileCases(50);
            for (int i = 0; i < 5; i++) a.RunMonth(cap, 3_333);

            var buffer = new MemoryStream();
            a.Write(new BinaryWriter(buffer));
            buffer.Position = 0;
            JusticeLedger b = JusticeLedger.Read(new BinaryReader(buffer));

            for (int i = 0; i < 30; i++)
            {
                a.FileCases(i % 4);
                b.FileCases(i % 4);
                JusticeMonth ma = a.RunMonth(cap, 3_333), mb = b.RunMonth(cap, 3_333);
                Assert.That(mb.Heard, Is.EqualTo(ma.Heard));
                Assert.That(mb.Released, Is.EqualTo(ma.Released));
                Assert.That(b.Inmates, Is.EqualTo(a.Inmates));
                Assert.That(b.Backlog, Is.EqualTo(a.Backlog));
                Assert.That(b.Deterrence, Is.EqualTo(a.Deterrence));
            }
        }

        [Test]
        public void StateRunCourtsAndPrisonsAreGodModesOnly()
        {
            ServiceOwnership before = ServiceOwnership.Current;
            bool god = ServiceOwnership.GodMode;
            try
            {
                var o = new ServiceOwnership();
                o.Set("courts", ServiceOwner.State);
                o.Set("prisons", ServiceOwner.State);
                ServiceOwnership.Current = o;
                ServiceOwnership.GodMode = false;
                Assert.That(ServiceOwnership.PlayerRuns("courts"), Is.False);
                Assert.That(ServiceOwnership.PlayerRuns("prisons"), Is.False);
                ServiceOwnership.GodMode = true;
                Assert.That(ServiceOwnership.PlayerRuns("courts"), Is.True);
            }
            finally
            {
                ServiceOwnership.Current = before;
                ServiceOwnership.GodMode = god;
            }
        }
    }
}
