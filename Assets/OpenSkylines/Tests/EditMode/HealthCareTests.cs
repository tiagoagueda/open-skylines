using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using OpenSkylines.Core;
using OpenSkylines.Core.Services;

namespace OpenSkylines.Tests
{
    /// <summary>The health service's rules and state (issue #289, Core/Services/HealthCare.cs).</summary>
    public class HealthCareTests
    {
        static ServiceRegistry Registry()
        {
            var r = new ServiceRegistry();
            r.Register(new ServiceCategory(HealthRules.HospitalCategory, "Hospitals"));
            r.Register(new ServiceType
            {
                Id = "health.hospital", CategoryId = HealthRules.HospitalCategory, Capacity = 100_000, Beds = 10, RangeMetres = 10_000,
                Effects = { new ServiceEffect(ServiceEffects.Healthcare, 30) },
                Vehicles = new ServiceVehicles { Count = 1, Kind = "ambulance", SpeedKmh = 72, ServiceSeconds = 60 },
            });
            return r;
        }

        static HealthCare WithHospital(int beds, int background = 0)
        {
            var care = new HealthCare { Today = 100 };
            care.SetHospitals(new[] { new HospitalBeds { Id = 1, Beds = beds, Background = background } });
            return care;
        }

        [Test]
        public void EmergenciesRiseWithAgePoorHealthAndHeat()
        {
            Assert.That(HealthRules.EmergencyPpm(85, 100, 100), Is.GreaterThan(HealthRules.EmergencyPpm(30, 100, 100)));
            Assert.That(HealthRules.EmergencyPpm(50, 300, 100), Is.GreaterThan(HealthRules.EmergencyPpm(50, 100, 100)));
            Assert.That(HealthRules.EmergencyPpm(80, 100, 140), Is.GreaterThan(HealthRules.EmergencyPpm(80, 100, 100)), "a heat wave brings calls among the old");
            Assert.That(HealthRules.EmergencyPpm(30, 100, 140), Is.EqualTo(HealthRules.EmergencyPpm(30, 100, 100)), "and not among the young");

            // About 0.13 calls a person a year in a typical population.
            double year = HealthRules.EmergencyPpm(40, 100, 100) * 365 / 1e6;
            Assert.That(year, Is.InRange(0.05, 0.2));
        }

        [Test]
        public void CausesFollowTheirRates()
        {
            int accidents = 0, heat = 0, total = 2000;
            for (uint d = 0; d < total; d++)
            {
                EmergencyCause c = HealthRules.CauseOf(80, 100, 150, d * 2654435761u);
                if (c == EmergencyCause.Accident) accidents++;
                if (c == EmergencyCause.HeatCold) heat++;
            }

            Assert.That(accidents, Is.GreaterThan(0));
            Assert.That(heat, Is.GreaterThan(accidents), "in a heat wave the old are taken ill more than hurt");
            Assert.That(HealthRules.CauseOf(30, 100, 150, 12345u), Is.Not.EqualTo(EmergencyCause.HeatCold));
        }

        [Test]
        public void LateCareAndCrowdedHospitalsHarmAndKill()
        {
            Assert.That(HealthRules.ResponseQuality(300), Is.EqualTo(100));
            Assert.That(HealthRules.ResponseQuality(3600), Is.EqualTo(30));
            Assert.That(HealthRules.CareQuality(300, HospitalCare.Corridor), Is.LessThan(HealthRules.CareQuality(300, HospitalCare.Bed)));
            Assert.That(HealthRules.LastingHarm(true, 100), Is.EqualTo(0));
            Assert.That(HealthRules.LastingHarm(true, 30), Is.GreaterThan(HealthRules.LastingHarm(false, 30)));
            Assert.That(HealthRules.ExcessDeathBp(true, 100), Is.EqualTo(0), "good care: no deaths beyond the life table");
            Assert.That(HealthRules.ExcessDeathBp(true, 30), Is.GreaterThan(1000));
            Assert.That(HealthRules.ExcessDeathBp(false, 30), Is.EqualTo(0));
        }

