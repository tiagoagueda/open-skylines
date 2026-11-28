using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using OpenSkylines.Core.Air;

namespace OpenSkylines.Tests
{
    /// <summary>The Unity-free side of airports (issue #219): types, runway geometry, layout, capacity, cost and the book's save.</summary>
    public class AirportTests
    {
        static AirportType Regional => Airports.Type("airport.regional");
        static AirportType International => Airports.Type("airport.international");

        static AirportRunway RunwayOf(AirportType type, float heading, int length, float x = 1000f, float z = -500f) =>
            new AirportRunway(x, z, heading, length, type.RunwayWidthM, 20f, 25f);

        [Test]
        public void TypesAndAircraftAreThere()
        {
            Assert.NotNull(Regional);
            Assert.NotNull(International);
            Assert.AreEqual(2, Airports.Aircraft.Count);
            foreach (AirportType t in Airports.Types)
            {
                Assert.That(t.DefaultRunwayM % Airports.RunwayStepM, Is.EqualTo(0), t.Id);
                Assert.That(t.MinRunwayM % Airports.RunwayStepM, Is.EqualTo(0), t.Id);
                Assert.That(t.MaxRunwayM % Airports.RunwayStepM, Is.EqualTo(0), t.Id);
                Assert.That(t.MinRunwayM, Is.LessThanOrEqualTo(t.DefaultRunwayM));
                Assert.That(t.DefaultRunwayM, Is.LessThanOrEqualTo(t.MaxRunwayM));
            }
        }

        [Test]
        public void RunwayLengthsSnapToWholePiecesWithinTheRange()
        {
            Assert.AreEqual(1_800, Airports.ClampRunway(Regional, 0f));
            Assert.AreEqual(1_860, Airports.ClampRunway(Regional, 1_845f));
            Assert.AreEqual(1_320, Airports.ClampRunway(Regional, 500f));
            Assert.AreEqual(4_020, Airports.ClampRunway(International, 9_000f));
        }

        [Test]
        public void DesignatorsFollowTheHeading()
        {
            Assert.AreEqual("09/27", Airports.RunwayName(87f));
            Assert.AreEqual("36/18", Airports.RunwayName(4f));
            Assert.AreEqual("03/21", RunwayOf(Regional, 33f, 1_800).Name);
            Assert.AreEqual("36", AirportRunway.Designator(-2f));
        }

        [Test]
        public void RunwayEndsFrameAndHeights()
        {
            var r = new AirportRunway(0f, 0f, 90f, 2_000f, 45f, 10f, 30f);
            r.End(0, out float ax, out float az, out float ay);
            r.End(1, out float bx, out float bz, out float by);
            Assert.AreEqual(-1_000f, ax, 0.01f);
            Assert.AreEqual(0f, az, 0.01f);
            Assert.AreEqual(1_000f, bx, 0.01f);
            Assert.AreEqual(10f, ay);
            Assert.AreEqual(30f, by);
            Assert.AreEqual(30f, r.Elevation);
            Assert.AreEqual(1f, r.GradientPct, 1e-4f);
            Assert.AreEqual(20f, r.HeightAt(0f), 1e-4f);
            Assert.AreEqual(270f, r.HeadingFrom(1));
            // Right of east is south.
            r.ToWorld(0f, 100f, out float x, out float z);
            Assert.AreEqual(0f, x, 0.01f);
            Assert.AreEqual(-100f, z, 0.01f);
            r.ToLocal(500f, -40f, out float along, out float right);
            Assert.AreEqual(500f, along, 0.01f);
            Assert.AreEqual(40f, right, 0.01f);
            Assert.IsTrue(r.Contains(900f, 20f));
            Assert.IsFalse(r.Contains(900f, 30f));
            Assert.AreEqual(50f, r.DistanceToCentreLine(1_050f, 0f), 0.01f);

            Runway flight = r.ToFlightRunway();
            Assert.AreEqual(2_000.0, flight.Length, 0.01);
            Assert.AreEqual(30.0, flight.Elevation);
            Assert.AreEqual(-1_000.0, flight.X0, 0.01);
        }

