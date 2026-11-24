using NUnit.Framework;
using OpenSkylines.Core.Utilities;

namespace OpenSkylines.Tests
{
    public class StreetFloodingTests
    {
        const long Hour = 3600;

        [Test]
        public void ExcessRainFillsAFlatStreetFasterThanASteepOne()
        {
            // 20 mm/h the drains cannot take, for an hour.
            long flat = StreetFlooding.Step(0, 200, true, 5, Hour);
            long gentle = StreetFlooding.Step(0, 200, true, 20, Hour);
            long steep = StreetFlooding.Step(0, 200, true, 80, Hour);
            Assert.That(gentle, Is.EqualTo(20_000)); // 20 mm
            Assert.That(flat, Is.EqualTo(50_000));   // gathers the land around it
            Assert.That(steep, Is.EqualTo(6_000));
        }

        [Test]
        public void WaterRecedesFasterWhereDrainsHaveRoomAgain()
        {
            long drained = StreetFlooding.Step(100_000, 0, true, 5, Hour);
            long undrained = StreetFlooding.Step(100_000, 0, false, 5, Hour);
            Assert.That(drained, Is.EqualTo(60_000));
            Assert.That(undrained, Is.EqualTo(94_000));
            Assert.That(StreetFlooding.Step(10_000, 0, true, 5, 10 * Hour), Is.EqualTo(0));
        }

        [Test]
        public void DepthNeverPassesTheKerbSpill()
        {
            Assert.That(StreetFlooding.Step(0, 10_000, false, 0, 24 * Hour), Is.EqualTo(StreetFlooding.MaxDepthMm * 1000L));
        }

        [Test]
        public void TenMinuteStepsAddUpLikeOneHour()
        {
            long depth = 0;
            for (int i = 0; i < 6; i++)
            {
                depth = StreetFlooding.Step(depth, 200, true, 20, 600);
            }

            Assert.That(depth, Is.EqualTo(StreetFlooding.Step(0, 200, true, 20, Hour)).Within(6)); // a micrometre lost per step at most
        }

        [Test]
        public void ShallowWaterSlowsThenDeepWaterCloses()
        {
            Assert.That(StreetFlooding.SpeedCap(Wader.Car, 10), Is.EqualTo(float.PositiveInfinity));
            Assert.That(StreetFlooding.SpeedCap(Wader.Car, 60), Is.EqualTo(8.3f).Within(0.01f));
            Assert.That(StreetFlooding.SpeedCap(Wader.Car, 200), Is.LessThan(StreetFlooding.SpeedCap(Wader.Car, 120)));
            Assert.That(StreetFlooding.Passable(Wader.Car, 299), Is.True);
            Assert.That(StreetFlooding.Passable(Wader.Car, 300), Is.False);
        }

        [Test]
        public void BusesWadeDeeperThanCarsAndBikesLeastOfAll()
        {
            Assert.That(StreetFlooding.WadeLimitMm(Wader.Bus), Is.GreaterThan(StreetFlooding.WadeLimitMm(Wader.Car)));
            Assert.That(StreetFlooding.WadeLimitMm(Wader.Car), Is.GreaterThan(StreetFlooding.WadeLimitMm(Wader.Walk)));
            Assert.That(StreetFlooding.WadeLimitMm(Wader.Walk), Is.GreaterThan(StreetFlooding.WadeLimitMm(Wader.Bike)));
            Assert.That(StreetFlooding.Passable(Wader.Bus, 350), Is.True);
            Assert.That(StreetFlooding.Passable(Wader.Car, 350), Is.False);
        }
    }

    public class SanitationFieldTests
    {
        const long Day = 86_400;

        static SanitationSources OneBlock(bool backedUp, long leak = 0, bool flooded = false, int wellPermille = 0)
        {
            var s = new SanitationSources();
            s.AddBuilding(10f, 10f, 20, backedUp, leak, flooded, wellPermille);
            return s;
        }

        [Test]
        public void BackedUpSewageIsFeltWithinHoursAndFadesOverDays()
        {
            var field = new SanitationField();
            SanitationSources bad = OneBlock(true);
            for (int i = 0; i < 6; i++)
            {
                field.Step(bad, 600);
            }

            Assert.That(field.Level(10f, 10f, Nuisance.SewageBackup), Is.InRange(600, 700)); // within the hour
            field.Step(bad, 6 * 3600);
            Assert.That(field.Level(10f, 10f, Nuisance.SewageBackup), Is.EqualTo(1000));

            var clean = OneBlock(false);
            field.Step(clean, Day);
            int afterADay = field.Level(10f, 10f, Nuisance.SewageBackup);
            Assert.That(afterADay, Is.InRange(500, 800));
            for (int i = 0; i < 10; i++)
            {
                field.Step(clean, Day);
            }

            Assert.That(field.Level(10f, 10f, Nuisance.SewageBackup), Is.LessThan(20));
        }

        [Test]
        public void HalfTheHomesBackingUpIsHalfTheLevel()
        {
            var s = new SanitationSources();
            s.AddBuilding(5f, 5f, 10, true, 0, false, 0);
            s.AddBuilding(20f, 30f, 10, false, 0, false, 0);
            var field = new SanitationField();
            field.Step(s, Day);
            Assert.That(field.Level(1f, 1f, Nuisance.SewageBackup), Is.EqualTo(500));
            Assert.That(field.Level(200f, 1f, Nuisance.SewageBackup), Is.EqualTo(0));
        }

