using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using OpenSkylines.Core.Disasters;
using OpenSkylines.Core.Services;

namespace OpenSkylines.Tests
{
    /// <summary>Warning systems (issue #357): warning facilities as services, lead time by kind, warnings going out, sirens and alerts, who was warned, saving.</summary>
    public class WarningSystemTests
    {
        const long Start = 1_800_000_000_000L;   // a calendar time in 2027
        const long Hour = DisasterTime.Hour;

        static WarningSpec Gauge() => new WarningSpec { Senses = { HazardKinds.Flood, HazardKinds.DamBreak }, SenseMetres = 30_000 };
        static WarningSpec Siren(int metres = 1500) => new WarningSpec { SirenMetres = metres };
        static WarningSpec Seismic() => new WarningSpec { Senses = { HazardKinds.Earthquake }, SenseMetres = 80_000 };
        static WarningSpec Centre() => new WarningSpec { SirenMetres = 1000, Centre = true };

        static WarningNetwork Network(params WarningFacility[] facilities)
        {
            var n = new WarningNetwork();
            foreach (WarningFacility f in facilities) n.Add(f);
            return n;
        }

        [Test]
        public void KindFamiliesCoverTheirMembers()
        {
            Assert.That(HazardKinds.Covers("flood", DisasterIds.RiverFlood), Is.True);
            Assert.That(HazardKinds.Covers("flood", DisasterIds.CoastalFlood), Is.True);
            Assert.That(HazardKinds.Covers("flood", "floods"), Is.False);
            Assert.That(HazardKinds.Covers(DisasterIds.RiverFlood, "flood"), Is.False);
            Assert.That(HazardKinds.Covers(DisasterIds.Tornado, DisasterIds.Tornado), Is.True);
        }

        [Test]
        public void LeadTimesByKind()
        {
            foreach (string kind in HazardKinds.All)
            {
                Assert.That(WarningRules.SensedLeadSeconds(kind), Is.GreaterThanOrEqualTo(WarningRules.NoticeLeadSeconds(kind)), kind);
            }

            Assert.That(WarningRules.SensedLeadSeconds(DisasterIds.Earthquake), Is.EqualTo(10), "earthquake early warning: seconds");
            Assert.That(WarningRules.NoticeLeadSeconds(DisasterIds.Earthquake), Is.EqualTo(0));
            Assert.That(WarningRules.SensedLeadSeconds(DisasterIds.Tornado), Is.EqualTo(540), "the US mean tornado warning");
            Assert.That(WarningRules.SensedLeadSeconds(DisasterIds.RiverFlood), Is.GreaterThan(WarningRules.NoticeLeadSeconds(DisasterIds.RiverFlood)));
            Assert.That(WarningRules.SensedLeadSeconds(DisasterIds.Meteor), Is.EqualTo(0), "nothing foresees a meteor");
            Assert.That(WarningRules.Applies(DisasterIds.Epidemic), Is.False);
            Assert.That(WarningRules.Applies(DisasterIds.Drought), Is.False);
            Assert.That(WarningRules.Applies(DisasterIds.Storm), Is.True);
        }

        [Test]
        public void ContentDeclaresWarningFacilities()
        {
            var registry = new ServiceRegistry();
            var root = new Dictionary<string, object>
            {
                ["categories"] = new List<object> { new Dictionary<string, object> { ["id"] = "civil_protection", ["name"] = "Civil protection" } },
                ["services"] = new List<object>
                {
                    new Dictionary<string, object>
                    {
                        ["id"] = "civil_protection.river_gauge", ["category"] = "civil_protection", ["capacity"] = 0.0, ["range"] = 500.0,
                        ["warning"] = new Dictionary<string, object> { ["senses"] = new List<object> { "flood", "dam.break" }, ["sense_range"] = 30000.0 },
                    },
                    new Dictionary<string, object>
                    {
                        ["id"] = "civil_protection.centre", ["category"] = "civil_protection",
                        ["warning"] = new Dictionary<string, object> { ["sirens"] = 1000.0, ["centre"] = true },
                    },
                },
            };
            ServiceContentReader.Read(registry, root, "test.lua", "test");

            WarningSpec gauge = registry.Find("civil_protection.river_gauge").Warning;
            Assert.That(gauge, Is.Not.Null);
            Assert.That(gauge.Senses, Is.EqualTo(new[] { "flood", "dam.break" }));
            Assert.That(gauge.SenseMetres, Is.EqualTo(30_000));
            Assert.That(gauge.SensesKind(DisasterIds.RiverFlood), Is.True);
            Assert.That(gauge.SensesKind(DisasterIds.Storm), Is.False);
            WarningSpec centre = registry.Find("civil_protection.centre").Warning;
            Assert.That(centre.Centre, Is.True);
            Assert.That(centre.SirenMetres, Is.EqualTo(1000));
            Assert.That(registry.Find("civil_protection.centre").Capacity, Is.EqualTo(0), "serves no homes");
        }

