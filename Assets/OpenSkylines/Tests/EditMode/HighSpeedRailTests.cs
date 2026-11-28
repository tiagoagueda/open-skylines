using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Transit;
using OpenSkylines.Core.Transport;

namespace OpenSkylines.Tests
{
    /// <summary>High-speed lines and stations (issue #209): the 400 m station, coupled trainsets, which station takes which train.</summary>
    public class HighSpeedRailTests
    {
        static TransitVehicleType T(string id)
        {
            TransitVehicleType t = TransitVehicleCatalog.Type(id);
            Assert.That(t, Is.Not.Null, id);
            return t;
        }

        [Test]
        public void TheHighSpeedStationHasA400MetrePlatformAndItsOwnPrice()
        {
            TransportFacilityType hs = TransportCatalog.Type(RailStations.HighSpeedStation);
            Assert.That(hs, Is.Not.Null);
            Assert.That(hs.Kind, Is.EqualTo(TransportFacilityKind.RailStation));
            Assert.That(hs.IsStop && hs.IsRail, Is.True);
            Assert.That(hs.BelowGround, Is.False);
            Assert.That(hs.PlatformMetres, Is.EqualTo(400f));

            TransportRules rules = TransportRules.Default();
            long main = rules.BuildCostCents(TransportCatalog.Type("rail.station.main"), 0);
            long highSpeed = rules.BuildCostCents(hs, 0);
            Assert.That(highSpeed, Is.GreaterThan(main), "a longer platform costs more");
            Assert.That(rules.MonthlyUpkeepCents(hs, 0), Is.GreaterThan(rules.MonthlyUpkeepCents(TransportCatalog.Type("rail.station.main"), 0)));
        }

        [Test]
        public void TwoCoupledUnitsAreOneTrainTwiceAsLongAndBig()
        {
            TransitVehicleType one = T("highspeed.8car"), two = T("highspeed.8car.x2");
            Assert.That(two.Mode, Is.EqualTo(TransitMode.HighSpeedRail));
            Assert.That(two.Units, Is.EqualTo(2));
            Assert.That(one.Units, Is.EqualTo(1));
            Assert.That(two.Cars, Is.EqualTo(16));
            Assert.That(two.CarsPerUnit, Is.EqualTo(8));
            Assert.That(two.EndCars, Is.EqualTo(2), "each unit has a power car at each end");
            Assert.That(two.LengthMetres, Is.EqualTo(400f));
            Assert.That(two.Seats, Is.EqualTo(2 * one.Seats));
            Assert.That(two.Capacity, Is.EqualTo(2 * one.Capacity));
            Assert.That(two.DoorChannels, Is.EqualTo(2 * one.DoorChannels));
            Assert.That(two.PurchaseCents, Is.EqualTo(2 * one.PurchaseCents));
            Assert.That(two.CostPerKmCents, Is.EqualTo(2 * one.CostPerKmCents).Within(1));
            Assert.That(two.CostPerHourCents, Is.EqualTo(one.CostPerHourCents), "one crew drives both");
            Assert.That(two.CostPerYearCents, Is.GreaterThan(one.CostPerYearCents));
            Assert.That(two.WireWhPerKm, Is.EqualTo(2 * one.WireWhPerKm));
            Assert.That(two.MaxSpeedKmh, Is.EqualTo(one.MaxSpeedKmh));
            Assert.That(two.AccelerationMs2, Is.EqualTo(one.AccelerationMs2));
            Assert.That(two.GaugeMm, Is.EqualTo(one.GaugeMm));
            Assert.That(two.AssetId, Is.EqualTo(one.AssetId));
            Assert.That(two.MiddleAssetId, Is.EqualTo(one.MiddleAssetId));
            Assert.That(two.Spec.PriceEuros, Is.EqualTo(2 * one.Spec.PriceEuros), "the fleet ages both units");
            Assert.That(one.Spec.PriceEuros, Is.EqualTo(30_000_000), "the unit's own spec is left alone");

            Assert.That(TransitVehicleCatalog.Coupled(one, 1, "x", "x"), Is.SameAs(one), "one unit is the unit");
            Assert.That(TransitVehicleCatalog.Coupled(null, 2, "x", "x"), Is.Null);
        }

