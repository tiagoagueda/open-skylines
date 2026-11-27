using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using OpenSkylines.Core.Geology;
using OpenSkylines.Core.Underground;
using OpenSkylines.Core.Utilities;

namespace OpenSkylines.Tests
{
    /// <summary>Digging below the water table: dewatering, flooding and settlement (issue #234).</summary>
    public class GroundwaterWorksTests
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

        /// <summary>A 20 m square basement at the origin, its bottom at <paramref name="bottomY"/>.</summary>
        static WorksSite Basement(float bottomY, long buildSecondsLeft = 0, bool powered = true, ulong key = 7) => new WorksSite
        {
            Key = key,
            Kind = UndergroundKind.Foundation,
            X = 0f,
            Z = 0f,
            BottomY = bottomY,
            AreaM2 = 400f,
            PerimeterM = 80f,
            BuildSecondsLeft = buildSecondsLeft,
            Powered = powered,
        };

        /// <summary>Steps the works and the groundwater together, as the utility system does; returns every event.</summary>
        static List<WorksEvent> Run(GroundwaterWorks works, GroundwaterField field, ISettlementGeology geo, long seconds, long step,
            IReadOnlyList<WorksSite> sites, List<GroundwaterFlux> wells = null)
        {
            var events = new List<WorksEvent>();
            for (long t = 0; t < seconds; t += step)
            {
                var pumping = new List<GroundwaterFlux>();
                if (wells != null) pumping.AddRange(wells);
                works.Pump(step, field, geo, sites, pumping);
                events.AddRange(works.Events);
                field.Step(step, 0, pumping, null, null);
                works.Settle(step, field, geo);
                foreach (WorksEvent e in works.Events)
                {
                    if (e.Kind == WorksEventKind.SettlementDamage) events.Add(e);
                }
            }

            return events;
        }

        static bool Has(List<WorksEvent> events, WorksEventKind kind) => events.Exists(e => e.Kind == kind);

        [Test]
        public void InflowFollowsTheGroundTheDepthAndThePerimeter()
        {
            // 20 m square, 2 m into sand: about 9 L/s; in clay almost nothing; a diaphragm wall lets a tenth through.
            long sand = GroundwaterWorks.InflowMlPerS(2_000, 80f, 10_000, false);
            Assert.That(sand, Is.InRange(9_000, 9_500));
            Assert.That(GroundwaterWorks.InflowMlPerS(2_000, 80f, 1, false), Is.LessThan(10));
            Assert.That(GroundwaterWorks.InflowMlPerS(2_000, 80f, 10_000, true), Is.EqualTo(sand * GroundwaterWorks.CutOffPermille / 1000));
            Assert.That(GroundwaterWorks.InflowMlPerS(0, 80f, 10_000, false), Is.Zero, "nothing above the table");
            Assert.That(GroundwaterWorks.InflowMlPerS(50_000, 2_000f, 100_000, false), Is.EqualTo(GroundwaterWorks.MaxInflowMlPerS));
            Assert.That(GroundwaterWorks.NeedsCutOffWall(5_000, 10_000), Is.True, "deep in sand");
            Assert.That(GroundwaterWorks.NeedsCutOffWall(5_000, 1), Is.False, "clay holds the water back on its own");
            Assert.That(GroundwaterWorks.NeedsCutOffWall(2_000, 10_000), Is.False, "shallow digs are pumped open");
        }

        [Test]
        public void SettlementClassesGoFromHarmlessToSevere()
        {
            Assert.That(GroundwaterWorks.ClassOf(5_000), Is.EqualTo(SettlementClass.None));
            Assert.That(GroundwaterWorks.ClassOf(10_000), Is.EqualTo(SettlementClass.Settling));
            Assert.That(GroundwaterWorks.ClassOf(30_000), Is.EqualTo(SettlementClass.Slight));
            Assert.That(GroundwaterWorks.ClassOf(60_000), Is.EqualTo(SettlementClass.Moderate));
            Assert.That(GroundwaterWorks.ClassOf(150_000), Is.EqualTo(SettlementClass.Severe));
        }

