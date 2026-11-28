using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using OpenSkylines.Core;
using OpenSkylines.Core.Services;

namespace OpenSkylines.Tests
{
    /// <summary>Fire, police and health answering disasters, pure part (issue #359, docs/design/SERVICES.md "Disaster response").</summary>
    public class DisasterResponseTests
    {
        const ulong Second = SimConstants.TicksPerSecond;

        static ServiceRegistry Registry()
        {
            var r = new ServiceRegistry();
            r.Register(new ServiceCategory(FireRules.Category, "Fire and rescue"));
            r.Register(new ServiceCategory(PoliceRules.Category, "Police"));
            r.Register(new ServiceCategory(HealthRules.HospitalCategory, "Hospitals"));
            r.Register(new ServiceType
            {
                Id = "fire.station", CategoryId = FireRules.Category, Capacity = 50000, RangeMetres = 3000,
                Vehicles = new ServiceVehicles { Count = 4, Kind = "fire", LengthMetres = 8.5f, SpeedKmh = 60f, ServiceSeconds = 300 },
            });
            r.Register(new ServiceType
            {
                Id = "police.station", CategoryId = PoliceRules.Category, Capacity = 20000, RangeMetres = 2500,
                Vehicles = new ServiceVehicles { Count = 4, Kind = "police", LengthMetres = 4.8f, SpeedKmh = 80f, ServiceSeconds = 90 },
            });
            r.Register(new ServiceType
            {
                Id = "health.hospital", CategoryId = HealthRules.HospitalCategory, Capacity = 20000, RangeMetres = 5000,
                Vehicles = new ServiceVehicles { Count = 4, Kind = "ambulance", LengthMetres = 6.5f, SpeedKmh = 80f, ServiceSeconds = 300 },
            });
            return r;
        }

        /// <summary>A dispatcher with a fire station, a police station and a hospital 500 m from the scene (or no buildings).</summary>
        static ServiceDispatcher Dispatcher(DisasterResponse response, bool withServices = true)
        {
            ServiceRegistry r = Registry();
            var d = new ServiceDispatcher();
            response.HandleOn(d);
            var points = new List<ServicePoint>();
            if (withServices)
            {
                points.Add(new ServicePoint { Id = 1, TypeKey = r.Find("fire.station").Key, X = 500, Z = 0, StaffingBp = 10_000, Open = true });
                points.Add(new ServicePoint { Id = 2, TypeKey = r.Find("police.station").Key, X = 0, Z = 500, StaffingBp = 10_000, Open = true });
                points.Add(new ServicePoint { Id = 3, TypeKey = r.Find("health.hospital").Key, X = -500, Z = 0, StaffingBp = 10_000, Open = true });
            }

            d.SetBuildings(points, r);
            return d;
        }

        static DisasterScene Quake(bool active = true) => new DisasterScene
        {
            Id = 7, Kind = "earthquake", X = 0, Z = 0, RadiusMetres = 400, SeverityBp = 6_000, Casualties = 4, Collapsed = 2, Active = active,
        };

        /// <summary>Runs dispatcher and response tick by tick, as the game does; returns the responses that closed.</summary>
        static List<DisasterResponseOutcome> Run(DisasterResponse response, ServiceDispatcher d, ulong from, ulong to)
        {
            var closed = new List<DisasterResponseOutcome>();
            for (ulong t = from; t <= to; t++)
            {
                d?.Update(t, null);
                response.Step(t, d, closed);
            }

            return closed;
        }

        [Test]
        public void WhatEachServiceHasToDoFollowsTheScene()
        {
            DisasterScene q = Quake();
            Assert.That(DisasterResponseRules.NeedSeconds(ResponseService.Fire, q),
                Is.EqualTo(DisasterResponseRules.FireSceneSeconds * 6 / 10 + 2 * DisasterResponseRules.RescueSecondsPerCollapse));
            Assert.That(DisasterResponseRules.NeedSeconds(ResponseService.Police, q),
                Is.EqualTo((DisasterResponseRules.PoliceSceneSeconds + 4 * DisasterResponseRules.PoliceSecondsPer100Metres) * 6 / 10));
            Assert.That(DisasterResponseRules.NeedSeconds(ResponseService.Health, q), Is.EqualTo(4 * DisasterResponseRules.TriageSecondsPerCasualty));

            var calm = new DisasterScene { Id = 1, SeverityBp = 0 };
            foreach (ResponseService s in DisasterResponseRules.Services)
            {
                Assert.That(DisasterResponseRules.NeedSeconds(s, calm), Is.Zero, "nothing happened, nothing to do");
            }

            Assert.That(DisasterResponseRules.CategoryOf(ResponseService.Fire), Is.EqualTo(FireRules.Category));
            Assert.That(DisasterResponseRules.CategoryOf(ResponseService.Police), Is.EqualTo(PoliceRules.Category));
            Assert.That(DisasterResponseRules.CategoryOf(ResponseService.Health), Is.EqualTo(HealthRules.HospitalCategory));
        }

