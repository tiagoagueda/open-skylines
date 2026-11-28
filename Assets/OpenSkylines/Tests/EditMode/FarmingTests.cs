using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using OpenSkylines.Core.Farming;
using OpenSkylines.Core.Sky;
using OpenSkylines.Core.Terrain.Layers;

namespace OpenSkylines.Tests
{
    /// <summary>Farming (issue #310): fields from farm plots, crops by season and climate, sowing, growth, harvest, yields, wear, saving.</summary>
    public class FarmingTests
    {
        static Climate Lisbon => ClimateCatalog.Lisbon;

        // A cool, wet climate (England-like), with cold winters.
        static Climate Cool()
        {
            var c = new Climate { Name = "Cool" };
            float[] mean = { 4f, 4.5f, 6.5f, 8.5f, 12f, 15f, 17f, 16.5f, 14f, 10.5f, 7f, 4.5f };
            for (int m = 0; m < 12; m++)
            {
                c.MeanTemperature[m] = mean[m];
                c.DailyRange[m] = 7f;
                c.Precipitation[m] = 60f;
                c.WetDays[m] = 12f;
            }

            return c;
        }

        static List<FieldPlan> PlanFarm(ulong farmId, FarmRole role, float plotWidth = 100f, float plotDepth = 200f)
        {
            var plans = new List<FieldPlan>();
            // Plot facing +Z (the street at z = +100), farmhouse 20 m deep near the front.
            FarmFields.Plan(farmId, 0f, 0f, 0f, 1f, plotWidth * 0.5f, plotDepth * 0.5f, 0f, plotDepth * 0.5f - 25f, 10f, role, 0f, plans);
            return plans;
        }

        static float Good(LayerArea _) => SoilFertility.Prime;

        static FarmDay Day(long dayNumber, Climate c, float rain = 0f, int work = 1000)
        {
            int doy = (int)(((dayNumber % 365) + 365) % 365);
            float mean = Climate.Daily(c.MeanTemperature, doy);
            return new FarmDay { DayNumber = dayNumber, DayOfYear = doy, MeanTemperature = mean, MinTemperature = mean - 3f, Precipitation = rain, FieldWorkPermille = work };
        }

        [Test]
        public void PlotIsCutIntoStripsBehindTheFarmstead()
        {
            List<FieldPlan> plans = PlanFarm(7, FarmRole.Arable);
            Assert.That(plans.Count, Is.EqualTo(3));
            foreach (FieldPlan p in plans)
            {
                Assert.That(p.FarmId, Is.EqualTo(7UL));
                // Behind the farmstead (its back at z = 65) and its yard.
                Assert.That(p.Z + p.HalfDepth, Is.LessThanOrEqualTo(65f - FarmFields.YardDepth + 0.01f));
                Assert.That(p.Z - p.HalfDepth, Is.EqualTo(-100f).Within(0.01f));
                Assert.That(p.HalfWidth * 2f, Is.GreaterThanOrEqualTo(FarmFields.MinStripWidth - 0.01f));
            }

            Assert.That(plans[0].Id, Is.EqualTo(28UL));
            Assert.That(plans[2].Id, Is.EqualTo(30UL));
            Assert.That(PlanFarm(8, FarmRole.Arable, 40f).Count, Is.EqualTo(1), "a narrow plot is one field");
            Assert.That(PlanFarm(9, FarmRole.Arable, 60f, 40f).Count, Is.EqualTo(0), "no room behind the farmstead");
        }

        [Test]
        public void CropsSuitTheirClimates()
        {
            Assert.That(Crops.SuitabilityPermille(Crops.Of(CropKind.SpringBarley), Cool(), 0f), Is.GreaterThan(800));
            Assert.That(Crops.SuitabilityPermille(Crops.Of(CropKind.WinterWheat), Cool(), 0f), Is.GreaterThan(800));
            Assert.That(Crops.SuitabilityPermille(Crops.Of(CropKind.Sorghum), Cool(), 0f), Is.LessThan(Crops.LeastWorthSowing),
                "sorghum does not ripen in a cool summer");
            Assert.That(Crops.SuitabilityPermille(Crops.Of(CropKind.WinterWheat), Lisbon, 0f), Is.LessThan(
                Crops.SuitabilityPermille(Crops.Of(CropKind.WinterWheat), Cool(), 0f)), "Lisbon's winters are mild for wheat");
            Assert.That(Crops.SuitabilityPermille(Crops.Of(CropKind.Fallow), Lisbon, 0f), Is.EqualTo(0));
            // Higher up is colder: maize gets less out of the season.
            Assert.That(Crops.SuitabilityPermille(Crops.Of(CropKind.Maize), Cool(), 6f), Is.LessThan(
                Crops.SuitabilityPermille(Crops.Of(CropKind.Maize), Cool(), 0f)));
        }