        [Test]
        public void ANewHighSpeedLineStillStartsWithOneUnit()
        {
            Assert.That(TransitVehicleCatalog.DefaultFor(TransitMode.HighSpeedRail).Id, Is.EqualTo("highspeed.8car"));
            Assert.That(TransitVehicleCatalog.ChoicesFor(TransitMode.HighSpeedRail).Select(t => t.Id), Has.Member("highspeed.8car.x2"));
            Assert.That(TransitVehicleCatalog.Types.Select(t => t.Id).Distinct().Count(), Is.EqualTo(TransitVehicleCatalog.Types.Count));
            Assert.That(TransitVehicleCatalog.Types.All(t => System.Text.Encoding.UTF8.GetByteCount(t.Id) <= TransitVehicleCatalog.MaxIdBytes), Is.True);
        }

        [Test]
        public void ThePresenterFindsEachUnitsEndCars()
        {
            TransitVehicleType two = T("highspeed.8car.x2");
            Assert.That(TransitVehicleCatalog.CarsPerUnit(two.AssetId, 16), Is.EqualTo(8));
            Assert.That(TransitVehicleCatalog.CarsPerUnit(two.AssetId, 8), Is.EqualTo(8), "a single unit");
            Assert.That(TransitVehicleCatalog.CarsPerUnit("core.europe-vehicles/metro-car", 4), Is.EqualTo(4));
            Assert.That(TransitVehicleCatalog.CarsPerUnit(null, 1), Is.EqualTo(1));
        }

        [Test]
        public void TrainsCallOnlyWherePlatformsAreLongEnough()
        {
            TransportFacilityType plain = TransportCatalog.Type("rail.station"), main = TransportCatalog.Type("rail.station.main"),
                hs = TransportCatalog.Type(RailStations.HighSpeedStation);
            TransitVehicleType one = T("highspeed.8car"), two = T("highspeed.8car.x2");

            Assert.That(RailStations.Fits(plain, one), Is.False, "200 m on 160 m");
            Assert.That(RailStations.Fits(main, one), Is.True);
            Assert.That(RailStations.Fits(main, two), Is.False, "400 m on 240 m");
            Assert.That(RailStations.Fits(hs, two), Is.True);
            Assert.That(RailStations.Fits(hs, 400.5f), Is.True, "buffers overhang");
            Assert.That(RailStations.Fits(hs, 401f), Is.False);
            Assert.That(RailStations.Fits(TransportCatalog.Type("bus.stop"), two), Is.True, "no platform to check");
            Assert.That(RailStations.Fits(plain, T("bus.city")), Is.True, "road vehicles have no platforms");

            Assert.That(RailStations.Surface().Select(t => t.Id), Is.EqualTo(new[] { "rail.station", "rail.station.main", "rail.station.highspeed" }));
            Assert.That(RailStations.ShortestFor(100f).Id, Is.EqualTo("rail.station"));
            Assert.That(RailStations.ShortestFor(one.LengthMetres).Id, Is.EqualTo("rail.station.main"));
            Assert.That(RailStations.ShortestFor(two.LengthMetres).Id, Is.EqualTo("rail.station.highspeed"));
            Assert.That(RailStations.ShortestFor(600f), Is.Null);
        }

        [Test]
        public void ImportedLinesGetAStationTheirTrainsFit()
        {
            Assert.That(RailStations.ForMode(TransitMode.HighSpeedRail).Id, Is.EqualTo("rail.station.highspeed"));
            Assert.That(RailStations.ForMode(TransitMode.HeavyRail).Id, Is.EqualTo("rail.station.main"), "a 175 m intercity train");
            Assert.That(RailStations.ForMode(TransitMode.CommuterRail).Id, Is.EqualTo("rail.station"), "a 100 m commuter train");
            Assert.That(RailStations.Fits(RailStations.ForMode(TransitMode.HeavyRail), TransitVehicleCatalog.DefaultFor(TransitMode.HeavyRail)), Is.True);
        }
    }
}
