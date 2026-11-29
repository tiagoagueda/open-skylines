using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using OpenSkylines.Core.Disasters;
using OpenSkylines.Core.People;
using OpenSkylines.Core.Services;

namespace OpenSkylines.Tests
{
    /// <summary>Shelters and evacuation, pure part (issue #358, docs/design/SERVICES.md "Emergency shelters and evacuation").</summary>
    public class EvacuationTests
    {
        const long Minute = 60_000L;
        const long Hour = 60 * Minute;
        const long Now = 1_000L * 24 * Hour;
        const uint Seed = 42;

        static EvacuationHome Home(uint id, float x, float z, int people = 3, bool car = true) =>
            new EvacuationHome { HouseholdId = id, X = x, Z = z, People = people, Car = car };

        static ShelterPlace Shelter(int id, float x, float z, int places) => new ShelterPlace { Id = id, X = x, Z = z, Places = places };

        static EvacuationZone Zone(float x, float z, float r, long untilMs = 0)
        {
            var zone = new EvacuationZone { Reason = "River flood", UntilMs = untilMs };
            zone.Circles.Add(new EvacuationCircle(x, z, r));
            return zone;
        }

        /// <summary>Households that always leave (no draw falls above compliance) for a zone with this id.</summary>
        static List<EvacuationHome> Leavers(int zoneId, int count, float x, float z, int people = 3)
        {
            var list = new List<EvacuationHome>();
            for (uint id = 1; list.Count < count && id < 100_000; id++)
            {
                if (EvacuationLedger.Draw(Seed, zoneId, id, 0) % 10_000UL < EvacuationLedger.ComplianceBp) list.Add(Home(id, x, z, people));
            }

            return list;
        }

        static DisasterWarning Warning(int id, float x, float z, string kind = HazardKinds.Volcano, WarningStage stage = WarningStage.Issued) =>
            new DisasterWarning { Id = id, Kind = kind, X = x, Z = z, RadiusM = 800, Stage = stage, WasIssued = stage != WarningStage.Pending };

        [Test]
        public void ANoticeIsAboutTheWarningThatStartsWhereItPoints()
        {
            var ledger = new EvacuationLedger();
            var warnings = new List<DisasterWarning>
            {
                Warning(1, 0, 0, HazardKinds.Storm),                         // people shelter where they are
                Warning(2, 10, 0, stage: WarningStage.Over),
                Warning(3, 20, 0),
                Warning(4, 5000, 0, stage: WarningStage.Pending),            // not out yet: the player may be ahead of it
            };

            NoticeEvacuation action = EvacuationNotices.For(warnings, ledger, 0, 0);
            Assert.That(action.Kind, Is.EqualTo(NoticeEvacuationKind.Evacuate));
            Assert.That(action.Warning.Id, Is.EqualTo(3));
            Assert.That(EvacuationNotices.For(warnings, ledger, 5000, 10).Warning.Id, Is.EqualTo(4));
            Assert.That(EvacuationNotices.For(warnings, ledger, 2000, 0).Kind, Is.EqualTo(NoticeEvacuationKind.None), "a notice elsewhere");
            Assert.That(EvacuationNotices.For(warnings, ledger, float.NaN, float.NaN).Kind, Is.EqualTo(NoticeEvacuationKind.None));

            int zone = ledger.Order(EvacuationNotices.PlayerZone(warnings[2]), Now);
            action = EvacuationNotices.For(warnings, ledger, 0, 0);
            Assert.That(action.Kind, Is.EqualTo(NoticeEvacuationKind.Lift));
            Assert.That(action.Zone.Id, Is.EqualTo(zone));

            // An order with no warning any more is still lifted from its own notice.
            Assert.That(EvacuationNotices.For(null, ledger, 20, 0).Zone.Id, Is.EqualTo(zone));
            ledger.Lift(zone, Now);
            Assert.That(EvacuationNotices.For(warnings, ledger, 0, 0).Kind, Is.EqualTo(NoticeEvacuationKind.Evacuate));
        }