        [Test]
        public void TheProfileMustBeGentleAndEven()
        {
            var flat = new List<float> { 10f, 10f, 10f, 10f };
            Assert.IsNull(Airports.CheckProfile(Regional, 1_800, flat));
            Assert.NotNull(Airports.CheckProfile(Regional, 1_800, new List<float> { 10f, 10f, 40f }));     // 30 m over 1.8 km: 1.7 %
            Assert.NotNull(Airports.CheckProfile(Regional, 1_800, new List<float> { 10f, 20f, 10f }));     // a 10 m hump
            Assert.NotNull(Airports.CheckProfile(Regional, 1_200, flat));                                 // too short
            Assert.IsNull(Airports.CheckProfile(Regional, 1_800, new List<float> { 10f, 15f, 25f }));     // 15 m: 0.8 %, 2.5 m off the grade
        }

        [Test]
        public void TheRunwayDecidesTheAircraft()
        {
            Assert.AreEqual(AircraftClass.Turboprop, Airports.LargestAircraft(Regional, 1_800, 0f).Class);
            Assert.AreEqual(AircraftClass.NarrowBody, Airports.LargestAircraft(Regional, 2_160, 0f).Class);
            // Thin air: 2 160 m is not enough at 600 m up (2 100 + 14 %).
            Assert.AreEqual(AircraftClass.Turboprop, Airports.LargestAircraft(Regional, 2_160, 600f).Class);
            Assert.AreEqual(2_394, Airports.RequiredRunM(Airports.AircraftOf(AircraftClass.NarrowBody), 600f));
            Assert.IsNull(Airports.LargestAircraft(Regional, 1_200, 0f));
        }

        [Test]
        public void CapacityIsTheLeastOfRunwayStandsAndTerminal()
        {
            AirportCapacity small = Airports.Capacity(Regional, 1_800, 0f);
            Assert.AreEqual(AircraftClass.Turboprop, small.Aircraft);
            Assert.AreEqual(56, small.PassengersPerMovement);
            Assert.AreEqual(20 * 56, small.RunwayPassengersPerHour);
            Assert.AreEqual(4 * 120 / 30, small.StandMovementsPerHour);
            Assert.AreEqual(400, small.PassengersPerHour);
            Assert.AreEqual(AirportLimit.Terminal, small.Limit);
            Assert.AreEqual(400L * Airports.BusyHoursPerYear, small.PassengersPerYear);
            Assert.AreEqual(400 * Airports.BusyHoursPerDay, small.PassengersPerDay);

            AirportCapacity large = Airports.Capacity(International, 3_000, 100f);
            Assert.AreEqual(AircraftClass.NarrowBody, large.Aircraft);
            Assert.AreEqual(144, large.PassengersPerMovement);
            Assert.AreEqual(10 * 120 / 45, large.StandMovementsPerHour);
            Assert.AreEqual(1_800, large.PassengersPerHour);
            Assert.AreEqual(13, large.MovementsPerHour);
            Assert.That(large.PassengersPerYear, Is.GreaterThan(5_000_000));

            Assert.AreEqual(0, Airports.Capacity(Regional, 1_000, 0f).PassengersPerHour);
        }

        [Test]
        public void CostAndUpkeep()
        {
            Assert.AreEqual(4_200_000_000L + 550_000L * 1_800, Airports.BuildCostCents(Regional, 1_800));
            Assert.AreEqual(1_000_000L * 250 / 10_000, Airports.UpkeepCentsPerYear(Regional, 1_000_000));
        }

