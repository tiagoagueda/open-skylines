using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using OpenSkylines.Core;
using OpenSkylines.Core.Services;

namespace OpenSkylines.Tests
{
    /// <summary>Service vehicles' dispatch layer, pure part (issue #281, docs/design/SERVICES.md "Service vehicles").</summary>
    public class ServiceDispatchTests
    {
        const ulong Second = SimConstants.TicksPerSecond;

        static ServiceRegistry Registry(int count = 1)
        {
            var r = new ServiceRegistry();
            r.Register(new ServiceCategory("waste", "Waste"));
            r.Register(new ServiceCategory("health", "Healthcare"));
            r.Register(new ServiceType
            {
                Id = "waste.depot", CategoryId = "waste", Capacity = 1000, RangeMetres = 2000,
                Vehicles = new ServiceVehicles { Count = count, Kind = "refuse", LengthMetres = 9f, SpeedKmh = 36f, ServiceSeconds = 30 },
            });
            r.Register(new ServiceType { Id = "health.clinic", CategoryId = "health", Capacity = 100, RangeMetres = 1000 });
            return r;
        }

        static ServicePoint Depot(ServiceRegistry r, int id, float x, float z, int staffingBp = 10_000, bool open = true) =>
            new ServicePoint { Id = id, TypeKey = r.Find("waste.depot").Key, X = x, Z = z, StaffingBp = staffingBp, Open = open };

        sealed class Log : ServiceJobHandler
        {
            public readonly List<string> Lines = new List<string>();
            public override void Arrived(ServiceDispatcher d, ServiceJob job, ulong tick) => Lines.Add($"{tick} arrived {job.Id} from {job.Building}");
            public override void Completed(ServiceDispatcher d, ServiceJob job, ulong tick) => Lines.Add($"{tick} completed {job.Id}");
            public override void Returned(ServiceDispatcher d, ServiceJob job, ulong tick) => Lines.Add($"{tick} returned {job.Id}");
            public override void Failed(ServiceDispatcher d, ServiceJob job, ServiceJobEnd why, ulong tick) => Lines.Add($"{tick} failed {job.Id} {why}");
        }

        /// <summary>Traffic stand-in: every drive is an agent, ended by hand.</summary>
        sealed class FakeRoads : IServiceRoads
        {
            public readonly List<(int agent, bool emergency, float toX, float toZ)> Drives = new List<(int, bool, float, float)>();
            public int Drive(ServiceVehicles vehicles, bool emergency, float fromX, float fromZ, float toX, float toZ, ulong tick)
            {
                Drives.Add((Drives.Count, emergency, toX, toZ));
                return Drives.Count - 1;
            }
        }

        static ServiceCall Call(float x, float z, bool emergency = false) => new ServiceCall { Category = "waste", X = x, Z = z, Emergency = emergency };

        static void Run(ServiceDispatcher d, ulong from, ulong to, IServiceRoads roads = null)
        {
            for (ulong t = from; t <= to; t++) d.Update(t, roads);
        }

        [Test]
        public void TheNearestBuildingAnswersAndTheRunGoesOutWorksAndComesBack()
        {
            ServiceRegistry r = Registry();
            var d = new ServiceDispatcher();
            var log = new Log();
            d.Handle("waste", log);
            d.SetBuildings(new[] { Depot(r, 1, 0, 0), Depot(r, 2, 900, 0) }, r);
            long job = d.Call(Call(1000, 0), 0);
            d.Update(0, null);
            Assert.That(d.Job(job).Building, Is.EqualTo(2), "the depot 100 m away, not the one 1 km away");
            Assert.That(d.Free(2), Is.Zero);
            Assert.That(d.Free(1), Is.EqualTo(1));

            // 100 m at 10 m/s, times 1.3: 13 s out; 30 s on site; 13 s back.
            ulong outTicks = ServiceDispatcher.EstimateTicks(r.Find("waste.depot").Vehicles, 900, 0, 1000, 0);
            Assert.That(outTicks, Is.EqualTo(13 * Second));
            Run(d, 1, 13 * Second + 30 * Second + 13 * Second);
            Assert.That(log.Lines, Is.EqualTo(new[]
            {
                $"{13 * Second} arrived {job} from 2",
                $"{43 * Second} completed {job}",
                $"{56 * Second} returned {job}",
            }));
            Assert.That(d.VehiclesOut, Is.Zero);
            Assert.That(d.Job(job), Is.Null);
            Assert.That(d.Stats.Completed, Is.EqualTo(1));
            Assert.That(d.Stats.ResponseTicks, Is.EqualTo(13 * Second));
        }