        [Test]
        public void SoftLayersBelowTheTableSinkAndClaySinksSlowly()
        {
            var strata = new[]
            {
                new Stratum(GroundMaterial.Clay, 50f, 40f),
                new Stratum(GroundMaterial.Sand, 40f, GroundColumn.DeepY),
            };
            var column = new GroundColumn(0f, 0f, GeologyUnit.ClayVale, 50f, 50f, 48f, strata, null);
            long umPerM = GeologySettlement.Compressibility(column, out long seconds);
            // 8 m of clay below the table at 5 mm, then 20 m of sand down to 30 m at 0.3 mm.
            Assert.That(umPerM, Is.EqualTo(8 * 5_000 + 20 * 300));
            Assert.That(seconds, Is.GreaterThan(300 * Day), "mostly clay: about a year");

            var rock = new GroundColumn(0f, 0f, GeologyUnit.Granite, 50f, 50f, 48f,
                new[] { new Stratum(GroundMaterial.Granite, 50f, GroundColumn.DeepY) }, null);
            Assert.That(GeologySettlement.Compressibility(rock, out _), Is.Zero, "rock does not settle");
            Assert.That(GeologySettlement.Conductivity(column, 48f, 44f), Is.EqualTo(1), "the clay around the dig");
            Assert.That(GeologySettlement.Conductivity(column, 40f, 35f), Is.EqualTo(10_000));
        }

        [Test]
        public void ADigBelowTheTableIsPumpedDryAndLowersTheTableAround()
        {
            GroundwaterField field = Field();
            var works = new GroundwaterWorks(field);
            var geo = new StandInSettlement();
            Run(works, field, geo, 600, 600, new WorksSite[0]);   // the game was already running

            long before = field.TableMm(field.CellOf(0, 0));
            var site = new[] { Basement(43f, buildSecondsLeft: 60 * Day) };
            List<WorksEvent> events = Run(works, field, geo, 10 * Day, Hour, site);

            Assert.That(Has(events, WorksEventKind.DewateringStarted), Is.True);
            Assert.That(works.StateOf(7), Is.EqualTo(WorksWaterState.Dewatering));
            Assert.That(works.PumpedMlPerS, Is.GreaterThan(0));
            Assert.That(field.TableMm(field.CellOf(0, 0)), Is.LessThan(before - 100), "pumping draws the table down");
            Assert.That(field.TableMm(field.CellOf(300, 0)), Is.LessThan(before), "and around it");
            Assert.That(works.WaterMm(7), Is.Zero);
        }

        [Test]
        public void ABasementAboveTheTableIsNotTracked()
        {
            GroundwaterField field = Field();
            var works = new GroundwaterWorks(field);
            Run(works, field, new StandInSettlement(), Day, Hour, new[] { Basement(47f, buildSecondsLeft: 30 * Day) });
            Assert.That(works.TrackedSites, Is.Zero);
            Assert.That(works.PumpedMlPerS, Is.Zero);
        }

        [Test]
        public void DrainedWorksFloodWhenTheirPumpsStopAndDryWhenTheyRestart()
        {
            GroundwaterField field = Field();
            var works = new GroundwaterWorks(field);
            var geo = new StandInSettlement();
            // Standing on the first step: taken as built below the table, with sump pumps.
            List<WorksEvent> events = Run(works, field, geo, Day, Hour, new[] { Basement(44f) });
            Assert.That(Has(events, WorksEventKind.DewateringStarted), Is.False, "old works are not dug again");
            Assert.That(works.StateOf(7), Is.EqualTo(WorksWaterState.Drained));

            events = Run(works, field, geo, 10 * Day, Hour, new[] { Basement(44f, powered: false) });
            Assert.That(Has(events, WorksEventKind.Flooded), Is.True);
            Assert.That(works.StateOf(7), Is.EqualTo(WorksWaterState.Flooded));
            Assert.That(works.WaterMm(7), Is.GreaterThanOrEqualTo(GroundwaterWorks.FloodedMm));

            events = Run(works, field, geo, 5 * Day, Hour, new[] { Basement(44f) });
            Assert.That(Has(events, WorksEventKind.Dried), Is.True);
            Assert.That(works.StateOf(7), Is.EqualTo(WorksWaterState.Drained));
        }

        [Test]
        public void ABasementBuiltInPumpedDownGroundFloodsWhenTheTableComesBack()
        {
            GroundwaterField field = Field();
            var works = new GroundwaterWorks(field);
            var geo = new StandInSettlement();
            var well = new List<GroundwaterFlux> { new GroundwaterFlux(0f, 0f, 120_000) };
            Run(works, field, geo, 600, 600, new WorksSite[0]);
            Run(works, field, geo, 60 * Day, 6 * Hour, new WorksSite[0], well);
            long lowered = field.TableMm(field.CellOf(0, 0));
            Assert.That(lowered, Is.LessThan(44_000), "the wells drew the table below where the basement will go");

            // Built dry in the lowered ground, then the wells stop and the table recovers.
            Run(works, field, geo, Day, Hour, new[] { Basement(44.5f) }, well);
            Assert.That(works.TrackedSites, Is.Zero, "dry: nothing to pump");
            List<WorksEvent> events = Run(works, field, geo, 200 * Day, 6 * Hour, new[] { Basement(44.5f) });
            Assert.That(Has(events, WorksEventKind.Flooded), Is.True, "built without pumps, it floods as the table rises");
        }