        [Test]
        public void TheLayoutPutsEverythingOnTheTerminalSide()
        {
            foreach (AirportType type in Airports.Types)
            {
                foreach (int side in new[] { 1, -1 })
                {
                    AirportRunway r = RunwayOf(type, 33f, type.DefaultRunwayM);
                    var layout = new AirportLayout(type, r, side);
                    int runwayPieces = 0, thresholds = 0, terminals = 0, bridges = 0;
                    foreach (AirportPiece p in layout.Pieces)
                    {
                        (float along, float across) = layout.Local(p.X, p.Z);
                        Assert.AreEqual(p.Along, along, 0.05f, p.Kind.ToString());
                        Assert.AreEqual(p.Across, across, 0.05f, p.Kind.ToString());
                        Assert.IsTrue(layout.Area.Contains(p.X, p.Z, 0.5f), $"{type.Id} {p.Kind} outside its ground");
                        if (p.OnRunway) runwayPieces++;
                        if (p.Kind == AirportPieceKind.RunwayThreshold) thresholds++;
                        if (p.Kind == AirportPieceKind.Terminal) terminals++;
                        if (p.Kind == AirportPieceKind.JetBridge) bridges++;
                        if (p.Kind == AirportPieceKind.Terminal || p.Kind == AirportPieceKind.Stand) Assert.That(p.Across, Is.GreaterThan(type.TaxiwaySeparationM));
                    }

                    Assert.AreEqual(type.DefaultRunwayM / 60, runwayPieces);
                    Assert.AreEqual(2, thresholds);
                    Assert.AreEqual(1, terminals);
                    Assert.AreEqual(type.JetBridges ? type.ContactStands : 0, bridges);
                    Assert.AreEqual(type.Stands, layout.Stands.Count);

                    // Stands do not overlap each other by more than the contact spacing allows, and noses point at the terminal.
                    for (int i = 1; i < layout.Stands.Count; i++)
                    {
                        (float a0, float _) = layout.Local(layout.Stands[i - 1].X, layout.Stands[i - 1].Z);
                        (float a1, float _) = layout.Local(layout.Stands[i].X, layout.Stands[i].Z);
                        Assert.That(a1 - a0, Is.GreaterThanOrEqualTo(type.ContactSpacingM - 0.01f));
                    }

                    AirportStand s0 = layout.Stands[0];
                    (float _, float stopAcross) = layout.Local(s0.StopX, s0.StopZ);
                    (float _, float standAcross) = layout.Local(s0.X, s0.Z);
                    Assert.That(stopAcross, Is.GreaterThan(standAcross));
                    Assert.AreEqual(layout.AcrossDeg, s0.NoseDeg, 0.01f);

                    // The terminal side follows the side asked for.
                    (float tx, float tz) = layout.Terminal;
                    r.ToLocal(tx, tz, out float _, out float right);
                    Assert.AreEqual(side, Math.Sign(right));
                }
            }
        }

        [Test]
        public void ThresholdBarsFaceOutOfTheRunway()
        {
            var layout = new AirportLayout(Regional, RunwayOf(Regional, 0f, 1_800), 1);
            var ends = new List<AirportPiece>();
            foreach (AirportPiece p in layout.Pieces)
            {
                if (p.Kind == AirportPieceKind.RunwayThreshold) ends.Add(p);
            }

            // Runway heading north: end A to the south. A model's +X faces yaw + 90.
            AirportPiece a = ends[0].Along < 0 ? ends[0] : ends[1];
            AirportPiece b = ends[0].Along < 0 ? ends[1] : ends[0];
            Assert.AreEqual(180f, AirportRunway.NormaliseDegrees(a.YawDeg + 90f), 0.01f);
            Assert.AreEqual(0f, AirportRunway.NormaliseDegrees(b.YawDeg + 90f), 0.01f);
        }

        [Test]
        public void TaxiRoutesRunFromTheStandToTheRunwayEnd()
        {
            var layout = new AirportLayout(International, RunwayOf(International, 120f, 3_000), -1);
            List<(float x, float z)> route = layout.TaxiRoute(2, 0);
            Assert.AreEqual(4, route.Count);
            (float along, float across) = layout.Local(route[3].x, route[3].z);
            Assert.AreEqual(layout.LinkAlongA, along, 0.05f);
            Assert.AreEqual(0f, across, 0.05f);
            (float _, float onTaxiway) = layout.Local(route[1].x, route[1].z);
            Assert.AreEqual(layout.TaxiwayAcross, onTaxiway, 0.05f);
            Assert.AreEqual(0, layout.TaxiRoute(99, 0).Count);
        }