        [Test]
        public void OnlyDenseUnseweredAreasSufferFromCesspits()
        {
            var field = new SanitationField();
            field.Step(OneBlock(false, 3_000), 60 * Day);   // one farmhouse's worth
            Assert.That(field.Level(10f, 10f, Nuisance.Cesspits), Is.LessThan(50));
            field.Step(OneBlock(false, 150_000), 60 * Day); // a whole unsewered block
            Assert.That(field.Level(10f, 10f, Nuisance.Cesspits), Is.EqualTo(1000));
        }

        [Test]
        public void FloodsAreRememberedForWeeks()
        {
            var field = new SanitationField();
            var s = new SanitationSources();
            s.AddStreet(10f, 10f, 300);
            field.Step(s, 3 * 3600);
            Assert.That(field.Level(10f, 10f, Nuisance.Flooding), Is.EqualTo(1000));
            field.Step(new SanitationSources(), 7 * Day);
            Assert.That(field.Level(10f, 10f, Nuisance.Flooding), Is.InRange(700, 800));
        }

        [Test]
        public void SpillsReachAroundTheWorks()
        {
            var s = new SanitationSources();
            s.AddOverflow(0f, 0f, 400, 300f);
            var field = new SanitationField();
            field.Step(s, 30 * Day);
            Assert.That(field.Level(0f, 0f, Nuisance.Overflow), Is.EqualTo(400));
            Assert.That(field.Level(250f, 0f, Nuisance.Overflow), Is.EqualTo(400));
            Assert.That(field.Level(600f, 0f, Nuisance.Overflow), Is.EqualTo(0));
        }

        [Test]
        public void OnlyWellsPastTheDrinkingLimitCount()
        {
            var field = new SanitationField();
            field.Step(OneBlock(false, 0, false, 999), 60 * Day);
            Assert.That(field.Level(10f, 10f, Nuisance.DirtyWells), Is.EqualTo(0));
            field.Step(OneBlock(false, 0, false, 1500), 60 * Day);
            Assert.That(field.Level(10f, 10f, Nuisance.DirtyWells), Is.EqualTo(1000));
        }

        [Test]
        public void HazardsCostHappinessHealthAndLandValue()
        {
            Assert.That(new SanitationField().HazardsAt(0f, 0f).LandValuePermille, Is.EqualTo(1000));

            var levels = new int[SanitationField.NuisanceCount];
            levels[(int)Nuisance.SewageBackup] = 1000;
            HomeHazards h = SanitationField.HazardsOf(levels);
            Assert.That(h.QualityPenalty, Is.EqualTo(30));
            Assert.That(h.HealthPenalty, Is.EqualTo(12));
            Assert.That(h.LandValuePermille, Is.EqualTo(800));

            for (int n = 0; n < levels.Length; n++)
            {
                levels[n] = 1000;
            }

            Assert.That(SanitationField.HazardsOf(levels).LandValuePermille, Is.EqualTo(SanitationField.LandValueFloorPermille));
        }

        [Test]
        public void PowerAndWaterCutsHurtWhereTheyHappenAndAreSoonForgotten()
        {
            const long Day = 86_400;
            var field = new SanitationField();
            var cut = new SanitationSources();
            cut.AddBuilding(10f, 10f, 10, false, 0, false, 0, powerCut: true, waterCut: 2);
            cut.AddBuilding(10f, 20f, 10, false, 0, false, 0, powerCut: false, waterCut: 1);
            field.Step(cut, 6 * 3600);
            Assert.That(field.Level(10f, 10f, Nuisance.PowerCut), Is.EqualTo(500), "half the homes in the cell are dark");
            Assert.That(field.Level(10f, 10f, Nuisance.WaterCut), Is.EqualTo(750), "half with none, half with too little pressure (counts half)");

            HomeHazards h = field.HazardsAt(10f, 10f);
            Assert.That(h.QualityPenalty, Is.GreaterThan(20), "an outage is felt");
            Assert.That(h.LandValuePermille, Is.LessThan(1000));

            field.Step(new SanitationSources(), 7 * Day);
            Assert.That(field.Level(10f, 10f, Nuisance.PowerCut), Is.LessThan(100), "forgotten within days, unlike a flood");
        }

                [Test]
        public void NegativeCoordinatesGetTheirOwnCells()
        {
            long a = SanitationField.KeyOf(-1f, -1f);
            long b = SanitationField.KeyOf(1f, 1f);
            Assert.That(a, Is.Not.EqualTo(b));
            Assert.That(SanitationField.CellX(a), Is.EqualTo(-1));
            Assert.That(SanitationField.CellZ(a), Is.EqualTo(-1));
            Assert.That(SanitationField.CellX(SanitationField.KeyOf(-70_000f, 90_000f)), Is.EqualTo(-1094));
        }

        [Test]
        public void ExportAndImportGiveTheSameField()
        {
            var field = new SanitationField();
            field.Step(OneBlock(true, 50_000, true), Day);
            field.Export(out long[] keys, out int[][] levels);
            var copy = new SanitationField();
            copy.Import(keys, levels);
            foreach (Nuisance n in new[] { Nuisance.SewageBackup, Nuisance.Cesspits, Nuisance.Flooding })
            {
                Assert.That(copy.Level(10f, 10f, n), Is.EqualTo(field.Level(10f, 10f, n)));
            }

            field.Step(OneBlock(false), Day);
            copy.Step(OneBlock(false), Day);
            Assert.That(copy.Level(10f, 10f, Nuisance.SewageBackup), Is.EqualTo(field.Level(10f, 10f, Nuisance.SewageBackup)));
        }
    }
}