        [Test]
        public void ContentRejectsAWarningThatDoesNothing()
        {
            var root = new Dictionary<string, object>
            {
                ["categories"] = new List<object> { new Dictionary<string, object> { ["id"] = "civil_protection" } },
                ["services"] = new List<object>
                {
                    new Dictionary<string, object> { ["id"] = "civil_protection.nothing", ["category"] = "civil_protection", ["warning"] = new Dictionary<string, object>() },
                },
            };
            Assert.Throws<ServiceContentReader.ContentException>(() => ServiceContentReader.Read(new ServiceRegistry(), root, "test.lua"));

            root["services"] = new List<object>
            {
                new Dictionary<string, object>
                {
                    ["id"] = "civil_protection.blind", ["category"] = "civil_protection",
                    ["warning"] = new Dictionary<string, object> { ["senses"] = new List<object> { "flood" } },   // no sense_range
                },
            };
            Assert.Throws<ServiceContentReader.ContentException>(() => ServiceContentReader.Read(new ServiceRegistry(), root, "test.lua"));
        }

        [Test]
        public void TheNetworkComesFromTheServiceBuildings()
        {
            var registry = new ServiceRegistry();
            registry.Register(new ServiceCategory("civil_protection", "Civil protection"));
            var gaugeType = new ServiceType { Id = "civil_protection.river_gauge", CategoryId = "civil_protection", Warning = Gauge() };
            var clinic = new ServiceType { Id = "health.clinic", CategoryId = "civil_protection" };
            registry.Register(gaugeType);
            registry.Register(clinic);
            var points = new List<ServicePoint>
            {
                new ServicePoint { Id = 7, TypeKey = gaugeType.Key, X = 0, Z = 0, StaffingBp = 10_000, Open = true },
                new ServicePoint { Id = 3, TypeKey = clinic.Key, X = 0, Z = 0, StaffingBp = 10_000, Open = true },
                new ServicePoint { Id = 9, TypeKey = gaugeType.Key, X = 100, Z = 0, StaffingBp = 4000, Open = true },
            };
            WarningNetwork n = WarningNetwork.From(points, registry);
            Assert.That(n.Facilities.Count, Is.EqualTo(2), "only the types with a warning");
            Assert.That(n.Facilities[0].Id, Is.EqualTo(7));
            Assert.That(n.Facilities[1].Working, Is.False, "staffed below half: out of order");
            Assert.That(n.KindsSensed(), Is.EqualTo(new[] { DisasterIds.RiverFlood, DisasterIds.CoastalFlood, DisasterIds.DamBreak }));
        }

        [Test]
        public void ASensorInRangeGivesTheLongerLead()
        {
            WarningNetwork n = Network(new WarningFacility(1, 0, 0, Gauge(), true), new WarningFacility(2, 50_000, 0, Gauge(), false));
            WarningLead near = n.LeadFor(DisasterIds.RiverFlood, 10_000, 0);
            Assert.That(near.SensorId, Is.EqualTo(1));
            Assert.That(near.Seconds, Is.EqualTo(WarningRules.SensedLeadSeconds(DisasterIds.RiverFlood)));

            WarningLead far = n.LeadFor(DisasterIds.RiverFlood, 50_000, 0);
            Assert.That(far.Sensed, Is.False, "out of range, and the one there is out of order");
            Assert.That(far.Seconds, Is.EqualTo(WarningRules.NoticeLeadSeconds(DisasterIds.RiverFlood)));

            Assert.That(n.LeadFor(DisasterIds.Earthquake, 0, 0).Any, Is.False, "no notice of a quake without a seismic station");
            Assert.That(n.LeadFor(DisasterIds.Epidemic, 0, 0).Any, Is.False);
        }