        [Test]
        public void AreasOverlapOnlyWhenTheyMeet()
        {
            var a = new AirportArea(0f, 0f, 0f, 1f, 100f, 1_000f);
            Assert.IsTrue(a.Overlaps(new AirportArea(150f, 0f, 1f, 0f, 100f, 100f)));
            Assert.IsFalse(a.Overlaps(new AirportArea(300f, 0f, 0f, 1f, 100f, 1_000f)));
            Assert.IsTrue(a.Contains(99f, 999f));
            Assert.IsFalse(a.Contains(101f, 0f));
            Assert.AreEqual(4, a.Corners().Length);
        }

        [Test]
        public void TheBookNumbersFindsAndSurvivesASave()
        {
            var book = new AirportBook();
            Airport one = book.Add(new Airport { TypeId = Regional.Id, Runway = RunwayOf(Regional, 33f, 1_800), Side = 1, CostCents = 123, OpenedTick = 77 });
            Airport two = book.Add(new Airport { TypeId = International.Id, Runway = RunwayOf(International, 90f, 3_000, 20_000f, 20_000f), Side = -1 });
            Assert.AreEqual(1, one.Number);
            Assert.AreEqual(2, two.Number);
            Assert.AreSame(one, book.FindAt(1_000f, -500f));
            Assert.AreSame(two, book.FindAt(20_000f, 20_000f));
            Assert.IsNull(book.FindAt(-50_000f, 0f));

            uint before = book.Revision;
            Assert.IsTrue(book.Remove(1));
            Assert.That(book.Revision, Is.Not.EqualTo(before));
            Assert.IsFalse(book.Remove(1));
            book.Add(new Airport { TypeId = Regional.Id, Runway = RunwayOf(Regional, 200f, 1_500), Side = 1 });
            Assert.AreEqual(3, book.All[1].Number, "numbers are never reused");

            var stream = new MemoryStream();
            book.Write(new BinaryWriter(stream));
            var read = new AirportBook();
            stream.Position = 0;
            read.Read(new BinaryReader(stream), AirportBook.SaveVersion);
            Assert.AreEqual(book.Count, read.Count);
            Assert.AreEqual(4, read.NextNumber);
            for (int i = 0; i < book.Count; i++)
            {
                Assert.AreEqual(book.All[i].Number, read.All[i].Number);
                Assert.AreEqual(book.All[i].TypeId, read.All[i].TypeId);
                Assert.AreEqual(book.All[i].Runway, read.All[i].Runway);
                Assert.AreEqual(book.All[i].Side, read.All[i].Side);
                Assert.AreEqual(book.All[i].CostCents, read.All[i].CostCents);
                Assert.AreEqual(book.All[i].OpenedTick, read.All[i].OpenedTick);
            }

            var again = new MemoryStream();
            read.Write(new BinaryWriter(again));
            CollectionAssert.AreEqual(stream.ToArray(), again.ToArray());
        }

        [Test]
        public void AirportsReportThemselvesToFlightsAndAirRoutes()
        {
            var book = new AirportBook();
            Airport a = book.Add(new Airport { TypeId = International.Id, Runway = RunwayOf(International, 90f, 3_000), Side = 1 });
            var fields = new List<Airfield>();
            book.GetAirfields(fields);
            Assert.AreEqual(1, fields.Count);
            Airfield f = fields[0];
            Assert.AreEqual(a.Number, f.Id);
            Assert.AreEqual(1, f.Runways.Count);
            Assert.AreEqual(3_000.0, f.Runways[0].Length, 0.1);
            Assert.AreEqual(International.Stands, f.Stands.Count);
            Assert.AreEqual(2, f.Taxiway.Count);
            Assert.AreEqual(a.Capacity.MovementsPerHour, f.MovementsPerHour);

            var sites = new List<Core.Economy.AirportSite>();
            book.GetSites(sites);
            Assert.AreEqual(1, sites.Count);
            Assert.AreEqual(3_000, sites[0].LongestRunwayM);
            Assert.AreEqual(1, sites[0].Runways);
            Assert.AreEqual(a.Capacity.PassengersPerDay, sites[0].TerminalPassengersPerDay);
        }