        [Test]
        public void SowingFollowsTheSeasons()
        {
            Climate cool = Cool();
            int barley = Crops.SowDay(Crops.Of(CropKind.SpringBarley), cool, 0f);
            int wheat = Crops.SowDay(Crops.Of(CropKind.WinterWheat), cool, 0f);
            Assert.That(barley, Is.InRange(40, 120), "barley in spring");
            Assert.That(wheat, Is.InRange(240, 320), "wheat in autumn");
            Assert.That(Crops.SowDay(Crops.Of(CropKind.Grass), cool, 0f), Is.EqualTo(-1), "grass is never sown");

            // The southern hemisphere: the same climate half a year on sows half a year on.
            var south = new Climate();
            for (int m = 0; m < 12; m++) south.MeanTemperature[m] = cool.MeanTemperature[(m + 6) % 12];
            int southBarley = Crops.SowDay(Crops.Of(CropKind.SpringBarley), south, 0f);
            Assert.That(((southBarley - barley) % 365 + 365) % 365, Is.InRange(170, 195));
        }

        [Test]
        public void LisbonSowsInWinterAndTheTropicsGrowSorghum()
        {
            // Mediterranean: wheat sown in December, barley in January (no winter cold enough to wait for).
            Assert.That(Crops.SowDay(Crops.Of(CropKind.WinterWheat), Lisbon, 0f), Is.InRange(320, 364));
            Assert.That(Crops.SowDay(Crops.Of(CropKind.SpringBarley), Lisbon, 0f), Is.InRange(0, 40));
            Assert.That(Crops.Choose(FarmRole.Arable, 0, Lisbon, 0f), Is.EqualTo(CropKind.WinterWheat));
            // Too warm for winter wheat: sorghum takes its slot.
            Assert.That(Crops.Choose(FarmRole.Arable, 0, ClimateCatalog.Generic(20), 0f), Is.EqualTo(CropKind.Sorghum));
        }

        [Test]
        public void RotationTakesTheCropsThatSuit()
        {
            Climate cool = Cool();
            Assert.That(Crops.Choose(FarmRole.Arable, 0, cool, 0f), Is.EqualTo(CropKind.WinterWheat));
            Assert.That(Crops.Choose(FarmRole.Arable, 1, cool, 0f), Is.EqualTo(CropKind.SpringBarley));
            Assert.That(Crops.Choose(FarmRole.Arable, 3, cool, 0f), Is.EqualTo(CropKind.Clover));
            Assert.That(Crops.Choose(FarmRole.Garden, 0, cool, 0f), Is.EqualTo(CropKind.Vegetables));
            Assert.That(Crops.Choose(FarmRole.Pasture, 2, cool, 0f), Is.EqualTo(CropKind.Grass));
            Assert.That(Crops.Choose(FarmRole.None, 0, cool, 0f), Is.EqualTo(CropKind.Fallow));
        }

        [Test]
        public void AYearOfFarmingSowsGrowsAndHarvests()
        {
            Climate cool = Cool();
            var fields = new FarmFields();
            fields.Sync(PlanFarm(1, FarmRole.Arable), cool, Good, 0);
            var harvests = new List<Harvest>();
            var stages = new HashSet<FieldStage>();
            for (long d = 1; d <= 3 * 365; d++)
            {
                fields.StepDay(Day(d, cool), cool, Good, harvests);
                foreach (FarmField f in fields.Fields) stages.Add(f.Stage);
            }

            Assert.That(stages, Has.Member(FieldStage.Sown));
            Assert.That(stages, Has.Member(FieldStage.Growing));
            Assert.That(stages, Has.Member(FieldStage.Ripe));
            Assert.That(harvests.Count, Is.GreaterThanOrEqualTo(6), "three strips, a harvest a year each");
            var crops = new HashSet<CropKind>();
            foreach (Harvest h in harvests) crops.Add(h.Crop);
            Assert.That(crops.Count, Is.GreaterThanOrEqualTo(3), "the rotation moves on");
            Assert.That(fields.FarmYieldPermille(1), Is.InRange(500, 1000));
            Assert.That(fields.FarmYieldPermille(2), Is.EqualTo(-1));
        }