        [Test]
        public void AWarningGoesOutItsLeadBeforeAndSoundsTheSirens()
        {
            WarningNetwork n = Network(new WarningFacility(1, 0, 0, Gauge(), true), new WarningFacility(2, 500, 0, Siren(), true),
                new WarningFacility(3, 20_000, 0, Siren(), true));
            var c = new WarningCentre();
            DisasterWarning w = c.Announce(DisasterIds.RiverFlood, 42, WarningClock.Calendar, 0, 0, 3000, Start + 12 * Hour, Start, n);
            Assert.That(w, Is.Not.Null);
            Assert.That(w.Planned, Is.True);
            Assert.That(w.SensorId, Is.EqualTo(1));
            Assert.That(w.IssueMs, Is.EqualTo(Start + 6 * Hour), "six hours of river gauges' lead");
            Assert.That(w.Stage, Is.EqualTo(WarningStage.Pending));
            Assert.That(c.ReachAt(500, 0).Any, Is.False, "not out yet");

            c.Step(Start + 6 * Hour - 1, 0, n);
            Assert.That(c.TakeEvents(), Is.Empty);
            c.Step(Start + 6 * Hour, 0, n);
            List<WarningEvent> events = c.TakeEvents();
            Assert.That(events.Count, Is.EqualTo(1));
            Assert.That(events[0].Kind, Is.EqualTo(WarningEventKind.Issued));
            Assert.That(w.Stage, Is.EqualTo(WarningStage.Issued));
            Assert.That(w.Sirens.Count, Is.EqualTo(1), "only the siren heard over the area");
            Assert.That(w.Sirens[0].Id, Is.EqualTo(2));
            Assert.That(w.LeadSeconds, Is.EqualTo(6 * 3600));

            WarningReach underSiren = c.ReachAt(800, 0);
            Assert.That(underSiren.Siren, Is.True);
            Assert.That(underSiren.ShareBp, Is.EqualTo(WarningRules.SirenBp));
            Assert.That(underSiren.LeadMs, Is.EqualTo(6 * Hour));
            WarningReach beyond = c.ReachAt(-2500, 0);
            Assert.That(beyond.Siren, Is.False);
            Assert.That(beyond.ShareBp, Is.EqualTo(WarningRules.BroadcastBp), "radio, television and phones");
            Assert.That(c.ReachAt(10_000, 0).WarningId, Is.EqualTo(0), "outside the area");

            c.Step(Start + 12 * Hour, 0, n);
            Assert.That(c.TakeEvents()[0].Kind, Is.EqualTo(WarningEventKind.Struck));
            c.Step(Start + 48 * Hour, 0, n);
            Assert.That(w.Stage, Is.EqualTo(WarningStage.Struck), "a disaster's warning stays out until the disaster ends it");

            Assert.That(c.End(DisasterIds.RiverFlood, 42, Start + 50 * Hour), Is.True);
            Assert.That(c.TakeEvents()[0].Kind, Is.EqualTo(WarningEventKind.AllClear));
            Assert.That(c.Active, Is.Empty);
            Assert.That(c.Recent.Count, Is.EqualTo(1));
            Assert.That(c.ReachAt(800, 0).Any, Is.False);
            Assert.That(c.IssuedCount, Is.EqualTo(1));
        }

        [Test]
        public void ACentreRaisesTheAlertsReach()
        {
            WarningNetwork n = Network(new WarningFacility(4, 90_000, 0, Centre(), true));
            var c = new WarningCentre();
            DisasterWarning w = c.Announce(DisasterIds.Storm, 1, WarningClock.Calendar, 0, 0, 5000, Start + 24 * Hour, Start, n);
            c.Step(Start + 18 * Hour, 0, n);
            Assert.That(w.SensorId, Is.EqualTo(0), "no radar: the weather service's notice");
            Assert.That(w.IssueMs, Is.EqualTo(Start + 18 * Hour));
            Assert.That(w.BroadcastBp, Is.EqualTo(WarningRules.CentreBroadcastBp));
            Assert.That(c.ReachAt(0, 0).ShareBp, Is.EqualTo(WarningRules.CentreBroadcastBp));
        }