        [Test]
        public void ThePlayersOrderOfAWarningsZoneIsItsWholeAreaAndIsNotRepeatedByTheWarning()
        {
            DisasterWarning w = Warning(7, 0, 0, HazardKinds.DamBreak, WarningStage.Pending);
            w.Path.Add(new WarningPoint { X = 2000, Z = 0, RadiusM = 300 });
            EvacuationZone zone = EvacuationNotices.PlayerZone(w);
            Assert.That(zone.Circles.Count, Is.EqualTo(2));
            Assert.That(zone.Source, Is.EqualTo(EvacuationSource.Order));
            Assert.That(zone.ReachAt(0, 0), Is.EqualTo(10_000), "everyone hears the mayor's order");

            var ledger = new EvacuationLedger();
            int id = ledger.Order(zone, Now);
            w.Stage = WarningStage.Issued;
            w.WasIssued = true;
            var active = new List<DisasterWarning> { w };
            EvacuationWarnings.Follow(ledger, active, Now);
            Assert.That(ledger.Zones.Count, Is.EqualTo(1), "no second order for the same zone");

            // Lifted by the player: it stays lifted, and the all clear of the warning lifts nothing of the player's.
            ledger.Lift(id, Now);
            EvacuationWarnings.Follow(ledger, active, Now);
            Assert.That(ledger.Zones.Count, Is.EqualTo(1));
            Assert.That(ledger.Zones[0].InForce, Is.False);
        }

        [Test]
        public void ADrawnZoneSaysWhoItWouldMoveAndWhereThereIsRoom()
        {
            var ledger = new EvacuationLedger();
            ledger.Order(Zone(400, 0, 100), Now);
            var homes = new List<EvacuationHome> { Home(1, 0, 0, 4), Home(2, 100, 0, 6), Home(3, 400, 0, 2), Home(4, 9000, 0, 5) };
            var shelters = new List<ShelterPlace>
            {
                Shelter(1, 50, 0, 100),    // inside the drawn circle
                Shelter(2, 420, 0, 100),   // inside an order in force
                Shelter(3, 3000, 0, 30),
            };

            EvacuationPreview preview = EvacuationPreview.Of(homes, shelters, ledger, new EvacuationCircle(0, 0, 450));
            Assert.That(preview.Households, Is.EqualTo(2));
            Assert.That(preview.People, Is.EqualTo(10));
            Assert.That(preview.AlreadyOrdered, Is.EqualTo(2));
            Assert.That(preview.ExpectedToLeave, Is.EqualTo(8));
            Assert.That(preview.Shelters, Is.EqualTo(1));
            Assert.That(preview.FreePlaces, Is.EqualTo(30));
            Assert.That(preview.SheltersInDanger, Is.EqualTo(2));
        }

        [Test]
        public void HouseholdsInTheZoneGoToTheNearestShelterOutsideIt()
        {
            var ledger = new EvacuationLedger();
            int zone = ledger.Order(Zone(0, 0, 500), Now);
            Assert.That(zone, Is.EqualTo(1));
            List<EvacuationHome> homes = Leavers(zone, 3, 100, 0);
            homes.Add(Home(900_001, 2000, 0)); // outside the zone
            var shelters = new List<ShelterPlace>
            {
                Shelter(10, 200, 0, 100),   // inside the zone: not safe
                Shelter(11, 3000, 0, 100),
                Shelter(12, 1500, 0, 100),  // the nearest safe one
            };

            List<EvacuationTrip> trips = ledger.Step(Now, Seed, homes, shelters, null);
            Assert.That(trips.Count, Is.EqualTo(3));
            foreach (EvacuationTrip t in trips)
            {
                Assert.That(t.Leg, Is.EqualTo(EvacuationLeg.Out));
                Assert.That(t.ShelterId, Is.EqualTo(12));
                Assert.That(t.DepartMs, Is.InRange(Now + EvacuationLedger.MinLeaveMinutes * Minute, Now + EvacuationLedger.MaxLeaveMinutes * Minute));
            }

            Assert.That(ledger.PeopleIn(12), Is.EqualTo(9));
            Assert.That(ledger.PeopleIn(10), Is.EqualTo(0));
            Assert.That(ledger.TryGet(900_001, out _), Is.False, "outside the zone");
            Assert.That(ledger.IsEvacuating(trips[0].HouseholdId), Is.True);
            Assert.That(ledger.IsAway(trips[0].HouseholdId, Now), Is.False, "still packing");
            Assert.That(ledger.IsAway(trips[0].HouseholdId, Now + 2 * Hour), Is.True);
            Assert.That(ledger.Find(zone).Households, Is.EqualTo(3));
            Assert.That(ledger.Find(zone).Sheltered, Is.EqualTo(9));
            Assert.That(ledger.Pending, Is.False);
        }