        /// <summary>Issue #570: an airport ordered today opens after its construction time; before, it has no flights, routes, staff or upkeep.</summary>
        [Test]
        public void AnAirportOpensAfterItsConstructionTime()
        {
            var book = new AirportBook();
            Assert.That(Regional.ConstructionDays, Is.GreaterThan(0));
            Airport built = book.Add(new Airport { TypeId = Regional.Id, Runway = RunwayOf(Regional, 33f, 1_800), Side = 1 });
            Airport building = book.Add(new Airport { TypeId = International.Id, Runway = RunwayOf(International, 90f, 3_000, 20_000f, 20_000f), Side = 1, OpensDay = 1_000 + International.ConstructionDays });
            Assert.That(book.Advance(1_000), Is.False, "nothing opens or closes on the first day");
            var fields = new List<Airfield>();
            book.GetAirfields(fields);
            Assert.That(fields.ConvertAll(f => f.Id), Is.EqualTo(new long[] { built.Number }), "no flights to a building site");
            var sites = new List<Core.Economy.AirportSite>();
            book.GetSites(sites);
            Assert.That(sites.Count, Is.EqualTo(1));
            var posts = new List<Core.Economy.PublicPost>();
            AirportCharges.AddPosts(book, posts);
            Assert.That(posts.ConvertAll(p => p.Id), Is.EqualTo(new[] { AirportCharges.PostId(built.Number) }));
            long early = AirportCharges.MonthlyCents(book, null);

            uint revision = book.Revision;
            Assert.That(book.Advance(1_000 + International.ConstructionDays - 1), Is.False);
            Assert.That(book.Advance(1_000 + International.ConstructionDays), Is.True, "it opens");
            Assert.That(book.Revision, Is.Not.EqualTo(revision), "so the flights and the routes look again");
            fields.Clear();
            book.GetAirfields(fields);
            Assert.That(fields.Count, Is.EqualTo(2));
            Assert.That(AirportCharges.MonthlyCents(book, null), Is.GreaterThan(early), "its upkeep starts");
            Assert.That(building.IsOpenOn(book.Day), Is.True);
        }

        /// <summary>Issue #570: a save before construction times reads every airport as open; the opening day survives a save.</summary>
        [Test]
        public void OpeningDaysAreSavedAndOldSavesOpenAtOnce()
        {
            var book = new AirportBook();
            book.Add(new Airport { TypeId = Regional.Id, Runway = RunwayOf(Regional, 33f, 1_800), Side = 1, CostCents = 5, OpenedTick = 9, OpensDay = 20_500 });
            var stream = new MemoryStream();
            book.Write(new BinaryWriter(stream));
            stream.Position = 0;
            var read = new AirportBook();
            read.Read(new BinaryReader(stream), AirportBook.SaveVersion);
            Assert.AreEqual(20_500L, read.All[0].OpensDay);

            // Version 1: the same without the opening day.
            var old = new MemoryStream();
            var w = new BinaryWriter(old);
            byte[] all = stream.ToArray();
            w.Write(all, 0, all.Length - sizeof(long));
            old.Position = 0;
            var fromOld = new AirportBook();
            fromOld.Read(new BinaryReader(old), 1);
            Assert.AreEqual(long.MinValue, fromOld.All[0].OpensDay);
            Assert.IsTrue(fromOld.All[0].IsOpenOn(long.MinValue), "open before anything says what day it is");
            Assert.AreEqual(9UL, fromOld.All[0].OpenedTick);
        }