        [Test]
        public void ALateAnnouncementGoesOutAtOnceWithWhatIsLeft()
        {
            WarningNetwork n = Network(new WarningFacility(1, 0, 0, Gauge(), true));
            var c = new WarningCentre();
            DisasterWarning w = c.Announce(DisasterIds.RiverFlood, 5, WarningClock.Calendar, 0, 0, 1000, Start + Hour, Start, n);
            Assert.That(w.Stage, Is.EqualTo(WarningStage.Issued), "foreseen only an hour ahead: out at once");
            Assert.That(w.LeadSeconds, Is.EqualTo(3600));
            Assert.That(c.TakeEvents()[0].Kind, Is.EqualTo(WarningEventKind.Issued));
        }

        [Test]
        public void AQuakeIsWarnedOnlyByEarlyDetection()
        {
            var c = new WarningCentre();
            DisasterWarning blind = c.Announce(DisasterIds.Earthquake, 1, WarningClock.Calendar, 0, 0, 5000, Start, Start, WarningNetwork.None);
            Assert.That(blind.Planned, Is.False);
            c.Step(Start, 0, WarningNetwork.None);
            List<WarningEvent> events = c.TakeEvents();
            Assert.That(events.Count, Is.EqualTo(1));
            Assert.That(events[0].Kind, Is.EqualTo(WarningEventKind.Unwarned));
            Assert.That(c.UnwarnedCount, Is.EqualTo(1));
            Assert.That(c.ReachAt(0, 0).ShareBp, Is.EqualTo(0), "in the area, but nobody warned");

            WarningNetwork n = Network(new WarningFacility(1, 40_000, 0, Seismic(), true), new WarningFacility(2, 0, 0, Siren(), true));
            DisasterWarning early = c.Announce(DisasterIds.Earthquake, 2, WarningClock.Calendar, 0, 0, 5000, Start + Hour, Start + Hour, n);
            Assert.That(early.Stage, Is.EqualTo(WarningStage.Issued));
            Assert.That(early.EarlyMs, Is.EqualTo(10_000));
            Assert.That(early.LeadSeconds, Is.EqualTo(10));
            Assert.That(c.ReachAt(100, 0).LeadMs, Is.EqualTo(10_000));
        }

        [Test]
        public void ATravellingHazardReachesItsPathLater()
        {
            var c = new WarningCentre();
            var path = new List<WarningPoint>
            {
                new WarningPoint { X = 2000, Z = 0, RadiusM = 300, AfterMs = 10 * DisasterTime.Minute },
                new WarningPoint { X = 4000, Z = 0, RadiusM = 300, AfterMs = 25 * DisasterTime.Minute },
            };
            DisasterWarning w = c.Announce(DisasterIds.DamBreak, 3, WarningClock.Calendar, 0, 0, 300, Start, Start, WarningNetwork.None, path, issueNow: true);
            Assert.That(w.Stage, Is.EqualTo(WarningStage.Issued), "the dam's own plan raised the alarm");
            Assert.That(w.SensorId, Is.EqualTo(-1));
            Assert.That(c.ReachAt(4000, 100).LeadMs, Is.EqualTo(25 * DisasterTime.Minute));
            Assert.That(c.ReachAt(2000, 0).ArrivalMs, Is.EqualTo(Start + 10 * DisasterTime.Minute));
            Assert.That(w.LastArrivalMs, Is.EqualTo(Start + 25 * DisasterTime.Minute));
        }

        [Test]
        public void IssueNowPutsAPendingWarningOut()
        {
            var c = new WarningCentre();
            DisasterWarning w = c.Announce(DisasterIds.DamBreak, 8, WarningClock.Calendar, 0, 0, 300, Start + Hour, Start, WarningNetwork.None);
            Assert.That(w.Planned, Is.False, "no gauge: no warning of its own");
            Assert.That(c.IssueNow(DisasterIds.DamBreak, 8, Start + 30 * DisasterTime.Minute, WarningNetwork.None), Is.True);
            Assert.That(w.WasIssued, Is.True);
            Assert.That(w.LeadSeconds, Is.EqualTo(1800));
            Assert.That(c.IssueNow(DisasterIds.DamBreak, 8, Start + 40 * DisasterTime.Minute, WarningNetwork.None), Is.False, "already out");
        }

