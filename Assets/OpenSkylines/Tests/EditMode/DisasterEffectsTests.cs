using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using OpenSkylines.Core.Air;
using OpenSkylines.Core.Disasters;
using OpenSkylines.Core.Farming;
using OpenSkylines.Core.Sky;
using OpenSkylines.Core.Terrain.Layers;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// Issue #580: casualties drawn per person from the households, fallen
    /// trees on roads in storms, volcanic ash on roads, fields and water
    /// intakes, lava closing roads, and wildfire smoke in the air.
    /// </summary>
    public class DisasterEffectsTests
    {
        // ------------------------------------------------------------------ casualties

        [Test]
        public void BuildingCasualtiesGrowWithTheDamageAndACollapseIsTheWorst()
        {
            Assert.That(BuildingCasualties.At(0).None, Is.True);
            Assert.That(BuildingCasualties.At(40).None, Is.True, "below the damage model's least damage nobody is hurt");
            CasualtyChance previous = BuildingCasualties.At(0);
            for (int s = 50; s <= 1000; s += 50)
            {
                CasualtyChance c = BuildingCasualties.At(s);
                Assert.That(c.Death, Is.GreaterThanOrEqualTo(previous.Death));
                Assert.That(c.Injury, Is.GreaterThanOrEqualTo(previous.Injury));
                previous = c;
            }

            Assert.That(BuildingCasualties.At(1000).Death, Is.EqualTo(0.015).Within(1e-12), "a collapse kills one and a half in a hundred inside");
            Assert.That(BuildingCasualties.At(1000).Injury, Is.EqualTo(0.15).Within(1e-12));
            Assert.That(BuildingCasualties.At(200).Death, Is.Zero, "a moderately damaged building hurts, it does not kill");
            Assert.That(BuildingCasualties.At(2000).Death, Is.EqualTo(BuildingCasualties.At(1000).Death), "clamped");
        }

        [Test]
        public void ABlowOnADamagedBuildingDrawsOnlyForWhatItAdds()
        {
            CasualtyChance first = BuildingCasualties.Between(0, 500);
            CasualtyChance second = BuildingCasualties.Between(500, 1000);
            CasualtyChance whole = BuildingCasualties.At(1000);
            Assert.That(1 - (1 - first.Death) * (1 - second.Death), Is.EqualTo(whole.Death).Within(1e-12));
            Assert.That(1 - (1 - first.Injury) * (1 - second.Injury), Is.EqualTo(whole.Injury).Within(1e-12));
            Assert.That(BuildingCasualties.Between(600, 600).None, Is.True, "no worse, nobody drawn");
            Assert.That(BuildingCasualties.Between(700, 300).None, Is.True);
        }

        [Test]
        public void EachPersonIsDrawnTheSameWayEveryTimeAndTheSharesComeOut()
        {
            var chance = new CasualtyChance(0.1, 0.3);
            int dead = 0, hurt = 0;
            const int people = 20_000;
            for (ulong p = 1; p <= people; p++)
            {
                CasualtyOutcome o = Casualties.Draw(42u, 0x1234u, 7, p, 0, chance);
                Assert.That(Casualties.Draw(42u, 0x1234u, 7, p, 0, chance), Is.EqualTo(o), "the same person, the same fate");
                if (o == CasualtyOutcome.Killed) dead++;
                else if (o == CasualtyOutcome.Injured) hurt++;
            }

            Assert.That(dead / (double)people, Is.EqualTo(0.1).Within(0.01));
            Assert.That(hurt / (double)people, Is.EqualTo(0.9 * 0.3).Within(0.015), "hurt among the survivors");

            // Salt 0 is the meteor's draw of before (one blow: the person alone).
            double u = DisasterRandom.For(42u, 0x1234u, 7, 99UL).NextDouble();
            Assert.That(Casualties.Draw(42u, 0x1234u, 7, 99UL, 0, chance), Is.EqualTo(Casualties.Of(u, chance)));
            Assert.That(Casualties.Key(99UL, 0), Is.EqualTo(99UL));
            Assert.That(Casualties.Key(99UL, 5), Is.Not.EqualTo(Casualties.Key(99UL, 6)), "two blows draw apart");

            Assert.That(Casualties.Draw(42u, 0x1234u, 7, 1, 0, default), Is.EqualTo(CasualtyOutcome.Unhurt));
            Assert.That(CasualtyChance.Per10000(5000, 3000).Death, Is.EqualTo(0.5));
            Assert.That(new CasualtyChance(-1, 2).Injury, Is.EqualTo(1), "clamped to a share");
        }

        [Test]
        public void TheKindsThatTakeTheirOwnCasualtiesSaySo()
        {
            Assert.That(new EarthquakeKind().CountsOwnCasualties, Is.True);
            Assert.That(new TornadoKind().CountsOwnCasualties, Is.True);
            Assert.That(new TsunamiKind().CountsOwnCasualties, Is.True);
            Assert.That(new MeteorKind().CountsOwnCasualties, Is.True);
            Assert.That(new MonsterKind().CountsOwnCasualties, Is.True);
            Assert.That(new StormKind().CountsOwnCasualties, Is.False, "the response draws the hurt of the others");
        }

        // ------------------------------------------------------------------ storms: trees on the roads

        [Test]
        public void TreesFallOnRoadsThroughWoodsInAGale()
        {
            float onset = StormRules.WindthrowOnsetMs(true);
            Assert.That(StormRules.TreeOnRoadPerMillion(onset, 1000, 1f), Is.Zero, "not at the onset");
            Assert.That(StormRules.TreeOnRoadPerMillion(40f, 1000, 0f), Is.Zero, "no trees, none falls");
            Assert.That(StormRules.TreeOnRoadPerMillion(40f, 0, 1f), Is.Zero);
            int light = StormRules.TreeOnRoadPerMillion(30f, 1000, 1f), strong = StormRules.TreeOnRoadPerMillion(40f, 1000, 1f);
            Assert.That(light, Is.GreaterThan(0));
            Assert.That(strong, Is.GreaterThan(light));
            Assert.That(StormRules.TreeOnRoadPerMillion(40f, 2000, 1f), Is.GreaterThan(strong), "a longer road, more trees");
            Assert.That(StormRules.TreeOnRoadPerMillion(40f, 1000, 0.5f), Is.LessThan(strong), "thinner woods, fewer");
            Assert.That(StormRules.TreeOnRoadPerMillion(200f, 1_000_000, 1f), Is.LessThanOrEqualTo(1_000_000));
        }

        [Test]
        public void AStormRecordKeepsTheRoadsItBlockedAndReadsTheOldFormat()
        {
            var record = new StormRecord { Type = StormType.Windstorm, PeakGustMs = 35f, Hours = 10, LastHour = 77, TreesDownM3 = 12.5, RoadsBlocked = 4 };
            using var ms = new MemoryStream();
            using (var w = new BinaryWriter(ms, System.Text.Encoding.UTF8, true)) record.Write(w);
            ms.Position = 0;
            using (var r = new BinaryReader(ms, System.Text.Encoding.UTF8, true))
            {
                StormRecord back = StormRecord.Read(r);
                Assert.That(back.RoadsBlocked, Is.EqualTo(4));
                Assert.That(back.TreesDownM3, Is.EqualTo(12.5));
            }

            // Format 1, from before the roads (issue #580): read with none blocked.
            using var old = new MemoryStream();
            using (var w = new BinaryWriter(old, System.Text.Encoding.UTF8, true))
            {
                w.Write((byte)1);
                w.Write((byte)StormType.Thunderstorm);
                w.Write(30f);
                w.Write(3);
                w.Write(200f);
                w.Write((byte)StormWarningLevel.Orange);
                w.Write(true);
                w.Write(55L);
                w.Write(1);
                w.Write(2);
                w.Write(3);
                w.Write(4.5);
                w.Write(false);
                w.Write(true);
                w.Write(true);
            }

            old.Position = 0;
            StormRecord v1 = StormRecord.Read(new BinaryReader(old));
            Assert.That(v1.Type, Is.EqualTo(StormType.Thunderstorm));
            Assert.That(v1.LastHour, Is.EqualTo(55L));
            Assert.That(v1.WeatherForced, Is.True);
            Assert.That(v1.RoadsBlocked, Is.Zero);
        }

        // ------------------------------------------------------------------ volcanoes: ash and lava

        [Test]
        public void AshOnTheRoadsSlowsTrafficMoreTheDeeperItLies()
        {
            Assert.That(VolcanicAsh.RoadSpeedLossPermille(0f), Is.Zero);
            Assert.That(VolcanicAsh.RoadSpeedLossPermille(0.4f), Is.Zero);
            Assert.That(VolcanicAsh.RoadSpeedLossPermille(0.5f), Is.EqualTo(100));
            Assert.That(VolcanicAsh.RoadSpeedLossPermille(10f), Is.EqualTo(500));
            Assert.That(VolcanicAsh.RoadSpeedLossPermille(50f), Is.EqualTo(700));
            Assert.That(VolcanicAsh.RoadSpeedLossPermille(float.NaN), Is.Zero);
            int previous = 0;
            for (float mm = 0f; mm <= 80f; mm += 0.25f)
            {
                int loss = VolcanicAsh.RoadSpeedLossPermille(mm);
                Assert.That(loss, Is.GreaterThanOrEqualTo(previous), "never less for deeper ash");
                Assert.That(loss, Is.LessThan(1000), "slowed, never stopped");
                previous = loss;
            }
        }

        [Test]
        public void AshSpoilsCropsAndCloudsTheWaterIntakes()
        {
            Assert.That(VolcanicAsh.CropLossPermillePerHour(1f), Is.Zero, "a dusting does no harm");
            Assert.That(VolcanicAsh.CropLossPermillePerHour(3f), Is.EqualTo(3));
            Assert.That(VolcanicAsh.CropLossPermillePerHour(11f) * 72, Is.GreaterThanOrEqualTo(1000), "10 mm more ruin a crop in three days");
            Assert.That(VolcanicAsh.CropLossPermillePerHour(100f), Is.EqualTo(1000), "buried");

            Assert.That(VolcanicAsh.IntakeOutputPermille(0f), Is.EqualTo(1000));
            Assert.That(VolcanicAsh.IntakeOutputPermille(0.5f), Is.EqualTo(1000));
            Assert.That(VolcanicAsh.IntakeOutputPermille(5f), Is.InRange(1, 999));
            Assert.That(VolcanicAsh.IntakeOutputPermille(20f), Is.Zero, "shut to be cleaned");
            Assert.That(VolcanicAsh.IntakeOutputPermille(5f), Is.GreaterThan(VolcanicAsh.IntakeOutputPermille(10f)));

            Assert.That(VolcanicAsh.LavaRoadClosedDays * 86_400f, Is.GreaterThan(LavaField.SetSeconds), "closed until the lava has set, and longer");
        }

        [Test]
        public void SpoilingTakesFromTheCropsInTheGroundOnly()
        {
            Climate climate = ClimateCatalog.Lisbon;
            var fields = new FarmFields();
            var plans = new List<FieldPlan>();
            FarmFields.Plan(7, 0f, 0f, 0f, 1f, 50f, 100f, 0f, 75f, 10f, FarmRole.Arable, 0f, plans);
            fields.Sync(plans, climate, _ => SoilFertility.Prime, 0);
            Assert.That(fields.Count, Is.GreaterThan(0));

            // Through the year until something grows.
            bool growing = false;
            for (long day = 0; day < 730 && !growing; day++)
            {
                int doy = (int)(day % 365);
                float mean = Climate.Daily(climate.MeanTemperature, doy);
                fields.StepDay(new FarmDay { DayNumber = day, DayOfYear = doy, MeanTemperature = mean, MinTemperature = mean - 3f, FieldWorkPermille = 1000 },
                    climate, _ => SoilFertility.Prime);
                foreach (FarmField f in fields.Fields) growing |= f.Stage != FieldStage.Bare;
            }

            Assert.That(growing, Is.True, "a crop was sown");
            var before = new Dictionary<ulong, (FieldStage stage, int condition)>();
            foreach (FarmField f in fields.Fields) before[f.Id] = (f.Stage, f.ConditionPermille);
            int hit = fields.Spoil(_ => 300);
            Assert.That(hit, Is.GreaterThan(0));
            foreach (FarmField f in fields.Fields)
            {
                (FieldStage stage, int condition) = before[f.Id];
                int expected = stage == FieldStage.Bare || condition <= 0 ? condition : System.Math.Max(0, condition - 300);
                Assert.That(f.ConditionPermille, Is.EqualTo(expected));
            }

            Assert.That(fields.Spoil(_ => 0), Is.Zero);
            Assert.That(fields.Spoil(null), Is.Zero);
        }

        // ------------------------------------------------------------------ wildfires: smoke

        [Test]
        public void ABurningCellSmokesAndTheAirCarriesIt()
        {
            Assert.That(WildfireSmoke.GramsPerHour(0f, 600, 16f), Is.Zero);
            float full = WildfireSmoke.GramsPerHour(1f, 600, 16f);
            Assert.That(full, Is.EqualTo(1f * WildfireSmoke.FuelKgPerM2 * 256f * WildfireSmoke.GramsPerKg * WildfireSmoke.NearGroundShare).Within(1e-3f));
            Assert.That(WildfireSmoke.GramsPerHour(0.5f, 600, 16f), Is.EqualTo(full / 2).Within(1e-3f));
            Assert.That(WildfireSmoke.GramsPerHour(1f, 7200, 16f), Is.EqualTo(full / 2).Within(1e-3f), "burning two hours: half of it this hour");
            Assert.That(full, Is.GreaterThan(AirPollution.HeavyGramsPerHour * 30), "a burning cell smokes more than thirty lorries");

            var layers = new NumberLayerSet(-2000f, -2000f, 4000f, 4000f, 8f);
            NumberLayer air = AirPollution.Layer(layers);
            var westerly = new AirWeather(4f, 270f, 0f, 15f);
            var sources = new[] { new AirSource(0f, 0f, full, AirSourceKind.Fire) };
            for (int h = 0; h < 6; h++) AirPollution.Step(air, sources, westerly);
            float east = air.Sample(600f, 0f), west = air.Sample(-600f, 0f);
            Assert.That(east, Is.GreaterThan(1f), "one burning cell's smoke is in the air downwind");
            Assert.That(east, Is.GreaterThan(west * 10f), "the smoke drifts downwind");
        }

        // ------------------------------------------------------------------ where people are

        [Test]
        public void PeopleAreAtWorkInTheirShiftAtSchoolInSchoolHoursAndHomeAtNight()
        {
            Assert.That(PeopleWhereabouts.DayOfWeek(0), Is.EqualTo(3), "1 January 1970 was a Thursday");
            Assert.That(PeopleWhereabouts.IsWorkday(0), Is.True);
            Assert.That(PeopleWhereabouts.IsWorkday(2), Is.False, "a Saturday");

            int Count(System.Func<double, Whereabouts> where, Whereabouts w)
            {
                int n = 0;
                for (int k = 0; k < 1000; k++)
                {
                    if (where((k + 0.5) / 1000.0) == w) n++;
                }

                return n;
            }

            // A worker on a 9:00 shift, at 11:00 on a workday: most at work; on a Sunday, at home or out.
            Assert.That(Count(u => PeopleWhereabouts.Of(true, 540, false, 660, true, u), Whereabouts.Work), Is.EqualTo(850));
            Assert.That(Count(u => PeopleWhereabouts.Of(true, 540, false, 660, false, u), Whereabouts.Work), Is.Zero);
            // On the way in the hour before the shift and after it.
            Assert.That(Count(u => PeopleWhereabouts.Of(true, 540, false, 500, true, u), Whereabouts.Out), Is.EqualTo(500));
            Assert.That(Count(u => PeopleWhereabouts.Of(true, 540, false, 1050, true, u), Whereabouts.Out), Is.EqualTo(500));
            // A night shift wraps round midnight.
            Assert.That(PeopleWhereabouts.Of(true, 22 * 60, false, 2 * 60, true, 0.1), Is.EqualTo(Whereabouts.Work));
            // A pupil at 10:00 at school, at 20:00 at home.
            Assert.That(Count(u => PeopleWhereabouts.Of(false, 0, true, 600, true, u), Whereabouts.School), Is.EqualTo(900));
            Assert.That(Count(u => PeopleWhereabouts.Of(false, 0, true, 23 * 60, true, u), Whereabouts.Home), Is.EqualTo(970), "at night nearly all at home");
            Assert.That(Count(u => PeopleWhereabouts.Of(false, 0, false, 15 * 60, true, u), Whereabouts.Home), Is.EqualTo(700));
            Assert.That(PeopleWhereabouts.Of(false, 0, false, -60, true, 0.5), Is.EqualTo(Whereabouts.Home), "minutes wrap");
        }

        // ------------------------------------------------------------------ flood water and people

        [Test]
        public void DeepFastWaterIsMoreDangerousThanShallowStillWater()
        {
            Assert.That(FloodHazard.VelocityMs(0, 0.01), Is.Zero);
            Assert.That(FloodHazard.VelocityMs(1, 0.001), Is.EqualTo(System.Math.Sqrt(0.001) / FloodHazard.ManningN).Within(1e-9));
            Assert.That(FloodHazard.VelocityMs(2, 0.001), Is.GreaterThan(FloodHazard.VelocityMs(1, 0.001)), "deeper runs faster");
            Assert.That(FloodHazard.VelocityMs(1, 0), Is.GreaterThan(0), "even flat ground drains a little");
            Assert.That(FloodHazard.VelocityMs(10, 1), Is.EqualTo(FloodHazard.MaxVelocityMs));
            Assert.That(FloodHazard.VelocityMs(1, double.NaN), Is.EqualTo(FloodHazard.VelocityMs(1, FloodHazard.MinSlope)));

            Assert.That(FloodHazard.DebrisFactor(0.2), Is.Zero);
            Assert.That(FloodHazard.DebrisFactor(0.5), Is.EqualTo(0.5));
            Assert.That(FloodHazard.DebrisFactor(1), Is.EqualTo(1));
            Assert.That(FloodHazard.Rating(0.5, 1), Is.EqualTo(0.5 * 1.5 + 0.5).Within(1e-12));
            Assert.That(FloodHazard.Rating(0, 3), Is.Zero);

            Assert.That(FloodHazard.ClassOf(0.5), Is.EqualTo(FloodHazardClass.Low));
            Assert.That(FloodHazard.ClassOf(1.0), Is.EqualTo(FloodHazardClass.DangerForSome));
            Assert.That(FloodHazard.ClassOf(1.5), Is.EqualTo(FloodHazardClass.DangerForMost));
            Assert.That(FloodHazard.ClassOf(2.5), Is.EqualTo(FloodHazardClass.DangerForAll));

            Assert.That(FloodHazard.Chance(0.6, false).None, Is.True, "low hazard: caution, nobody drawn");
            CasualtyChance two = FloodHazard.Chance(2, false);
            Assert.That(two.Injury, Is.EqualTo(0.04).Within(1e-12));
            Assert.That(two.Death, Is.EqualTo(0.04 * 0.04).Within(1e-12));
            Assert.That(FloodHazard.Chance(2, true).Injury, Is.EqualTo(0.02).Within(1e-12), "the warned are half as vulnerable");
            Assert.That(FloodHazard.Chance(6, false).Death, Is.GreaterThan(two.Death * 5));

            CasualtyChance first = FloodHazard.Chance(1, false), more = FloodHazard.ChanceBetween(1, 3, false);
            Assert.That(1 - (1 - first.Injury) * (1 - more.Injury), Is.EqualTo(FloodHazard.Chance(3, false).Injury).Within(1e-12));
            Assert.That(FloodHazard.ChanceBetween(3, 2, false).None, Is.True, "the water going down hurts nobody new");
            Assert.That(FloodHazard.Centis(1.234), Is.EqualTo(123));
        }

        [Test]
        public void ThePlainIsAsWideAsTheGroundStaysBelowTheFlood()
        {
            // A valley floor at 10 m rising at 1 m in 50 m from 200 m east and 100 m west of the river (along z).
            float Ground(float x, float z) => x > 200f ? 10f + (x - 200f) / 50f : x < -100f ? 10f + (-100f - x) / 50f : 10f;
            float level = 11f;
            Assert.That(FloodPlain.ReachM(Ground, 0f, 0f, 1f, 0f, level, 1500f), Is.EqualTo(225f), "to 250 m east, where the ground reaches 11 m");
            Assert.That(FloodPlain.ReachM(Ground, 0f, 0f, -1f, 0f, level, 1500f), Is.EqualTo(125f));
            Assert.That(FloodPlain.HalfWidthM(Ground, 0f, 0f, 0f, 1f, level, 1500f), Is.EqualTo(225f), "the wider side");
            Assert.That(FloodPlain.HalfWidthM(Ground, 0f, 0f, 0f, 1f, 5f, 1500f), Is.EqualTo(FloodPlain.MinHalfWidthM), "at least the banks");
            Assert.That(FloodPlain.ReachM(Ground, 0f, 0f, 1f, 0f, 100f, 300f), Is.EqualTo(300f), "no further than the most");
            Assert.That(FloodPlain.LevelOver(10f, 100, 2f), Is.GreaterThan(10f + FloodPlain.FreeboardM));
        }

        [Test]
        public void AFloodEventKeepsWhoItCaughtUntilTheWaterHasGone()
        {
            var e = new FloodExposure();
            Assert.That(e.EventId, Is.Zero);
            e.Raise(5, 100);
            Assert.That(e.WorstOf(5), Is.Zero, "no event, nothing kept");
            e.Exposed(10);
            Assert.That(e.EventId, Is.EqualTo(1));
            e.Raise(5, 150);
            e.Raise(5, 120);
            Assert.That(e.WorstOf(5), Is.EqualTo(150), "the worst stays");
            e.Deaths = 2;
            e.UnreportedInjured = 3;
            e.LastHour = 30;

            var ms = new MemoryStream();
            e.Write(new BinaryWriter(ms));
            ms.Position = 0;
            FloodExposure back = FloodExposure.Read(new BinaryReader(ms));
            Assert.That(back.EventId, Is.EqualTo(1));
            Assert.That(back.WorstOf(5), Is.EqualTo(150));
            Assert.That(back.Deaths, Is.EqualTo(2));
            Assert.That(back.UnreportedInjured, Is.EqualTo(3));
            Assert.That(back.LastHour, Is.EqualTo(30));

            Assert.That(back.CloseIfQuiet(10 + FloodExposure.EventEndsHours - 1), Is.False);
            Assert.That(back.CloseIfQuiet(10 + FloodExposure.EventEndsHours), Is.True);
            Assert.That(back.EventId, Is.Zero);
            Assert.That(back.Count, Is.Zero);
            back.Exposed(200);
            Assert.That(back.EventId, Is.EqualTo(2), "a new flood, a new event");

            // A hostile count is refused, not allocated.
            var bad = new MemoryStream();
            var w = new BinaryWriter(bad);
            w.Write(FloodExposure.Format);
            w.Write(0); w.Write(1); w.Write(0L); w.Write(0L); w.Write(0); w.Write(0); w.Write(0L); w.Write(0); w.Write(0);
            w.Write(int.MaxValue);
            bad.Position = 0;
            Assert.Throws<InvalidDataException>(() => FloodExposure.Read(new BinaryReader(bad)));
            Assert.That(new CoastalFloodKind().CountsOwnCasualties, Is.True);
        }

        // ------------------------------------------------------------------ ash into the soil

        [Test]
        public void AshWeatheringIntoTheSoilMakesItMoreFertileLater()
        {
            var layers = new NumberLayerSet(-1000f, -1000f, 2000f, 2000f, 8f);
            NumberLayer ash = VolcanicAsh.Layer(layers);
            NumberLayer boost = SoilFertility.AshBoost(layers);
            ash.CellOf(100f, 100f, out int i, out int j);
            ash.Set(i, j, 50f);
            ash.Flush();
            Assert.That(SoilFertility.WeatherAsh(ash, boost, 0.5f), Is.EqualTo(1));
            float gain = 50f * 0.5f * SoilFertility.AshBoostPerMm;
            float cx = ash.CellX(i) + ash.CellSize * 0.5f, cz = ash.CellZ(j) + ash.CellSize * 0.5f;
            Assert.That(boost.Nearest(cx - 16f, cz - 16f), Is.EqualTo(gain).Within(1e-5f), "every finer cell under the ash fed once");
            Assert.That(boost.Nearest(cx + 16f, cz + 16f), Is.EqualTo(gain).Within(1e-5f));
            Assert.That(boost.Nearest(-800f, -800f), Is.Zero, "no ash, no boost");
            Assert.That(SoilFertility.WeatherAsh(ash, boost, 0f), Is.Zero);

            Assert.That(SoilFertility.Combine(0.6f, 0f, 0f, 0.1f), Is.EqualTo(0.7f).Within(1e-6f));
            Assert.That(SoilFertility.Combine(0.6f, 0f, 0f, 5f), Is.EqualTo(0.6f + SoilFertility.MaxAshBoost).Within(1e-6f), "capped");
            Assert.That(SoilFertility.Combine(0.6f, 0.1f, 0f, 0f), Is.EqualTo(SoilFertility.Combine(0.6f, 0.1f, 0f)), "no ash, as before");
            Assert.That(System.Math.Pow(SoilFertility.AshBoostDailyKeep, 365.25 * SoilFertility.AshBoostHalfLifeYears), Is.EqualTo(0.5).Within(1e-3));

            NumberLayer fertility = SoilFertility.Layer(layers), natural = SoilFertility.Natural(layers);
            natural.Fill((x, z) => 0.5f);
            SoilFertility.Rebuild(fertility, natural, null, null, boost);
            Assert.That(fertility.Sample(cx, cz), Is.GreaterThan(fertility.Sample(-800f, -800f)));
        }
    }
}