        [Test]
        public void AFullShelterSendsTheRestToTheNextOrOutOfTown()
        {
            var ledger = new EvacuationLedger();
            int zone = ledger.Order(Zone(0, 0, 500), Now);
            List<EvacuationHome> homes = Leavers(zone, 4, 0, 0, people: 4);
            var shelters = new List<ShelterPlace> { Shelter(1, 1000, 0, 8), Shelter(2, 5000, 0, 4) };
            var exits = new List<EvacuationExit> { new EvacuationExit { Id = 7, X = 9000, Z = 0 } };

            List<EvacuationTrip> trips = ledger.Step(Now, Seed, homes, shelters, exits);
            Assert.That(trips.Count, Is.EqualTo(4));
            Assert.That(trips[0].ShelterId, Is.EqualTo(1));
            Assert.That(trips[1].ShelterId, Is.EqualTo(1));
            Assert.That(trips[2].ShelterId, Is.EqualTo(2));
            Assert.That(trips[3].ShelterId, Is.EqualTo(-1));
            Assert.That(trips[3].ExitId, Is.EqualTo(7), "no room anywhere: out of town by the road out");
            Assert.That(ledger.PeopleIn(1), Is.EqualTo(8));
            Assert.That(ledger.PeopleIn(2), Is.EqualTo(4));
            Assert.That(ledger.Find(zone).Elsewhere, Is.EqualTo(4));
        }

        [Test]
        public void WithNoShelterOrRoadOutTheyGoToFamilyWithNoTrip()
        {
            var ledger = new EvacuationLedger();
            int zone = ledger.Order(Zone(0, 0, 500), Now);
            List<EvacuationHome> homes = Leavers(zone, 2, 0, 0);
            List<EvacuationTrip> trips = ledger.Step(Now, Seed, homes, null, null);
            Assert.That(trips, Is.Empty);
            Assert.That(ledger.IsEvacuating(homes[0].HouseholdId), Is.True);
            Assert.That(ledger.Count().elsewhere, Is.EqualTo(6));
        }

        [Test]
        public void MostLeaveAndSomeStay()
        {
            var ledger = new EvacuationLedger();
            ledger.Order(Zone(0, 0, 5000), Now);
            var homes = new List<EvacuationHome>();
            for (uint id = 1; id <= 2000; id++) homes.Add(Home(id, 0, 0, 1));
            ledger.Step(Now, Seed, homes, null, null);
            (int away, _, _, int stayed) = ledger.Count();
            Assert.That(away + stayed, Is.EqualTo(2000));
            Assert.That(away, Is.InRange(1600, 1800), "about 85 % comply");
            Assert.That(stayed, Is.GreaterThan(0));
        }

        [Test]
        public void OnlyThoseWhoHearTheOrderLeave()
        {
            var ledger = new EvacuationLedger();
            EvacuationZone z = Zone(0, 0, 5000);
            z.ReachBp = 0;                                    // no alerts beyond the sirens
            z.Sirens.Add(new EvacuationCircle(-3000, 0, 1000));  // a siren over the west end
            ledger.Order(z, Now);
            var homes = new List<EvacuationHome>();
            for (uint id = 1; id <= 200; id++) homes.Add(Home(id, id % 2 == 0 ? -3000 : 3000, 0, 1));
            ledger.Step(Now, Seed, homes, null, null);
            foreach (EvacuationHome h in homes)
            {
                ledger.TryGet(h.HouseholdId, out Evacuee e);
                if (h.X > 0) Assert.That(e.Status, Is.EqualTo(EvacueeStatus.Stayed), "never heard it");
            }

            Assert.That(ledger.Count().away, Is.GreaterThan(70), "under the siren most leave");
        }