        [Test]
        public void AnnouncedAgainWhilePendingItIsWorkedOutAgain()
        {
            WarningNetwork n = Network(new WarningFacility(1, 0, 0, Gauge(), true));
            var c = new WarningCentre();
            DisasterWarning w = c.Announce(DisasterIds.RiverFlood, 9, WarningClock.Calendar, 0, 0, 1000, Start + 24 * Hour, Start, n);
            Assert.That(w.IssueMs, Is.EqualTo(Start + 18 * Hour));
            DisasterWarning again = c.Announce(DisasterIds.RiverFlood, 9, WarningClock.Movement, 50_000, 0, 1000, 10 * Hour, 0, n);
            Assert.That(again, Is.SameAs(w), "one warning per disaster");
            Assert.That(w.Clock, Is.EqualTo(WarningClock.Movement));
            Assert.That(w.SensorId, Is.EqualTo(0), "moved out of the gauge's range");
            Assert.That(w.IssueMs, Is.EqualTo(10 * Hour - WarningRules.NoticeLeadSeconds(DisasterIds.RiverFlood) * 1000L));
            Assert.That(c.Active.Count, Is.EqualTo(1));
        }

        [Test]
        public void SlowHazardsAreNotWarned()
        {
            var c = new WarningCentre();
            Assert.That(c.Announce(DisasterIds.Epidemic, 1, WarningClock.Calendar, 0, 0, 1000, Start + Hour, Start, WarningNetwork.None), Is.Null);
            Assert.That(c.Active, Is.Empty);
        }

        [Test]
        public void AWarningWithNoDisasterClearsItself()
        {
            var c = new WarningCentre();
            DisasterWarning w = c.Announce(DisasterIds.Tornado, 0, WarningClock.Movement, 0, 0, 500, 600_000, 0, WarningNetwork.None);
            Assert.That(w.IssueMs, Is.EqualTo(600_000 - 60_000), "the weather service's minute");
            c.Step(Start, 540_000, WarningNetwork.None);
            Assert.That(w.Stage, Is.EqualTo(WarningStage.Issued), "on its own clock");
            c.Step(Start, 600_000, WarningNetwork.None);
            c.Step(Start, 600_000 + WarningRules.HoldSeconds * 1000L, WarningNetwork.None);
            Assert.That(w.Stage, Is.EqualTo(WarningStage.Over));
        }

        [Test]
        public void WarningsSaveAndLoad()
        {
            WarningNetwork n = Network(new WarningFacility(1, 0, 0, Gauge(), true), new WarningFacility(2, 500, 0, Siren(), true));
            var c = new WarningCentre();
            c.Announce(DisasterIds.RiverFlood, 42, WarningClock.Calendar, 0, 0, 3000, Start + 12 * Hour, Start, n);
            var path = new List<WarningPoint> { new WarningPoint { X = 2000, Z = 0, RadiusM = 300, AfterMs = 600_000 } };
            c.Announce(DisasterIds.DamBreak, 3, WarningClock.Calendar, 0, 0, 300, Start, Start, n, path, issueNow: true);
            c.Announce(DisasterIds.Earthquake, 4, WarningClock.Calendar, 0, 0, 300, Start, Start, n);
            c.Step(Start + 7 * Hour, 0, n);
            c.End(DisasterIds.Earthquake, 4, Start + 7 * Hour);

            byte[] bytes = Save(c);
            var loaded = new WarningCentre();
            using (var r = new BinaryReader(new MemoryStream(bytes))) loaded.Read(r);
            Assert.That(Save(loaded), Is.EqualTo(bytes), "the same bytes again");
            Assert.That(loaded.Active.Count, Is.EqualTo(2));
            Assert.That(loaded.Recent.Count, Is.EqualTo(1));
            Assert.That(loaded.NextId, Is.EqualTo(c.NextId));
            Assert.That(loaded.UnwarnedCount, Is.EqualTo(c.UnwarnedCount));
            WarningReach a = c.ReachAt(2000, 0), b = loaded.ReachAt(2000, 0);
            Assert.That(b.WarningId, Is.EqualTo(a.WarningId));
            Assert.That(b.ShareBp, Is.EqualTo(a.ShareBp));
            Assert.That(b.LeadMs, Is.EqualTo(a.LeadMs));
            Assert.That(loaded.ReachAt(800, 0).Siren, Is.True);
        }

        static byte[] Save(WarningCentre c)
        {
            using var stream = new MemoryStream();
            using (var w = new BinaryWriter(stream)) c.Write(w);
            return stream.ToArray();
        }

