using System.Collections.Generic;
using NUnit.Framework;
using OpenSkylines.Core.Terrain.Layers;
using OpenSkylines.Core.Transport;

namespace OpenSkylines.Tests
{
    /// <summary>The parking map modes (issue #732): spaces taken round a place, and the walk from the car to a door.</summary>
    public class ParkingLensTests
    {
        const float MaxWalk = 400f;

        static NumberLayer Layer(string name) =>
            new NumberLayerSet(-1000f, -1000f, 2000f, 2000f, 8f)
                .GetOrCreateMetres(name, NumberLayerKind.Derived, ParkingLens.CellMetres, baseline: 0f, min: 0f, max: 100_000f);

        static ParkingPlace Place(ParkingSupply supply, long key, double x, int spaces, int parked = 0,
            ParkingPlaceKind kind = ParkingPlaceKind.Kerb)
        {
            ParkingPlace p = supply.Add(kind, key, x, 0, spaces);
            p.DriveLane = 0;
            for (int i = 0; i < parked; i++) Assert.That(supply.Park(p, reserved: false), Is.True);
            return p;
        }

        [Test]
        public void OccupancyCountsPublicGeneralSpacesNearAndThoseHeld()
        {
            var supply = new ParkingSupply();
            ParkingPlace a = Place(supply, 1, 0, 10, parked: 6);
            Assert.That(supply.Reserve(a), Is.True);
            Place(supply, 2, 100, 10, parked: 1, kind: ParkingPlaceKind.CarPark);
            Place(supply, 3, 20, 4, parked: 4).Use = BayUse.Disabled;
            Place(supply, 4, 900, 10, parked: 10);
            var lens = new ParkingLens(supply, null, MaxWalk);

            ParkingArea here = lens.AreaAt(0f, 0f);
            Assert.That(here.Spaces, Is.EqualTo(20), "reserved kinds of bay and far streets are left out");
            Assert.That(here.Taken, Is.EqualTo(8), "a car on its way holds its space");
            Assert.That(here.SharePercent, Is.EqualTo(40));
            Assert.That(lens.AreaAt(-600f, 0f).Spaces, Is.Zero);
            Assert.That(lens.Totals().Public.Spaces, Is.EqualTo(30));
        }

        [Test]
        public void TheWalkIsToTheNearestFreeSpaceAndNoneBeyondReach()
        {
            var supply = new ParkingSupply();
            Place(supply, 1, 50, 5, parked: 5);
            Place(supply, 2, 200, 5);
            var doors = new List<ParkingDoor> { new ParkingDoor(0f, 0f), new ParkingDoor(-500f, 0f) };
            var lens = new ParkingLens(supply, doors, MaxWalk);

            Assert.That(lens.WalkFrom(doors[0]), Is.EqualTo(200f).Within(0.01f), "the nearer street is full");
            Assert.That(lens.WalkFrom(doors[1]), Is.Null);
            ParkingTotals totals = lens.Totals();
            Assert.That(totals.Doors, Is.EqualTo(2));
            Assert.That(totals.DoorsServed, Is.EqualTo(1));
            Assert.That(totals.UnservedPercent, Is.EqualTo(50));
            Assert.That(totals.MeanWalkMetres, Is.EqualTo(200f).Within(0.01f));
        }

        [Test]
        public void ABuildingsOwnFreeBayComesFirstAndOnlyForIt()
        {
            var supply = new ParkingSupply();
            Place(supply, 1, 100, 5);
            (ParkingPlace yard, _) = supply.AddBuilding(new BuildingBays
            {
                Building = 7, Footprint = new BuildingFootprint(0, 0, 0, 1, 10, 10), EntranceX = 8, EntranceZ = 0, Yard = 1,
            });
            yard.DriveLane = 0;
            var lens = new ParkingLens(supply, null, MaxWalk);

            Assert.That(lens.WalkFrom(new ParkingDoor(0f, 0f, 7)), Is.EqualTo(8f).Within(0.01f));
            Assert.That(lens.WalkFrom(new ParkingDoor(0f, 0f, 8)), Is.EqualTo(100f).Within(0.01f), "a neighbour may not use it");
            Assert.That(lens.Totals().Private.Spaces, Is.EqualTo(1));

            Assert.That(supply.Park(yard, reserved: false), Is.True);
            Assert.That(lens.WalkFrom(new ParkingDoor(0f, 0f, 7)), Is.EqualTo(100f).Within(0.01f), "full: out to the street");
        }

        [Test]
        public void TheLayersColourTheStreetsAndTheDoorsOnly()
        {
            var supply = new ParkingSupply();
            Place(supply, 1, 0, 10);
            var doors = new List<ParkingDoor> { new ParkingDoor(64f, 0f), new ParkingDoor(-800f, 0f) };
            var lens = new ParkingLens(supply, doors, MaxWalk);

            NumberLayer occupancy = Layer(ParkingLens.OccupancyLayerName);
            Assert.That(lens.PaintOccupancy(occupancy), Is.GreaterThan(0));
            Assert.That(occupancy.Nearest(0f, 0f), Is.EqualTo(1f), "an empty street is drawn, as 1");
            Assert.That(occupancy.Nearest(500f, 500f), Is.Zero);

            NumberLayer walk = Layer(ParkingLens.WalkLayerName);
            Assert.That(lens.PaintWalk(walk), Is.GreaterThan(0));
            Assert.That(walk.Nearest(64f, 0f), Is.EqualTo(64f).Within(0.01f));
            Assert.That(walk.Nearest(-800f, 0f), Is.EqualTo(lens.NoSpaceValue));
            Assert.That(walk.Nearest(0f, 300f), Is.Zero);
        }
    }
}