        [Test]
        public void PoorSoilYieldsLess()
        {
            Climate cool = Cool();
            var rich = new FarmFields();
            var poor = new FarmFields();
            rich.Sync(PlanFarm(1, FarmRole.Arable), cool, Good, 0);
            poor.Sync(PlanFarm(1, FarmRole.Arable), cool, _ => 0.3f, 0);
            Assert.That(poor.FarmYieldPermille(1), Is.LessThan(rich.FarmYieldPermille(1)), "expected before the first harvest");
            for (long d = 1; d <= 2 * 365; d++)
            {
                rich.StepDay(Day(d, cool), cool, Good);
                poor.StepDay(Day(d, cool), cool, _ => 0.3f);
            }

            Assert.That(poor.FarmYieldPermille(1), Is.LessThan(rich.FarmYieldPermille(1) * 6 / 10));
        }

        [Test]
        public void FrostAndDroughtHurtTheCrop()
        {
            Climate cool = Cool();
            var fair = new FarmFields();
            var harsh = new FarmFields();
            fair.Sync(PlanFarm(1, FarmRole.Garden, 40f), cool, Good, 0);
            harsh.Sync(PlanFarm(1, FarmRole.Garden, 40f), cool, Good, 0);
            var fairHarvests = new List<Harvest>();
            var harshHarvests = new List<Harvest>();
            for (long d = 1; d <= 365; d++)
            {
                FarmDay day = Day(d, cool, d % 5 == 0 ? 8f : 0f);
                fair.StepDay(day, cool, Good, fairHarvests);
                // A heat wave with no rain all summer.
                FarmDay hot = Day(d, cool);
                if (d >= 150 && d < 240) hot.MeanTemperature += 8f;
                harsh.StepDay(hot, cool, Good, harshHarvests);
            }

            Assert.That(fairHarvests.Count, Is.GreaterThan(0));
            Assert.That(harshHarvests.Count, Is.GreaterThan(0));
            int Min(List<Harvest> list)
            {
                int m = int.MaxValue;
                foreach (Harvest h in list) m = System.Math.Min(m, h.YieldPermille);
                return m;
            }

            Assert.That(Min(harshHarvests), Is.LessThan(Min(fairHarvests)));

            // A hard frost on growing vegetables.
            var frosted = new FarmFields();
            frosted.Sync(PlanFarm(1, FarmRole.Garden, 40f), cool, Good, 0);
            long day0 = 150;
            for (long d = day0; d < day0 + 20; d++) frosted.StepDay(Day(d, cool), cool, Good);
            Assert.That(frosted.Fields[0].Stage, Is.Not.EqualTo(FieldStage.Bare));
            FarmDay frost = Day(day0 + 20, cool);
            frost.MinTemperature = -8f;
            frosted.StepDay(frost, cool, Good);
            Assert.That(frosted.Fields[0].ConditionPermille, Is.LessThan(1000));
        }

        [Test]
        public void FieldsWearTheSoilByTheirCrop()
        {
            Climate cool = Cool();
            var fields = new FarmFields();
            fields.Sync(PlanFarm(1, FarmRole.Arable), cool, Good, 0);
            var uses = new List<SoilUse>();
            fields.GatherUses(uses);
            Assert.That(uses.Count, Is.EqualTo(3));
            foreach (SoilUse u in uses) Assert.That(u.PerYear, Is.EqualTo(0f), "nothing in the ground yet");
            Assert.That(fields.HasFields(1), Is.True);
            Assert.That(fields.HasFields(2), Is.False);

            bool sawClover = false, sawCrop = false;
            for (long d = 1; d <= 4 * 365; d++)
            {
                fields.StepDay(Day(d, cool), cool, Good);
                uses.Clear();
                fields.GatherUses(uses);
                foreach (SoilUse u in uses)
                {
                    if (u.PerYear < 0f) sawClover = true;
                    if (u.PerYear > 0.02f) sawCrop = true;
                }
            }

            Assert.That(sawCrop, Is.True);
            Assert.That(sawClover, Is.True, "the clover ley gives back");
        }