        [Test]
        public void AWarnedAreaCountsDownUntilTheHazardGetsThere()
        {
            var marks = new List<WarningCountdown>();
            var centre = new WarningCentre();
            // A storm in 10 hours, warned 6 hours ahead (the national notice).
            DisasterWarning w = centre.Announce(DisasterIds.Storm, 1, WarningClock.Calendar, 100, 200, 3_000, Start + 10 * Hour, Start, WarningNetwork.None);
            WarningCountdowns.Collect(centre.Active, Start, 0, marks);
            Assert.That(marks, Is.Empty, "not yet warned");

            centre.Step(Start + 5 * Hour, 0, WarningNetwork.None);
            Assert.That(w.WasIssued, Is.True);
            WarningCountdowns.Collect(centre.Active, Start + 5 * Hour, 0, marks);
            Assert.That(marks.Count, Is.EqualTo(1));
            Assert.That(marks[0].X, Is.EqualTo(100));
            Assert.That(marks[0].Z, Is.EqualTo(200));
            Assert.That(marks[0].RadiusM, Is.EqualTo(3_000));
            Assert.That(marks[0].LeftMs, Is.EqualTo(5 * Hour));
            Assert.That(marks[0].Labelled, Is.True);
            Assert.That(WarningCountdowns.Text(marks[0]), Does.EndWith("5 hours left"));

            centre.Step(Start + 10 * Hour, 0, WarningNetwork.None);
            WarningCountdowns.Collect(centre.Active, Start + 10 * Hour, 0, marks);
            Assert.That(marks, Is.Empty, "it has struck");
        }

        [Test]
        public void ATravellingHazardShowsThePlacesStillToBeReachedWithOneLabelOnTheNext()
        {
            var marks = new List<WarningCountdown>();
            var centre = new WarningCentre();
            var path = new List<WarningPoint>
            {
                new WarningPoint { X = 1_000, Z = 0, RadiusM = 20, AfterMs = Hour },
                new WarningPoint { X = 2_000, Z = 0, RadiusM = 300, AfterMs = 2 * Hour },
            };
            centre.Announce(DisasterIds.DamBreak, 1, WarningClock.Calendar, 0, 0, 500, Start, Start, WarningNetwork.None, path, issueNow: true);
            centre.Step(Start, 0, WarningNetwork.None);
            WarningCountdowns.Collect(centre.Active, Start + Hour / 2, 0, marks);
            Assert.That(marks.Count, Is.EqualTo(2), "the wall's own area is reached already");
            Assert.That(marks[0].RadiusM, Is.EqualTo(WarningCountdowns.MinRadiusM));
            Assert.That(marks[0].LeftMs, Is.EqualTo(Hour / 2));
            Assert.That(marks[0].Labelled, Is.True);
            Assert.That(marks[1].Labelled, Is.False);

            // A warning on the movement clock counts on that clock.
            var movement = new WarningCentre();
            movement.Announce(DisasterIds.Tornado, 2, WarningClock.Movement, 0, 0, 400, 100_000, 90_000, WarningNetwork.None, issueNow: true);
            WarningCountdowns.Collect(movement.Active, Start, 70_000, marks);
            Assert.That(marks.Count, Is.EqualTo(1));
            Assert.That(marks[0].LeftMs, Is.EqualTo(30_000));
        }

        [Test]
        public void TheReadoutSaysWhatAFacilityDoes()
        {
            Assert.That(WarningReadout.Duration(10), Is.EqualTo("10 seconds"));
            Assert.That(WarningReadout.Duration(1200), Is.EqualTo("20 minutes"));
            Assert.That(WarningReadout.Duration(6 * 3600), Is.EqualTo("6 hours"));
            Assert.That(WarningReadout.Duration(3 * 86400), Is.EqualTo("3 days"));

            List<string> gauge = WarningReadout.FacilityLines(Gauge());
            Assert.That(gauge.Count, Is.EqualTo(3), "river floods, coastal floods, dam breaks");
            Assert.That(gauge[0], Does.Contain("6 hours"));
            Assert.That(WarningReadout.FacilityLines(Centre()).Count, Is.EqualTo(2), "sirens and alerts");

            var w = new DisasterWarning { Kind = DisasterIds.Meteor };
            Assert.That(WarningReadout.UnwarnedBody(w), Does.Contain("nothing can foresee it"));
        }
    }
}
