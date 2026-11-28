using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Underground;
using OpenSkylines.Core.Utilities;
using Vector2 = System.Numerics.Vector2;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// Issue #572: how a dig below the water table is kept dry (the player's
    /// mitigation), what settlement and flooding cost and damage, and where an
    /// underground mall's stairs come up. Pure; runs in Unity and with
    /// <c>dotnet test DotNet/OpenSkylines.Pure.sln</c>.
    /// </summary>
    public class GroundDamageTests
    {
        sealed class FlatGround : IGroundwaterGeology
        {
            public long GroundMm(float x, float z) => 50_000;
            public long NaturalTableMm(float x, float z) => 45_000;
            public long BoreholeYieldMlPerS(float x, float z, int depthM) => 15_000;
            public int RechargePermille(float x, float z) => 250;
        }

        const long Day = 86_400;
        const long Hour = 3_600;

        static GroundwaterField Field() => GroundwaterField.Create(-2000, -2000, 4000, 4000, new FlatGround());

        static WorksSite Dig(float bottomY, GroundMitigation mitigation, long buildSecondsLeft = 0, bool powered = true, bool cityPays = false,
            ulong key = 7, float x = 0f, float area = 400f, float perimeter = 80f) => new WorksSite
        {
            Key = key,
            Kind = cityPays ? UndergroundKind.Station : UndergroundKind.Foundation,
            X = x,
            Z = 0f,
            BottomY = bottomY,
            AreaM2 = area,
            PerimeterM = perimeter,
            BuildSecondsLeft = buildSecondsLeft,
            Powered = powered,
            Mitigation = mitigation,
            CityPays = cityPays,
        };

        static List<WorksEvent> Run(GroundwaterWorks works, GroundwaterField field, ISettlementGeology geo, long seconds, long step,
            IReadOnlyList<WorksSite> sites, List<GroundwaterFlux> wells = null, List<long> bills = null)
        {
            var events = new List<WorksEvent>();
            for (long t = 0; t < seconds; t += step)
            {
                var pumping = new List<GroundwaterFlux>();
                if (wells != null) pumping.AddRange(wells);
                works.Pump(step, field, geo, sites, pumping);
                events.AddRange(works.Events);
                bills?.Add(works.RepairCents);
                field.Step(step, 0, pumping, null, null);
                works.Settle(step, field, geo);
            }

            return events;
        }

        // ---- the rules ----

        [Test]
        public void EachMitigationWallsPaysAndDrawsAsItSays()
        {
            Assert.That(GroundMitigations.Walled(GroundMitigation.Auto, 5_000, 10_000), Is.True, "deep in sand the ground calls for a wall");
            Assert.That(GroundMitigations.Walled(GroundMitigation.Auto, 2_000, 10_000), Is.False);
            Assert.That(GroundMitigations.Walled(GroundMitigation.Dewatering, 5_000, 10_000), Is.False, "pumped open whatever the ground");
            Assert.That(GroundMitigations.Walled(GroundMitigation.DiaphragmWall, 1_000, 10), Is.True);
            Assert.That(GroundMitigations.NetDrawPermille(GroundMitigation.RechargeWells), Is.EqualTo(1000 - GroundMitigations.RechargePermille));
            Assert.That(GroundMitigations.NetDrawPermille(GroundMitigation.Dewatering), Is.EqualTo(1000));
            Assert.That(GroundMitigations.Seeps(GroundMitigation.Tanked), Is.False);
            Assert.That(GroundMitigations.Seeps(GroundMitigation.Auto), Is.True);

            Assert.That(GroundMitigations.PremiumBp(GroundMitigation.DiaphragmWall, 0, 10_000), Is.Zero, "above the table nothing is needed");
            Assert.That(GroundMitigations.PremiumBp(GroundMitigation.Auto, 5_000, 10_000), Is.EqualTo(GroundMitigations.WallPremiumBp));
            Assert.That(GroundMitigations.PremiumBp(GroundMitigation.Dewatering, 5_000, 10_000), Is.Zero, "the cheap way");
            Assert.That(GroundMitigations.WithPremium(1_000_000, GroundMitigation.Tanked, 1_000, 10), Is.EqualTo(1_100_000));
            Assert.That(GroundMitigations.IsKnown((GroundMitigation)200), Is.False);
        }

        [Test]
        public void DamageComesFromTheWholeSinkingOrOneSideSinkingMore()
        {
            Assert.That(GroundwaterWorks.DamageClassOf(30_000, 30_000, 20f), Is.EqualTo(SettlementClass.Slight), "30 mm all over: hairline cracks");
            Assert.That(GroundwaterWorks.DamageClassOf(15_000, 15_000, 20f), Is.EqualTo(SettlementClass.None), "settling evenly is harmless");
            Assert.That(GroundwaterWorks.DamageClassOf(50_000, 0, 20f), Is.EqualTo(SettlementClass.Moderate), "50 mm moderate overall");
            Assert.That(GroundwaterWorks.DifferentialClassOf(50_000, 20f), Is.EqualTo(SettlementClass.Slight), "1/400 cracks walls");
            Assert.That(GroundwaterWorks.DifferentialClassOf(100_000, 20f), Is.EqualTo(SettlementClass.Moderate), "1/200");
            Assert.That(GroundwaterWorks.DifferentialClassOf(200_000, 20f), Is.EqualTo(SettlementClass.Severe), "1/100 is structural");
            Assert.That(GroundwaterWorks.DamageClassOf(40_000, 20_000, 400f), Is.EqualTo(SettlementClass.Slight), "over a long work a small difference does nothing");
            Assert.That(GroundwaterWorks.RepairCentsPerM2(SettlementClass.Severe), Is.GreaterThan(GroundwaterWorks.RepairCentsPerM2(SettlementClass.Moderate)));
        }

        // ---- the choices in the ground ----

        [Test]
        public void RechargeWellsKeepTheTableUpWhereOpenPumpingDrawsItDown()
        {
            long TableNear(GroundMitigation m)
            {
                GroundwaterField field = Field();
                var works = new GroundwaterWorks(field);
                var geo = new StandInSettlement();
                Run(works, field, geo, 600, 600, new WorksSite[0]);
                Run(works, field, geo, 10 * Day, Hour, new[] { Dig(40f, m, buildSecondsLeft: 60 * Day) });
                Assert.That(works.PumpedMlPerS, Is.GreaterThan(0), m + " pumps");
                return field.TableMm(field.CellOf(300, 0));
            }

            long open = TableNear(GroundMitigation.Dewatering);
            long recharged = TableNear(GroundMitigation.RechargeWells);
            long walled = TableNear(GroundMitigation.DiaphragmWall);
            Assert.That(recharged, Is.GreaterThan(open), "the wells give most of the water back");
            Assert.That(walled, Is.GreaterThan(open), "a wall lets a tenth in");
        }

        [Test]
        public void AWallCutsWhatIsPumpedEvenWhereTheGroundWouldNotCallForOne()
        {
            long Pumped(GroundMitigation m)
            {
                GroundwaterField field = Field();
                var works = new GroundwaterWorks(field);
                var geo = new StandInSettlement();
                Run(works, field, geo, 600, 600, new WorksSite[0]);
                works.Pump(Hour, field, geo, new[] { Dig(43f, m, buildSecondsLeft: 30 * Day) }, new List<GroundwaterFlux>());
                return works.PumpedMlPerS;
            }

            long open = Pumped(GroundMitigation.Auto);
            Assert.That(open, Is.GreaterThan(1_000), "2 m into sand, pumped open");
            Assert.That(Pumped(GroundMitigation.DiaphragmWall), Is.EqualTo(open * GroundwaterWorks.CutOffPermille / 1000));
        }

        [Test]
        public void ATankedBoxDoesNotFloodWhenItsPowerGoes()
        {
            WorksWaterState After(GroundMitigation m)
            {
                GroundwaterField field = Field();
                var works = new GroundwaterWorks(field);
                var geo = new StandInSettlement();
                Run(works, field, geo, Day, Hour, new[] { Dig(44f, m) });   // standing on the first step: built that way
                Run(works, field, geo, 10 * Day, Hour, new[] { Dig(44f, m, powered: false) });
                return works.StateOf(7);
            }

            Assert.That(After(GroundMitigation.Auto), Is.EqualTo(WorksWaterState.Flooded));
            Assert.That(After(GroundMitigation.Tanked), Is.Not.EqualTo(WorksWaterState.Flooded), "sealed watertight: nothing seeps in");
        }

        // ---- what it costs ----

        [Test]
        public void SettlementDamagesWorksOncePerClassAndTheCityPaysOnlyForItsOwn()
        {
            GroundwaterField field = Field();
            var works = new GroundwaterWorks(field);
            var clay = new StandInSettlement { UmPerM = 50_000, Seconds = 60 * Day };
            var well = new List<GroundwaterFlux> { new GroundwaterFlux(0f, 0f, 60_000) };
            // A dry mall of the city's and a house beside it, both above the table.
            var sites = new[]
            {
                Dig(48f, GroundMitigation.Auto, cityPays: true, key: 1, area: 2_000f, perimeter: 180f),
                Dig(48f, GroundMitigation.Auto, key: 2, x: 30f),
            };

            var bills = new List<long>();
            List<WorksEvent> events = Run(works, field, clay, 360 * Day, 6 * Hour, sites, well, bills);
            List<WorksEvent> damage = events.Where(e => e.Kind == WorksEventKind.WorksDamaged).ToList();
            Assert.That(damage.Any(e => e.Key == 1), Is.True, "the sunken ground damaged the mall");
            Assert.That(damage.Any(e => e.Key == 2), Is.True, "and the house");
            Assert.That(damage.Where(e => e.Key == 2).All(e => e.RepairCents == 0), Is.True, "its owner bears it");

            long billed = damage.Where(e => e.Key == 1).Sum(e => e.RepairCents);
            SettlementClass worst = works.DamageOf(1);
            Assert.That(worst, Is.GreaterThanOrEqualTo(SettlementClass.Slight));
            Assert.That(billed, Is.EqualTo(2_000 * GroundwaterWorks.RepairCentsPerM2(worst)), "each class's bill once: in all, the worst class's");
            Assert.That(bills.Sum(), Is.EqualTo(billed), "the city's bill is what the events say");
            Assert.That(damage.Select(e => (e.Key, e.Class)).Distinct().Count(), Is.EqualTo(damage.Count), "never the same class twice");

            // Once assessed, a class is not billed or damaged again.
            SettlementClass mall = works.DamageOf(1), houseClass = works.DamageOf(2);
            List<WorksEvent> later = Run(works, field, clay, 5 * Day, Day, sites);
            Assert.That(later.Any(e => e.Kind == WorksEventKind.WorksDamaged && e.Class <= (e.Key == 1 ? mall : houseClass)), Is.False);
        }

        [Test]
        public void AFloodedWorkOfTheCitysIsBilledWhenItIsDry()
        {
            GroundwaterField field = Field();
            var works = new GroundwaterWorks(field);
            var geo = new StandInSettlement();
            Run(works, field, geo, Day, Hour, new[] { Dig(44f, GroundMitigation.Auto, cityPays: true) });
            Run(works, field, geo, 10 * Day, Hour, new[] { Dig(44f, GroundMitigation.Auto, powered: false, cityPays: true) });
            Assert.That(works.StateOf(7), Is.EqualTo(WorksWaterState.Flooded));

            var bills = new List<long>();
            List<WorksEvent> events = Run(works, field, geo, 5 * Day, Hour, new[] { Dig(44f, GroundMitigation.Auto, cityPays: true) }, null, bills);
            WorksEvent repaired = events.Single(e => e.Kind == WorksEventKind.FloodRepaired);
            Assert.That(repaired.RepairCents, Is.EqualTo(400 * GroundwaterWorks.FloodRepairCentsPerM2));
            Assert.That(bills.Sum(), Is.EqualTo(repaired.RepairCents));

            // A private basement drying out costs the city nothing.
            GroundwaterField f2 = Field();
            var house = new GroundwaterWorks(f2);
            Run(house, f2, geo, Day, Hour, new[] { Dig(44f, GroundMitigation.Auto) });
            Run(house, f2, geo, 10 * Day, Hour, new[] { Dig(44f, GroundMitigation.Auto, powered: false) });
            List<WorksEvent> dried = Run(house, f2, geo, 5 * Day, Hour, new[] { Dig(44f, GroundMitigation.Auto) });
            Assert.That(dried.Any(e => e.Kind == WorksEventKind.Dried), Is.True);
            Assert.That(dried.Any(e => e.Kind == WorksEventKind.FloodRepaired), Is.False);
        }

        // ---- saves ----

        static byte[] Save(GroundwaterWorks works)
        {
            using var stream = new MemoryStream();
            using (var w = new BinaryWriter(stream, System.Text.Encoding.UTF8, true))
            {
                works.Write(w);
            }

            return stream.ToArray();
        }

        [Test]
        public void TheDamageAssessedIsSavedAndAnOlderSaveReadsWithout()
        {
            GroundwaterField field = Field();
            var works = new GroundwaterWorks(field);
            var clay = new StandInSettlement { UmPerM = 50_000, Seconds = 30 * Day };
            var well = new List<GroundwaterFlux> { new GroundwaterFlux(0f, 0f, 60_000) };
            var sites = new[] { Dig(48f, GroundMitigation.Auto, cityPays: true, key: 1) };
            Run(works, field, clay, 200 * Day, 6 * Hour, sites, well);
            Assert.That(works.DamageOf(1), Is.GreaterThan(SettlementClass.None), "test data reaches the damage");

            byte[] saved = Save(works);
            var loaded = new GroundwaterWorks(field);
            using (var r = new BinaryReader(new MemoryStream(saved)))
            {
                Assert.That(loaded.Read(r, field), Is.True);
                Assert.That(r.BaseStream.Position, Is.EqualTo(saved.Length));
            }

            Assert.That(loaded.DamageOf(1), Is.EqualTo(works.DamageOf(1)));
            Assert.That(Save(loaded), Is.EqualTo(saved));

            // Layout 1 had no damage list: a save of works with none, less its empty list, reads as layout 1.
            var fresh = new GroundwaterWorks(Field());
            byte[] layout2 = Save(fresh);
            byte[] layout1 = layout2.Take(layout2.Length - 4).ToArray();
            var old = new GroundwaterWorks(Field());
            using (var r = new BinaryReader(new MemoryStream(layout1)))
            {
                Assert.That(old.Read(r, Field(), 1), Is.True);
                Assert.That(r.BaseStream.Position, Is.EqualTo(layout1.Length));
            }
        }

        // ---- closed car parks and the station passage ----

        [Test]
        public void AFloodedCarParkTakesNoCarsAndKeepsThoseInItUntilItOpens()
        {
            var supply = new Core.Transport.ParkingSupply();
            Core.Transport.ParkingPlace park = supply.Add(Core.Transport.ParkingPlaceKind.CarPark, 42, 0, 0, 10);
            Assert.That(supply.Reserve(park), Is.True);
            Assert.That(supply.Park(park, reserved: true), Is.True);
            Assert.That(supply.Reserve(park), Is.True, "a second car on its way");

            park.Closed = true;
            Assert.That(park.Free, Is.Zero, "closed: no bay is free");
            Assert.That(supply.Reserve(park), Is.False);
            Assert.That(supply.Park(park, reserved: true), Is.False, "the car on its way finds it shut");
            Assert.That(supply.Rereserve(42), Is.False);
            Assert.That(park.Parked, Is.EqualTo(1), "the car already in stays");

            park.Closed = false;
            Assert.That(park.Free, Is.EqualTo(9));
            Assert.That(supply.Leave(park), Is.True, "and drives out once it is dry");
        }

        [Test]
        public void ThePassageTakesTheWalkAndTheStairs()
        {
            float stairs = UndergroundMalls.PassageSeconds(0f);
            Assert.That(stairs, Is.EqualTo(2f * (UndergroundMalls.RoofCover + UndergroundMalls.LevelHeight) * UndergroundMalls.StairSecondsPerMetre).Within(1e-3));
            Assert.That(UndergroundMalls.PassageSeconds(120f) - stairs, Is.EqualTo(100f).Within(1e-3), "120 m at 1.2 m/s");
            Assert.That(UndergroundMalls.PassageSeconds(-5f), Is.EqualTo(stairs), "no negative walks");
        }

        // ---- the mall's stairs ----

        [Test]
        public void AMallsStairsComeUpInsideItsFootprint()
        {
            MallType arcade = UndergroundMalls.Type("mall.arcade");
            MallType centre = UndergroundMalls.Type("mall.centre");
            var forward = new Vector2(0f, 1f);
            List<Vector2> a = UndergroundMalls.Entrances(arcade, 100f, 200f, forward);
            Assert.That(a.Count, Is.EqualTo(2), "an arcade: front and back");
            Assert.That(a[0].X, Is.EqualTo(100f).Within(1e-3));
            Assert.That(a[0].Y, Is.EqualTo(200f + arcade.Depth * 0.5f - UndergroundMalls.EntranceDepth * 0.5f).Within(1e-3), "the main entrance at the front");
            Assert.That(a[1].Y, Is.LessThan(200f));

            List<Vector2> c = UndergroundMalls.Entrances(centre, 0f, 0f, forward);
            Assert.That(c.Count, Is.EqualTo(4), "a shopping centre adds one on each side");
            foreach (Vector2 p in c)
            {
                Assert.That(System.Math.Abs(p.X), Is.LessThanOrEqualTo(centre.Width * 0.5f));
                Assert.That(System.Math.Abs(p.Y), Is.LessThanOrEqualTo(centre.Depth * 0.5f));
            }

            Assert.That(UndergroundMalls.Entrances(null, 0f, 0f, forward), Is.Empty);
        }
    }
}