        [Test]
        public void CallsWaitForAFreeVehicleEmergenciesFirst()
        {
            ServiceRegistry r = Registry();
            var d = new ServiceDispatcher();
            d.SetBuildings(new[] { Depot(r, 1, 0, 0) }, r);
            long first = d.Call(Call(10, 0), 0);
            d.Update(0, null);
            long ordinary = d.Call(Call(10, 0), 1);
            long urgent = d.Call(Call(10, 0, emergency: true), 2);
            d.Update(2, null);
            Assert.That(d.Job(first).Status, Is.EqualTo(ServiceJobStatus.EnRoute));
            Assert.That(d.Waiting, Is.EqualTo(2));

            Run(d, 3, 200 * Second);
            Assert.That(d.Job(first), Is.Null);
            Assert.That(d.Stats.Dispatched, Is.EqualTo(3));
            Assert.That(d.Job(ordinary), Is.Null);
            Assert.That(d.Job(urgent), Is.Null);
        }

        [Test]
        public void TheUrgentCallTakesTheVehicleThatComesBack()
        {
            ServiceRegistry r = Registry();
            var d = new ServiceDispatcher();
            d.SetBuildings(new[] { Depot(r, 1, 0, 0) }, r);
            d.Call(Call(10, 0), 0);
            d.Update(0, null);
            long ordinary = d.Call(Call(10, 0), 1);
            long urgent = d.Call(Call(10, 0, emergency: true), 2);
            ulong t = 2;
            while (d.Job(urgent).Status == ServiceJobStatus.Waiting) d.Update(++t, null);
            Assert.That(d.Job(ordinary).Status, Is.EqualTo(ServiceJobStatus.Waiting));
        }

        [Test]
        public void FleetFollowsCountStaffingAndOpening()
        {
            ServiceRegistry r = Registry(count: 4);
            var d = new ServiceDispatcher();
            d.SetBuildings(new[] { Depot(r, 1, 0, 0, 10_000), Depot(r, 2, 0, 0, 5_100), Depot(r, 3, 0, 0, 0), Depot(r, 4, 0, 0, 10_000, open: false) }, r);
            Assert.That(d.Fleet(1), Is.EqualTo(4));
            Assert.That(d.Fleet(2), Is.EqualTo(3), "rounded up");
            Assert.That(d.Fleet(3), Is.Zero);
            Assert.That(d.Fleet(4), Is.Zero);
        }

        [Test]
        public void ACallWithNoFleetFailsAndOneThatWaitsTooLongExpires()
        {
            ServiceRegistry r = Registry();
            var d = new ServiceDispatcher();
            var log = new Log();
            d.Handle("waste", log);
            d.SetBuildings(Array.Empty<ServicePoint>(), r);
            long none = d.Call(Call(0, 0), 0);
            d.Update(0, null);
            Assert.That(log.Lines, Is.EqualTo(new[] { $"0 failed {none} NoFleet" }));

            log.Lines.Clear();
            d.SetBuildings(new[] { Depot(r, 1, 0, 0, open: false) }, r);
            ServiceCall c = Call(0, 0);
            c.ExpiresAfterTicks = 10;
            long late = d.Call(c, 1);
            Run(d, 1, 20);
            Assert.That(log.Lines, Is.EqualTo(new[] { $"11 failed {late} Expired" }), "a closed depot is still a fleet: the call waits, then expires");
        }

        [Test]
        public void VehiclesDriveThroughTrafficAndRunBlueLightsOnlyToEmergencies()
        {
            ServiceRegistry r = Registry();
            var d = new ServiceDispatcher();
            var log = new Log();
            d.Handle("fire.call", log);
            var roads = new FakeRoads();
            d.SetBuildings(new[] { Depot(r, 1, 0, 0) }, r);
            ServiceCall c = Call(500, 0, emergency: true);
            c.Kind = "fire.call";
            c.ServiceSeconds = 2;
            long job = d.Call(c, 0);
            d.Update(0, roads);
            Assert.That(roads.Drives, Has.Count.EqualTo(1));
            Assert.That(roads.Drives[0].emergency, Is.True);
            Assert.That(d.IsEmergency(0), Is.True);
            Assert.That(d.VehicleOfAgent(0).Job, Is.EqualTo(job));

            Run(d, 1, 1000, roads);
            Assert.That(log.Lines, Is.Empty, "it is still driving: only traffic ends a leg");
            d.DriveEnded(0, 1000);
            d.Update(1001, roads);
            Assert.That(log.Lines, Is.EqualTo(new[] { $"1001 arrived {job} from 1" }));
            Assert.That(d.IsEmergency(0), Is.False);

            Run(d, 1002, 1001 + 2 * Second, roads);
            Assert.That(roads.Drives, Has.Count.EqualTo(2));
            Assert.That(roads.Drives[1].emergency, Is.False, "back at normal speed");
            Assert.That((roads.Drives[1].toX, roads.Drives[1].toZ), Is.EqualTo((0f, 0f)));
            d.DriveEnded(1, 5000);
            d.Update(5000, roads);
            Assert.That(log.Lines[log.Lines.Count - 1], Is.EqualTo($"5000 returned {job}"));
            Assert.That(d.VehiclesOut, Is.Zero);
        }

