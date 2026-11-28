using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Assets;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Modding;
using OpenSkylines.Core.Politics.Policies;
using OpenSkylines.Core.Transit;
using OpenSkylines.Core.Transport;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// Bus rapid transit (#421), ride-hailing (#422), autonomous vehicles (#423),
    /// car sharing (#424), passenger helicopters (#425) and tankers (#428):
    /// the content, the rules, mode choice, the fleets and their saves.
    /// </summary>
    public class OnDemandMobilityTests
    {
        static readonly long Y2035 = GameCalendar.ToMilliseconds(2035, 3, 1, 8);
        const long Hour = 3_600_000L;

        static MobilityServiceType RideHail() => new MobilityServiceType
        {
            Id = "t.ride", Name = "Ride", Kind = MobilityKind.RideHail, AvailableYear = 2010, FlagFallCents = 100, PerKmCents = 70, PerMinuteCents = 15,
            MinFareCents = 400, BookingFeeCents = 50, DriversPer10k = 20, DriverHourCents = 1_200,
        };

        static MobilityServiceType Robotaxi() => new MobilityServiceType
        {
            Id = "t.robo", Name = "Robo", Kind = MobilityKind.Robotaxi, AvailableYear = 2030, PerKmCents = 50, FleetPer10k = 10, Electric = true,
        };

        static MobilityServiceType Stations() => new MobilityServiceType
        {
            Id = "t.share", Name = "Share", Kind = MobilityKind.CarShare, AvailableYear = 2000, FlagFallCents = 100, PerMinuteCents = 30,
            StationAsset = "x/station", StationBays = 4, MaxWalkMetres = 500f,
        };

        static MobilityServiceType Floating() => new MobilityServiceType
        {
            Id = "t.float", Name = "Float", Kind = MobilityKind.CarShare, AvailableYear = 2000, PerMinuteCents = 35, FleetPer10k = 50, MaxWalkMetres = 500f,
        };

        static OnDemandPolicy Open => OnDemandPolicy.Of(new OnDemandRules { Autonomous = AutonomousPermit.Driverless });

        // ---------------------------------------------------------------- content

        [Test]
        public void TheBaseContentHasTheNewServicesTankersAndHelicopters()
        {
            var errors = new List<string>();
            TransportContent c = TransportContent.LoadBase(errors);
            Assert.That(errors, Is.Empty, string.Join("\n", errors));
            Assert.That(c.Mobility.All.Select(t => t.Kind), Is.EquivalentTo(new[] { MobilityKind.RideHail, MobilityKind.Robotaxi, MobilityKind.CarShare, MobilityKind.CarShare }));
            Assert.That(c.Mobility.Find("mobility.car-share-stations").StationAsset, Is.EqualTo("core.europe-transit/car-share-station"));
            Assert.That(c.Tankers.Find("tanker.lng").Cargo, Is.EqualTo(PortCargo.Gas));
            Assert.That(c.Tankers.Find("tanker.river").Inland, Is.True);
            Assert.That(c.Helicopters.Find("heli.evtol").Evtol, Is.True);
            Assert.That(c.AirTours.Find(AirTourCatalog.HelicopterTours).Kind, Is.EqualTo(AirTourKind.Helicopter));
            Assert.That(c.Facilities.Find("bus.brt").LevelBoarding && c.Facilities.Find("bus.brt").OffBoardFares, Is.True);
        }

        [Test]
        public void ABrokenMobilityTypeIsRefusedNotBelieved()
        {
            var c = new TransportContent();
            var errors = new List<string>();
            int added = c.AddFile("test", "catalog = \"mobility\"\n[\"x\"]\nname = \"X\"\nkind = \"ride-hail\"\nmax_surge_bp = 5000\n", errors);
            Assert.That(added, Is.EqualTo(0));
            Assert.That(errors.Count, Is.EqualTo(1));
            Assert.That(errors[0], Does.Contain("drivers_per10k"));
        }

        [Test]
        public void TheNewVehiclesMatchTheirModels()
        {
            using ModPackage package = ModPackage.Open(Folder("core.europe-vehicles"));
            var errors = new List<string>();
            Dictionary<string, AssetDefinition> a = AssetDefinition.ReadAll(package, errors).ToDictionary(x => x.Id);
            Assert.That(errors, Is.Empty);
            Assert.That(a["autonomous-shuttle"].Spec.Crew, Is.EqualTo(0));
            Assert.That(a["robotaxi"].Spec.Crew, Is.EqualTo(0));
            Assert.That(a["oil-tanker"].Spec.CargoKind, Is.EqualTo("liquid"));
            Assert.That(a["lng-carrier"].Spec.CargoKind, Is.EqualTo("gas"));
            Assert.That(a["biarticulated-bus"].Passengers, Is.EqualTo(190));
            Assert.That(a["evtol-air-taxi"].Spec.Primary, Is.EqualTo(EnergySource.Battery));
        }

        static string Folder(string id)
        {
            foreach (string start in new[] { TestContext.CurrentContext.TestDirectory, Directory.GetCurrentDirectory() })
            {
                for (string d = Path.GetFullPath(start); d != null; d = Path.GetDirectoryName(d))
                {
                    string candidate = Path.Combine(d, "Assets", "StreamingAssets", "Packages", id);
                    if (Directory.Exists(candidate)) return candidate;
                }
            }

            Assert.Fail($"{id} not found");
            return null;
        }

        // ---------------------------------------------------------------- bus rapid transit (#421)

        [Test]
        public void ABrtStationShortensTheDwell()
        {
            TransitVehicleType bus = TransitVehicleCatalog.Type("bus.biarticulated");
            Assert.That(bus, Is.Not.Null);
            Assert.That(bus.Capacity, Is.GreaterThan(TransitVehicleCatalog.Type("bus.articulated").Capacity));
            StopBerths brt = StopBerths.Of(TransportCatalog.Type("bus.brt"));
            Assert.That(brt.Boarding.LevelBoarding && brt.Boarding.OffBoardFares, Is.True);
            Assert.That(StopBerths.Of(TransportCatalog.Type("bus.shelter")).Boarding.Any, Is.False);
            float kerb = DwellModel.Seconds(bus, 10, 40, 0);
            float station = DwellModel.Seconds(bus, 10, 40, 0, brt.Boarding);
            Assert.That(station, Is.LessThan(kerb * 0.7f), "every door, quicker steps");
            Assert.That(DwellModel.Seconds(bus, 10, 40, 0, default), Is.EqualTo(kerb), "a kerbside stop is as before");
            Assert.That(TransportRules.Default().Cost("brt_station").FixedCents, Is.GreaterThan(TransportRules.Default().Cost("bus_interchange").FixedCents));
        }

        // ---------------------------------------------------------------- autonomous vehicles (#423)

        [Test]
        public void ADriverlessBusPaysSupervisionNotADriverAndIsBannedWhereTheRulesSaySo()
        {
            TransitVehicleType shuttle = TransitVehicleCatalog.Type("bus.autonomous");
            Assert.That(shuttle.Autonomous, Is.True);
            Assert.That(shuttle.CostPerHourCents, Is.EqualTo(TransitVehicleCatalog.RemoteSupervisionCentsPerHour));
            Assert.That(TransitVehicleCatalog.Type("bus.city").Autonomous, Is.False);
            AutonomousPermit before = AutonomousPolicy.CityPermit;
            try
            {
                AutonomousPolicy.CityPermit = AutonomousPermit.Banned;
                Assert.That(TransitVehicleCatalog.Offered(shuttle, Y2035, null), Is.False);
                AutonomousPolicy.CityPermit = AutonomousPermit.Driverless;
                Assert.That(TransitVehicleCatalog.Offered(TransitVehicleCatalog.Type("bus.city"), Y2035, null), Is.True);
            }
            finally
            {
                AutonomousPolicy.CityPermit = before;
            }
        }

        [Test]
        public void SelfDrivingCarsCutParkingTimeOnlyWhereDriverless()
        {
            var rules = new OnDemandRules { PrivateAutonomousFromYear = 2035, PrivateAutonomousBpPerYear = 1_000, PrivateAutonomousMaxBp = 5_000, AutonomousParkFactor = 0.2f };
            Assert.That(rules.PrivateAutonomousBp(2034), Is.EqualTo(0));
            Assert.That(rules.PrivateAutonomousBp(2036), Is.EqualTo(2_000));
            Assert.That(rules.PrivateAutonomousBp(2050), Is.EqualTo(5_000), "at most the cap");
            Assert.That(rules.CarParkFactor(2050, AutonomousPermit.Driverless), Is.EqualTo(0.6f).Within(1e-4));
            Assert.That(rules.CarParkFactor(2050, AutonomousPermit.SafetyOperator), Is.EqualTo(1f));

            var o = new TripOptions { Metres = 5_000, CarAvailable = true, CarSeconds = 600 };
            var p = new ModeChoiceParams();
            float pCar = ModeChoice.Choose(o, p, 0.5).PCar;
            o.Transit = null;
            o.RideHailAvailable = true;
            o.RideHailWaitSeconds = 300;
            o.RideHailFareCents = 1_200;
            float pCarWithRides = ModeChoice.Choose(o, p, 0.5).PCar;
            Assert.That(pCarWithRides, Is.LessThan(pCar), "a ride takes some trips from the car");
            o.CarParkFactor = 0.2f;
            Assert.That(ModeChoice.Choose(o, p, 0.5).PCar, Is.GreaterThan(pCarWithRides), "less time parking makes driving better");
        }

        // ---------------------------------------------------------------- mode choice

        [Test]
        public void WithoutOnDemandEveryDrawFallsAsBefore()
        {
            var o = new TripOptions { Metres = 2_500, CarAvailable = true, CarSeconds = 400, TaxiAvailable = true, TaxiWaitSeconds = 200, TaxiFareCents = 900 };
            var p = new ModeChoiceParams();
            for (double d = 0; d < 1; d += 0.01)
            {
                ModeChoiceResult r = ModeChoice.Choose(o, p, d);
                Assert.That(r.Mode, Is.Not.EqualTo(TripMode.RideHail).And.Not.EqualTo(TripMode.CarShare));
                Assert.That(r.PRideHail + r.PCarShare, Is.EqualTo(0f));
            }

            o.CarShareAvailable = true;
            o.CarShareWalkMetres = 200;
            o.CarShareFareCents = 300;
            ModeChoiceResult last = ModeChoice.Choose(o, p, 0.999999);
            Assert.That(last.Mode, Is.EqualTo(TripMode.CarShare), "the top of the draw falls on the newest mode");
            Assert.That(last.PCarShare, Is.GreaterThan(0f));
        }

        // ---------------------------------------------------------------- ride-hailing (#422)

        [Test]
        public void RideHailingRunsByYearAndPolicyAndSurgesWhenBusy()
        {
            var m = new OnDemandMobility();
            var rules = new OnDemandRules();
            var types = new List<MobilityServiceType> { RideHail(), Robotaxi() };
            OnDemandPolicy banned = Open;
            banned.RideHailCapPer10k = 0;
            banned.Autonomous = AutonomousPermit.Banned;
            m.Update(Y2035, 100_000, types, banned, false);
            Assert.That(m.Services.All(s => s.Vehicles == 0), Is.True, "banned: none on the road");
            Assert.That(m.QuoteRide(3_000, 400, banned, rules, types, 1_000).Ok, Is.False);

            m.Update(Y2035 + 1, 100_000, types, Open, false);
            OnDemandService ride = m.Service("t.ride");
            Assert.That(ride.Vehicles, Is.EqualTo(50), "a quarter of the pool of 200 drivers starts");
            Assert.That(m.Service("t.robo").Vehicles, Is.EqualTo(100));
            RideQuote q = m.QuoteRide(3_000, 400, Open, rules, types, 1_000);
            Assert.That(q.Ok, Is.True);
            Assert.That(q.WaitSeconds, Is.GreaterThan(OnDemandMobility.BookSeconds));

            // A busy hour: more booked than the cars can carry.
            RideQuote r = m.QuoteRide(5_000, 900, Open, rules, new List<MobilityServiceType> { RideHail() }, 1_000);
            for (int i = 0; i < 400; i++) m.BookRide(r, 5_000, 900, 1, Open, types);
            Assert.That(ride.Stats.EmptyMetres, Is.GreaterThan(0), "empty running to the pick-ups");
            long hourStart = Y2035 - Y2035 % Hour;
            m.Update(hourStart + Hour + 1, 100_000, types, Open, false);
            Assert.That(ride.SurgeBp, Is.GreaterThan(10_000), "fares surge when the cars are busy");
            Assert.That(ride.Vehicles, Is.GreaterThan(50), "a well-paid hour brings drivers online");
            Assert.That(ride.Vehicles, Is.LessThanOrEqualTo(200), "never more than the pool");

            OnDemandPolicy capped = Open;
            capped.RideHailCapPer10k = 2;
            m.Update(hourStart + 2 * Hour + 1, 100_000, types, capped, false);
            Assert.That(ride.Vehicles, Is.LessThanOrEqualTo(20), "the cap holds");
        }

        [Test]
        public void TheLevyGoesToTheMunicipality()
        {
            var m = new OnDemandMobility();
            var types = new List<MobilityServiceType> { RideHail() };
            OnDemandPolicy levy = Open;
            levy.LevyCents = 100;
            m.Update(Y2035, 50_000, types, levy, false);
            RideQuote q = m.QuoteRide(2_000, 300, levy, new OnDemandRules(), types, 1_000);
            Assert.That(q.Ok, Is.True);
            m.BookRide(q, 2_000, 300, 3, levy, types);
            Assert.That(m.TakeIncome(), Is.EqualTo(300));
            Assert.That(m.TakeIncome(), Is.EqualTo(0));
        }

        [Test]
        public void ARobotaxiWithASafetyOperatorCostsMore()
        {
            var m = new OnDemandMobility();
            var types = new List<MobilityServiceType> { Robotaxi() };
            m.Update(Y2035, 100_000, types, Open, false);
            var rules = new OnDemandRules();
            long driverless = m.QuoteRide(4_000, 500, Open, rules, types, 1_000).FareCents;
            OnDemandPolicy safety = Open;
            safety.Autonomous = AutonomousPermit.SafetyOperator;
            Assert.That(m.QuoteRide(4_000, 500, safety, rules, types, 1_000).FareCents, Is.GreaterThan(driverless));
        }

        // ---------------------------------------------------------------- car sharing (#424)

        [Test]
        public void SharedCarsMoveBetweenStationsAndPayTheirLicence()
        {
            var m = new OnDemandMobility();
            var types = new List<MobilityServiceType> { Stations() };
            m.SetStations(new[]
            {
                new CarShareSite { Id = 1, TypeId = "t.share", X = 0, Z = 0, Bays = 4 },
                new CarShareSite { Id = 2, TypeId = "t.share", X = 3_000, Z = 0, Bays = 4 },
            });
            m.Update(Y2035, 20_000, types, Open, false);
            Assert.That(m.Station(1).Cars, Is.EqualTo(4), "stocked full");
            Assert.That(m.QuoteCarShare(100, 0, 3_100, 0, 400, false, false, new OnDemandRules(), types, 1_000).Ok, Is.False, "the far end is full");

            m.SetStations(new[]
            {
                new CarShareSite { Id = 1, TypeId = "t.share", X = 0, Z = 0, Bays = 4 },
                new CarShareSite { Id = 2, TypeId = "t.share", X = 3_000, Z = 0, Bays = 6 },
            });
            CarShareQuote q = m.QuoteCarShare(100, 0, 3_100, 0, 400, false, false, new OnDemandRules(), types, 1_000);
            Assert.That(q.Ok, Is.True);
            Assert.That((q.FromStation, q.ToStation), Is.EqualTo((1L, 2L)));
            Assert.That(q.WalkMetres, Is.EqualTo(200f).Within(1e-3));
            Assert.That(m.TakeCarShare(q, 3_000, 400, 3, Y2035, types), Is.EqualTo(2), "as many as the bays free there");
            Assert.That(m.Station(1).Cars, Is.EqualTo(2));
            m.Update(Y2035 + 10 * 60_000, 20_000, types, Open, false);
            Assert.That(m.Station(2).Cars, Is.EqualTo(6), "the cars arrived");
            Assert.That(m.Service("t.share").Stats.Trips, Is.EqualTo(2));

            m.TakeIncome();
            m.Update(Y2035 + 24 * Hour + 1, 20_000, types, Open, false);
            Assert.That(m.TakeIncome(), Is.EqualTo(new OnDemandRules().CarShareLicenceCentsPerYear * 8 / 365), "a day of licences for eight cars");
        }

        [Test]
        public void FreeFloatingCarsNeedTheZoneAtBothEnds()
        {
            var m = new OnDemandMobility();
            var types = new List<MobilityServiceType> { Floating() };
            m.Update(Y2035, 40_000, types, Open, true);
            m.Update(Y2035 + Hour, 40_000, types, Open, true);
            OnDemandService s = m.Service("t.float");
            Assert.That(s.FloatingFree, Is.EqualTo(200));
            var rules = new OnDemandRules();
            Assert.That(m.QuoteCarShare(0, 0, 2_000, 0, 300, true, false, rules, types, 1_000).Ok, Is.False, "left outside the zone");
            CarShareQuote q = m.QuoteCarShare(0, 0, 2_000, 0, 300, true, true, rules, types, 1_000);
            Assert.That(q.Ok, Is.True);
            Assert.That(m.TakeCarShare(q, 2_000, 300, 5, Y2035 + Hour, types), Is.EqualTo(5));
            Assert.That(s.FloatingFree, Is.EqualTo(195));
            m.Update(Y2035 + Hour + 10 * 60_000, 40_000, types, Open, true);
            Assert.That(s.FloatingFree, Is.EqualTo(200), "back in the zone");
        }

        [Test]
        public void SharedCarsNearHomeTakeACarFromSomeHouseholds()
        {
            int fewer = 0;
            for (uint seed = 1; seed <= 2_000; seed++)
            {
                int t = CarShareOwnership.Target(2, true, seed, 250);
                Assert.That(t, Is.EqualTo(CarShareOwnership.Target(2, true, seed, 250)), "the same household always");
                Assert.That(CarShareOwnership.Target(2, false, seed, 250), Is.EqualTo(2), "none in reach: as before");
                if (t == 1) fewer++;
            }

            Assert.That(fewer, Is.InRange(400, 600), "about a quarter");
            Assert.That(CarShareOwnership.Target(0, true, 7, 1000), Is.EqualTo(0));
        }

        [Test]
        public void TheFleetsReplayFromTheirSaveAndRefuseAHostileOne()
        {
            var m = new OnDemandMobility();
            var types = new List<MobilityServiceType> { RideHail(), Stations() };
            m.SetStations(new[] { new CarShareSite { Id = 9, TypeId = "t.share", X = 0, Z = 0, Bays = 4 } });
            m.Update(Y2035, 60_000, types, Open, false);
            m.BookRide(m.QuoteRide(3_000, 400, Open, new OnDemandRules(), types, 1_000), 3_000, 400, 2, Open, types);
            var ms = new MemoryStream();
            m.Write(new BinaryWriter(ms));
            var back = new OnDemandMobility();
            back.Read(new BinaryReader(new MemoryStream(ms.ToArray())));
            var again = new MemoryStream();
            back.Write(new BinaryWriter(again));
            Assert.That(again.ToArray(), Is.EqualTo(ms.ToArray()));
            Assert.That(back.Service("t.ride").Stats.Trips, Is.EqualTo(2));

            byte[] bytes = ms.ToArray();
            // The service count (after five numbers: 8 + 8 + 8 + 8 + 4 bytes) made huge.
            bytes[36] = 0xFF; bytes[37] = 0xFF; bytes[38] = 0xFF; bytes[39] = 0x7F;
            Assert.Throws<InvalidDataException>(() => new OnDemandMobility().Read(new BinaryReader(new MemoryStream(bytes))));
        }

        [Test]
        public void ThePoliciesSetTheRulesAtAPlace()
        {
            PolicyCatalog catalog = PolicyCatalog.WithDefaults();
            var book = new PolicyBook();
            var rules = new OnDemandRules { Autonomous = AutonomousPermit.SafetyOperator };
            Assert.That(PolicyEffects.OnDemandAt(book, catalog, 0, rules).Autonomous, Is.EqualTo(AutonomousPermit.SafetyOperator));
            book.Enact(PolicyDefaults.AutonomousVehicles, 0, 2, 0);
            book.Enact(PolicyDefaults.AutonomousVehicles, 3, 0, 0);
            book.Enact(PolicyDefaults.RideHailCap, 0, 0, 0);
            book.Enact(PolicyDefaults.CarShareZone, 4, 0, 0);
            Assert.That(PolicyEffects.OnDemandAt(book, catalog, 0, rules).Autonomous, Is.EqualTo(AutonomousPermit.Driverless));
            Assert.That(PolicyEffects.OnDemandAt(book, catalog, 3, rules).Autonomous, Is.EqualTo(AutonomousPermit.Banned), "a district's own");
            Assert.That(PolicyEffects.OnDemandAt(book, catalog, 0, rules).Allows(RideHail()), Is.False, "a cap of none bans ride-hailing");
            Assert.That(PolicyEffects.CarShareZone(book, catalog, 4), Is.True);
            Assert.That(PolicyEffects.CarShareZone(book, catalog, 5), Is.False);
            Assert.That(PolicyEffects.AnyCarShareZone(book, catalog), Is.True);
        }

        // ---------------------------------------------------------------- helicopters (#425)

        [Test]
        public void HelicopterShuttlesFlyWhereTheTimeSavedIsWorthTheFare()
        {
            HelicopterServiceType heli = TransportContent.Current.Helicopters.Find("heli.shuttle");
            Assert.That(heli, Is.Not.Null);
            var town = new HeliPad { Id = 1, X = 0, Z = 0, Passengers = true };
            var airport = new HeliPad { Id = 2, X = 20_000, Z = 0, Passengers = true, Airport = true };
            var near = new HeliPad { Id = 3, X = 1_000, Z = 0, Passengers = true };
            Assert.That(HeliShuttles.Refusal(town, near, heli), Is.Not.Null, "too close");
            Assert.That(HeliShuttles.Refusal(town, new HeliPad { Id = 4, X = 20_000, Passengers = false }, heli), Is.Not.Null, "an emergency pad");
            Assert.That(HeliShuttles.TakeUpBp(heli, 20, 15f), Is.EqualTo(0), "slower than driving: nobody");
            HeliShuttleDay day = HeliShuttles.Day(heli, town, airport, 75f, 200_000, 20_000);
            Assert.That(day.Departures, Is.EqualTo(heli.DeparturesPerDay * 2));
            Assert.That(day.Passengers, Is.GreaterThan(0).And.LessThanOrEqualTo(day.Departures * heli.Seats));
            Assert.That(day.AirportPassengers, Is.GreaterThan(0), "it feeds the airport's flights");
            Assert.That(day.Movements, Is.EqualTo(day.Departures * 2));
            Assert.That(day.CostCents, Is.GreaterThan(0));
        }

        [Test]
        public void ARooftopHelipadNeedsAClearApproach()
        {
            Dictionary<string, object> asset = TomlLite.Parse("[helipad]\nheight_m = 100.0\nsize_m = 20.0\n");
            HelipadSpec pad = HelipadSpec.Read("tower", asset);
            Assert.That(pad.HeightM, Is.EqualTo(100.0));
            Assert.That(pad.Passengers, Is.True);
            Assert.Throws<ModException>(() => HelipadSpec.Read("tower", TomlLite.Parse("[helipad]\nsize_m = 2.0\n")));
            Assert.Throws<ModException>(() => HelipadSpec.Read("tower", TomlLite.Parse("[helipad]\nwhat = 1\n")));
            var obstacles = new List<(float x, float z, float top, float radius)>
            {
                (0f, 200f, 150f, 10f),   // on the approach, above the one-in-eight surface (100 + 180 / 8 = 122.5)
                (0f, -400f, 140f, 10f),  // on the departure side, under it (100 + 380 / 8 = 147.5)
                (300f, 0f, 400f, 20f),   // off to the side
            };
            Assert.That(pad.Obstructions(0f, 0f, 0f, obstacles), Is.EqualTo(new[] { 0 }));
        }

        // ---------------------------------------------------------------- second round

        [Test]
        public void ADriverlessLineVehiclePaysASafetyOperatorWhereOneIsRequired()
        {
            TransitVehicleType shuttle = TransitVehicleCatalog.Type("bus.autonomous");
            AutonomousPermit before = AutonomousPolicy.CityPermit;
            try
            {
                AutonomousPolicy.CityPermit = AutonomousPermit.Driverless;
                Assert.That(shuttle.HourCostCents, Is.EqualTo(TransitVehicleCatalog.RemoteSupervisionCentsPerHour));
                var month = new LineMonth { VehicleKm = 0, VehicleHours = 100, Fleet = 0 };
                long driverless = TransitAccounting.OperatorCost(shuttle, month);
                AutonomousPolicy.CityPermit = AutonomousPermit.SafetyOperator;
                Assert.That(shuttle.HourCostCents, Is.EqualTo(TransitVehicleCatalog.CrewCentsPerHour));
                Assert.That(TransitAccounting.OperatorCost(shuttle, month), Is.GreaterThan(driverless));
                Assert.That(TransitVehicleCatalog.Type("bus.city").HourCostCents, Is.EqualTo(TransitVehicleCatalog.Type("bus.city").CostPerHourCents), "a driven bus as before");
            }
            finally
            {
                AutonomousPolicy.CityPermit = before;
            }
        }

        [Test]
        public void CollisionsComeAtTheirRateAndRobotaxisHaveFewer()
        {
            long Crashes(MobilityServiceType t)
            {
                var m = new OnDemandMobility();
                var types = new List<MobilityServiceType> { t };
                m.Update(Y2035, 100_000, types, Open, false);
                RideQuote q = m.QuoteRide(10_000, 900, Open, new OnDemandRules(), types, 1_000);
                for (int i = 0; i < 2_000; i++) m.BookRide(q, 10_000, 900, 50, Open, types);
                Assert.That(m.TakeAccidents(), Is.EqualTo(m.Service(t.Id).Stats.Accidents));
                return m.Service(t.Id).Stats.Accidents;
            }

            MobilityServiceType human = RideHail();
            MobilityServiceType robo = Robotaxi();
            robo.CrashesPerMillionKm = 0.3f;
            long h = Crashes(human), r = Crashes(robo);
            Assert.That(h, Is.GreaterThan(0));
            Assert.That(r, Is.LessThan(h));
            Assert.That(Crashes(RideHail()), Is.EqualTo(h), "the same on every run");
        }

        [Test]
        public void RidesFromNearAPickupZoneWaitThereAndTheDrivesQueueForTheTraffic()
        {
            var m = new OnDemandMobility();
            var types = new List<MobilityServiceType> { RideHail() };
            m.Update(Y2035, 100_000, types, Open, false);
            m.SetPickupZones(new[] { (100f, 0f) });
            var rules = new OnDemandRules();
            RideQuote atZone = m.QuoteRide(3_000, 400, Open, rules, types, 1_000, 0f, 0f);
            RideQuote kerb = m.QuoteRide(3_000, 400, Open, rules, types, 1_000, 1_000f, 0f);
            Assert.That(atZone.AtZone, Is.True);
            Assert.That(atZone.ZoneWalkMetres, Is.EqualTo(100f).Within(1e-3));
            Assert.That(kerb.AtZone, Is.False);
            m.BookRide(atZone, 3_000, 400, 2, Open, types);
            m.BookRide(kerb, 3_000, 400, 3, Open, types);
            Assert.That((m.Service("t.ride").Stats.ZonePickups, m.Service("t.ride").Stats.KerbPickups), Is.EqualTo((2L, 3L)));

            m.QueueDrive(new OnDemandDrive { StartX = 1, FromX = 2, ToX = 3 });
            var ms = new MemoryStream();
            m.Write(new BinaryWriter(ms));
            var back = new OnDemandMobility();
            back.Read(new BinaryReader(new MemoryStream(ms.ToArray())));
            Assert.That(back.Service("t.ride").Stats.KerbPickups, Is.EqualTo(3));
            List<OnDemandDrive> drives = back.TakeDrives();
            Assert.That(drives.Count, Is.EqualTo(1));
            Assert.That(drives[0].ToX, Is.EqualTo(3f));
            Assert.That(back.TakeDrives(), Is.Empty);
        }

        [Test]
        public void SharedElectricCarsChargeAtTheirStations()
        {
            var m = new OnDemandMobility();
            MobilityServiceType share = Stations();
            share.Electric = true;
            var types = new List<MobilityServiceType> { share };
            m.SetStations(new[] { new CarShareSite { Id = 5, TypeId = "t.share", X = 10, Z = 20, Bays = 4 } });
            m.Update(Y2035, 20_000, types, Open, false);
            List<(long station, float x, float z, long watts)> loads = m.StationCharging(types);
            Assert.That(loads.Count, Is.EqualTo(1));
            Assert.That(loads[0].watts, Is.EqualTo(4 * OnDemandMobility.ChargeWattsPerCar));
            share.Electric = false;
            Assert.That(m.StationCharging(types), Is.Empty, "petrol cars draw nothing");
        }

        [Test]
        public void HelicopterLinesFlyTheirDaysAndReplay()
        {
            HelicopterServiceType heli = TransportContent.Current.Helicopters.Find("heli.shuttle");
            var set = new HeliLineSet();
            var town = new HeliPad { Id = 10, X = 0, Z = 0, Passengers = true };
            var airport = new HeliPad { Id = -5, X = 20_000, Z = 0, Passengers = true, Airport = true };
            Assert.That(set.Add("heli.shuttle", town, town, heli, out string why), Is.EqualTo(0));
            Assert.That(why, Is.Not.Null);
            int line = set.Add("heli.shuttle", town, airport, heli, out why);
            Assert.That(line, Is.EqualTo(1), why);
            Assert.That(set.Add("heli.shuttle", airport, town, heli, out _), Is.EqualTo(0), "the same hop twice");
            var pads = new Dictionary<long, HeliPad> { [10] = town, [-5] = airport };
            HeliPad? Pad(long id) => pads.TryGetValue(id, out HeliPad p) ? p : (HeliPad?)null;
            HelicopterServiceType Type(string id) => id == "heli.shuttle" ? heli : null;
            set.Update(Y2035, Pad, (a, b) => 75f, 200_000, 20_000, Type);
            set.Update(Y2035 + 2 * 24 * Hour, Pad, (a, b) => 75f, 200_000, 20_000, Type);
            HeliLine l = set.Line(line);
            Assert.That(l.Stats.Days, Is.EqualTo(2));
            Assert.That(l.Stats.Passengers, Is.GreaterThan(0));
            Assert.That(set.MovementsAt(10), Is.GreaterThan(0));
            set.TakeMoney(out long income, out long cost);
            Assert.That(income, Is.EqualTo(l.Stats.FareCents));
            Assert.That(cost, Is.EqualTo(l.Stats.CostCents));

            pads.Remove(10);
            set.Update(Y2035 + 3 * 24 * Hour, Pad, (a, b) => 75f, 200_000, 20_000, Type);
            Assert.That(l.Flying, Is.False, "its pad went");

            var ms = new MemoryStream();
            set.Write(new BinaryWriter(ms));
            var back = new HeliLineSet();
            back.Read(new BinaryReader(new MemoryStream(ms.ToArray())));
            var again = new MemoryStream();
            back.Write(new BinaryWriter(again));
            Assert.That(again.ToArray(), Is.EqualTo(ms.ToArray()));
            byte[] bytes = ms.ToArray();
            bytes[28] = 0xFF; bytes[29] = 0xFF; bytes[30] = 0xFF; bytes[31] = 0x7F; // the line count, after 4 + 8 + 8 + 8 bytes
            Assert.Throws<InvalidDataException>(() => new HeliLineSet().Read(new BinaryReader(new MemoryStream(bytes))));
        }

        [Test]
        public void TheLiquidTradeFillsTankersAndTheirSpillsReachTheWater()
        {
            TankerType product = TransportContent.Current.Tankers.Find("tanker.product");
            var trade = new TankerTrade();
            TankerSpills.Clear();
            double seconds = trade.Book(3, 10f, 20f, PortCargo.Liquid, 1_000_000, product, 2_000);
            Assert.That(seconds, Is.EqualTo(TankerTrade.VoyageSeconds + TankerTerminals.BerthHours(product, 1_000, 2_000) * 3600.0).Within(1e-6));
            Assert.That(trade.Stats.Calls, Is.EqualTo(0), "not yet a shipload");
            for (int i = 0; i < 44; i++) trade.Book(3, 10f, 20f, PortCargo.Liquid, 1_000_000, product, 2_000);
            Assert.That(trade.Stats.Calls, Is.EqualTo(1), "45 000 t: one tanker");
            Assert.That(trade.Stats.LiquidKg, Is.EqualTo(45_000_000));

            var risky = new TankerType { Id = "risky", Cargo = PortCargo.Liquid, CargoTonnes = 1, SpillsPerMillionCalls = 1_000_000, SpillTonnes = 2, PumpTonnesPerHour = 100 };
            trade.Book(4, 50f, 60f, PortCargo.Liquid, 1_000, risky, 0);
            Assert.That(trade.Stats.Spills, Is.EqualTo(1));
            Assert.That(TankerSpills.Pending, Is.EqualTo(1));
            var spills = new List<OpenSkylines.Core.Utilities.WaterSpill>();
            TankerSpills.AppendTo(spills, 100);
            Assert.That(spills.Count, Is.EqualTo(1));
            Assert.That(spills[0].MlPerS, Is.EqualTo((long)(2 * TankerSpills.SewageMlPerTonne / 100)));
            Assert.That(TankerSpills.Pending, Is.EqualTo(0));

            var ms = new MemoryStream();
            trade.Write(new BinaryWriter(ms));
            var back = new TankerTrade();
            back.Read(new BinaryReader(new MemoryStream(ms.ToArray())));
            Assert.That(back.Stats.Calls, Is.EqualTo(2));
            back.Book(3, 10f, 20f, PortCargo.Liquid, 45_000_000, product, 2_000);
            Assert.That(back.Stats.Calls, Is.EqualTo(3), "the filling tanker carried on");
        }

        // ---------------------------------------------------------------- third round

        [Test]
        public void AMinimumWageForDriversIsPassedOnInTheFares()
        {
            var types = new List<MobilityServiceType> { RideHail() };
            long FareAfterAQuietHour(long minimum)
            {
                var m = new OnDemandMobility();
                OnDemandPolicy p = Open;
                p.MinDriverHourCents = minimum;
                m.Update(Y2035, 100_000, types, p, false);
                RideQuote q = m.QuoteRide(3_000, 400, p, new OnDemandRules(), types, 1_000);
                m.BookRide(q, 3_000, 400, 1, p, types);
                m.Update(Y2035 - Y2035 % Hour + Hour + 1, 100_000, types, p, false);
                return m.QuoteRide(3_000, 400, p, new OnDemandRules(), types, 1_000).FareCents;
            }

            long free = FareAfterAQuietHour(0), floor = FareAfterAQuietHour(1_800);
            Assert.That(floor, Is.GreaterThan(free), "fifty drivers paid for an hour that brought one fare");
            Assert.That(OnDemandPolicy.Of(new OnDemandRules { MinDriverHourCents = 1_500 }).MinDriverHourCents, Is.EqualTo(1_500));
        }

        [Test]
        public void ElectricFreeFloatingCarsAreAsManyAsThePublicChargersServe()
        {
            MobilityServiceType floating = Floating();
            floating.Electric = true;
            var types = new List<MobilityServiceType> { floating };
            int FleetWith(int points)
            {
                var m = new OnDemandMobility { PublicChargePoints = points };
                m.Update(Y2035, 40_000, types, Open, true);
                m.Update(Y2035 + Hour, 40_000, types, Open, true);
                return m.Service("t.float").Vehicles;
            }

            Assert.That(FleetWith(-1), Is.EqualTo(200), "no limit known");
            Assert.That(FleetWith(10), Is.EqualTo(80), "eight cars a charge point");
            Assert.That(FleetWith(0), Is.EqualTo(50), "a quarter by battery swaps");
        }

        [Test]
        public void AHelipadsApproachLimitsTheHeightAround()
        {
            var limits = new OpenSkylines.Core.Terrain.Layers.HeightLimitSet(null);
            (float x0, float z0, float x1, float z1) = HeliShuttles.PadLine(0f, 0f, 0f);
            limits.SetAirport(1UL << 40, OpenSkylines.Core.Terrain.Layers.AerodromeClass.Heliport, 100f, new[] { (x0, z0, x1, z1) });
            Assert.That(limits.LimitAt(0f, 0f), Is.EqualTo(100f).Within(1e-3), "nothing above the pad");
            Assert.That(limits.LimitAt(0f, 412f), Is.EqualTo(150f).Within(0.5f), "one in eight along the approach: 400 m out is 50 m up");
            Assert.That(float.IsPositiveInfinity(limits.LimitAt(1500f, 0f)), Is.True, "off to the side, past the conical surface (#573), no limit");
        }

        [Test]
        public void ChartersFlyOnlyWhatIsBookedAndPadsAreHeard()
        {
            HelicopterServiceType charter = TransportContent.Current.Helicopters.Find("heli.charter");
            Assert.That(charter.Charter, Is.True);
            var town = new HeliPad { Id = 1, X = 0, Z = 0, Passengers = true };
            var airport = new HeliPad { Id = -2, X = 25_000, Z = 0, Passengers = true, Airport = true };
            HeliShuttleDay d = HeliShuttles.Day(charter, town, airport, 120f, 100_000, 5_000);
            Assert.That(d.Passengers, Is.GreaterThan(0));
            Assert.That(d.Departures, Is.LessThan(charter.DeparturesPerDay * 2));
            Assert.That(d.Departures, Is.EqualTo((d.Passengers + charter.Seats - 1) / charter.Seats).Or.EqualTo(charter.DeparturesPerDay * 2));
            Core.Traffic.NoiseLine quiet = HeliShuttles.PadNoise(0f, 0f, 0f, 2, 88f), busy = HeliShuttles.PadNoise(0f, 0f, 0f, 200, 88f);
            Assert.That(busy.PowerDb - quiet.PowerDb, Is.EqualTo(20f).Within(1e-3), "a hundred times the movements, 20 dB");
        }

        [Test]
        public void TankerFiresAreQueuedForTheFireService()
        {
            TankerSpills.Clear();
            var trade = new TankerTrade();
            var burning = new TankerType { Id = "burning", Cargo = PortCargo.Gas, CargoTonnes = 1, FiresPerMillionCalls = 1_000_000, PumpTonnesPerHour = 100 };
            trade.Book(1, 5f, 6f, PortCargo.Gas, 1_000, burning, 0);
            Assert.That(trade.Stats.Fires, Is.EqualTo(1));
            List<(float x, float z)> fires = TankerSpills.TakeFires();
            Assert.That(fires, Is.EqualTo(new[] { (5f, 6f) }));
            Assert.That(TankerSpills.TakeFires(), Is.Empty);
        }

        // ---------------------------------------------------------------- tankers (#428)

        [Test]
        public void TankersBerthAtJettiesTheirWaterTakes()
        {
            PortSpec jetty = PortSpec.Defaults(PortKind.Jetty);
            Assert.That(jetty.Handles, Is.EqualTo(PortCargo.Liquid));
            Assert.That(jetty.ExclusionMetres, Is.GreaterThan(0));
            Assert.That(PortSpec.Defaults(PortKind.TankFarm).Check(), Is.Null);
            Assert.That(PortSpec.CargoName(PortCargo.Gas), Is.EqualTo("gas"));
            PortFacility j = PortSiting.Measure(1, "j", jetty, 40, 80, 0, -40, 0, (x, z) => z > 0 ? 13f : 0f);
            PortFacility farm = PortSiting.Measure(2, "f", PortSpec.Defaults(PortKind.TankFarm), 100, 70, 0, -500, 0, (x, z) => 0f);
            Assert.That(PortSiting.Refusal(farm, (x, z) => z <= 0, null), Is.Null);
            var ports = new PortFacilities();
            ports.SetFacilities(new[] { j, farm });
            PortLine line = ports.LineOf(1);
            Assert.That(line.Tanks, Is.EqualTo(new[] { 2 }), "the farm serves the jetty");
            Assert.That(line.StorageTonnes, Is.EqualTo(100_000.0));
            Assert.That(ports.LineOf(2), Is.SameAs(line));

            var types = TransportContent.Current.Tankers.All;
            TankerType largest = TankerTerminals.Largest(line, PortCargo.Liquid, types);
            Assert.That(largest.Id, Is.EqualTo("tanker.product"), "13 m of water takes the product tanker, not the Aframax");
            Assert.That(TankerTerminals.Largest(line, PortCargo.Gas, types), Is.Null, "an oil jetty takes no gas carrier");
            Assert.That(TankerTerminals.BerthHours(largest, 45_000, 2_000), Is.EqualTo(6 + 22.5).Within(1e-9));
            long calls = TankerTerminals.CallsPerYear(largest, 1_000_000);
            Assert.That(calls, Is.EqualTo(23));
            Assert.That(TankerTerminals.OccupancyBp(largest, 1_000_000, line), Is.InRange(500, 1_000));
            Assert.That(TankerTerminals.ExpectedSpillTonnesPerYear(largest, 1_000_000), Is.EqualTo(15.0).Within(1e-9));
            Assert.That(TankerTerminals.ExpectedSpillTonnesPerYear(types.First(t => t.Id == "tanker.lng"), 1_000), Is.EqualTo(0.0), "LNG does not spill");
            Assert.That(TankerTerminals.Spills(largest, 42), Is.EqualTo(TankerTerminals.Spills(largest, 42)));

            List<int> inside = PortSiting.InExclusionZone(j, new List<(float x, float z)> { (0f, -100f), (2_000f, 0f) });
            Assert.That(inside, Is.EqualTo(new[] { 0 }));
        }

        [Test]
        public void APipelineFromTheTankFarmCarriesTheLandLegWhileItHasRoom()
        {
            var crude = new Core.Economy.GoodDef { Id = "crude_oil", Cargo = Core.Economy.CargoClass.Liquid, MassKgPerUnit = 1_000, Pipeline = "crude" };
            var fuel = new Core.Economy.GoodDef { Id = "fuel", Cargo = Core.Economy.CargoClass.Liquid, MassKgPerUnit = 1_000, Pipeline = "products" };
            var milk = new Core.Economy.GoodDef { Id = "milk", Cargo = Core.Economy.CargoClass.Liquid, MassKgPerUnit = 1_000 };
            var farm = new Core.Economy.MapPoint(0, -500);
            var refinery = new Core.Economy.MapPoint(3_000, -500);
            var pipes = new Core.Economy.OilPipelines();
            Core.Economy.PipelineSegment seg = pipes.Build("oil.crude_300", farm, refinery, 0, out string reason);
            Assert.That(seg, Is.Not.Null, reason);

            int network = TankFarmPipelines.LandLegNetwork(pipes, crude, farm, new Core.Economy.MapPoint(3_100, -450), 1_000_000, 7);
            Assert.That(network, Is.EqualTo(seg.Id), "the refinery is within reach of the line's far end");
            Assert.That(TankFarmPipelines.LandLegNetwork(pipes, fuel, farm, refinery, 1_000_000, 7), Is.EqualTo(-1), "a crude line carries no fuel");
            Assert.That(TankFarmPipelines.LandLegNetwork(pipes, milk, farm, refinery, 1_000_000, 7), Is.EqualTo(-1), "no pipeline carries milk");
            Assert.That(TankFarmPipelines.LandLegNetwork(pipes, crude, farm, new Core.Economy.MapPoint(1_500, -500), 1_000_000, 7), Is.EqualTo(-1), "a line is reached at its ends, not along it");
            Assert.That(TankFarmPipelines.LandLegNetwork(null, crude, farm, refinery, 1_000_000, 7), Is.EqualTo(-1));

            // Capacity by the kind of pipe: 8 000 t a day through a 300 mm crude line.
            Assert.That(TankFarmPipelines.LandLegNetwork(pipes, crude, farm, refinery, 8_000_001, 7), Is.EqualTo(-1), "more than the pipe moves in a day goes by lorry");
            pipes.Carry(network, 7_500_000, 7);
            Assert.That(TankFarmPipelines.LandLegNetwork(pipes, crude, farm, refinery, 1_000_000, 7), Is.EqualTo(-1), "only 500 t of room left today");
            Assert.That(TankFarmPipelines.LandLegNetwork(pipes, crude, farm, refinery, 500_000, 7), Is.EqualTo(network));
            Assert.That(TankFarmPipelines.LandLegNetwork(pipes, crude, farm, refinery, 1_000_000, 8), Is.EqualTo(network), "a new day, the pipe's room again");

            // A wider pipe moves more.
            var wide = new Core.Economy.OilPipelines();
            wide.Build("oil.crude_600", farm, refinery, 0, out _);
            Assert.That(TankFarmPipelines.LandLegNetwork(wide, crude, farm, refinery, 30_000_000, 7), Is.GreaterThanOrEqualTo(0));
        }

        [Test]
        public void TheLandLegsByPipelineAreSavedAndAnOlderSaveHadNone()
        {
            var trade = new TankerTrade();
            trade.Piped(2_000_000);
            trade.Piped(500_000);
            var ms = new MemoryStream();
            trade.Write(new BinaryWriter(ms));
            byte[] bytes = ms.ToArray();
            var back = new TankerTrade();
            back.Read(new BinaryReader(new MemoryStream(bytes)));
            Assert.That(back.Stats.PipedShipments, Is.EqualTo(2));
            Assert.That(back.Stats.PipedKg, Is.EqualTo(2_500_000));

            // Version 2 ended before the port calls' count (none here), version 1 before the pipelines' two counts too.
            var v2 = new TankerTrade();
            v2.Read(new BinaryReader(new MemoryStream(bytes, 0, bytes.Length - 4)), 2);
            Assert.That(v2.Stats.PipedKg, Is.EqualTo(2_500_000));
            var old = new TankerTrade();
            old.Read(new BinaryReader(new MemoryStream(bytes, 0, bytes.Length - 20)), 1);
            Assert.That(old.Stats.PipedKg, Is.EqualTo(0));
            Assert.Throws<InvalidDataException>(() => new TankerTrade().Read(new BinaryReader(new MemoryStream(bytes)), TankerTrade.SaveVersion + 1));
        }

        [Test]
        public void HomesAlreadyInsideASafetyDistanceAreLeftStandingButLoseValueAndEmpty()
        {
            PortSpec spec = PortSpec.Defaults(PortKind.TankFarm);
            PortFacility farm = PortSiting.Measure(2, "f", spec, 100, 70, 0, -500, 0, (x, z) => 0f);
            var all = new[] { farm };
            float reach = (float)(spec.ExclusionMetres + 50);
            Assert.That(TankerSafety.Inside(farm, 0f, -500f + reach - 1f), Is.True);
            Assert.That(TankerSafety.Inside(farm, 0f, -500f + reach + 1f), Is.False);
            Assert.That(TankerSafety.QualityPenaltyAt(all, 10f, -500f), Is.EqualTo(TankerSafety.QualityPenalty));
            Assert.That(TankerSafety.QualityPenaltyAt(all, 5_000f, 0f), Is.EqualTo(0));
            Assert.That(TankerSafety.LandValuePermilleAt(all, 10f, -500f), Is.LessThan(Core.Zoning.Redevelopment.MinLandValuePermille), "nobody redevelops for homes there");
            Assert.That(TankerSafety.LandValuePermilleAt(all, 5_000f, 0f), Is.EqualTo(1000));
            Assert.That(TankerSafety.Sensitive(10, 0f) && TankerSafety.Sensitive(0, 200f) && !TankerSafety.Sensitive(0, 0f), Is.True, "homes and shops mind it, industry does not");
            Assert.That(TankerSafety.InsideAny(null, 0f, 0f), Is.False);

            // A full, new block of flats on good land, outside and inside, month after month.
            int MonthsToAbandon(bool inZone, int landValue)
            {
                var c = new Core.Zoning.AgeingCase
                {
                    ConditionPermille = Core.Zoning.BuildingAgeing.Full, AgeYears = 0, OccupiedPermille = 1000, LandValuePermille = landValue,
                    DemandPermille = 1000, IncentivePermille = 1000, InSafetyZone = inZone,
                };
                for (int month = 1; month <= 600; month++)
                {
                    // The worst roll for an owner who might renovate (0 renovates whenever it may).
                    Core.Zoning.AgeingOutcome o = Core.Zoning.BuildingAgeing.Step(c, 0f, out int after, out bool abandoned);
                    if (o == Core.Zoning.AgeingOutcome.Renovated) return -1;
                    c.ConditionPermille = after;
                    if (abandoned) return month;
                }

                return int.MaxValue;
            }

            Assert.That(MonthsToAbandon(false, 1000), Is.EqualTo(-1), "outside, the owner renovates once it is worn");
            int months = MonthsToAbandon(true, TankerSafety.LandValuePermille);
            Assert.That(months, Is.InRange(8 * 12, 10 * 12), "inside, nobody renovates and it is abandoned in some 8 years");
        }

        [Test]
        public void AShipmentThePipeHasNoRoomForIsSplitBetweenThePipeAndTheLorries()
        {
            var crude = new Core.Economy.GoodDef { Id = "crude_oil", Cargo = Core.Economy.CargoClass.Liquid, MassKgPerUnit = 1_000, Pipeline = "crude" };
            var farm = new Core.Economy.MapPoint(0, -500);
            var refinery = new Core.Economy.MapPoint(3_000, -500);
            var pipes = new Core.Economy.OilPipelines();
            int network = pipes.Build("oil.crude_300", farm, refinery, 0, out _).Id;

            Assert.That(TankFarmPipelines.PipedKg(pipes, crude, farm, refinery, 1_000_000, 3, out int n), Is.EqualTo(1_000_000), "room for all of it");
            Assert.That(n, Is.EqualTo(network));
            pipes.Carry(network, 7_600_000, 3);
            Assert.That(TankFarmPipelines.PipedKg(pipes, crude, farm, refinery, 1_000_000, 3, out n), Is.EqualTo(400_000), "the day's last 400 t by pipe, the rest by lorry");
            pipes.Carry(network, 399_500, 3);
            Assert.That(TankFarmPipelines.PipedKg(pipes, crude, farm, refinery, 1_000_000, 3, out n), Is.EqualTo(0), "half a tonne of room is not worth a part");
            Assert.That(n, Is.EqualTo(-1));
            Assert.That(TankFarmPipelines.PipedKg(pipes, crude, farm, refinery, 400, 3, out n), Is.EqualTo(400), "a small shipment that fits goes whole");
            Assert.That(TankFarmPipelines.PipedKg(pipes, crude, farm, new Core.Economy.MapPoint(1_500, 0), 1_000, 4, out n), Is.EqualTo(0), "off the network");
        }

        [Test]
        public void AnOilFiredPlantOnAProductsLineFromATankFarmBurnsPipedFuel()
        {
            var farm = new Core.Economy.MapPoint(0, -500);
            var plant = new Core.Economy.MapPoint(2_000, -500);
            var gates = new[] { farm };
            Core.Utilities.FacilityType oil = Core.Utilities.UtilityCatalog.Facility("power.oil");
            Assert.That(oil.Fuel, Is.EqualTo(Core.Utilities.PlantFuel.Oil));
            Assert.That(Core.Utilities.PowerPlants.IsDispatched(oil), Is.True);
            long perDay = Core.Utilities.PowerPlants.OilKgPerDay(oil, oil.Capacity);
            Assert.That(perDay, Is.InRange(200_000, 250_000), "40 MW at 38 %: some 220 t of fuel oil a day");

            var products = new Core.Economy.OilPipelines();
            products.Build("oil.products_250", farm, plant, 0, out _);
            Assert.That(TankFarmPipelines.PlantNetwork(products, gates, plant, perDay), Is.GreaterThanOrEqualTo(0));
            Assert.That(TankFarmPipelines.PlantNetwork(products, gates, plant, 6_000_000), Is.EqualTo(-1), "more than a 250 mm line moves in a day");
            Assert.That(TankFarmPipelines.PlantNetwork(products, new[] { new Core.Economy.MapPoint(-5_000, 0) }, plant, perDay), Is.EqualTo(-1), "no tank farm on the line");
            var crude = new Core.Economy.OilPipelines();
            crude.Build("oil.crude_300", farm, plant, 0, out _);
            Assert.That(TankFarmPipelines.PlantNetwork(crude, gates, plant, perDay), Is.EqualTo(-1), "a crude line carries no fuel oil");

            var prices = new Core.Roads.RoadCostRules();
            Assert.That(Core.Utilities.PowerPlants.MeritCentsPerMwh(oil, prices, piped: true), Is.LessThan(Core.Utilities.PowerPlants.MeritCentsPerMwh(oil, prices)), "piped fuel is cheaper");
            Assert.That(Core.Utilities.PowerPlants.MonthFuelCents(oil, 30_000_000, 730, piped: true), Is.LessThan(Core.Utilities.PowerPlants.MonthFuelCents(oil, 30_000_000, 730)));
            var run = new Core.Utilities.FacilityRun { Type = oil, Output = 30_000_000, FuelPiped = true };
            Assert.That(Core.Utilities.UtilityCosts.FacilityMonth(run).FuelCents,
                Is.EqualTo((long)System.Math.Round(Core.Utilities.PowerPlants.MonthFuelCents(oil, 30_000_000, Core.Utilities.UtilityCosts.HoursPerMonth, true))));
        }

        [Test]
        public void ARegasificationTerminalFeedsTheGasGridOnlyByAnLngJetty()
        {
            Core.Utilities.FacilityType terminal = Core.Utilities.UtilityCatalog.Facility(Core.Utilities.Regasification.TypeId);
            Assert.That(terminal.Kind, Is.EqualTo(Core.Networks.UtilityKind.Gas));
            Assert.That(terminal.Role, Is.EqualTo(Core.Utilities.FacilityRole.Producer));
            Assert.That(Core.Utilities.Regasification.Capacity(terminal, true), Is.EqualTo(terminal.Capacity));
            Assert.That(Core.Utilities.Regasification.Capacity(terminal, false), Is.Zero, "no LNG jetty in reach, no gas");
            Assert.That(Core.Utilities.Regasification.Capacity(Core.Utilities.UtilityCatalog.Facility("gas.city_gate"), true), Is.Zero);
            Assert.That(Core.Utilities.Regasification.LngKg(13_500_000, 3_600_000), Is.EqualTo(1_000), "13.5 MW for an hour: a tonne of LNG");
            Assert.That(Core.Utilities.Regasification.MeritCentsPerMwh, Is.GreaterThan(0), "after the city gate");
            Assert.That(Core.Utilities.UtilityCosts.FacilityMonth(new Core.Utilities.FacilityRun { Type = terminal, Output = 1_000_000 }).FuelCents, Is.GreaterThan(0), "the LNG is bought");

            var lng = new TankerType { Id = "t.lng", Cargo = PortCargo.Gas, CargoTonnes = 1, DraughtM = 5, LengthM = 10, PumpTonnesPerHour = 100 };
            PortSpec spec = PortSpec.Defaults(PortKind.Jetty);
            spec.Handles = PortCargo.Gas;
            PortFacility near = PortSiting.Measure(1, "lng", spec, 40, 80, 0, -40, 0, (x, z) => z > 0 ? 13f : 0f);
            PortFacility oilJetty = PortSiting.Measure(2, "oil", PortSpec.Defaults(PortKind.Jetty), 40, 80, 500, -40, 0, (x, z) => z > 0 ? 13f : 0f);
            var ports = new PortFacilities();
            ports.SetFacilities(new[] { near, oilJetty });
            var types = new[] { lng };
            PortLine found = TankerTerminals.LngJettyNear(ports.Lines, types, 300f, -600f, 2_000f);
            Assert.That(found, Is.Not.Null);
            Assert.That(found.Id, Is.EqualTo(ports.LineOf(1).Id), "the gas jetty, not the oil one nearer");
            Assert.That(TankerTerminals.LngJettyNear(ports.Lines, types, 5_000f, 0f, 2_000f), Is.Null, "too far");

            // The LNG it sends out comes in by tanker: shiploads are port calls, kept for drawing the ships.
            var trade = new TankerTrade();
            TankerSpills.Clear();
            trade.Book(found.Id, found.X, found.Z, PortCargo.Gas, 2_500, lng, 100, 1_000_000);
            Assert.That(trade.Stats.Calls, Is.EqualTo(2));
            Assert.That(trade.Stats.GasKg, Is.EqualTo(2_500));
            Assert.That(trade.Calls.Count, Is.EqualTo(2));
            Assert.That(trade.Calls[0].AtMs, Is.EqualTo(1_000_000));
            TankerSpills.Clear();
        }

        [Test]
        public void TankersAreDrawnComingInAlongsideAndLeavingAndTheirCallsAreSaved()
        {
            var call = new TankerPortCall(3, 10f, 20f, "tanker.product", 10_000_000);
            double approachMs = TankerTrade.ApproachHours * 3_600_000.0;
            Assert.That(TankerTrade.ShipAt(call, 10, 10_000_000 - (long)approachMs - 1_000, out _, out _), Is.False, "not yet on the map");
            Assert.That(TankerTrade.ShipAt(call, 10, 10_000_000 - (long)(approachMs / 2), out double coming, out bool leaving), Is.True);
            Assert.That(coming, Is.EqualTo(TankerTrade.ApproachMetres / 2).Within(1.0));
            Assert.That(leaving, Is.False);
            Assert.That(TankerTrade.ShipAt(call, 10, 10_000_000 + 5 * 3_600_000L, out double alongside, out leaving), Is.True);
            Assert.That(alongside, Is.EqualTo(0.0), "pumping at the berth");
            Assert.That(TankerTrade.ShipAt(call, 10, 10_000_000 + 10 * 3_600_000L + (long)(approachMs / 4), out double going, out leaving), Is.True);
            Assert.That(leaving, Is.True);
            Assert.That(going, Is.EqualTo(TankerTrade.ApproachMetres / 4).Within(1.0));
            Assert.That(TankerTrade.ShipAt(call, 10, 10_000_000 + 11 * 3_600_000L + (long)approachMs, out _, out _), Is.False, "gone");

            var risky = new TankerType { Id = "small", Cargo = PortCargo.Liquid, CargoTonnes = 1, PumpTonnesPerHour = 100 };
            var trade = new TankerTrade();
            TankerSpills.Clear();
            for (int i = 0; i < TankerTrade.MaxCalls + 5; i++) trade.Book(7, 1f, 2f, PortCargo.Liquid, 1_000, risky, 0, i * 1_000L);
            Assert.That(trade.Calls.Count, Is.EqualTo(TankerTrade.MaxCalls), "only the latest are kept");
            Assert.That(trade.Calls[0].AtMs, Is.EqualTo(5_000L));
            var ms = new MemoryStream();
            trade.Write(new BinaryWriter(ms));
            var back = new TankerTrade();
            back.Read(new BinaryReader(new MemoryStream(ms.ToArray())));
            Assert.That(back.Calls.Count, Is.EqualTo(TankerTrade.MaxCalls));
            Assert.That(back.Calls[TankerTrade.MaxCalls - 1].AtMs, Is.EqualTo(trade.Calls[TankerTrade.MaxCalls - 1].AtMs));
            Assert.That(back.Calls[0].TypeId, Is.EqualTo("small"));
            TankerSpills.Clear();
        }
    }
}