        [Test]
        public void LiftingSendsThemHomeAndCallsOffWhoHadNotLeft()
        {
            var ledger = new EvacuationLedger();
            int zone = ledger.Order(Zone(0, 0, 500), Now);
            List<EvacuationHome> homes = Leavers(zone, 3, 0, 0);
            var shelters = new List<ShelterPlace> { Shelter(5, 2000, 0, 100) };
            List<EvacuationTrip> outs = ledger.Step(Now, Seed, homes, shelters, null);
            Assert.That(outs.Count, Is.EqualTo(3));

            // Lifted at once: nobody has left yet, so their trips out are called off.
            Assert.That(ledger.Lift(zone, Now + Minute), Is.True);
            Assert.That(ledger.Pending, Is.True);
            List<EvacuationTrip> cancel = ledger.Step(Now + Minute, Seed, homes, shelters, null);
            Assert.That(cancel.Count, Is.EqualTo(3));
            Assert.That(cancel.TrueForAll(t => t.Leg == EvacuationLeg.Cancel), Is.True);
            Assert.That(ledger.EvacueeCount, Is.EqualTo(0));

            // A second order, lifted hours later: they come back from the shelter.
            int again = ledger.Order(Zone(0, 0, 500), Now + 2 * Hour);
            homes = Leavers(again, 3, 0, 0);
            ledger.Step(Now + 2 * Hour, Seed, homes, shelters, null);
            ledger.Lift(again, Now + 10 * Hour);
            List<EvacuationTrip> back = ledger.Step(Now + 10 * Hour, Seed, homes, shelters, null);
            Assert.That(back.Count, Is.EqualTo(3));
            foreach (EvacuationTrip t in back)
            {
                Assert.That(t.Leg, Is.EqualTo(EvacuationLeg.Back));
                Assert.That(t.ShelterId, Is.EqualTo(5));
                Assert.That(t.X, Is.EqualTo(2000f));
                Assert.That(t.DepartMs, Is.InRange(Now + 10 * Hour, Now + 10 * Hour + EvacuationLedger.ReturnWindowMinutes * Minute));
            }

            Assert.That(ledger.PeopleIn(5), Is.EqualTo(0));
            Assert.That(ledger.Totals.Returned, Is.EqualTo(9));
            Assert.That(ledger.Busy, Is.False);
        }

        [Test]
        public void AnOrderForSomeHoursLiftsItself()
        {
            var ledger = new EvacuationLedger();
            int zone = ledger.Order(Zone(0, 0, 500, untilMs: Now + 6 * Hour), Now);
            List<EvacuationHome> homes = Leavers(zone, 1, 0, 0);
            ledger.Step(Now, Seed, homes, null, null);
            Assert.That(ledger.Find(zone).InForce, Is.True);
            ledger.Step(Now + 5 * Hour, Seed, homes, null, null);
            Assert.That(ledger.Find(zone).InForce, Is.True);
            ledger.Step(Now + 6 * Hour, Seed, homes, null, null);
            Assert.That(ledger.Find(zone).InForce, Is.False);
            Assert.That(ledger.EvacueeCount, Is.EqualTo(0));
        }

        [Test]
        public void AHomeStillInAnotherZoneStaysAway()
        {
            var ledger = new EvacuationLedger();
            int first = ledger.Order(Zone(0, 0, 500), Now);
            int second = ledger.Order(Zone(300, 0, 500), Now);
            List<EvacuationHome> homes = Leavers(first, 1, 150, 0);
            ledger.Step(Now, Seed, homes, null, null);
            Assert.That(ledger.TryGet(homes[0].HouseholdId, out Evacuee e) && e.ZoneId == first, Is.True);
            ledger.Lift(first, Now + 3 * Hour);
            List<EvacuationTrip> trips = ledger.Step(Now + 3 * Hour, Seed, homes, null, null);
            Assert.That(trips, Is.Empty);
            Assert.That(ledger.TryGet(homes[0].HouseholdId, out e) && e.ZoneId == second, Is.True);
        }

        [Test]
        public void AClosedShelterAndAHouseholdGoneAreHandled()
        {
            var ledger = new EvacuationLedger();
            int zone = ledger.Order(Zone(0, 0, 500), Now);
            List<EvacuationHome> homes = Leavers(zone, 2, 0, 0);
            var shelters = new List<ShelterPlace> { Shelter(3, 1000, 0, 100) };
            ledger.Step(Now, Seed, homes, shelters, null);
            Assert.That(ledger.PeopleIn(3), Is.EqualTo(6));

            // The shelter closes and one household leaves the city.
            var still = new List<EvacuationHome> { homes[0] };
            ledger.Step(Now + Hour, Seed, still, null, null);
            Assert.That(ledger.PeopleIn(3), Is.EqualTo(0));
            Assert.That(ledger.TryGet(homes[0].HouseholdId, out Evacuee e), Is.True);
            Assert.That(e.ShelterId, Is.EqualTo(-1), "moved on to family");
            Assert.That(ledger.TryGet(homes[1].HouseholdId, out _), Is.False, "gone, forgotten");
        }

