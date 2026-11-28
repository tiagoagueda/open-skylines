using NUnit.Framework;
using OpenSkylines.Core.Roads.Lanes;

namespace OpenSkylines.Tests
{
    /// <summary>Modal filters' plain rules (issue #168): what each kind stops, and which roads can take one.</summary>
    public class ModalFiltersTests
    {
        [Test]
        public void EachKindStopsItsVehiclesAndIsKnownAgain()
        {
            foreach (ModalFilterKind kind in new[] { ModalFilterKind.None, ModalFilterKind.Bollards, ModalFilterKind.BusGate, ModalFilterKind.Closed })
            {
                Assert.That(ModalFilters.KindOf(ModalFilters.Stops(kind)), Is.EqualTo(kind));
            }

            Assert.That(ModalFilters.Bollards & VehicleMask.Bus, Is.EqualTo(VehicleMask.Bus));
            Assert.That(ModalFilters.Bollards & VehicleMask.Bike, Is.EqualTo(VehicleMask.None));
            Assert.That(ModalFilters.BusGate & VehicleMask.Bus, Is.EqualTo(VehicleMask.None));
            Assert.That(ModalFilters.BusGate & VehicleMask.Lorry, Is.EqualTo(VehicleMask.Lorry));
            Assert.That(ModalFilters.Closed & VehicleMask.Bike, Is.EqualTo(VehicleMask.Bike));
            Assert.That(ModalFilters.KindOf(VehicleMask.Lorry), Is.EqualTo(ModalFilterKind.Custom));
        }

        [Test]
        public void PeopleTramsAndTrainsAreNeverStoppedAndTaxisGoWithCars()
        {
            Assert.That(ModalFilters.Normalize(VehicleMask.Pedestrian | VehicleMask.Tram | VehicleMask.Train), Is.EqualTo(VehicleMask.None));
            Assert.That(ModalFilters.Normalize(VehicleMask.Car), Is.EqualTo(VehicleMask.Car | VehicleMask.Taxi));
            Assert.That(ModalFilters.Normalize(VehicleMask.Taxi), Is.EqualTo(VehicleMask.Car | VehicleMask.Taxi));
        }

        [Test]
        public void TheButtonGoesRoundTheKinds()
        {
            ModalFilterKind kind = ModalFilterKind.None;
            var seen = new System.Collections.Generic.List<ModalFilterKind>();
            for (int i = 0; i < 4; i++)
            {
                kind = ModalFilters.Next(kind);
                seen.Add(kind);
            }

            Assert.That(seen, Is.EqualTo(new[] { ModalFilterKind.Bollards, ModalFilterKind.BusGate, ModalFilterKind.Closed, ModalFilterKind.None }));
            Assert.That(ModalFilters.Next(ModalFilterKind.Custom), Is.EqualTo(ModalFilterKind.None));
        }

        [Test]
        public void ATurnPastAFilterLosesWhatItStops()
        {
            VehicleMask all = VehicleMask.RoadVehicles;
            Assert.That(ModalFilters.Through(all, ModalFilters.BusGate, VehicleMask.None), Is.EqualTo(VehicleMask.Bus | VehicleMask.Bike));
            Assert.That(ModalFilters.Through(all, VehicleMask.None, ModalFilters.Bollards), Is.EqualTo(VehicleMask.Bike));
            Assert.That(ModalFilters.CarriesAny(ModalFilters.Through(all, ModalFilters.Closed, VehicleMask.None)), Is.False);
            Assert.That(ModalFilters.Through(all, VehicleMask.None, VehicleMask.None), Is.EqualTo(all));
        }

        [Test]
        public void OnlyARoadWithTrafficBothWaysTakesAFilter()
        {
            var twoWay = new[] { (LaneType.Sidewalk, LaneDirection.Both), (LaneType.Driving, LaneDirection.Backward), (LaneType.Driving, LaneDirection.Forward) };
            var oneWay = new[] { (LaneType.Sidewalk, LaneDirection.Both), (LaneType.Driving, LaneDirection.Forward), (LaneType.Driving, LaneDirection.Forward) };
            var footpath = new[] { (LaneType.Sidewalk, LaneDirection.Both) };
            Assert.That(ModalFilters.CanFilter(twoWay), Is.True);
            Assert.That(ModalFilters.CanFilter(oneWay), Is.False);
            Assert.That(ModalFilters.CanFilter(footpath), Is.False);
            Assert.That(ModalFilters.CanFilter(null), Is.False);
        }
    }
}