        [Test]
        public void WhoIsHurtGrowsWithIntensityAndFallsWithAWarning()
        {
            Assert.That(DisasterResponseRules.InjuredPerMillion(0f, false), Is.Zero);
            Assert.That(DisasterResponseRules.InjuredPerMillion(1f, false), Is.EqualTo(DisasterResponseRules.InjuredPerMillionAtFull));
            Assert.That(DisasterResponseRules.InjuredPerMillion(0.5f, false), Is.EqualTo(DisasterResponseRules.InjuredPerMillionAtFull / 4));
            Assert.That(DisasterResponseRules.InjuredPerMillion(1f, true), Is.EqualTo(DisasterResponseRules.InjuredPerMillionAtFull / 2));
            Assert.That(DisasterResponseRules.InjuredPerMillion(2f, false), Is.EqualTo(DisasterResponseRules.InjuredPerMillionAtFull), "clamped");

            int hurt = 0, warnedHurt = 0;
            for (ulong person = 1; person <= 20_000; person++)
            {
                Assert.That(DisasterResponseRules.IsHurt(5, 3, person, 1f, false), Is.EqualTo(DisasterResponseRules.IsHurt(5, 3, person, 1f, false)), "the same draw every time");
                if (DisasterResponseRules.IsHurt(5, 3, person, 1f, false)) hurt++;
                if (DisasterResponseRules.IsHurt(5, 3, person, 1f, true)) warnedHurt++;
                Assert.That(DisasterResponseRules.IsHurt(5, 3, person, 0f, false), Is.False);
            }

            Assert.That(hurt, Is.InRange(650, 950), "about 4 % at full intensity");
            Assert.That(warnedHurt, Is.LessThan(hurt));
            Assert.That(DisasterResponseRules.RescuesFor(2, 9), Is.EqualTo(4));
        }

        [Test]
        public void QualityRewardsAQuickArrivalAndTheCitysOwnCrews()
        {
            Assert.That(DisasterResponseRules.ArrivalScoreBp(60), Is.EqualTo(10_000));
            Assert.That(DisasterResponseRules.ArrivalScoreBp(DisasterResponseRules.TargetArrivalSeconds), Is.EqualTo(10_000));
            Assert.That(DisasterResponseRules.ArrivalScoreBp(DisasterResponseRules.TargetArrivalSeconds * 4), Is.Zero);
            Assert.That(DisasterResponseRules.ArrivalScoreBp(DisasterResponseRules.TargetArrivalSeconds * 5 / 2), Is.EqualTo(5_000));
            Assert.That(DisasterResponseRules.ArrivalScoreBp(-1), Is.EqualTo(DisasterResponseRules.RegionalArrivalScoreBp));

            Assert.That(DisasterResponseRules.QualityBp(60, 1000, 0), Is.EqualTo(10_000));
            Assert.That(DisasterResponseRules.QualityBp(60, 500, 500), Is.EqualTo(8_000));
            Assert.That(DisasterResponseRules.QualityBp(-1, 0, 1000), Is.EqualTo(DisasterResponseRules.RegionalArrivalScoreBp * 6 / 10));
            Assert.That(DisasterResponseRules.QualityBp(-1, 0, 1000), Is.LessThan(DisasterResponseRules.ExpectedQualityBp));
        }