        [Test]
        public void ItIsDeterministicAndSurvivesASave()
        {
            List<EvacuationTrip> Run(EvacuationLedger l, long t, List<EvacuationHome> h) =>
                l.Step(t, Seed, h, new List<ShelterPlace> { Shelter(1, 2000, 0, 50) }, new List<EvacuationExit> { new EvacuationExit { Id = 4, X = 8000, Z = 0 } });

            var homes = new List<EvacuationHome>();
            for (uint id = 1; id <= 60; id++) homes.Add(Home(id, id * 5f, 0, 2));
            var a = new EvacuationLedger();
            EvacuationZone za = Zone(0, 0, 1000);
            za.Sirens.Add(new EvacuationCircle(0, 0, 200));
            za.ReachBp = 4000;
            a.Order(za, Now);
            List<EvacuationTrip> first = Run(a, Now, homes);

            var stream = new MemoryStream();
            using (var w = new BinaryWriter(stream, System.Text.Encoding.UTF8, true)) a.Write(w);
            stream.Position = 0;
            var b = new EvacuationLedger();
            using (var r = new BinaryReader(stream)) b.Read(r, EvacuationLedger.SaveVersion);

            Assert.That(b.EvacueeCount, Is.EqualTo(a.EvacueeCount));
            Assert.That(b.Count(), Is.EqualTo(a.Count()));
            Assert.That(b.PeopleIn(1), Is.EqualTo(a.PeopleIn(1)));
            Assert.That(b.Find(1).ReachBp, Is.EqualTo(4000));
            Assert.That(b.Find(1).Sirens.Count, Is.EqualTo(1));
            Assert.That(b.NextZoneId, Is.EqualTo(2));

            // Both go on alike: lifted, the same trips home.
            a.Lift(1, Now + 5 * Hour);
            b.Lift(1, Now + 5 * Hour);
            List<EvacuationTrip> ta = Run(a, Now + 5 * Hour, homes), tb = Run(b, Now + 5 * Hour, homes);
            Assert.That(ta.Count, Is.EqualTo(tb.Count));
            Assert.That(ta.Count, Is.GreaterThan(0));
            for (int i = 0; i < ta.Count; i++)
            {
                Assert.That(tb[i].HouseholdId, Is.EqualTo(ta[i].HouseholdId));
                Assert.That(tb[i].DepartMs, Is.EqualTo(ta[i].DepartMs));
                Assert.That(tb[i].ShelterId, Is.EqualTo(ta[i].ShelterId));
                Assert.That(tb[i].ExitId, Is.EqualTo(ta[i].ExitId));
            }

            // And a fresh ledger with the same input makes the same trips out.
            var c = new EvacuationLedger();
            EvacuationZone zc = Zone(0, 0, 1000);
            zc.Sirens.Add(new EvacuationCircle(0, 0, 200));
            zc.ReachBp = 4000;
            c.Order(zc, Now);
            List<EvacuationTrip> again = Run(c, Now, homes);
            Assert.That(again.Count, Is.EqualTo(first.Count));
            for (int i = 0; i < first.Count; i++) Assert.That(again[i].DepartMs, Is.EqualTo(first[i].DepartMs));
        }

        [Test]
        public void SheltersAreAServiceAndSchoolsOpenAsThem()
        {
            Assert.That(EvacuationLedger.ShelterPlaces(new ServiceType { Demand = ServiceDemand.Evacuees, Capacity = 400 }), Is.EqualTo(400));
            Assert.That(EvacuationLedger.ShelterPlaces(new ServiceType { Demand = ServiceDemand.SecondaryPupils, Capacity = 900, Shelter = 300 }), Is.EqualTo(300));
            Assert.That(EvacuationLedger.ShelterPlaces(new ServiceType { Demand = ServiceDemand.Residents, Capacity = 900 }), Is.EqualTo(0));
            Assert.That(EvacuationLedger.ShelterPlaces(null), Is.EqualTo(0));
            Assert.That(new ServiceSite { Residents = 50 }.DemandFor(ServiceDemand.Evacuees), Is.EqualTo(0), "a shelter serves no homes");

            var r = new ServiceRegistry();
            var root = new Dictionary<string, object>
            {
                ["categories"] = new List<object> { new Dictionary<string, object> { ["id"] = "civil_protection", ["name"] = "Civil protection" } },
                ["services"] = new List<object>
                {
                    new Dictionary<string, object>
                    {
                        ["id"] = "civil_protection.shelter", ["category"] = "civil_protection", ["demand"] = "evacuees", ["capacity"] = 400.0,
                    },
                    new Dictionary<string, object>
                    {
                        ["id"] = "civil_protection.gym", ["category"] = "civil_protection", ["capacity"] = 1000.0, ["shelter"] = 250.0,
                    },
                },
            };
            ServiceContentReader.Read(r, root, "shelters.lua");
            Assert.That(r.Find("civil_protection.shelter").Demand, Is.EqualTo(ServiceDemand.Evacuees));
            Assert.That(EvacuationLedger.ShelterPlaces(r.Find("civil_protection.shelter")), Is.EqualTo(400));
            Assert.That(r.Find("civil_protection.gym").Shelter, Is.EqualTo(250));
        }

