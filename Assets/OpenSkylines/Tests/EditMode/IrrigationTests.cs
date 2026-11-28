using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Farming;
using OpenSkylines.Core.Sky;
using OpenSkylines.Core.Terrain.Layers;

namespace OpenSkylines.Tests
{
    /// <summary>Irrigation (issue #398): districts along the canals, demand by crop and weather, shares in a shortage, drought and yields, fees, saving.</summary>
    public class IrrigationTests
    {
        // A hot, dry summer climate (inland Iberia-like): warm enough for maize, too dry for it without water.
        static Climate Dry()
        {
            var c = new Climate { Name = "Dry" };
            float[] mean = { 7f, 8.5f, 11f, 13f, 17f, 22f, 26f, 25.5f, 21.5f, 16f, 11f, 8f };
            float[] rain = { 40f, 35f, 30f, 35f, 30f, 15f, 4f, 6f, 20f, 40f, 45f, 45f };
            for (int m = 0; m < 12; m++)
            {
                c.MeanTemperature[m] = mean[m];
                c.DailyRange[m] = 13f;
                c.Precipitation[m] = rain[m];
                c.WetDays[m] = 5f;
            }

            return c;
        }

        static List<FieldPlan> PlanFarm(ulong farmId, FarmRole role, float x = 0f, float plotWidth = 100f, float plotDepth = 200f)
        {
            var plans = new List<FieldPlan>();
            FarmFields.Plan(farmId, x, 0f, 0f, 1f, plotWidth * 0.5f, plotDepth * 0.5f, x, plotDepth * 0.5f - 25f, 10f, role, 0f, plans);
            return plans;
        }

        static float Good(LayerArea _) => SoilFertility.Prime;

        static FarmDay Day(long dayNumber, Climate c, float rain = 0f, float warmer = 0f)
        {
            int doy = (int)(((dayNumber % 365) + 365) % 365);
            float mean = Climate.Daily(c.MeanTemperature, doy) + warmer;
            return new FarmDay { DayNumber = dayNumber, DayOfYear = doy, MeanTemperature = mean, MinTemperature = mean - 5f, Precipitation = rain, FieldWorkPermille = 1000 };
        }

        // A canal running north-south along x = 0.
        static IrrigationScheme Canal(float x = 0f, float level = 100f) => new IrrigationScheme
        {
            Source = IrrigationSource.Reservoir,
            DamId = 1,
            Xs = new[] { x, x },
            Zs = new[] { -1000f, 1000f },
            OutletLevel = level,
        };

        [Test]
        public void DemandFollowsTheWeatherAndTheCrop()
        {
            Assert.That(Irrigation.Et0MmPerDay(0), Is.EqualTo(0));
            Assert.That(Irrigation.Et0MmPerDay(25), Is.InRange(4.5, 6.5), "about 5 mm on a 25 °C day");
            Assert.That(Irrigation.Et0MmPerDay(30), Is.GreaterThan(Irrigation.Et0MmPerDay(15)));

            var growing = new FarmField { Crop = CropKind.Maize, Stage = FieldStage.Growing, HalfWidth = 50, HalfDepth = 50 };
            var bare = new FarmField { Crop = CropKind.Maize, Stage = FieldStage.Bare };
            Assert.That(Irrigation.NeedMm(growing, 25, 0), Is.GreaterThan(Irrigation.Et0MmPerDay(25)), "maize uses more than grass at its height");
            Assert.That(Irrigation.NeedMm(growing, 25, 20), Is.EqualTo(0), "none when it rains enough");
            Assert.That(Irrigation.NeedMm(growing, 25, 2), Is.LessThan(Irrigation.NeedMm(growing, 25, 0)));
            Assert.That(Irrigation.NeedMm(bare, 25, 0), Is.EqualTo(0), "bare ground needs nothing");
        }

