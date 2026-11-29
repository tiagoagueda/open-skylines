using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Assets;
using OpenSkylines.Core.Modding;
using OpenSkylines.Core.Transit;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// Choosing a line's vehicle and timetable: the vehicles a line may run,
    /// what each would need and cost on the line, cost recovery, and editing
    /// the periods of a timetable.
    /// </summary>
    public class TransitLinesTests
    {
        static string PackageFolder(string id)
        {
            foreach (string start in new[] { TestContext.CurrentContext.TestDirectory, Directory.GetCurrentDirectory() })
            {
                for (string d = Path.GetFullPath(start); d != null; d = Path.GetDirectoryName(d))
                {
                    string candidate = Path.Combine(d, "Assets", "StreamingAssets", "Packages", id);
                    if (Directory.Exists(candidate))
                    {
                        return candidate;
                    }
                }
            }

            Assert.Fail($"{id} not found");
            return null;
        }

        [TearDown]
        public void TearDown() => TransitVehicleCatalog.Refresh(null);

        [Test]
        public void BusLinesCanRunEveryBusOfThePackIncludingTheSmallElectricOnes()
        {
            List<string> buses = TransitVehicleCatalog.ChoicesFor(TransitMode.Bus).Select(t => t.Id).ToList();
            Assert.That(buses, Is.EqualTo(new[] { "bus.city", "bus.midi", "bus.mini", "bus.articulated", "bus.biarticulated", "bus.autonomous" }));

            using ModPackage package = ModPackage.Open(PackageFolder(TransitVehicleCatalog.VehiclesPack));
            var errors = new List<string>();
            List<AssetDefinition> assets = AssetDefinition.ReadAll(package, errors);
            Assert.That(errors, Is.Empty);
            var inTable = new HashSet<string>(TransitVehicleCatalog.BaseTypes.Select(t => t.AssetId));
            foreach (AssetDefinition a in assets)
            {
                if (a.Type == BuildingType.Vehicle && AssetCatalog.RoleOf(a) == "bus" && a.Passengers > 0)
                {
                    // A left-hand traffic version (city-bus-lh) runs as its right-hand counterpart's type.
                    string id = a.TrafficSide == "left" && a.Id.EndsWith("-lh") ? a.Id.Substring(0, a.Id.Length - 3) : a.Id;
                    Assert.That(inTable.Contains(AssetDefinition.FullId(package.Id, id)), Is.True, $"{a.Id} is a bus the base table lacks");
                }
            }

            TransitVehicleType midi = TransitVehicleCatalog.Type("bus.midi");
            Assert.That(midi.IsElectric, Is.True);
            Assert.That(midi.RangeLimited, Is.True);
            Assert.That(midi.Co2GramsPerKm, Is.EqualTo(0f));
            Assert.That(midi.LengthMetres, Is.EqualTo(8.55f).Within(1e-3f));
            Assert.That(TransitVehicleCatalog.Type("trolleybus.standard").RangeLimited, Is.False, "wires feed it");
            Assert.That(TransitVehicleCatalog.Type("bus.mini").DoorChannels, Is.EqualTo(1));
        }

        [Test]
        public void PackageVehiclesJoinByRoleWithoutDuplicates()
        {
            using ModPackage package = ModPackage.Open(PackageFolder(TransitVehicleCatalog.VehiclesPack));
            AssetCatalog catalog = AssetCatalog.Build(new[] { package });
            TransitVehicleCatalog.Refresh(catalog);
            var assets = new HashSet<string>(TransitVehicleCatalog.Types.Select(t => t.AssetId));
            foreach (CatalogAsset a in catalog.Vehicles)
            {
                if (TransitVehicleCatalog.ModeOfRole(AssetCatalog.RoleOf(a.Definition)) != null && a.Definition.Passengers > 0)
                {
                    CatalogAsset type = catalog.ForSide(a, Core.Setup.TrafficSide.Right);
                    Assert.That(assets.Contains(type.FullId), Is.True, $"{a.FullId} can run a line (as {type.FullId})");
                }
            }

            Assert.That(TransitVehicleCatalog.ChoicesFor(TransitMode.Tram)[0].Id, Is.EqualTo("tram.lowfloor"));
            Assert.That(TransitVehicleCatalog.ChoicesFor(TransitMode.Bus).Count, Is.EqualTo(6), "no bus twice");
            var single = TransitVehicleCatalog.Types.Where(t => t.Cars == 1).ToList();
            Assert.That(single.Select(t => t.AssetId).Distinct().Count(), Is.EqualTo(single.Count), "one type per vehicle model (trains reuse their cars)");
            Assert.That(TransitVehicleCatalog.Types.Select(t => t.Id).Distinct().Count(), Is.EqualTo(TransitVehicleCatalog.Types.Count));
            Assert.That(TransitVehicleCatalog.Types.All(t => System.Text.Encoding.UTF8.GetByteCount(t.Id) <= TransitVehicleCatalog.MaxIdBytes), Is.True);

            TransitVehicleCatalog.Refresh(null);
            Assert.That(TransitVehicleCatalog.Types.Count, Is.EqualTo(TransitVehicleCatalog.BaseTypes.Count));
        }

        static LineGeometry TenKmLine() => new LineGeometry
        {
            Mode = TransitMode.Bus, RoundKm = 10, DrivingSeconds = 1_800, Calls = 20, Termini = 2,
        };

        [Test]
        public void FleetEstimatesShowWhatEachVehicleTakesAndCosts()
        {
            Timetable t = Timetable.UrbanDefault();
            List<FleetEstimate> all = FleetEstimate.Compare(TenKmLine(), t);
            Assert.That(all.Count, Is.EqualTo(6), "the bi-articulated bus (#421) and the autonomous shuttle (#423) too");
            FleetEstimate city = all.First(e => e.Type.Id == "bus.city");
            FleetEstimate artic = all.First(e => e.Type.Id == "bus.articulated");
            FleetEstimate mini = all.First(e => e.Type.Id == "bus.mini");
            FleetEstimate midi = all.First(e => e.Type.Id == "bus.midi");

            // Cycle: driving, a planned dwell at each call, the layover at each terminus.
            float dwell = DwellModel.PlannedSeconds(city.Type);
            var plan = new ServicePlan(TransitMode.Bus, 1_800 + 20 * dwell, 2);
            Assert.That(city.CycleSeconds, Is.EqualTo(plan.CycleSeconds).Within(1e-3));
            Assert.That(city.PeakVehicles, Is.EqualTo(plan.VehiclesFor(480)));
            Assert.That(city.PeakPlacesPerHour, Is.EqualTo(3600 * city.Type.ComfortCapacity / 480));
            Assert.That(city.WeekdayDepartures, Is.EqualTo(t.DepartureMinutes(ServiceDay.Weekday).Count));
            Assert.That(city.WeekdayVehicleKm, Is.EqualTo(city.WeekdayDepartures * 10.0).Within(1e-6));
            Assert.That(city.Fleet, Is.EqualTo(city.Vehicles + ServicePlan.Spares(city.Vehicles)));
            Assert.That(city.RangeVehicles, Is.LessThan(city.PeakVehicles), "a diesel bus's tank lasts a day of a busy line");

            Assert.That(artic.PeakPlacesPerHour, Is.GreaterThan(city.PeakPlacesPerHour));
            Assert.That(mini.PeakPlacesPerHour, Is.LessThan(city.PeakPlacesPerHour / 3));
            Assert.That(mini.YearlyCo2Tonnes, Is.EqualTo(0));
            Assert.That(city.YearlyCo2Tonnes, Is.GreaterThan(50), "a diesel line of 10 km puts out tens of tonnes a year");
            Assert.That(mini.CycleSeconds, Is.GreaterThan(city.CycleSeconds), "one narrow door makes longer stops");

            // A weekday of the standard timetable is ~150 rounds of 10 km: 1 500 km, more than the battery buses do on a charge.
            Assert.That(midi.RangeVehicles, Is.EqualTo((int)System.Math.Ceiling(midi.WeekdayVehicleKm / (250 * FleetEstimate.UsableRangeShare))));
            Assert.That(midi.Vehicles, Is.EqualTo(System.Math.Max(midi.PeakVehicles, midi.RangeVehicles)));
            Assert.That(midi.YearlyFixedCents, Is.EqualTo(midi.Type.CostPerYearCents * midi.Fleet));
            Assert.That(city.YearlyCents, Is.EqualTo(city.YearlyRunningCents + city.YearlyFixedCents));
            Assert.That(city.CentsPerPlaceKm, Is.GreaterThan(0));
        }

        [Test]
        public void ALineWithNoServiceNeedsNoFleet()
        {
            var t = new Timetable();
            FleetEstimate e = FleetEstimate.For(TransitVehicleCatalog.Type("bus.city"), TenKmLine(), t);
            Assert.That(e.Fleet, Is.EqualTo(0));
            Assert.That(e.YearlyCents, Is.EqualTo(0));
            Assert.That(e.PeakPlacesPerHour, Is.EqualTo(0));
        }

        [Test]
        public void GeometryComesFromTheLegsWithoutTheDwell()
        {
            var g = LineGeometry.FromLegs(TransitMode.Bus, new[] { 500f, 700f, 800f }, new[] { 80f, 100f, 120f }, 20f, 1);
            Assert.That(g.RoundKm, Is.EqualTo(2.0).Within(1e-6));
            Assert.That(g.DrivingSeconds, Is.EqualTo(240).Within(1e-6));
            Assert.That(g.Calls, Is.EqualTo(3));
        }

        [Test]
        public void CostRecoveryIsFaresOverTheDaysCosts()
        {
            TransitVehicleType bus = TransitVehicleCatalog.Type("bus.city");
            var day = new LineDayStats { VehicleKm = 1_000, VehicleHours = 60, FaresCents = 100_000 };
            day.Boardings[8] = 400;
            LineDayReport r = LineDayReport.Of(day, bus, 10);
            long cost = bus.CostPerKmCents * 1_000 + bus.CostPerHourCents * 60 + bus.CostPerYearCents * 10 / 365;
            Assert.That(r.CostCents, Is.EqualTo(cost));
            Assert.That(r.CostRecoveryBp, Is.EqualTo((int)(100_000L * 10_000 / cost)));
            Assert.That(r.Boardings, Is.EqualTo(400));
            Assert.That(r.PeakHour, Is.EqualTo(8));
            Assert.That(LineDayReport.Of(null, bus, 10).CostRecoveryBp, Is.EqualTo(0));
        }

        [Test]
        public void HeadwaysStepThroughClockFaceIntervals()
        {
            Assert.That(Timetable.StepHeadway(480, true), Is.EqualTo(450));
            Assert.That(Timetable.StepHeadway(480, false), Is.EqualTo(600));
            Assert.That(Timetable.StepHeadway(540, true), Is.EqualTo(480), "an odd headway snaps to the next step");
            Assert.That(Timetable.StepHeadway(7_200, false), Is.EqualTo(0), "past two hours: no service");
            Assert.That(Timetable.StepHeadway(0, true), Is.EqualTo(7_200));
            Assert.That(Timetable.StepHeadway(120, true), Is.EqualTo(120));
        }

        [Test]
        public void TimetablePeriodsCanBeChangedSplitJoinedAndMoved()
        {
            Timetable t = Timetable.UrbanDefault();
            t.SetHeadway(ServiceDay.Weekday, 1, 300);
            Assert.That(t.HeadwayAt(ServiceDay.Weekday, 8 * 60), Is.EqualTo(300));
            Assert.That(t.PeakHeadwaySeconds, Is.EqualTo(300));

            Assert.That(t.Split(ServiceDay.Weekday, 2), Is.True, "10 to 16 splits at 13");
            Assert.That(t.Periods(ServiceDay.Weekday)[2].EndMinute, Is.EqualTo(13 * 60));
            Assert.That(t.Periods(ServiceDay.Weekday)[3].StartMinute, Is.EqualTo(13 * 60));
            Assert.That(t.Periods(ServiceDay.Weekday).Count, Is.EqualTo(6));

            Assert.That(t.MergeWithNext(ServiceDay.Weekday, 2), Is.True);
            Assert.That(t.Periods(ServiceDay.Weekday).Count, Is.EqualTo(5));
            Assert.That(t.Periods(ServiceDay.Weekday)[2].EndMinute, Is.EqualTo(16 * 60));
            Assert.That(t.MergeWithNext(ServiceDay.Weekday, 4), Is.False, "the last has no next");

            Assert.That(t.MoveBoundary(ServiceDay.Weekday, 1, 30), Is.True, "the morning peak runs to 10:30");
            Assert.That(t.Periods(ServiceDay.Weekday)[1].EndMinute, Is.EqualTo(10 * 60 + 30));
            Assert.That(t.Periods(ServiceDay.Weekday)[2].StartMinute, Is.EqualTo(10 * 60 + 30), "and the next starts then");
            Assert.That(t.MoveBoundary(ServiceDay.Weekday, 0, -60, TimetableEdge.Before), Is.True, "service starts at 5");
            Assert.That(t.Periods(ServiceDay.Weekday)[0].StartMinute, Is.EqualTo(5 * 60));
            Assert.That(t.MoveBoundary(ServiceDay.Weekday, 4, 30), Is.False, "nothing runs past midnight on a day's timetable");
            Assert.That(t.MoveBoundary(ServiceDay.Weekday, 0, 200), Is.False, "a period of 30 minutes is the shortest the next may become");

            t.CopyDay(ServiceDay.Weekday, ServiceDay.Saturday);
            Assert.That(t.Periods(ServiceDay.Saturday), Is.EqualTo(t.Periods(ServiceDay.Weekday)));
            Assert.That(t.SameAs(t.Clone()), Is.True);
            Assert.That(t.SameAs(Timetable.UrbanDefault()), Is.False);
        }

        [Test]
        public void TheDayAndNightPresetRunsEveryTenMinutesByDayAndThirtyAtNight()
        {
            Timetable t = Timetable.Preset(TimetablePreset.DayNight);
            foreach (ServiceDay day in new[] { ServiceDay.Weekday, ServiceDay.Saturday, ServiceDay.Sunday })
            {
                Assert.That(t.HeadwayAt(day, 3 * 60), Is.EqualTo(30 * 60));
                Assert.That(t.HeadwayAt(day, 7 * 60), Is.EqualTo(10 * 60));
                Assert.That(t.HeadwayAt(day, 20 * 60 - 1), Is.EqualTo(10 * 60));
                Assert.That(t.HeadwayAt(day, 20 * 60), Is.EqualTo(30 * 60));
                Assert.That(t.HeadwayAt(day, 24 * 60 - 1), Is.EqualTo(30 * 60));
            }

            Assert.That(t.PeakHeadwaySeconds, Is.EqualTo(10 * 60));
        }

        [Test]
        public void PresetsRunFromFrequentToRural()
        {
            Assert.That(Timetable.Preset(TimetablePreset.Frequent).PeakHeadwaySeconds, Is.EqualTo(300));
            Assert.That(Timetable.Preset(TimetablePreset.Urban).SameAs(Timetable.UrbanDefault()), Is.True);
            Assert.That(Timetable.Preset(TimetablePreset.Suburban).PeakHeadwaySeconds, Is.EqualTo(900));
            Timetable rural = Timetable.Preset(TimetablePreset.Rural);
            Assert.That(rural.Kind, Is.EqualTo(TimetableKind.ClockFace));
            Assert.That(rural.Periods(ServiceDay.Sunday), Is.Empty);
            Assert.That(rural.DepartureMinutes(ServiceDay.Weekday).Count, Is.EqualTo(13));
        }
    }
}