        [Test]
        public void FirePoliceAndAmbulancesAreSentAsEmergenciesAndTheResponseClosesWell()
        {
            var response = new DisasterResponse();
            ServiceDispatcher d = Dispatcher(response);
            SceneResponse scene = response.Report(Quake(), 1);
            Assert.That(response.Count, Is.EqualTo(1));

            Run(response, d, 1, 2 * Second);
            foreach (ResponseService s in DisasterResponseRules.Services)
            {
                Assert.That(scene.Of(s).Jobs.Count, Is.GreaterThan(0), $"{s} units called");
            }

            foreach (ServiceJob job in d.Jobs)
            {
                Assert.That(job.Call.Emergency, Is.True, "blue lights");
                Assert.That(job.Call.Target, Is.EqualTo(7L));
            }

            Assert.That(scene.Of(ResponseService.Fire).Jobs.Count, Is.EqualTo(5), "2 880 crew-seconds: five shifts of ten minutes");
            Assert.That(scene.Of(ResponseService.Police).Jobs.Count, Is.EqualTo(2), "1 260 crew-seconds: two shifts of fifteen minutes");
            Assert.That(scene.Of(ResponseService.Health).Jobs.Count, Is.EqualTo(4), "a crew per person hurt");

            Run(response, d, 2 * Second + 1, 120 * Second);
            foreach (ResponseService s in DisasterResponseRules.Services)
            {
                Assert.That(scene.ArrivalSeconds(s), Is.InRange(1, DisasterResponseRules.TargetArrivalSeconds), $"{s} there within the target, 500 m away");
            }

            response.End(7);
            List<DisasterResponseOutcome> closed = Run(response, d, 120 * Second + 1, 3_600 * Second);
            Assert.That(closed.Count, Is.EqualTo(1));
            DisasterResponseOutcome o = closed[0];
            Assert.That(o.Id, Is.EqualTo(7L));
            Assert.That(o.Kind, Is.EqualTo("earthquake"));
            Assert.That(o.Regional, Is.False);
            Assert.That(o.QualityBp, Is.EqualTo(10_000), "all there in time, all done by the city's crews");
            Assert.That(o.Sent, Is.GreaterThanOrEqualTo(9));
            Assert.That(response.Count, Is.Zero);
            Assert.That(response.Stats.Closed, Is.EqualTo(1));
            Assert.That(response.Stats.MeanQualityBp, Is.EqualTo(10_000));

            // Still in its aftermath for days: answered once, not again.
            Assert.That(response.IsClosed(7), Is.True);
            Assert.That(response.Report(Quake(active: false), 3_600 * Second), Is.Null);
            response.Sync(new[] { Quake(active: false) }, 3_600 * Second);
            Assert.That(response.Count, Is.Zero);
            Assert.That(response.IsClosed(7), Is.True, "kept while listed");
            response.Sync(new DisasterScene[0], 3_601 * Second);
            Assert.That(response.IsClosed(7), Is.False, "over for good: forgotten");
        }

        [Test]
        public void WithNoServicesTheNeighbouringTownsHelpLateAndTheResponseIsPoor()
        {
            var response = new DisasterResponse();
            ServiceDispatcher d = Dispatcher(response, withServices: false);
            response.Report(Quake(active: false), 1);
            List<DisasterResponseOutcome> closed = Run(response, d, 1, (ulong)(DisasterResponseRules.RegionalResponseSeconds + 3_000) * Second);
            Assert.That(closed.Count, Is.EqualTo(1));
            Assert.That(closed[0].Regional, Is.True);
            Assert.That(closed[0].Sent, Is.Zero, "nothing of the city's to send");
            Assert.That(closed[0].FireArrivalSeconds, Is.EqualTo(-1));
            Assert.That(closed[0].Seconds, Is.GreaterThan(DisasterResponseRules.RegionalResponseSeconds));
            Assert.That(closed[0].QualityBp, Is.LessThan(DisasterResponseRules.ExpectedQualityBp));
            Assert.That(response.Stats.Regional, Is.EqualTo(3), "for each service");
            Assert.That(d.Stats.Calls, Is.Zero, "no calls the dispatcher could only fail");
        }

        [Test]
        public void ThePoliceHoldTheCordonWhileTheHazardLasts()
        {
            var response = new DisasterResponse();
            ServiceDispatcher d = Dispatcher(response);
            var flood = new DisasterScene { Id = 3, Kind = "flood", X = 0, Z = 0, RadiusMetres = 100, SeverityBp = 10_000, Active = true };
            SceneResponse scene = response.Report(flood, 1);
            int need = DisasterResponseRules.NeedSeconds(ResponseService.Police, flood);
            Run(response, d, 1, (ulong)(need + 3 * DisasterResponseRules.PoliceUnitSeconds) * Second);
            ServiceResponse police = scene.Of(ResponseService.Police);
            Assert.That(police.CityDone, Is.GreaterThan(need), "relieved shift after shift beyond the work the scene first needed");
            Assert.That(police.Jobs.Count, Is.GreaterThan(0), "still on the cordon");
            Assert.That(response.Count, Is.EqualTo(1), "open while the water stands");

            response.Sync(new DisasterScene[0], 0);
            Assert.That(scene.Ended, Is.True, "gone from the disasters: over");
            List<DisasterResponseOutcome> closed = Run(response, d, (ulong)(need + 3 * DisasterResponseRules.PoliceUnitSeconds) * Second + 1, (ulong)(need + 6 * DisasterResponseRules.PoliceUnitSeconds) * Second);
            Assert.That(closed.Count, Is.EqualTo(1), "the last shift done, the cordon lifted");
        }

