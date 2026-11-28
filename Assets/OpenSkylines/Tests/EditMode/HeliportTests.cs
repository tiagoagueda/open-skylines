using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using NUnit.Framework;
using OpenSkylines.Core;
using OpenSkylines.Core.Services;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// Heliports and service helicopters (issue #221, docs/design/SERVICES.md
    /// "Helicopters and heliports"): flying vehicles answer emergencies when
    /// they get there first, fly straight without the roads, are drawn along
    /// their flight path, save, and the base game declares an air ambulance
    /// and a police air support base.
    /// </summary>
    public class HeliportTests
    {
        const ulong Second = SimConstants.TicksPerSecond;

        static ServiceRegistry Registry(int ambulances = 1)
        {
            var r = new ServiceRegistry();
            r.Register(new ServiceCategory(HealthRules.HospitalCategory, "Hospitals"));
            r.Register(new ServiceType
            {
                Id = "health.hospital", CategoryId = HealthRules.HospitalCategory, Capacity = 100_000, Beds = 10, RangeMetres = 10_000,
                Vehicles = new ServiceVehicles { Count = ambulances, Kind = "ambulance", SpeedKmh = 72f, ServiceSeconds = 60 },
            });
            r.Register(new ServiceType
            {
                Id = "health.air-ambulance", CategoryId = HealthRules.HospitalCategory, Capacity = 0, RangeMetres = 1,
                Vehicles = new ServiceVehicles { Count = 1, Kind = "aircraft", LengthMetres = 13.7f, SpeedKmh = 180f, Flies = true, LaunchSeconds = 120, ServiceSeconds = 60 },
            });
            return r;
        }

        static ServicePoint Hospital(ServiceRegistry r, int id, float x, float z) =>
            new ServicePoint { Id = id, TypeKey = r.Find("health.hospital").Key, X = x, Z = z, StaffingBp = 10_000, Open = true };

        static ServicePoint Heliport(ServiceRegistry r, int id, float x, float z) =>
            new ServicePoint { Id = id, TypeKey = r.Find("health.air-ambulance").Key, X = x, Z = z, StaffingBp = 10_000, Open = true };

        static ServiceCall Emergency(float x, float z, bool emergency = true) =>
            new ServiceCall { Category = HealthRules.HospitalCategory, Kind = "test", X = x, Z = z, Emergency = emergency };

        static ServiceVehicles Air(ServiceRegistry r) => r.Find("health.air-ambulance").Vehicles;

        sealed class Log : ServiceJobHandler
        {
            public readonly List<string> Lines = new List<string>();
            public override void Arrived(ServiceDispatcher d, ServiceJob job, ulong tick) => Lines.Add($"{tick} arrived {job.Id} from {job.Building}");
            public override void Completed(ServiceDispatcher d, ServiceJob job, ulong tick) => Lines.Add($"{tick} completed {job.Id}");
            public override void Returned(ServiceDispatcher d, ServiceJob job, ulong tick) => Lines.Add($"{tick} returned {job.Id}");
            public override void Failed(ServiceDispatcher d, ServiceJob job, ServiceJobEnd why, ulong tick) => Lines.Add($"{tick} failed {job.Id} {why}");
        }

        /// <summary>Traffic stand-in: counts the drives; every one is an agent.</summary>
        sealed class Roads : IServiceRoads
        {
            public int Drives;
            public int Drive(ServiceVehicles vehicles, bool emergency, float fromX, float fromZ, float toX, float toZ, ulong tick) => Drives++;
        }

        static void Run(ServiceDispatcher d, ulong from, ulong to, IServiceRoads roads = null)
        {
            for (ulong t = from; t <= to; t++) d.Update(t, roads);
        }

        [Test]
        public void TheHelicopterTakesTheFarEmergencyAndTheAmbulanceTheNearOne()
        {
            ServiceRegistry r = Registry();
            var d = new ServiceDispatcher();
            d.SetBuildings(new[] { Hospital(r, 1, 0, 0), Heliport(r, 2, 100, 0) }, r);

            // 1 km: the ambulance (65 s by road) beats the helicopter's launch alone (120 s).
            long near = d.Call(Emergency(1000, 0), 0);
            // 20 km: 1 300 s by road against 120 s + 19.9 km at 50 m/s.
            long far = d.Call(Emergency(20_000, 0), 0);
            d.Update(0, null);
            Assert.That(d.Job(near).Building, Is.EqualTo(1));
            Assert.That(d.Job(far).Building, Is.EqualTo(2));
            Assert.That(ServiceDispatcher.FlightTicks(Air(r), 100, 0, 20_000, 0, true), Is.EqualTo(518 * Second).Within(Second));
        }

        [Test]
        public void HelicoptersAnswerOnlyEmergenciesAndStepInWhenNoAmbulanceIsFree()
        {
            ServiceRegistry r = Registry();
            var d = new ServiceDispatcher();
            d.SetBuildings(new[] { Hospital(r, 1, 0, 0), Heliport(r, 2, 0, 0) }, r);
            long routine = d.Call(Emergency(20_000, 0, emergency: false), 0);
            d.Update(0, null);
            Assert.That(d.Job(routine).Building, Is.EqualTo(1), "a call that is not an emergency waits for the road, however far");

            long next = d.Call(Emergency(500, 0), 1);
            d.Update(1, null);
            Assert.That(d.Job(next).Building, Is.EqualTo(2), "the only ambulance is out: the helicopter goes");

            // A city with a heliport and no ambulances: routine calls have no fleet at all.
            var only = new ServiceDispatcher();
            var log = new Log();
            only.Handle("test", log);
            only.SetBuildings(new[] { Heliport(r, 2, 0, 0) }, r);
            Assert.That(only.HasFleet(HealthRules.HospitalCategory, true), Is.True);
            Assert.That(only.HasFleet(HealthRules.HospitalCategory, false), Is.False);
            long job = only.Call(Emergency(100, 0, emergency: false), 0);
            only.Update(0, null);
            Assert.That(log.Lines, Is.EqualTo(new[] { $"0 failed {job} NoFleet" }));
        }

        [Test]
        public void AFlightGoesStraightWithoutTheRoadsAndComesBack()
        {
            ServiceRegistry r = Registry();
            var d = new ServiceDispatcher();
            var log = new Log();
            d.Handle("test", log);
            d.SetBuildings(new[] { Heliport(r, 2, 0, 0) }, r);
            var roads = new Roads();
            long job = d.Call(Emergency(10_000, 0), 0);
            ulong outTicks = ServiceDispatcher.FlightTicks(Air(r), 0, 0, 10_000, 0, true);
            ulong backTicks = ServiceDispatcher.FlightTicks(Air(r), 10_000, 0, 0, 0, false);
            Assert.That(outTicks - backTicks, Is.EqualTo(120 * Second), "the launch is on the way out only");
            Run(d, 0, outTicks + 60 * Second + backTicks + 1, roads);
            Assert.That(log.Lines, Is.EqualTo(new[]
            {
                $"{outTicks} arrived {job} from 2",
                $"{outTicks + 60 * Second} completed {job}",
                $"{outTicks + 60 * Second + backTicks} returned {job}",
            }));
            Assert.That(roads.Drives, Is.Zero, "never on the roads");
            Assert.That(d.Stats.Flights, Is.EqualTo(2));
            Assert.That(d.Stats.Estimated, Is.Zero);
            Assert.That(d.VehiclesOut, Is.Zero);
        }

        [Test]
        public void TheFlightIsOnThePadThenUpAcrossAndDown()
        {
            ServiceRegistry r = Registry();
            var d = new ServiceDispatcher();
            d.SetBuildings(new[] { Heliport(r, 2, 0, 0) }, r);
            d.Call(Emergency(10_000, 0), 0);
            d.Update(0, null);
            ServiceVehicle v = new List<ServiceVehicle>(d.Vehicles)[0];
            ServiceVehicles spec = Air(r);
            Assert.That(v.Departed, Is.EqualTo(0UL));

            Assert.That(ServiceFlight.TryPose(v, spec, 60.0 * Second, out ServiceFlight.Pose pad), Is.True);
            Assert.That(pad.Airborne, Is.False, "the crew is still launching");
            Assert.That(pad.X, Is.EqualTo(0f));

            Assert.That(ServiceFlight.TryPose(v, spec, 121.0 * Second, out ServiceFlight.Pose lift), Is.True);
            Assert.That(lift.Height, Is.InRange(0.01f, 60f), "lifting off");

            double mid = 120.0 * Second + (v.Until - 120 * Second) / 2.0;
            Assert.That(ServiceFlight.TryPose(v, spec, mid, out ServiceFlight.Pose cruise), Is.True);
            Assert.That(cruise.Height, Is.EqualTo(ServiceFlight.CruiseMetres).Within(1e-3f));
            Assert.That(cruise.X, Is.EqualTo(5000f).Within(30f));
            Assert.That(cruise.Z, Is.EqualTo(0f).Within(1e-3f));
            Assert.That(cruise.Yaw, Is.EqualTo((float)(Math.PI / 2)).Within(1e-4f), "heading east");
            Assert.That(Math.Abs(cruise.Pitch), Is.LessThanOrEqualTo(ServiceFlight.MaxPitch));

            Assert.That(ServiceFlight.TryPose(v, spec, v.Until - 0.2 * Second, out ServiceFlight.Pose landing), Is.True);
            Assert.That(landing.Height, Is.InRange(0f, ServiceFlight.HoverMetres));
            Assert.That(landing.X, Is.EqualTo(10_000f).Within(1f));

            Run(d, 1, v.Until);
            Assert.That(v.Leg, Is.EqualTo(ServiceVehicleLeg.OnSite));
            Assert.That(ServiceFlight.TryPose(v, spec, v.Until - Second, out ServiceFlight.Pose onSite), Is.True);
            Assert.That(onSite.Airborne, Is.False);
            Assert.That(onSite.X, Is.EqualTo(10_000f));

            Assert.That(ServiceFlight.TryPose(v, r.Find("health.hospital").Vehicles, 0, out _), Is.False, "ambulances are the traffic's");
        }

        [Test]
        public void AShortHopClimbsOnlyAsHighAsItsLengthAllows()
        {
            var path = ServiceFlight.Path(0, 0, 300, 0);
            double top = 0;
            for (int i = 0; i < path.Count; i++) top = Math.Max(top, path[i].Y);
            Assert.That(top, Is.LessThan(ServiceFlight.CruiseMetres));
            Assert.That(top, Is.GreaterThanOrEqualTo(ServiceFlight.HoverMetres));
            Assert.That(path.End.X, Is.EqualTo(300).Within(1e-9));
            Assert.That(path.End.Y, Is.EqualTo(0).Within(1e-9));
        }

        [Test]
        public void AFlightSavedInTheAirGoesOnExactly()
        {
            ServiceRegistry r = Registry();
            ServicePoint[] buildings = { Hospital(r, 1, 0, 0), Heliport(r, 2, 0, 0) };
            ServiceDispatcher Make(Log log)
            {
                var d = new ServiceDispatcher();
                d.Handle("test", log);
                d.SetBuildings(buildings, r);
                return d;
            }

            var a = new Log();
            ServiceDispatcher running = Make(a);
            running.Call(Emergency(15_000, 3_000), 0);
            Run(running, 0, 200 * Second);

            var stream = new MemoryStream();
            running.Write(new BinaryWriter(stream));
            stream.Position = 0;
            var b = new Log();
            ServiceDispatcher loaded = Make(b);
            loaded.Read(new BinaryReader(stream));
            ServiceVehicle was = new List<ServiceVehicle>(running.Vehicles)[0], now = new List<ServiceVehicle>(loaded.Vehicles)[0];
            Assert.That((now.FromX, now.FromZ, now.Departed), Is.EqualTo((was.FromX, was.FromZ, was.Departed)));
            Assert.That(loaded.Stats.Flights, Is.EqualTo(1));

            int before = a.Lines.Count;
            Run(running, 200 * Second + 1, 1500 * Second);
            Run(loaded, 200 * Second + 1, 1500 * Second);
            Assert.That(b.Lines, Is.EqualTo(a.Lines.GetRange(before, a.Lines.Count - before)));
            Assert.That(b.Lines.Count, Is.EqualTo(3), "arrived, completed, returned");
        }

        [Test]
        public void ASaveFromBeforeHelicoptersStillReads()
        {
            // Version 2 of services.dispatch: one ambulance out on its way back, no flights.
            var stream = new MemoryStream();
            var w = new BinaryWriter(stream);
            w.Write(5L); // next job
            w.Write(3); // next vehicle
            for (int i = 0; i < 7; i++) w.Write(i + 1); // calls ... estimated
            w.Write(900UL); // response ticks
            w.Write(2); // arrivals
            w.Write(0); // chained
            w.Write(0); // jobs
            w.Write(1); // vehicles
            w.Write(2); // id
            w.Write(1); // building
            w.Write("health.hospital");
            w.Write(4L); // job
            w.Write((byte)ServiceVehicleLeg.Returning);
            w.Write(-1); // agent
            w.Write(300UL); // until
            w.Write(0f);
            w.Write(0f); // to
            w.Write(10f);
            w.Write(20f); // home
            w.Write(0); // load
            w.Write(1); // stops
            w.Write(0); // carried
            stream.Position = 0;

            var d = new ServiceDispatcher();
            d.Read(new BinaryReader(stream), 2);
            Assert.That(stream.Position, Is.EqualTo(stream.Length));
            ServiceVehicle v = d.Vehicle(2);
            Assert.That(v, Is.Not.Null);
            Assert.That((v.FromX, v.FromZ, v.Departed), Is.EqualTo((10f, 20f, 0UL)));
            Assert.That(d.Stats.Flights, Is.Zero);
            Assert.That(d.Stats.Estimated, Is.EqualTo(7));
        }

        [Test]
        public void ContentDeclaresFlyingVehicles()
        {
            Dictionary<string, object> Root(Dictionary<string, object> vehicles) => new Dictionary<string, object>
            {
                ["categories"] = new List<object> { new Dictionary<string, object> { ["id"] = "hospitals" } },
                ["services"] = new List<object>
                {
                    new Dictionary<string, object> { ["id"] = "health.air-ambulance", ["category"] = "hospitals", ["capacity"] = 0.0, ["vehicles"] = vehicles },
                },
            };

            var r = new ServiceRegistry();
            ServiceContentReader.Read(r, Root(new Dictionary<string, object>
            {
                ["count"] = 1.0, ["kind"] = "aircraft", ["speed"] = 250.0, ["flies"] = true, ["launch_time"] = 180.0,
            }), "test.lua");
            ServiceVehicles v = r.Find("health.air-ambulance").Vehicles;
            Assert.That(v.Flies, Is.True);
            Assert.That(v.LaunchSeconds, Is.EqualTo(180));
            Assert.That(v.SpeedKmh, Is.EqualTo(250f));

            Assert.Throws<ServiceContentReader.ContentException>(() => ServiceContentReader.Read(new ServiceRegistry(),
                Root(new Dictionary<string, object> { ["kind"] = "aircraft", ["speed"] = 250.0 }), "test.lua"), "250 km/h is for flying vehicles");
            Assert.Throws<ServiceContentReader.ContentException>(() => ServiceContentReader.Read(new ServiceRegistry(),
                Root(new Dictionary<string, object> { ["kind"] = "aircraft", ["flies"] = "yes" }), "test.lua"));
            Assert.Throws<ServiceContentReader.ContentException>(() => ServiceContentReader.Read(new ServiceRegistry(),
                Root(new Dictionary<string, object> { ["kind"] = "aircraft", ["flies"] = true, ["stops"] = 5.0 }), "test.lua"), "no rounds by air");
        }

        [Test]
        public void ThePoliceHelicopterAnswersIncidentsAndNeverPatrols()
        {
            var r = new ServiceRegistry();
            r.Register(new ServiceCategory(PoliceRules.Category, "Police"));
            r.Register(new ServiceType
            {
                Id = "police.air-support", CategoryId = PoliceRules.Category, Capacity = 0, RangeMetres = 1,
                Vehicles = new ServiceVehicles { Count = 1, Kind = "aircraft", SpeedKmh = 250f, Flies = true, LaunchSeconds = 300 },
            });
            var d = new ServiceDispatcher();
            var police = new PoliceDepartment { Seed = 1 };
            police.Attach(d);
            var base_ = new ServicePoint { Id = 9, TypeKey = r.Find("police.air-support").Key, X = 0, Z = 0, StaffingBp = 10_000, Open = true };
            d.SetBuildings(new[] { base_ }, r);
            d.Update(0, null);
            Assert.That(police.PlanPatrols(d, new[] { base_ }, null, 1, 0), Is.Zero);

            police.Report(d, 4000, 0, IncidentSeverity.Violent, 1);
            d.Update(1, null);
            foreach (ServiceJob j in d.Jobs) Assert.That(j.Building, Is.EqualTo(9));
            Assert.That(d.VehiclesOut, Is.EqualTo(1));
        }

        [Test]
        public void AFlownPatientGoesToTheHospitalWithBeds()
        {
            ServiceRegistry r = Registry();
            var d = new ServiceDispatcher();
            d.SetBuildings(new[] { Hospital(r, 1, 0, 0), Heliport(r, 2, 0, 0) }, r);
            var care = new HealthCare { Today = 100 };
            care.SetHospitals(new[] { new HospitalBeds { Id = 1, Beds = 5 } });
            d.Handle(HealthRules.AmbulanceCall, new AmbulanceHandler(care));

            Emergency e = care.Report(7, 70, 75, EmergencyCause.Illness, true, 25_000, 0, 0, 0);
            care.TakeDue(0);
            long job = d.Call(new ServiceCall { Category = HealthRules.HospitalCategory, Kind = HealthRules.AmbulanceCall, X = 25_000, Z = 0, Emergency = true, Target = e.Id }, 0);
            care.Called(e, job);
            d.Update(0, null);
            Assert.That(d.Job(job).Building, Is.EqualTo(2), "too far for the ambulance");
            for (ulong t = 1; t < 3600 * Second && care.Month.Emergencies == 0; t += Second) d.Update(t, null);

            Assert.That(care.Month.ByAmbulance, Is.EqualTo(1));
            Assert.That(care.Month.ResponseSeconds, Is.LessThan(HealthRules.LateResponseSeconds), "25 km in under half an hour");
            Assert.That(care.Inpatients.Count, Is.EqualTo(1));
            Assert.That(care.Inpatients[0].Hospital, Is.EqualTo(1), "flown in to the hospital: the heliport has no beds");
        }

        [Test]
        public void TheBasePackageDeclaresAnAirAmbulanceAndPoliceAirSupport()
        {
            string packages = null;
            foreach (string start in new[] { TestContext.CurrentContext.TestDirectory, Directory.GetCurrentDirectory() })
            {
                for (string dir = Path.GetFullPath(start); dir != null && packages == null; dir = Path.GetDirectoryName(dir))
                {
                    string candidate = Path.Combine(dir, "Assets", "StreamingAssets", "Packages");
                    if (Directory.Exists(Path.Combine(candidate, "core.europe-services"))) packages = candidate;
                }
            }

            Assert.That(packages, Is.Not.Null, "packages folder");
            string pack = Path.Combine(packages, "core.europe-services");
            // Each names its aircraft: otherwise the first air vehicle in load order would fly.
            foreach ((string file, string id, string asset, string aircraft) in new[]
                     {
                         ("health.lua", "health.air-ambulance", "heliport", "core.europe-vehicles/helicopter"),
                         ("police.lua", "police.air-support", "police-heliport", "core.europe-vehicles/police-helicopter"),
                     })
            {
                string lua = File.ReadAllText(Path.Combine(pack, "services", file));
                Match m = Regex.Match(lua, "\\{ id = \"" + Regex.Escape(id) + "\"[^}]*assets = \\{ \"core\\.europe-services/" + Regex.Escape(asset) + "\" \\}[^}]*vehicles = \\{([^}]*)\\}");
                Assert.That(m.Success, Is.True, $"{file} declares {id} on {asset}");
                StringAssert.Contains("flies = true", m.Groups[1].Value);
                StringAssert.Contains($"asset = \"{aircraft}\"", m.Groups[1].Value);
                Assert.That(File.Exists(Path.Combine(pack, "assets", asset, "model.glb")), Is.True, asset);
                Assert.That(File.ReadAllText(Path.Combine(pack, "assets", asset, "asset.toml")), Does.Contain("type = \"service\""));
            }

            Assert.That(Directory.Exists(Path.Combine(packages, "core.europe-vehicles", "assets", "helicopter")), Is.True);
        }
    }
}