        [Test]
        public void SoftGroundSinksOverTimeWhereTheTableIsLoweredAndRockDoesNot()
        {
            GroundwaterField field = Field();
            var well = new List<GroundwaterFlux> { new GroundwaterFlux(0f, 0f, 60_000) };
            var clay = new StandInSettlement { UmPerM = 50_000, Seconds = 180 * Day };
            var works = new GroundwaterWorks(field);
            List<WorksEvent> events = Run(works, field, clay, 30 * Day, 6 * Hour, new WorksSite[0], well);
            int cell = field.CellOf(0, 0);
            long early = works.SettlementUm(cell);
            Assert.That(early, Is.GreaterThan(0));
            Assert.That(early, Is.LessThan(works.FinalSettlementUm(cell)), "clay takes months to consolidate");

            events.AddRange(Run(works, field, clay, 360 * Day, 6 * Hour, new WorksSite[0], well));
            Assert.That(works.SettlementUm(cell), Is.GreaterThan(early));
            Assert.That(works.ClassAt(cell), Is.GreaterThanOrEqualTo(SettlementClass.Slight));
            Assert.That(Has(events, WorksEventKind.SettlementDamage), Is.True);

            // When the pumping stops the table recovers but the ground stays down.
            long sunk = works.SettlementUm(cell);
            Run(works, field, clay, 400 * Day, Day, new WorksSite[0]);
            Assert.That(works.SettlementUm(cell), Is.GreaterThanOrEqualTo(sunk));

            GroundwaterField field2 = Field();
            var rockWorks = new GroundwaterWorks(field2);
            Run(rockWorks, field2, new StandInSettlement { UmPerM = 0 }, 30 * Day, 6 * Hour, new WorksSite[0], well);
            Assert.That(rockWorks.SettledCells, Is.Zero);
        }

        [Test]
        public void TheStateSavesAndLoadsAndRunsTheSameAfterwards()
        {
            GroundwaterField field = Field();
            var works = new GroundwaterWorks(field);
            var geo = new StandInSettlement { UmPerM = 30_000, Seconds = 60 * Day };
            var sites = new[] { Basement(43f, buildSecondsLeft: 20 * Day), Basement(44f, powered: false, key: 9) };
            Run(works, field, geo, 600, 600, new WorksSite[0]);
            Run(works, field, geo, 10 * Day, 6 * Hour, sites);

            byte[] saved = Save(works);
            var loaded = new GroundwaterWorks(field);
            using (var r = new BinaryReader(new MemoryStream(saved)))
            {
                Assert.That(loaded.Read(r, field), Is.True);
            }

            Assert.That(Save(loaded), Is.EqualTo(saved));
            Assert.That(loaded.StateOf(7), Is.EqualTo(works.StateOf(7)));
            Assert.That(loaded.WaterMm(9), Is.EqualTo(works.WaterMm(9)));
            Assert.That(loaded.SettledCells, Is.EqualTo(works.SettledCells));

            // Another grid: the sunken ground is dropped.
            GroundwaterField other = GroundwaterField.Create(0, 0, 1000, 1000, new FlatGround());
            var elsewhere = new GroundwaterWorks(other);
            using (var r = new BinaryReader(new MemoryStream(saved)))
            {
                Assert.That(elsewhere.Read(r, other), Is.False);
            }

            Assert.That(elsewhere.SettledCells, Is.Zero);
        }

        [Test]
        public void KeysOfWorksWithoutAPlotAreStableAndApartFromPlotKeys()
        {
            ulong a = GroundwaterWorks.KeyOf(UndergroundKind.Tunnel, 10.04f, 20f, -5f);
            Assert.That(GroundwaterWorks.KeyOf(UndergroundKind.Tunnel, 10.04f, 20f, -5f), Is.EqualTo(a));
            Assert.That(GroundwaterWorks.KeyOf(UndergroundKind.CarPark, 10.04f, 20f, -5f), Is.Not.EqualTo(a));
            Assert.That(a >> 63, Is.EqualTo(1UL));
        }

        static byte[] Save(GroundwaterWorks works)
        {
            var stream = new MemoryStream();
            using (var w = new BinaryWriter(stream))
            {
                works.Write(w);
            }

            return stream.ToArray();
        }
    }
}