        /// <summary>Issue #570: each landing pays the landing fee for its seats and the passenger charge for those leaving on it.</summary>
        [Test]
        public void LandingsPayTheAirportsCharges()
        {
            AircraftCategory narrow = Airports.Aircraft[Airports.Aircraft.Count - 1];
            Assert.AreSame(narrow, Airports.AircraftOfLength(narrow.LengthM + 0.5));
            (long landing, long passengers) = Airports.LandingCharges(Regional, narrow.Seats);
            Assert.AreEqual(narrow.Seats * Regional.LandingFeeCentsPerSeat, landing);
            Assert.AreEqual((long)narrow.Seats * Airports.LoadFactorPct / 100 * Regional.PassengerChargeCents, passengers);
            Assert.That(passengers, Is.GreaterThan(landing), "passenger charges are most of an airport's income");

            var book = new AirportBook();
            Airport a = book.Add(new Airport { TypeId = Regional.Id, Runway = RunwayOf(Regional, 33f, 1_800), Side = 1 });
            var budget = new Core.Economy.MunicipalBudget(new Core.Economy.FixedFiscalRules(), Core.Calendar.GameCalendar.DefaultStartMs);
            long before = budget.BalanceCents;
            var plane = new Aircraft { AirfieldId = a.Number, Type = new AircraftType { Length = narrow.LengthM } };
            AirportCharges.Book(book, budget, plane);
            AirportCharges.Book(book, budget, new Aircraft { AirfieldId = 99, Type = plane.Type }); // another source's airfield: none of ours
            Assert.AreEqual(before + landing + passengers, budget.BalanceCents);
            Assert.AreEqual(landing, budget.Current.Income[AirportCharges.LandingLine]);
            Assert.AreEqual(passengers, budget.Current.Income[AirportCharges.PassengerLine]);
        }

        /// <summary>Issue #570: an airport's jobs become posts by skill that add up, and their wages join its upkeep.</summary>
        [Test]
        public void AirportStaffArePostsAndTheirWagesAreItsCost()
        {
            int[] posts = AirportCharges.Split(Regional.Jobs, Airports.StaffSkillsMilli);
            Assert.That(posts.Length, Is.EqualTo(Core.Economy.GoodDef.SkillCount));
            Assert.That(posts[0] + posts[1] + posts[2] + posts[3], Is.EqualTo(Regional.Jobs));
            Assert.That(AirportCharges.Split(7, new[] { 1, 1, 1, 0 }), Is.EqualTo(new[] { 3, 2, 2, 0 }), "the remainders go to the lower skills first");

            var book = new AirportBook();
            Airport a = book.Add(new Airport { TypeId = Regional.Id, Runway = RunwayOf(Regional, 33f, 1_800), Side = 1, CostCents = 60_000_000_00 });
            long upkeep = AirportCharges.MonthlyCents(book, null);
            Assert.AreEqual(Airports.UpkeepCentsPerYear(Regional, 60_000_000_00) / 12, upkeep);
            Assert.AreEqual(upkeep + 500_000_00, AirportCharges.MonthlyCents(book, id => id == AirportCharges.PostId(a.Number) ? 500_000_00 : 0));
        }