        [Test]
        public void FieldsWithinReachOfTheCanalAreServed()
        {
            Climate dry = Dry();
            var fields = new FarmFields();
            var plans = PlanFarm(1, FarmRole.Arable, 100f);
            plans.AddRange(PlanFarm(2, FarmRole.Arable, 2000f));   // far from the canal
            plans.AddRange(PlanFarm(3, FarmRole.Arable, -200f));   // near, but high up
            fields.Sync(plans, dry, Good, 0);

            var works = new IrrigationWorks();
            IrrigationScheme s = works.Add(Canal());
            IReadOnlyDictionary<ulong, int> water = works.Serve(fields, (x, z) => x < -100f ? 100f + Irrigation.MaxLiftM + 10f : 90f);
            Assert.That(s.Fields, Is.EqualTo(3), "farm 1's three strips");
            Assert.That(water.Count, Is.EqualTo(3));
            foreach (FarmField f in fields.Fields)
            {
                Assert.That(works.SchemeOf(f.Id), Is.EqualTo(f.FarmId == 1 ? s.Id : 0), "field " + f.Id);
            }

            // The first scheme by id takes a field two canals reach.
            IrrigationScheme second = works.Add(Canal(150f));
            works.Serve(fields, (x, z) => 90f);
            Assert.That(s.Fields, Is.EqualTo(6), "farm 3 is reached once nothing has to be lifted");
            Assert.That(second.Fields, Is.EqualTo(0));
        }

        [Test]
        public void DemandIsPlannedAndAShortageIsShared()
        {
            Climate dry = Dry();
            var fields = new FarmFields();
            fields.Sync(PlanFarm(1, FarmRole.Garden, 100f), dry, Good, 0);
            var works = new IrrigationWorks();
            IrrigationScheme s = works.Add(Canal());
            works.Serve(fields, (x, z) => 90f);

            // Get the vegetables growing in summer.
            for (long d = 150; d < 175; d++) fields.StepDay(Day(d, dry), dry, Good);
            Assert.That(fields.Fields[0].Stage, Is.Not.EqualTo(FieldStage.Bare));

            works.Plan(fields, Day(200, dry));
            double hot = s.DemandM3PerDay;
            Assert.That(hot, Is.GreaterThan(0));
            works.Plan(fields, Day(200, dry, 30f));
            Assert.That(s.DemandM3PerDay, Is.EqualTo(0), "a soaking rain: nothing asked");

            works.Plan(fields, Day(200, dry));
            works.TakeSupply(_ => hot / 2);
            Assert.That(s.SharePermille, Is.EqualTo(500));
            IReadOnlyDictionary<ulong, int> water = works.Serve(fields, (x, z) => 90f);
            foreach (int share in water.Values) Assert.That(share, Is.EqualTo(500));

            fields.Irrigate(water, dry);
            Assert.That(fields.Fields[0].Irrigated, Is.True);
            Assert.That(fields.Fields[0].WaterPermille, Is.EqualTo(500));

            (long fee, long pump) = works.TakeMoney();
            Assert.That(fee, Is.EqualTo((long)System.Math.Floor(hot / 2 * Irrigation.FeeCentsPerM3)));
            Assert.That(pump, Is.EqualTo(0), "nothing lifted by gravity");

            fields.Irrigate(null, dry);
            Assert.That(fields.Fields[0].Irrigated, Is.False);
        }

        [Test]
        public void IrrigationSavesTheCropInADrySpellAndYieldsMore()
        {
            Climate dry = Dry();
            Assert.That(Crops.SuitabilityPermille(Crops.Of(CropKind.Maize), dry, 0f, true),
                Is.GreaterThan(Crops.SuitabilityPermille(Crops.Of(CropKind.Maize), dry, 0f)), "watered maize does better in a dry climate");

            int Run(int water)
            {
                var fields = new FarmFields();
                fields.Sync(PlanFarm(1, FarmRole.Garden, 0f, 40f), dry, Good, 0);
                var map = new Dictionary<ulong, int>();
                foreach (FarmField f in fields.Fields) map[f.Id] = water;
                var harvests = new List<Harvest>();
                for (long d = 1; d <= 365; d++)
                {
                    fields.Irrigate(water > 0 ? map : null, dry);
                    // A heat wave with no rain all summer.
                    fields.StepDay(Day(d, dry, 0f, d >= 150 && d < 240 ? 6f : 0f), dry, Good, harvests);
                }

                long sum = 0;
                foreach (Harvest h in harvests) sum += h.YieldPermille;
                Assert.That(harvests.Count, Is.GreaterThan(0));
                return (int)(sum / harvests.Count);
            }

            int none = Run(0), half = Run(500), full = Run(1000);
            Assert.That(full, Is.GreaterThan(half));
            Assert.That(half, Is.GreaterThan(none));
        }