        [Test]
        public void AGrowingDisasterNeedsMoreAndRemovingItCallsTheUnitsOff()
        {
            var response = new DisasterResponse();
            ServiceDispatcher d = Dispatcher(response);
            DisasterScene q = Quake();
            response.Report(q, 1);
            int before = response.Scene(7).Of(ResponseService.Health).NeedSeconds;
            q.Casualties = 10;
            response.Report(q, 2);
            Assert.That(response.Scene(7).Of(ResponseService.Health).NeedSeconds, Is.GreaterThan(before));
            q.Casualties = 1;
            response.Report(q, 3);
            Assert.That(response.Scene(7).Of(ResponseService.Health).NeedSeconds, Is.EqualTo(10 * DisasterResponseRules.TriageSecondsPerCasualty), "needs never fall");

            Run(response, d, 1, 30 * Second);
            Assert.That(d.Jobs, Is.Not.Empty);
            Assert.That(response.Remove(7, d, 30 * Second), Is.True);
            Assert.That(response.Count, Is.Zero);
            foreach (ServiceJob job in d.Jobs)
            {
                Assert.That(job.Status, Is.EqualTo(ServiceJobStatus.Cancelled).Or.EqualTo(ServiceJobStatus.Done));
            }
        }

        [Test]
        public void ASavedResponseGoesOnAsTheRunningOne()
        {
            var a = new DisasterResponse();
            ServiceDispatcher da = Dispatcher(a);
            a.Report(Quake(), 1);
            Run(a, da, 1, 200 * Second);
            a.End(7);
            Assert.That(a.MarkHurt(7, 42), Is.True);
            Assert.That(a.MarkHurt(7, 42), Is.False, "hurt once");
            Assert.That(a.MarkHurt(99, 42), Is.False, "no such scene");
            a.Scene(7).CasualtiesCheckedMs = 1234;

            byte[] saved, dispatch;
            using (var ms = new MemoryStream())
            using (var w = new BinaryWriter(ms))
            {
                a.Write(w);
                saved = ms.ToArray();
            }

            using (var ms = new MemoryStream())
            using (var w = new BinaryWriter(ms))
            {
                da.Write(w);
                dispatch = ms.ToArray();
            }

            var b = new DisasterResponse();
            ServiceDispatcher db = Dispatcher(b);
            using (var r = new BinaryReader(new MemoryStream(dispatch))) db.Read(r);
            using (var r = new BinaryReader(new MemoryStream(saved))) b.Read(r, DisasterResponse.SaveVersion);
            b.Reconcile(db);

            using (var ms = new MemoryStream())
            using (var w = new BinaryWriter(ms))
            {
                b.Write(w);
                Assert.That(ms.ToArray(), Is.EqualTo(saved), "read back as written");
            }

            Assert.That(b.Scene(7).Hurt, Is.EqualTo(1));
            Assert.That(b.Scene(7).CasualtiesCheckedMs, Is.EqualTo(1234L));

            List<DisasterResponseOutcome> ca = Run(a, da, 200 * Second + 1, 3_600 * Second);
            List<DisasterResponseOutcome> cb = Run(b, db, 200 * Second + 1, 3_600 * Second);
            Assert.That(cb.Count, Is.EqualTo(ca.Count));
            Assert.That(ca.Count, Is.EqualTo(1));
            Assert.That(cb[0].QualityBp, Is.EqualTo(ca[0].QualityBp));
            Assert.That(cb[0].Seconds, Is.EqualTo(ca[0].Seconds));
            Assert.That(cb[0].Sent, Is.EqualTo(ca[0].Sent));

            Assert.Throws<InvalidDataException>(() => new DisasterResponse().Read(new BinaryReader(new MemoryStream(saved)), DisasterResponse.SaveVersion + 1));
        }

        [Test]
        public void JobsTheLoadedDispatcherLacksAreCalledAgain()
        {
            var a = new DisasterResponse();
            ServiceDispatcher da = Dispatcher(a);
            a.Report(Quake(), 1);
            Run(a, da, 1, 2 * Second);
            Assert.That(a.Scene(7).Of(ResponseService.Fire).Jobs.Count, Is.GreaterThan(0));

            ServiceDispatcher fresh = Dispatcher(a);
            a.Reconcile(fresh);
            foreach (ResponseService s in DisasterResponseRules.Services)
            {
                Assert.That(a.Scene(7).Of(s).Jobs.Count, Is.Zero);
            }

            Run(a, fresh, 2 * Second + 1, 4 * Second);
            Assert.That(a.Scene(7).Of(ResponseService.Fire).Jobs.Count, Is.GreaterThan(0), "called again on the dispatcher that runs");
        }
    }
}
