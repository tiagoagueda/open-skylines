using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Assets;
using OpenSkylines.Core.Modding;
using OpenSkylines.Core.Transport;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// The Unity-free parts of car parks, bus depots and stops: the catalogue
    /// against its models, the ruleset's costs, and the parking supply that
    /// car trips search.
    /// </summary>
    public class TransportModelTests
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

        [Test]
        public void TheCatalogueMatchesItsModels()
        {
            var errors = new List<string>();
            var assets = new Dictionary<string, AssetDefinition>();
            foreach (string pack in new[] { TransportCatalog.StarterPack, TransportCatalog.TransitPack, TransportCatalog.RailwaysPack })
            {
                using ModPackage package = ModPackage.Open(PackageFolder(pack));
                foreach (AssetDefinition a in AssetDefinition.ReadAll(package, errors)) assets[AssetDefinition.FullId(package.Id, a.Id)] = a;
            }

            Assert.That(errors, Is.Empty);

            foreach (TransportFacilityType type in TransportCatalog.Types)
            {
                Assert.That(assets.ContainsKey(type.AssetId), Is.True, $"{type.Id}: no model {type.AssetId}");
                AssetDefinition a = assets[type.AssetId];
                Assert.That(type.Width, Is.EqualTo(a.WidthMetres).Within(0.01), $"{type.Id} width");
                Assert.That(type.Depth, Is.EqualTo(a.DepthMetres).Within(0.01), $"{type.Id} depth");
                Assert.That(type.Spaces(type.DefaultLevels), Is.EqualTo(a.ParkingSpaces), $"{type.Id} spaces");
                Assert.That(type.BusBays, Is.EqualTo(a.BusBays), $"{type.Id} bus bays");
                Assert.That(type.StopBays, Is.EqualTo(a.StopBays), $"{type.Id} stop bays");
                Assert.That(type.TramBays, Is.EqualTo(a.TramBays), $"{type.Id} tram bays");
                Assert.That(type.Jobs, Is.EqualTo(a.Jobs), $"{type.Id} jobs");
                if (type.IsUnderground)
                {
                    Assert.That(type.DefaultLevels, Is.EqualTo(a.BasementLevels));
                    Assert.That(type.DepthBelowGround(type.DefaultLevels), Is.EqualTo((float)a.UndergroundDepthMetres).Within(0.01));
                }
                else if (type.IsParking)
                {
                    Assert.That(type.DefaultLevels, Is.EqualTo(a.ParkingLevels), $"{type.Id} levels");
                }
            }
        }

        [Test]
        public void UndergroundCarParksHaveAtLeastOneLevelAndChooseHowMany()
        {
            TransportFacilityType under = TransportCatalog.Type("parking.underground");
            Assert.That(under.ClampLevels(0), Is.EqualTo(2), "0 asks for the default");
            Assert.That(under.ClampLevels(-3), Is.EqualTo(2));
            Assert.That(under.ClampLevels(9), Is.EqualTo(TransportCatalog.MaxUndergroundLevels));
            Assert.That(under.Spaces(1), Is.EqualTo(76));
            Assert.That(under.Spaces(3), Is.EqualTo(228));
            Assert.That(under.DepthBelowGround(3), Is.EqualTo(10.5f).Within(1e-4f), "three 3 m levels and the raft");

            TransportFacilityType garage = TransportCatalog.Type("parking.garage");
            Assert.That(garage.ClampLevels(2), Is.EqualTo(5), "a multi-storey car park is as built");
            Assert.That(garage.DepthBelowGround(5), Is.EqualTo(0f));
        }

        [Test]
        public void CostsGrowWithDepthAndGround()
        {
            TransportRules rules = TransportRules.Default();
            TransportFacilityType under = TransportCatalog.Type("parking.underground");
            long one = rules.BuildCostCents(under, 1);
            long two = rules.BuildCostCents(under, 2);
            Assert.That(one, Is.EqualTo(76L * 3_000_000), "€30 000 a bay on the first level");
            Assert.That(two - one, Is.EqualTo(76L * 3_450_000), "the second level is 15 % dearer");
            Assert.That(rules.BuildCostCents(under, 2, 15_000), Is.EqualTo(two * 3 / 2), "bad ground costs half again");

            Assert.That(rules.BuildCostCents(TransportCatalog.Type("parking.surface"), 0), Is.EqualTo(24L * 250_000));
            Assert.That(rules.BuildCostCents(TransportCatalog.Type("bus.depot"), 0), Is.EqualTo(40L * 20_000_000));
            Assert.That(rules.BuildCostCents(TransportCatalog.Type("bus.shelter"), 0), Is.GreaterThan(rules.BuildCostCents(TransportCatalog.Type("bus.stop"), 0)));
            Assert.That(rules.MonthlyUpkeepCents(TransportCatalog.Type("parking.garage"), 0), Is.EqualTo(280L * 40_000 / 12));
        }

        [Test]
        public void OwnersComeFromTheRulesetParts()
        {
            var rules = new TransportRules { BusOwner = TransportOwner.Regional };
            Assert.That(rules.OwnerOf(TransportFacilityKind.BusStop), Is.EqualTo(TransportOwner.Regional));
            Assert.That(rules.OwnerOf(TransportFacilityKind.UndergroundParking), Is.EqualTo(TransportOwner.Municipal));
            Assert.That(TransportRules.RulesetPart(TransportFacilityKind.BusDepot), Is.EqualTo(("transit", "bus")));
            Assert.That(TransportRules.RulesetPart(TransportFacilityKind.SurfaceParking), Is.EqualTo(("parking", "off_street")));
            Assert.That(new TransportRules().Cost("unknown").PerSpaceCents, Is.EqualTo(0));
        }

        [Test]
        public void KerbsHoldOneCarEveryFiveAndAHalfMetres()
        {
            Assert.That(ParkingSupply.KerbSpaces(5.4f), Is.EqualTo(0));
            Assert.That(ParkingSupply.KerbSpaces(55f), Is.EqualTo(10));
            Assert.That(ParkingSupply.KerbSpaces(100f), Is.EqualTo(18));
            Assert.That(ParkingSupply.KerbKey(7, 0), Is.LessThan(0));
            Assert.That(ParkingSupply.KerbKey(7, 1), Is.Not.EqualTo(ParkingSupply.KerbKey(7, 0)));
            Assert.That(ParkingSupply.KerbKey(8, 0), Is.Not.EqualTo(ParkingSupply.KerbKey(7, 0)));
        }

        static ParkingSupply Street()
        {
            var s = new ParkingSupply();
            Reach(s.Add(ParkingPlaceKind.Kerb, ParkingSupply.KerbKey(1, 0), 0, 0, 2));
            Reach(s.Add(ParkingPlaceKind.Kerb, ParkingSupply.KerbKey(1, 1), 60, 0, 2));
            Reach(s.Add(ParkingPlaceKind.CarPark, 100, 300, 0, 24));
            s.Add(ParkingPlaceKind.CarPark, 101, 10, 0, 50);   // no road reaches it
            return s;
        }

        static void Reach(ParkingPlace p) => p.DriveLane = 0;

        [Test]
        public void CarsTakeTheNearestFreeBayTheyCanReach()
        {
            ParkingSupply s = Street();
            Assert.That(s.Capacity, Is.EqualTo(78));
            ParkingPlace first = s.NearestFree(5, 0, 500);
            Assert.That(first.Key, Is.EqualTo(ParkingSupply.KerbKey(1, 0)), "the unreachable car park is nearer but no road leads there");
            Assert.That(s.Reserve(first) && s.Reserve(first), Is.True);
            Assert.That(s.Reserve(first), Is.False, "two bays only");
            Assert.That(s.NearestFree(5, 0, 500).Key, Is.EqualTo(ParkingSupply.KerbKey(1, 1)));
            s.Reserve(s.NearestFree(5, 0, 500));
            s.Reserve(s.NearestFree(5, 0, 500));
            Assert.That(s.NearestFree(5, 0, 200), Is.Null, "the car park is 295 m away");
            Assert.That(s.NearestFree(5, 0, 500).Key, Is.EqualTo(100));

            Assert.That(s.Park(first, reserved: true), Is.True);
            Assert.That((first.Parked, first.Reserved, first.Free), Is.EqualTo((1, 1, 0)));
            Assert.That(s.NearestParked(300, 0, 500), Is.SameAs(first));
            Assert.That(s.Leave(first), Is.True);
            Assert.That(s.Leave(first), Is.False);
        }

        [Test]
        public void TiesGoToTheFirstPlaceAdded()
        {
            var s = new ParkingSupply();
            Reach(s.Add(ParkingPlaceKind.Kerb, -5, 10, 0, 1));
            Reach(s.Add(ParkingPlaceKind.Kerb, -6, -10, 0, 1));
            Assert.That(s.NearestFree(0, 0, 100).Key, Is.EqualTo(-5));
        }

        [Test]
        public void ParkedCarsStayAcrossARebuildAsFarAsTheirPlacesAllow()
        {
            ParkingSupply old = Street();
            ParkingPlace kerb = old.ByKey(ParkingSupply.KerbKey(1, 0));
            old.Park(kerb, false);
            old.Park(kerb, false);
            old.Park(old.ByKey(100), false);

            var now = new ParkingSupply();
            now.Add(ParkingPlaceKind.Kerb, ParkingSupply.KerbKey(1, 0), 0, 0, 1);   // the street lost a bay
            now.Add(ParkingPlaceKind.CarPark, 100, 300, 0, 24);
            Assert.That(now.CarryFrom(old), Is.EqualTo(1));
            Assert.That(now.Parked, Is.EqualTo(2));
            Assert.That(now.Rereserve(100), Is.True);
            Assert.That(now.Rereserve(ParkingSupply.KerbKey(1, 0)), Is.False, "full");
            Assert.That(now.Rereserve(12345), Is.False, "gone");
        }

        /// <summary>A block of flats facing a street along +Z: 20 m wide, 16 m deep, centred at (100, 50), 6 bays in the yard and 30 below.</summary>
        static BuildingBays Flats(ulong id) => new BuildingBays
        {
            Building = id,
            Footprint = new BuildingFootprint(100, 50, 0, 1, 10, 8),
            EntranceX = 100,
            EntranceZ = 70,
            Yard = 6,
            Basement = 30,
        };

        [Test]
        public void BuildingsAddTheirYardAndBasementAsPrivateBays()
        {
            ParkingSupply s = Street();
            (ParkingPlace yard, ParkingPlace basement) = s.AddBuilding(Flats(500));
            Reach(yard);
            Reach(basement);
            Assert.That(yard.Kind, Is.EqualTo(ParkingPlaceKind.Building));
            Assert.That(yard.Capacity, Is.EqualTo(6));
            Assert.That(basement.Capacity, Is.EqualTo(30));
            Assert.That(basement.Basement, Is.True);
            Assert.That(yard.Private && basement.Private, Is.True);
            Assert.That(s.BuildingPlace(500, false), Is.SameAs(yard));
            Assert.That(s.BuildingPlace(500, true), Is.SameAs(basement));
            Assert.That(s.CapacityOf(ParkingPlaceKind.Building), Is.EqualTo(36));

            // Keys never meet a car park's (both come from persistent ids) or a kerb's.
            Assert.That(yard.Key, Is.EqualTo(500L));
            Assert.That(basement.Key, Is.Not.EqualTo(yard.Key));
            Assert.That(basement.Key, Is.GreaterThan(0L));
            Assert.That(ParkingSupply.BuildingKey(500, true), Is.EqualTo(basement.Key));

            // Searches for any free bay pass the building's by: they are its people's.
            ParkingPlace any = s.NearestFree(100, 70, 500);
            Assert.That(any.Private, Is.False);
            Assert.That(s.NearestParked(100, 70, 500), Is.Null);

            // A building without a basement adds only its yard.
            BuildingBays house = Flats(501);
            house.Basement = 0;
            (ParkingPlace houseYard, ParkingPlace none) = s.AddBuilding(house);
            Assert.That(houseYard, Is.Not.Null);
            Assert.That(none, Is.Null);
            Assert.That(s.BuildingPlace(501, true), Is.Null);
        }

        [Test]
        public void ADestinationIsTheBuildingWhoseFootprintHoldsIt()
        {
            var s = new ParkingSupply();
            s.AddBuilding(Flats(7));
            var turned = new BuildingBays
            {
                Building = 8,
                // Facing +X, 40 m along the street, 10 m deep, centred at (200, 50).
                Footprint = new BuildingFootprint(200, 50, 1, 0, 20, 5),
                EntranceX = 210,
                EntranceZ = 50,
                Yard = 4,
            };
            s.AddBuilding(turned);

            Assert.That(s.BuildingAt(100, 50), Is.EqualTo(7UL));
            Assert.That(s.BuildingAt(109, 57), Is.EqualTo(7UL), "a corner of the flats");
            Assert.That(s.BuildingAt(111, 50, margin: 0), Is.EqualTo(0UL), "just beside them");
            Assert.That(s.BuildingAt(200, 68), Is.EqualTo(8UL), "along the turned building's frontage");
            Assert.That(s.BuildingAt(208, 50, margin: 0), Is.EqualTo(0UL), "out in front of it, past its depth");
            Assert.That(s.BuildingAt(400, 400), Is.EqualTo(0UL));

            var footprint = new BuildingFootprint(0, 0, 0, 1, 3, 2);
            Assert.That(footprint.Contains(2.9, 1.9), Is.True);
            Assert.That(footprint.Contains(3.5, 0), Is.False);
            Assert.That(footprint.Contains(3.5, 0, margin: 1), Is.True);
        }

        [Test]
        public void ResidentsCarsStayInTheirBuildingAcrossARebuild()
        {
            var old = new ParkingSupply();
            (ParkingPlace yard, ParkingPlace basement) = old.AddBuilding(Flats(9));
            Assert.That(old.Park(basement, reserved: false), Is.True);
            Assert.That(old.Park(basement, reserved: false), Is.True);
            Assert.That(old.Park(yard, reserved: false), Is.True);

            var now = new ParkingSupply();
            now.AddBuilding(Flats(9));
            Assert.That(now.CarryFrom(old), Is.EqualTo(0));
            Assert.That(now.BuildingPlace(9, true).Parked, Is.EqualTo(2));
            Assert.That(now.BuildingPlace(9, false).Parked, Is.EqualTo(1));

            // Demolished: its cars have nowhere to stay.
            Assert.That(new ParkingSupply().CarryFrom(now), Is.EqualTo(3));
        }
    }
}