        [Test]
        public void ACancelledCallTurnsItsVehicleBack()
        {
            ServiceRegistry r = Registry();
            var d = new ServiceDispatcher();
            var log = new Log();
            d.Handle("waste", log);
            d.SetBuildings(new[] { Depot(r, 1, 0, 0) }, r);
            long job = d.Call(Call(100, 0), 0);
            d.Update(0, null);
            Assert.That(d.Cancel(job, 5), Is.True);
            Run(d, 1, 200 * Second);
            Assert.That(log.Lines, Is.EqualTo(new[] { $"5 failed {job} Cancelled" }));
            Assert.That(d.VehiclesOut, Is.Zero);
            Assert.That(d.Free(1), Is.EqualTo(1));
        }

        [Test]
        public void AVehicleWhoseBuildingWentEndsItsRun()
        {
            ServiceRegistry r = Registry();
            var d = new ServiceDispatcher();
            var log = new Log();
            d.Handle("waste", log);
            d.SetBuildings(new[] { Depot(r, 1, 0, 0) }, r);
            long job = d.Call(Call(100, 0), 0);
            d.Update(0, null);
            d.SetBuildings(Array.Empty<ServicePoint>(), r);
            Run(d, 1, 200 * Second);
            Assert.That(log.Lines, Has.Count.EqualTo(2), "arrived and completed, never returned");
            Assert.That(d.VehiclesOut, Is.Zero);
            Assert.That(d.Job(job), Is.Null);
        }

        [Test]
        public void ASavedDispatchGoesOnExactlyAsTheRunningOne()
        {
            ServiceRegistry r = Registry(count: 2);
            ServicePoint[] buildings = { Depot(r, 1, 0, 0), Depot(r, 2, 700, 300) };

            ServiceDispatcher Make(Log log)
            {
                var d = new ServiceDispatcher();
                d.Handle("waste", log);
                d.SetBuildings(buildings, r);
                return d;
            }

            void Calls(ServiceDispatcher d, ulong t)
            {
                if (t % (7 * Second) == 0) d.Call(Call(t % 900, (t / 3) % 500, emergency: t % (21 * Second) == 0), t);
            }

            var a = new Log();
            ServiceDispatcher running = Make(a);
            var b = new Log();
            ServiceDispatcher saved = Make(b);
            for (ulong t = 0; t <= 300 * Second; t++)
            {
                Calls(running, t);
                running.Update(t, null);
                Calls(saved, t);
                saved.Update(t, null);
            }

            var stream = new MemoryStream();
            saved.Write(new BinaryWriter(stream));
            stream.Position = 0;
            var loaded = Make(b);
            loaded.Read(new BinaryReader(stream));
            b.Lines.Clear();
            int before = a.Lines.Count;
            for (ulong t = 300 * Second + 1; t <= 900 * Second; t++)
            {
                Calls(running, t);
                running.Update(t, null);
                Calls(loaded, t);
                loaded.Update(t, null);
            }

            Assert.That(b.Lines, Is.EqualTo(a.Lines.GetRange(before, a.Lines.Count - before)));
            Assert.That(b.Lines, Is.Not.Empty);
            Assert.That(loaded.Stats.Completed, Is.EqualTo(running.Stats.Completed));
        }

        [Test]
        public void LostAgentsEndTheirLegNow()
        {
            ServiceRegistry r = Registry();
            var d = new ServiceDispatcher();
            var roads = new FakeRoads();
            d.SetBuildings(new[] { Depot(r, 1, 0, 0) }, r);
            long job = d.Call(Call(100, 0), 0);
            d.Update(0, roads);
            d.LoseAgents(a => false, 10);
            d.Update(10, roads);
            Assert.That(d.Job(job).Status, Is.EqualTo(ServiceJobStatus.OnSite));
            Assert.That(d.Stats.Estimated, Is.EqualTo(1));
        }

        [Test]
        public void ContentDeclaresVehicles()
        {
            var r = new ServiceRegistry();
            var root = new Dictionary<string, object>
            {
                ["categories"] = new List<object> { new Dictionary<string, object> { ["id"] = "police" } },
                ["services"] = new List<object>
                {
                    new Dictionary<string, object>
                    {
                        ["id"] = "police.station", ["category"] = "police",
                        ["vehicles"] = new Dictionary<string, object> { ["count"] = 3.0, ["kind"] = "police", ["length"] = 4.8, ["speed"] = 90.0, ["service_time"] = 600.0 },
                    },
                },
            };
            ServiceContentReader.Read(r, root, "test.lua");
            ServiceVehicles v = r.Find("police.station").Vehicles;
            Assert.That(v.Count, Is.EqualTo(3));
            Assert.That(v.Kind, Is.EqualTo("police"));
            Assert.That(v.LengthMetres, Is.EqualTo(4.8f));
            Assert.That(v.SpeedKmh, Is.EqualTo(90f));
            Assert.That(v.ServiceSeconds, Is.EqualTo(600));

            ((Dictionary<string, object>)((Dictionary<string, object>)((List<object>)root["services"])[0])["vehicles"])["kind"] = "spaceship";
            Assert.Throws<ServiceContentReader.ContentException>(() => ServiceContentReader.Read(new ServiceRegistry(), root, "test.lua"));
        }
    }
}