        [Test]
        public void CrowdingTakesHospitalPointsAway()
        {
            Assert.That(HealthRules.CrowdingPenalty(30, 9_000), Is.EqualTo(0));
            Assert.That(HealthRules.CrowdingPenalty(30, 15_000), Is.EqualTo(15));
            Assert.That(HealthRules.CrowdingPenalty(30, 40_000), Is.EqualTo(30));
            Assert.That(HealthRules.BackgroundInpatients(100_000), Is.EqualTo(HealthRules.BackgroundInpatientsPer100k));
            var type = new ServiceType { Beds = 350 };
            Assert.That(HealthRules.BedsOf(type, 5_000, true), Is.EqualTo(175));
            Assert.That(HealthRules.BedsOf(type, 10_000, false), Is.EqualTo(0));
        }

        [Test]
        public void CriticalPatientsAreAdmittedUntilTheBedsRunOut()
        {
            HealthCare care = WithHospital(beds: 2);
            for (int i = 0; i < 3; i++)
            {
                Emergency e = care.Report((uint)(i + 1), (ulong)(i + 1), 70, EmergencyCause.Illness, true, 0, 0, 0, uint.MaxValue); // a draw that survives
                care.TakeDue(0);
                care.Resolve(e, 300, 1, true);
            }

            Assert.That(care.Inpatients.Count, Is.EqualTo(3));
            Assert.That(care.Month.Admitted, Is.EqualTo(3));
            Assert.That(care.Month.Corridor, Is.EqualTo(1), "the third waits on a trolley");
            Assert.That(care.OccupancyBp(1), Is.EqualTo(15_000));
            Assert.That(care.Month.MeanResponseSeconds, Is.EqualTo(300));
            Assert.That(care.Month.OnTime, Is.EqualTo(3));

            Assert.That(care.Discharge(100 + HealthRules.StayDays(true)), Is.EqualTo(3));
            Assert.That(care.OccupancyBp(1), Is.EqualTo(0));
        }

        [Test]
        public void WithoutHospitalsTheRegionTakesThem()
        {
            var care = new HealthCare();
            Emergency e = care.Report(1, 1, 80, EmergencyCause.HeatCold, true, 0, 0, 0, 0);
            care.TakeDue(0);
            HealthOutcome o = care.Resolve(e, HealthRules.RegionalResponseSeconds, 0, false);
            Assert.That(care.Month.Regional, Is.EqualTo(1));
            Assert.That(care.Month.ByRegion, Is.EqualTo(1));
            Assert.That(o.HealthLoss, Is.GreaterThan(0));
            Assert.That(care.Outcomes.Count, Is.EqualTo(1));
            Assert.That(care.TakeOutcomes().Count, Is.EqualTo(1));
            Assert.That(care.Outcomes.Count, Is.EqualTo(0));
        }

        [Test]
        public void ExtraInpatientsFillTheHospitals()
        {
            HealthCare care = WithHospital(beds: 100, background: 50);
            Assert.That(care.Occupied(1), Is.EqualTo(50));
            care.SetExtraInpatients("disease.flu", 80);
            Assert.That(care.Occupied(1), Is.EqualTo(130));
            Assert.That(care.CityOccupancyBp, Is.EqualTo(13_000));
            care.SetExtraInpatients("disease.flu", 0);
            Assert.That(care.Occupied(1), Is.EqualTo(50));
        }

        [Test]
        public void DueEmergenciesComeInTimeOrder()
        {
            var care = new HealthCare();
            care.Report(1, 1, 30, EmergencyCause.Accident, false, 0, 0, 500, 0);
            care.Report(2, 2, 30, EmergencyCause.Accident, false, 0, 0, 100, 0);
            care.Report(3, 3, 30, EmergencyCause.Accident, false, 0, 0, 900, 0);
            List<Emergency> due = care.TakeDue(600);
            Assert.That(due.ConvertAll(e => e.HouseholdId), Is.EqualTo(new List<uint> { 2, 1 }));
            Assert.That(care.Pending.Count, Is.EqualTo(1));
        }