        [Test]
        public void SyncKeepsStateAndDropsFarmsGone()
        {
            Climate cool = Cool();
            var fields = new FarmFields();
            var plans = PlanFarm(1, FarmRole.Arable);
            plans.AddRange(PlanFarm(2, FarmRole.Pasture));
            fields.Sync(plans, cool, Good, 0);
            for (long d = 1; d <= 200; d++) fields.StepDay(Day(d, cool), cool, Good);
            FarmField before = fields.Fields[0];

            Assert.That(fields.Sync(PlanFarm(1, FarmRole.Arable), cool, Good, 200), Is.True);
            Assert.That(fields.Count, Is.EqualTo(3));
            Assert.That(fields.Fields[0].Stage, Is.EqualTo(before.Stage));
            Assert.That(fields.Fields[0].DegreeDays, Is.EqualTo(before.DegreeDays));
            Assert.That(fields.Sync(PlanFarm(1, FarmRole.Arable), cool, Good, 200), Is.False, "nothing changed");

            // The farm closes: what is in the ground finishes, then the fields lie fallow.
            fields.Sync(PlanFarm(1, FarmRole.None), cool, Good, 200);
            for (long d = 201; d <= 900; d++) fields.StepDay(Day(d, cool), cool, Good);
            foreach (FarmField f in fields.Fields) Assert.That(f.Crop, Is.EqualTo(CropKind.Fallow));
        }

        [Test]
        public void DayWeatherIsGatheredHourByHour()
        {
            var fields = new FarmFields();
            for (int h = 0; h < 24; h++) fields.AddHour(h, h < 12 ? 2f : 10f, 0.5f, 900);
            fields.AddHour(23, 50f, 50f, 0); // the same hour again is not counted
            FarmDay day = fields.TakeDay(0, 0, Cool());
            Assert.That(day.MeanTemperature, Is.EqualTo(6f).Within(1e-4));
            Assert.That(day.MinTemperature, Is.EqualTo(2f));
            Assert.That(day.Precipitation, Is.EqualTo(12f).Within(1e-4));
            Assert.That(day.FieldWorkPermille, Is.EqualTo(900));
            FarmDay normal = fields.TakeDay(1, 1, Cool());
            Assert.That(normal.FieldWorkPermille, Is.EqualTo(1000), "no hours: the climate's normal");
            Assert.That(normal.MeanTemperature, Is.EqualTo(Climate.Daily(Cool().MeanTemperature, 1)).Within(1e-4));
        }

        [Test]
        public void SavedFieldsCarryOnTheSame()
        {
            Climate cool = Cool();
            var a = new FarmFields();
            var plans = PlanFarm(1, FarmRole.Arable);
            plans.AddRange(PlanFarm(5, FarmRole.Garden, 40f));
            a.Sync(plans, cool, Good, 0);
            for (long d = 1; d <= 300; d++) a.StepDay(Day(d, cool, d % 3 == 0 ? 2f : 0f), cool, Good);
            a.AddHour(300 * 24 + 3, 7f, 1f, 850);

            var stream = new MemoryStream();
            using (var w = new BinaryWriter(stream, System.Text.Encoding.UTF8, true)) a.Write(w);
            stream.Position = 0;
            FarmFields b;
            using (var r = new BinaryReader(stream)) b = FarmFields.Read(r);

            Assert.That(b.Count, Is.EqualTo(a.Count));
            Assert.That(b.LastDay, Is.EqualTo(a.LastDay));
            Assert.That(b.TotalHarvests, Is.EqualTo(a.TotalHarvests));
            for (long d = 301; d <= 900; d++)
            {
                a.StepDay(Day(d, cool), cool, Good);
                b.StepDay(Day(d, cool), cool, Good);
            }

            for (int i = 0; i < a.Count; i++)
            {
                Assert.That(b.Fields[i].Crop, Is.EqualTo(a.Fields[i].Crop));
                Assert.That(b.Fields[i].Stage, Is.EqualTo(a.Fields[i].Stage));
                Assert.That(b.Fields[i].DegreeDays, Is.EqualTo(a.Fields[i].DegreeDays));
                Assert.That(b.Fields[i].LastYieldPermille, Is.EqualTo(a.Fields[i].LastYieldPermille));
            }
        }
    }
}