        /// <summary>Issue #570: the economy hires an open airport's staff from its labour market and pays them; their wages are the airport's cost.</summary>
        [Test]
        public void TheEconomyHiresAnAirportsStaff()
        {
            var catalog = new Core.Economy.GoodsCatalog();
            catalog.Add(new Core.Economy.GoodDef { Id = "grain", Sector = Core.Economy.GoodSector.Primary, Cargo = Core.Economy.CargoClass.Bulk, WorldPriceCents = 230_00 });
            var farm = new Core.Economy.IndustryDef { Id = "farm", LandUse = "agricultural", SkillMixMilli = new[] { 1000, 0, 0, 0 }, StartWorkers = 2 };
            farm.Outputs.Add(new Core.Economy.GoodRate(0, 1000));
            catalog.Add(farm);
            long start = Core.Calendar.GameCalendar.ToMilliseconds(2026, 1, 1);
            var services = new Core.Economy.EconomyServices
            {
                Households = new Core.Economy.SyntheticHouseholds(3000, new Core.Economy.MapPoint(0, 0), 1500, 7),
                Sites = new Core.Economy.VirtualSites(),
            };
            var world = new Core.Economy.EconomyWorld(catalog, new Core.Economy.FixedFiscalRules(), services, 7, start);

            var book = new AirportBook();
            Airport open = book.Add(new Airport { TypeId = Regional.Id, Runway = RunwayOf(Regional, 33f, 1_800, 0f, 0f), Side = 1, CostCents = 60_000_000_00 });
            book.Add(new Airport { TypeId = Regional.Id, Runway = RunwayOf(Regional, 33f, 1_800, 30_000f, 0f), Side = 1, OpensDay = long.MaxValue }); // still being built
            book.Advance(Core.Calendar.GameCalendar.DayNumber(start));
            var posts = new List<Core.Economy.PublicPost>();
            AirportCharges.AddPosts(book, posts);
            Assert.That(posts.Count, Is.EqualTo(1), "only the open airport employs anyone");
            world.SetPublicPosts(posts);

            long now = world.NowMs;
            for (int h = 0; h < 24 * 3; h++) world.Step(now += Core.Economy.EconomyMath.MsPerHour);

            int id = AirportCharges.PostId(open.Number);
            int workers = world.PublicStaff.Workers(id);
            Assert.That(workers, Is.GreaterThan(Regional.Jobs / 2), "most posts are filled within days");
            Assert.That(workers, Is.LessThanOrEqualTo(Regional.Jobs));
            Core.Economy.PublicEmployer employer = world.PublicStaff.Find(id);
            for (int s = 0; s < Core.Economy.GoodDef.SkillCount; s++)
            {
                Assert.That(employer.WorkersAt((Core.Economy.SkillLevel)s), Is.LessThanOrEqualTo(employer.Posts[s]), "no more of a skill than its posts");
            }

            long wages = world.PublicStaff.MonthlyWagesCents(id);
            Assert.That(wages, Is.GreaterThan(0));
            long upkeep = Airports.UpkeepCentsPerYear(Regional, 60_000_000_00) / 12;
            Assert.That(AirportCharges.MonthlyCents(book, world.PublicStaff.MonthlyWagesCents), Is.EqualTo(upkeep + wages), "the airport costs its upkeep and its staff");

            // Closed (removed): its staff are let go.
            book.Remove(open.Number);
            posts.Clear();
            AirportCharges.AddPosts(book, posts);
            world.SetPublicPosts(posts);
            Assert.That(world.PublicStaff.Workers(id), Is.Zero);
        }

        [Test]
        public void EveryModelTheLayoutUsesIsInThePacks()
        {
            string packages = FindPackages();
            Assert.NotNull(packages, "Assets/StreamingAssets/Packages not found");
            var used = new HashSet<string>();
            foreach (AirportType type in Airports.Types)
            {
                foreach (AirportPiece p in new AirportLayout(type, RunwayOf(type, 0f, type.DefaultRunwayM), 1).Pieces) used.Add(p.AssetId);
            }

            foreach (AircraftCategory c in Airports.Aircraft) used.Add(c.AssetId);
            foreach (string id in used)
            {
                string[] parts = id.Split('/');
                Assert.IsTrue(File.Exists(Path.Combine(packages, parts[0], "assets", parts[1], "asset.toml")), id);
            }
        }

        static string FindPackages()
        {
            foreach (string start in new[] { Directory.GetCurrentDirectory(), TestContext.CurrentContext.TestDirectory })
            {
                for (var dir = new DirectoryInfo(start); dir != null; dir = dir.Parent)
                {
                    string p = Path.Combine(dir.FullName, "Assets", "StreamingAssets", "Packages");
                    if (Directory.Exists(p)) return p;
                }
            }

            return null;
        }
    }
}