        [Test]
        public void SeepageAndReturnFlowGoBackToTheGroundAlongTheCanal()
        {
            // Issue #583: of what the source gave, the canals' seepage and the fields' percolation.
            var s = new IrrigationScheme { Xs = new[] { 0f, 300f, 300f }, Zs = new[] { 0f, 0f, 100f } };
            Assert.That(Irrigation.Recharge(s), Is.Empty, "nothing given, nothing back");

            s.SuppliedM3PerDay = 86_400;   // 1 m³/s
            var back = Irrigation.Recharge(s);
            Assert.That(back.Count, Is.EqualTo(2), "a share at each stretch");
            double total = back.Sum(b => b.m3s);
            double lost = 1 - Irrigation.EfficiencyPermille / 1000d;
            Assert.That(total, Is.EqualTo(lost * Irrigation.SeepagePermilleOfLoss / 1000d + (1 - lost) * Irrigation.PercolationPermille / 1000d).Within(1e-9));
            Assert.That(total, Is.LessThan(1), "most of the water is used up");
            Assert.That(back[0].m3s, Is.EqualTo(back[1].m3s * 3).Within(1e-9), "by each stretch's length");
            Assert.That(back[0].x, Is.EqualTo(150f));
            Assert.That(back[1].z, Is.EqualTo(50f));
        }

        [Test]
        public void IrrigationIsSaved()
        {
            Climate dry = Dry();
            var fields = new FarmFields();
            fields.Sync(PlanFarm(1, FarmRole.Garden, 100f), dry, Good, 0);
            var works = new IrrigationWorks();
            IrrigationScheme s = works.Add(Canal());
            s.CostCents = Irrigation.CostCents(s.Xs, s.Zs);
            fields.Irrigate(works.Serve(fields, (x, z) => 95f), dry);
            for (long d = 150; d < 190; d++) fields.StepDay(Day(d, dry), dry, Good);
            works.Plan(fields, Day(190, dry));
            works.TakeSupply(_ => 123.5);

            var a = new MemoryStream();
            works.Write(new BinaryWriter(a));
            fields.Write(new BinaryWriter(a));
            a.Position = 0;
            var reader = new BinaryReader(a);
            IrrigationWorks w2 = IrrigationWorks.Read(reader);
            FarmFields f2 = FarmFields.Read(reader);

            Assert.That(w2.Schemes.Count, Is.EqualTo(1));
            IrrigationScheme s2 = w2.Schemes[0];
            Assert.That(s2.Id, Is.EqualTo(s.Id));
            Assert.That(s2.Xs, Is.EqualTo(s.Xs));
            Assert.That(s2.DemandM3PerDay, Is.EqualTo(s.DemandM3PerDay));
            Assert.That(s2.SuppliedM3PerDay, Is.EqualTo(s.SuppliedM3PerDay));
            Assert.That(s2.SharePermille, Is.EqualTo(s.SharePermille));
            Assert.That(s2.CostCents, Is.EqualTo(s.CostCents));
            Assert.That(s2.UpkeepCentsPerMonth, Is.GreaterThan(0));
            Assert.That(w2.Add(Canal()).Id, Is.EqualTo(s.Id + 1), "ids go on");

            for (int i = 0; i < fields.Count; i++)
            {
                Assert.That(f2.Fields[i].Irrigated, Is.EqualTo(fields.Fields[i].Irrigated));
                Assert.That(f2.Fields[i].WaterPermille, Is.EqualTo(fields.Fields[i].WaterPermille));
                Assert.That(f2.Fields[i].SeasonWaterPermille, Is.EqualTo(fields.Fields[i].SeasonWaterPermille));
            }

            Assert.That(f2.Fields[0].Irrigated, Is.True);
        }
    }
}