        static DisasterWarning Warning(int id, string kind, WarningStage stage = WarningStage.Issued)
        {
            var w = new DisasterWarning { Id = id, Kind = kind, X = 0, Z = 0, RadiusM = 800, WasIssued = true, Stage = stage, BroadcastBp = 4000, Clock = WarningClock.Calendar };
            w.Path.Add(new WarningPoint { X = 3000, Z = 0, RadiusM = 500, AfterMs = 20 * Minute });
            w.Sirens.Add(new WarningSiren { Id = 9, X = 0, Z = 0, Metres = 1500 });
            return w;
        }

        [Test]
        public void AWarningOutOrdersItsAreaAndAllClearLiftsIt()
        {
            var ledger = new EvacuationLedger();
            var warnings = new List<DisasterWarning> { Warning(1, HazardKinds.DamBreak), Warning(2, HazardKinds.Tornado) };
            Assert.That(EvacuationWarnings.Follow(ledger, warnings, Now), Is.EqualTo(1), "people shelter where they are from a tornado");
            EvacuationZone z = ledger.FindFrom(EvacuationSource.Warning, 1);
            Assert.That(z, Is.Not.Null);
            Assert.That(z.Circles.Count, Is.EqualTo(2), "the valley below too");
            Assert.That(z.Contains(3000, 100), Is.True);
            Assert.That(z.ReachAt(0, 0), Is.EqualTo(10_000), "under the siren");
            Assert.That(z.ReachAt(3000, 0), Is.EqualTo(4000), "the alerts beyond");

            Assert.That(EvacuationWarnings.Follow(ledger, warnings, Now + Minute), Is.EqualTo(0), "once");

            // Lifted by hand: not ordered again for the same warning.
            ledger.Lift(z.Id, Now + 2 * Minute);
            Assert.That(EvacuationWarnings.Follow(ledger, warnings, Now + 3 * Minute), Is.EqualTo(0));

            // A second warning, then all clear.
            warnings.Add(Warning(3, HazardKinds.Flood));
            EvacuationWarnings.Follow(ledger, warnings, Now + 4 * Minute);
            Assert.That(ledger.FindFrom(EvacuationSource.Warning, 3).InForce, Is.True);
            warnings.RemoveAt(2);
            Assert.That(EvacuationWarnings.Follow(ledger, warnings, Now + Hour), Is.EqualTo(1));
            Assert.That(ledger.FindFrom(EvacuationSource.Warning, 3).InForce, Is.False);

            // A warning not yet out orders nothing.
            var pending = new List<DisasterWarning> { Warning(4, HazardKinds.Flood, WarningStage.Pending) };
            pending[0].WasIssued = false;
            Assert.That(EvacuationWarnings.Follow(ledger, pending, Now + Hour), Is.EqualTo(0));
            Assert.That(EvacuationWarnings.Evacuates(HazardKinds.Earthquake), Is.False);
            Assert.That(EvacuationWarnings.Evacuates(HazardKinds.Wildfire), Is.True);
            Assert.That(EvacuationWarnings.Evacuates("flood.river"), Is.True, "the flood family");
            Assert.That(EvacuationWarnings.Evacuates("floodplain"), Is.False);
        }

        [Test]
        public void AZoneNeedsACircle()
        {
            var ledger = new EvacuationLedger();
            Assert.That(ledger.Order(new EvacuationZone(), Now), Is.EqualTo(-1));
            Assert.That(ledger.Order(Zone(0, 0, 0), Now), Is.EqualTo(-1));
            Assert.That(ledger.Lift(99, Now), Is.False);
            Assert.That(ledger.Busy, Is.False);
        }
    }
}
