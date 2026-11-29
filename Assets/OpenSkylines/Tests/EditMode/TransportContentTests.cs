using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Air;
using OpenSkylines.Core.Modding;
using OpenSkylines.Core.Transit;
using OpenSkylines.Core.Transport;
using OpenSkylines.Core.Underground;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// Transport types and tunnel profiles as package data (issue #79): the
    /// base game's in core.transport, read whole and as they were in the code,
    /// and mods adding, replacing and breaking types.
    /// </summary>
    public class TransportContentTests
    {
        /// <summary>The base game's facility types, in catalogue order; the counts below follow it.</summary>
        static readonly string[] BaseFacilities =
        {
            "parking.surface", "parking.garage", "parking.underground", "bus.depot", "bus.stop", "bus.shelter", "bus.layby", "bus.interchange",
            "bus.charger", "bus.brt", "tram.depot", "rail.station", "rail.station.main", "rail.station.highspeed", "rail.station.underground",
            "coach.terminal", "rail.depot", "metro.depot.small", "metro.depot", "metro.depot.large", "metro.depot.underground", "lightrail.depot",
            "metro.lightrail.depot", "metro.tram.depot",
            "maglev.depot", "tube.depot", "tube.station", "rail.freight.sidings", "rail.goods.shed",
        };

        static TransportContent Base()
        {
            var errors = new List<string>();
            TransportContent content = TransportContent.LoadBase(errors);
            Assert.That(errors, Is.Empty, string.Join("\n", errors));
            return content;
        }

        static TransportContent Read(string text, out List<string> errors)
        {
            errors = new List<string>();
            TransportContent content = Base();
            content.AddFile("test.toml", text, errors);
            return content;
        }

        [Test]
        public void TheBaseGameHasEveryCatalogue()
        {
            TransportContent c = Base();
            Assert.That(c.Facilities.Count, Is.EqualTo(BaseFacilities.Length));
            Assert.That(c.Ferries.Count, Is.EqualTo(2));
            Assert.That(c.Monorails.Count, Is.EqualTo(2));
            Assert.That(c.CableCars.Count, Is.EqualTo(6), "two gondolas and four ski lifts (#426)");
            Assert.That(c.AirTours.Count, Is.EqualTo(3), "balloons, airships and sightseeing helicopters (#425)");
            Assert.That(c.StreetLifts.Count, Is.EqualTo(2));
            Assert.That(c.Funiculars.Count, Is.EqualTo(2));
            Assert.That(c.Airports.Count, Is.EqualTo(2));
            Assert.That(c.Aircraft.All.Select(a => a.Class), Is.EqualTo(new[] { AircraftClass.Turboprop, AircraftClass.NarrowBody }), "smallest first");
            Assert.That(TransportContent.BaseErrors, Is.Empty, "the types in play read cleanly too");
            Assert.That(TransportContent.BasePackageFolder(), Is.Not.Null);
        }

        [Test]
        public void TheBaseTypesAreAsTheyWereInTheCode()
        {
            TransportContent c = Base();
            Assert.That(c.Facilities.All.Select(t => t.Id), Is.EqualTo(BaseFacilities), "in catalogue order");

            TransportFacilityType surface = c.Facilities.Find("parking.surface");
            Assert.That(surface.Kind, Is.EqualTo(TransportFacilityKind.SurfaceParking));
            Assert.That(surface.Name, Is.EqualTo("Surface car park, 24 spaces"));
            Assert.That(surface.Depth, Is.EqualTo(31.06f));
            Assert.That(surface.DefaultLevels, Is.EqualTo(1), "a field the file leaves out keeps its default");

            TransportFacilityType under = c.Facilities.Find("parking.underground");
            Assert.That((under.DefaultLevels, under.MinLevels, under.MaxLevels, under.LevelHeight), Is.EqualTo((2, 1, 5, 3f)));

            TransportFacilityType charger = c.Facilities.Find("bus.charger");
            Assert.That((charger.OffStreet, charger.ChargerKw, charger.AssetId), Is.EqualTo((true, 450, "core.europe-starter/bus-shelter")));

            TransportFacilityType hs = c.Facilities.Find("rail.station.highspeed");
            Assert.That((hs.PlatformMetres, hs.CostKey, hs.Jobs), Is.EqualTo((400f, "rail_station_highspeed", 6)));
            Assert.That(c.Facilities.Find("rail.station.underground").BelowGround, Is.True);

            TransportFacilityType shed = c.Facilities.Find("rail.goods.shed");
            Assert.That((shed.Kind, shed.Sidings, shed.SidingMetres, shed.LorryGates, shed.SecondsPerWagon, shed.Width, shed.Depth),
                Is.EqualTo((TransportFacilityKind.FreightYard, 1, 60f, 3, 90, 60f, 22.15f)));

            FerryType ropax = c.Ferries.Find(FerryCatalog.RoPax);
            Assert.That((ropax.Cars, ropax.PurchaseCents, ropax.CarFareCents, ropax.DraughtMetres), Is.EqualTo((120, 6_000_000_000L, 1_000L, 4.5f)));
            Assert.That(c.Ferries.Find(FerryCatalog.Passenger).CarriesCars, Is.False);

            MonorailType hanging = c.Monorails.Find(MonorailCatalog.Suspended);
            Assert.That((hanging.Suspended, hanging.TopSpeedMs, hanging.OpenMinute, hanging.CloseMinute, hanging.CrewPerTrain),
                Is.EqualTo((true, 16.7f, 5 * 60 + 30, 23 * 60 + 30, 1)));

            RopewayType tricable = c.CableCars.Find(RopewayCatalog.Tricable);
            Assert.That((tricable.CabinSeats, tricable.MaxSpanMetres, tricable.SagRatio), Is.EqualTo((30, 2500f, 0.04f)));

            AirTourType airship = c.AirTours.Find(AirTourCatalog.AirshipMast);
            Assert.That(airship.Kind, Is.EqualTo(AirTourKind.Airship));
            Assert.That(airship.LaunchMinutes, Is.EqualTo(new[] { 600, 690, 780, 870, 960, 1050 }));
            Assert.That(airship.VehicleAsset, Is.EqualTo("core.europe-vehicles/airship"));
            Assert.That(airship.MastAsset, Is.EqualTo("core.europe-airports/airship-mast"));
            Assert.That(airship.HangarAsset, Is.EqualTo("core.europe-airports/airship-hangar"));
            Assert.That(c.AirTours.Find(AirTourCatalog.BalloonField).MastAsset, Is.Null, "a balloon field has no mast");
            Assert.That(c.AirTours.Find(AirTourCatalog.BalloonField).VehicleAsset, Is.EqualTo("core.europe-vehicles/hot-air-balloon"));

            StreetLiftType lift = c.StreetLifts.Find("lift.panoramic");
            Assert.That((lift.Cabins, lift.SpeedMs, lift.UpkeepBpPerYear), Is.EqualTo((1, 1.6f, 500)));

            FunicularType hill = c.Funiculars.Find("funicular.hill");
            Assert.That((hill.Street, hill.GaugeMm, hill.MaxEarthworksM, hill.CrewPerCar), Is.EqualTo((false, 1000, 20f, 1)), "crew_per_car keeps its default");
            Assert.That(Funiculars.Type("funicular.street").Street, Is.True);

            AirportType international = c.Airports.Find("airport.international");
            Assert.That((international.DefaultRunwayM, international.PrecisionApproach, international.MaxAircraft, international.BuildingsCents, international.RunwayWidthM),
                Is.EqualTo((3000, true, AircraftClass.NarrowBody, 26_000_000_000L, 45f)));
            Assert.That(international.UpkeepBpPerYear, Is.EqualTo(250), "a default the file leaves alone");
            Assert.That(c.Aircraft.Find("turboprop").TakeOffRunM, Is.EqualTo(1_300));

            TunnelProfileFigures f = c.Tunnels;
            Assert.That(new[] { f.LiningShare, f.MinLining, f.AnnulusGap, f.BoxWall, f.HorseshoeLining, f.BoxGallery, f.BoxInnerWall, f.TrolleyWireInTunnel, f.TramWireInTunnel, f.WireSuspension },
                Is.EqualTo(new[] { 0.04f, 0.25f, 0.15f, 1.0f, 0.4f, 1.5f, 0.6f, 4.7f, 4.5f, 0.4f }));
        }

        [Test]
        public void TheCataloguesReadTheTypesInPlay()
        {
            Assert.That(TransportCatalog.Type("bus.depot").BusBays, Is.EqualTo(40));
            Assert.That(TransportCatalog.Type("no.such.type"), Is.Null);
            Assert.That(FerryCatalog.Type(FerryCatalog.RoPax), Is.Not.Null);
            Assert.That(Airports.AircraftOf(AircraftClass.NarrowBody).Seats, Is.EqualTo(180));
            Assert.That(TunnelProfiles.BoxGallery, Is.EqualTo(1.5f));

            TransportContent saved = TransportContent.Current;
            try
            {
                TransportContent modded = Read(@"
catalog = ""facilities""
[""bus.depot""]
name = ""Bus depot, 60 buses""
kind = ""bus-depot""
asset_id = ""core.europe-starter/bus-depot""
cost_key = ""bus_depot""
width = 72.06
depth = 80.0
bus_bays = 60
", out List<string> errors);
                Assert.That(errors, Is.Empty);
                TransportContent.Current = modded;
                Assert.That(TransportCatalog.Type("bus.depot").BusBays, Is.EqualTo(60));
                Assert.That(TransportCatalog.Types.ToList().FindIndex(t => t.Id == "bus.depot"), Is.EqualTo(3), "replaced where it stands");

                TransportContent.Current = null;
                Assert.That(TransportCatalog.Type("bus.depot").BusBays, Is.EqualTo(40), "null goes back to the base game's");
            }
            finally
            {
                TransportContent.Current = saved;
            }
        }

        [Test]
        public void AModAddsTypesAndRetunesTunnels()
        {
            TransportContent c = Read(@"
catalog = ""facilities""

[""someone.bus.stop.double""]
name = ""Double bus stop""
kind = ""bus-stop""
asset_id = ""someone.stops/double""
cost_key = ""bus_shelter""
width = 9.0
depth = 1.65
stop_bays = 2
off_street = true
", out List<string> errors);
            Assert.That(errors, Is.Empty);
            Assert.That(c.Facilities.Count, Is.EqualTo(BaseFacilities.Length + 1));
            Assert.That(c.Facilities.All.Last().Id, Is.EqualTo("someone.bus.stop.double"), "a new id goes at the end");
            Assert.That(c.Facilities.Find("someone.bus.stop.double").IsStop, Is.True);

            c.AddFile("tunnels.toml", "catalog = \"tunnel-profiles\"\n[box]\nwall = 1.2\n", errors);
            Assert.That(errors, Is.Empty);
            Assert.That(c.Tunnels.BoxWall, Is.EqualTo(1.2f));
            Assert.That(c.Tunnels.BoxGallery, Is.EqualTo(1.5f), "the others stay");

            c.AddFile("airports.toml", @"
catalog = ""aircraft""
[""turboprop""]
name = ""Big turboprop""
asset_id = ""core.europe-vehicles/regional-turboprop""
seats = 90
take_off_run_m = 1400
", errors);
            Assert.That(errors, Is.Empty);
            Assert.That(c.Aircraft.All.Select(a => a.Seats), Is.EqualTo(new[] { 90, 180 }));
        }

        [Test]
        public void BrokenTypesAreReportedAndLeftOut()
        {
            TransportContent c = Read(@"
catalog = ""facilities""

[""bad.key""]
name = ""Depot""
kind = ""bus-depot""
asset_id = ""a/b""
cost_key = ""bus_depot""
width = 10.0
depth = 10.0
buses = 4

[""bad.kind""]
name = ""Depot""
kind = ""hangar""
asset_id = ""a/b""
cost_key = ""bus_depot""
width = 10.0
depth = 10.0

[""missing""]
name = ""Depot""
kind = ""bus-depot""

[""negative""]
name = ""Depot""
kind = ""bus-depot""
asset_id = ""a/b""
cost_key = ""bus_depot""
width = 10.0
depth = 10.0
bus_bays = -4

[""levels""]
name = ""Garage""
kind = ""parking-garage""
asset_id = ""a/b""
cost_key = ""parking_garage""
width = 10.0
depth = 10.0
default_levels = 9
max_levels = 3

[""good""]
name = ""Depot""
kind = ""bus-depot""
asset_id = ""a/b""
cost_key = ""bus_depot""
width = 10.0
depth = 10.0
", out List<string> errors);
            Assert.That(errors.Count, Is.EqualTo(5), string.Join("\n", errors));
            Assert.That(errors[0], Does.Contain("bad.key").And.Contain("'buses' is not a key"));
            Assert.That(errors[1], Does.Contain("bad.kind").And.Contain("surface-parking"));
            Assert.That(errors[2], Does.Contain("'asset_id' is needed"));
            Assert.That(errors[3], Does.Contain("bus_bays"));
            Assert.That(errors[4], Does.Contain("levels"));
            Assert.That(c.Facilities.Find("good"), Is.Not.Null, "the rest of the file is read");
            Assert.That(c.Facilities.Find("bad.key"), Is.Null);
            Assert.That(c.Facilities.Count, Is.EqualTo(BaseFacilities.Length + 1));

            var more = new List<string>();
            c.AddFile("x.toml", "[\"a\"]\nname = \"A\"\n", more);
            c.AddFile("y.toml", "catalog = \"boats\"\n", more);
            c.AddFile("z.toml", "catalog = \"tunnel-profiles\"\n[box]\nroof = 1.0\n[wires]\ntram = -1\n", more);
            c.AddFile("w.toml", "catalog = \"aircraft\"\n[\"jumbo\"]\nname = \"Jumbo\"\n", more);
            c.AddFile("v.toml", "catalog = \"facilities\"\n[\"a\"\nname = 1\n", more);
            Assert.That(more.Count, Is.EqualTo(6), string.Join("\n", more));
            Assert.That(more[0], Does.Contain("needs catalog"));
            Assert.That(more[1], Does.Contain("'boats' is unknown"));
            Assert.That(more[2], Does.Contain("roof").And.Contain("wall, gallery, inner_wall"));
            Assert.That(more[3], Does.Contain("tram").And.Contain("above 0"));
            Assert.That(more[4], Does.Contain("named by its class"));
            Assert.That(more[5], Does.StartWith("v.toml: line"));
            Assert.That(c.Tunnels.TramWireInTunnel, Is.EqualTo(4.5f));
        }

        [Test]
        public void AGameLoadsTheBaseFirstThenItsPackages()
        {
            string dir = Path.Combine(Path.GetTempPath(), "os-transport-" + System.Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path.Combine(dir, "transport"));
            try
            {
                File.WriteAllText(Path.Combine(dir, ModManifest.FileName),
                    "id = \"someone.ferries\"\nname = \"Ferries\"\nversion = \"1.0.0\"\ntransport = [\"transport/ferries.toml\", \"transport/missing.toml\"]\n");
                File.WriteAllText(Path.Combine(dir, "transport", "ferries.toml"), @"
catalog = ""ferries""
[""ferry.ropax""]
name = ""Small car ferry""
asset_id = ""core.europe-vehicles/ro-pax-ferry""
passengers = 300
cars = 30
cruise_speed = 7.0
length_metres = 60.0
");
                var errors = new List<string>();
                TransportContent c;
                using (ModPackage mod = ModPackage.Open(dir))
                {
                    c = TransportContent.Load(new[] { mod }, errors);
                }

                Assert.That(errors, Has.Count.EqualTo(1));
                Assert.That(errors[0], Does.StartWith("someone.ferries: transport/missing.toml"));
                Assert.That(c.Facilities.Count, Is.EqualTo(BaseFacilities.Length), "the base game's, though the set leaves core.transport out");
                Assert.That(c.Ferries.Find(FerryCatalog.RoPax).Cars, Is.EqualTo(30));
                Assert.That(c.Ferries.All.Select(f => f.Id), Is.EqualTo(new[] { FerryCatalog.Passenger, FerryCatalog.RoPax }));
                Assert.That(c.Tunnels.Missing(), Is.Empty);
            }
            finally
            {
                Directory.Delete(dir, true);
            }
        }

        [Test]
        public void EveryBaseTypeTheHudListsStatesItsGroup()
        {
            TransportContent c = Base();
            var stated = c.Facilities.All.Select(t => (t.Id, t.Group))
                .Concat(c.Ferries.All.Select(t => (t.Id, t.Group)))
                .Concat(c.Monorails.All.Select(t => (t.Id, t.Group)))
                .Concat(c.CableCars.All.Select(t => (t.Id, t.Group)))
                .Concat(c.AirTours.All.Select(t => (t.Id, t.Group)))
                .Concat(c.StreetLifts.All.Select(t => (t.Id, t.Group)))
                .Concat(c.Funiculars.All.Select(t => (t.Id, t.Group)))
                .Concat(c.Airports.All.Select(t => (t.Id, t.Group)))
                .Concat(c.Helicopters.All.Select(t => (t.Id, t.Group)))
                .ToList();
            Assert.That(stated, Is.Not.Empty);
            Assert.That(stated.Where(s => s.Group == TransportGroup.Auto).Select(s => s.Id), Is.Empty);
        }

        [Test]
        public void ATypeWithoutAGroupTakesItsKinds()
        {
            TransportContent c = Base();
            foreach (TransportFacilityType t in c.Facilities.All)
            {
                var bare = new TransportFacilityType { Kind = t.Kind, Yards = t.Yards };
                // The one the kind cannot tell: a tube station is a rail station like any other.
                Assert.That(TransportGroups.Of(bare), Is.EqualTo(t.Group), t.Id);
            }

            Assert.That(TransportGroups.Of(new FerryType()), Is.EqualTo(TransportGroup.Water));
            Assert.That(TransportGroups.Of(new FunicularType()), Is.EqualTo(TransportGroup.Funiculars));
            Assert.That(TransportGroups.Id(TransportGroup.MetroAndLightRail), Is.EqualTo("metro-and-light-rail"));
        }

        [Test]
        public void APackagesTypeSaysItsGroup()
        {
            TransportContent c = Read("catalog = \"ferries\"\n[\"someone.ferry\"]\nname = \"Barge\"\ngroup = \"buses\"\nasset_id = \"a/b\"\npassengers = 10\ncruise_speed = 5.0\nlength_metres = 20.0\n", out List<string> errors);
            Assert.That(errors, Is.Empty, string.Join("\n", errors));
            Assert.That(c.Ferries.Find("someone.ferry").Group, Is.EqualTo(TransportGroup.Buses));
        }

        [Test]
        public void KeysAreTheFieldNamesInSnakeCase()
        {
            Assert.That(TransportContent.PascalCase("acceleration_ms2"), Is.EqualTo("AccelerationMs2"));
            Assert.That(TransportContent.SnakeCase("EnergyKwhPerTrainKm"), Is.EqualTo("energy_kwh_per_train_km"));
            Assert.That(TransportContent.KebabCase("NarrowBody"), Is.EqualTo("narrow-body"));
        }
    }
}