        [Test]
        public void AmbulancesAnswerAndTakePatientsToTheirHospital()
        {
            ServiceRegistry registry = Registry();
            var dispatcher = new ServiceDispatcher();
            dispatcher.SetBuildings(new[]
            {
                new ServicePoint { Id = 1, TypeKey = registry.Find("health.hospital").Key, X = 0, Z = 0, StaffingBp = 10_000, Open = true },
            }, registry);
            HealthCare care = WithHospital(beds: 5);
            dispatcher.Handle(HealthRules.AmbulanceCall, new AmbulanceHandler(care));

            Emergency e = care.Report(7, 70, 75, EmergencyCause.Illness, true, 400, 0, 0, 0);
            care.TakeDue(0);
            long job = dispatcher.Call(new ServiceCall { Category = HealthRules.HospitalCategory, Kind = HealthRules.AmbulanceCall, X = 400, Z = 0, Emergency = true, Target = e.Id }, 0);
            care.Called(e, job);

            for (ulong t = 0; t < 600UL * SimConstants.TicksPerSecond && care.Month.Emergencies == 0; t += SimConstants.TicksPerSecond)
            {
                dispatcher.Update(t, null);
            }

            Assert.That(care.Month.ByAmbulance, Is.EqualTo(1));
            Assert.That(care.Month.MeanResponseSeconds, Is.InRange(1, HealthRules.TargetResponseSeconds));
            Assert.That(care.Inpatients.Count, Is.EqualTo(1));
            Assert.That(care.Inpatients[0].Hospital, Is.EqualTo(1));
            Assert.That(care.OnCall, Is.Empty);
        }

        [Test]
        public void NoFleetSendsTheRegionsAmbulance()
        {
            var registry = new ServiceRegistry();
            registry.Register(new ServiceCategory(HealthRules.HospitalCategory, "Hospitals"));
            var dispatcher = new ServiceDispatcher();
            dispatcher.SetBuildings(new ServicePoint[0], registry);
            var care = new HealthCare();
            dispatcher.Handle(HealthRules.AmbulanceCall, new AmbulanceHandler(care));
            Emergency e = care.Report(1, 1, 50, EmergencyCause.Accident, false, 0, 0, 0, 0);
            care.TakeDue(0);
            care.Called(e, dispatcher.Call(new ServiceCall { Category = HealthRules.HospitalCategory, Kind = HealthRules.AmbulanceCall, Emergency = true }, 0));
            dispatcher.Update(1, null);
            Assert.That(care.Month.ByRegion, Is.EqualTo(1));
            Assert.That(care.OnCall, Is.Empty);
        }

        [Test]
        public void SavesAndReadsBack()
        {
            HealthCare care = WithHospital(beds: 3, background: 1);
            Emergency a = care.Report(1, 11, 60, EmergencyCause.Illness, true, 1, 2, 10, 99);
            care.Report(2, 22, 20, EmergencyCause.Accident, false, 3, 4, 50, 7, dispatch: false);
            care.TakeDue(10);
            care.Called(a, 42);
            care.Arrived(42, 360);
            care.SetExtraInpatients("x", 2);
            Emergency c = care.Report(3, 33, 90, EmergencyCause.HeatCold, true, 0, 0, 5, 0);
            care.TakeDue(5);
            care.Resolve(c, 600, 1, true);

            var ms = new MemoryStream();
            using (var w = new BinaryWriter(ms, System.Text.Encoding.UTF8, true)) care.Write(w);
            byte[] first = ms.ToArray();
            ms.Position = 0;
            var back = new HealthCare();
            using (var r = new BinaryReader(ms)) back.Read(r);

            Assert.That(back.Pending.Count, Is.EqualTo(1));
            Assert.That(back.Pending[0].Dispatch, Is.False);
            Assert.That(back.Inpatients.Count, Is.EqualTo(care.Inpatients.Count));
            Assert.That(back.Occupied(1), Is.EqualTo(care.Occupied(1)));
            Assert.That(back.Month.Emergencies, Is.EqualTo(1));
            Assert.That(back.Outcomes.Count, Is.EqualTo(1));

            var again = new MemoryStream();
            using (var w = new BinaryWriter(again)) back.Write(w);
            Assert.That(again.ToArray(), Is.EqualTo(first));

            back.Finish(42, 1);
            Assert.That(back.Month.ByAmbulance, Is.EqualTo(2), "the call answered before saving is finished after loading");
            Assert.That(back.Month.ResponseSeconds, Is.EqualTo(600 + 360));
        }
    }
}
