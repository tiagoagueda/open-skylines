using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Disasters;
using OpenSkylines.Core.Sky;
using OpenSkylines.Core.Utilities;

namespace OpenSkylines.Tests
{
    /// <summary>Drought (issue #351): the dry spell in the weather, the monitor's levels, what it does, the disaster kind, saving.</summary>
    public class DroughtTests
    {
        static readonly long Jan2027 = GameCalendar.DaysFromCivil(2027, 1, 1);

        /// <summary>The start of the wet season, when a failing one makes a drought.</summary>
        static readonly long Oct2027 = GameCalendar.DaysFromCivil(2027, 10, 1);

        [SetUp]
        public void SetUp() => DroughtSession.Reset();

        [TearDown]
        public void TearDown() => DroughtSession.Reset();

        // ------------------------------------------------------------ the dry spell in the weather

        [Test]
        public void DrynessRampsInHoldsAndEasesOff()
        {
            var s = ClimateSettings.Default;
            Assert.That(s.DrynessOn(Jan2027), Is.EqualTo(0f), "no spell by default");
            s.DryFromDay = 100;
            s.DryDays = 200;
            s.DryStrength = 0.8f;
            Assert.That(s.DrynessOn(99), Is.EqualTo(0f));
            Assert.That(s.DrynessOn(100), Is.GreaterThan(0f).And.LessThan(0.1f));
            Assert.That(s.DrynessOn(150), Is.EqualTo(0.8f).Within(1e-6f));
            Assert.That(s.DrynessOn(295), Is.GreaterThan(0f).And.LessThan(0.8f));
            Assert.That(s.DrynessOn(300), Is.EqualTo(0f));
        }

        static (double rainMm, double meanTemperature) Season(ClimateSettings settings, long fromMs, int days, uint seed)
        {
            Climate lisbon = ClimateCatalog.Lisbon;
            WeatherState state = WeatherModel.Start(lisbon, seed, fromMs, settings);
            long first = WeatherModel.HourNumber(fromMs);
            double rain = 0, temperature = 0;
            for (int h = 0; h < days * 24; h++)
            {
                WeatherModel.AdvanceTo(ref state, lisbon, seed, first + h, settings);
                rain += state.PrecipitationRate;
                temperature += state.Temperature;
            }

            return (rain, temperature / (days * 24));
        }

        [Test]
        public void ADrySpellTakesMostOfTheRainAndWarmsTheDays()
        {
            long from = GameCalendar.ToMilliseconds(2027, 10, 1);
            long fromDay = GameCalendar.DayNumber(from);
            var dry = ClimateSettings.Default;
            dry.DryFromDay = fromDay - 30;
            dry.DryDays = 400;
            dry.DryStrength = 0.9f;
            double normalRain = 0, dryRain = 0, normalT = 0, dryT = 0;
            for (uint seed = 1; seed <= 3; seed++)
            {
                (double r, double t) = Season(ClimateSettings.Default, from, 120, seed);
                (double rd, double td) = Season(dry, from, 120, seed);
                normalRain += r;
                dryRain += rd;
                normalT += t;
                dryT += td;
            }

            Assert.That(normalRain, Is.GreaterThan(300), "an autumn and early winter in Lisbon is wet");
            Assert.That(dryRain, Is.LessThan(normalRain * 0.45), "a strong spell leaves well under half the rain");
            Assert.That(dryT / 3, Is.GreaterThan(normalT / 3 + 0.5), "and warmer days");
        }

        [Test]
        public void WithoutASpellTheWeatherIsUnchanged()
        {
            long from = GameCalendar.ToMilliseconds(2027, 3, 1);
            var settings = ClimateSettings.Default;
            settings.DryFromDay = GameCalendar.DayNumber(from) + 1000;   // a spell long after
            settings.DryDays = 100;
            settings.DryStrength = 1f;
            Assert.That(Season(settings, from, 60, 9), Is.EqualTo(Season(ClimateSettings.Default, from, 60, 9)));
        }

        // ------------------------------------------------------------ the monitor

        /// <summary>Days of Lisbon's normal rain times <paramref name="share"/> (0: none at all).</summary>
        static void Feed(Drought d, long fromDay, int days, double share)
        {
            Climate lisbon = ClimateCatalog.Lisbon;
            for (long day = fromDay; day < fromDay + days; day++)
            {
                double normal = Drought.NormalRainMm(lisbon, day);
                d.EndDay(day, normal * share, normal, lisbon.AnnualPrecipitation);
            }
        }

        [Test]
        public void NormalRainIsNoDrought()
        {
            var d = new Drought();
            Feed(d, Jan2027, 3 * 365, 1.0);
            Assert.That(d.Level, Is.EqualTo(DroughtLevel.None));
            Assert.That(d.ShortPermille, Is.InRange(950, 1050));
            Assert.That(d.LongPermille, Is.InRange(950, 1050));
            Assert.That(d.TakeEvents(), Is.Empty);
        }

        [Test]
        public void ARainlessSummerInLisbonIsNotADrought()
        {
            var d = new Drought();
            Feed(d, Jan2027, 151, 1.0);                                   // January to May as usual
            Feed(d, GameCalendar.DaysFromCivil(2027, 6, 1), 92, 0.0);     // June, July, August: not a drop
            Assert.That(d.Level, Is.EqualTo(DroughtLevel.None), "the dry season is dry anyway: " + d.ShortPermille);
        }

        [Test]
        public void ADryWinterIsDeclaredAndGetsWorseAsItGoesOn()
        {
            var d = new Drought();
            Feed(d, Oct2027 - 365, 365, 1.0);
            long from = Oct2027;
            Feed(d, from, 75, 0.2);
            Assert.That(d.Level, Is.GreaterThanOrEqualTo(DroughtLevel.Warning), "two and a half months at a fifth of the rain: " + d.ShortPermille);
            Feed(d, from + 75, 120, 0.2);
            Assert.That(d.Level, Is.GreaterThanOrEqualTo(DroughtLevel.Severe), "half a year short: " + d.ShortPermille + " " + d.LongPermille);

            List<DroughtEvent> events = d.TakeEvents();
            Assert.That(events.Count, Is.GreaterThanOrEqualTo(2));
            Assert.That(events[0].Kind, Is.EqualTo(DroughtEventKind.Worse));
            for (int i = 1; i < events.Count; i++) Assert.That(events[i].Level, Is.GreaterThan(events[i - 1].Level), "each notice is news");
        }

        [Test]
        public void TheRainComingBackEndsItWithASummary()
        {
            var d = new Drought();
            Feed(d, Oct2027 - 365, 365, 1.0);
            Feed(d, Oct2027, 200, 0.15);
            DroughtLevel peak = d.Level;
            Assert.That(peak, Is.GreaterThanOrEqualTo(DroughtLevel.Severe));
            d.TakeEvents();

            Feed(d, Oct2027 + 200, 120, 0.15);   // the dry summer after it: still a drought
            Assert.That(d.Level, Is.GreaterThanOrEqualTo(DroughtLevel.Severe), "a dry season after a dry year does not end it");

            Feed(d, Oct2027 + 320, 400, 1.6);
            Assert.That(d.Level, Is.EqualTo(DroughtLevel.None));
            List<DroughtEvent> events = d.TakeEvents();
            DroughtEvent over = events.Find(e => e.Kind == DroughtEventKind.Over);
            Assert.That(over.Kind, Is.EqualTo(DroughtEventKind.Over), "an end notice");
            Assert.That(over.Peak, Is.EqualTo(peak));
            Assert.That(over.Days, Is.GreaterThan(150));
            Assert.That(over.EpisodePermille, Is.LessThan(1000));
            Assert.That(d.EpisodeFromDay, Is.EqualTo(long.MinValue));
        }

        [Test]
        public void ALevelIsNotLiftedByAFewWetDays()
        {
            var d = new Drought();
            Feed(d, Oct2027 - 365, 365, 1.0);
            Feed(d, Oct2027, 120, 0.2);
            DroughtLevel level = d.Level;
            Assert.That(level, Is.GreaterThanOrEqualTo(DroughtLevel.Warning));
            Feed(d, Oct2027 + 120, 4, 2.0);
            Assert.That(d.Level, Is.EqualTo(level), "four wet days do not end a drought");
        }

        [Test]
        public void HoursGatherIntoDays()
        {
            Climate lisbon = ClimateCatalog.Lisbon;
            var byHour = new Drought();
            var byDay = new Drought();
            long firstHour = Jan2027 * 24;
            for (int h = 0; h < 24 * 40; h++)
            {
                byHour.AddHour(firstHour + h, h % 24 == 5 ? 2.0 : 0.0, lisbon);
                byHour.AddHour(firstHour + h, 50.0, lisbon);   // the same hour again is skipped
            }

            for (int day = 0; day < 39; day++)
            {
                byDay.EndDay(Jan2027 + day, 2.0, Drought.NormalRainMm(lisbon, Jan2027 + day), lisbon.AnnualPrecipitation);
            }

            Assert.That(byHour.LastDay, Is.EqualTo(Jan2027 + 38), "the day under way is not taken yet");
            Assert.That(byHour.ShortPermille, Is.EqualTo(byDay.ShortPermille));
            Assert.That(byHour.LongPermille, Is.EqualTo(byDay.LongPermille));
        }

        [Test]
        public void DaysMissedInAJumpCountAsNormal()
        {
            var d = new Drought();
            Feed(d, Oct2027 - 365, 365, 1.0);
            Feed(d, Oct2027, 90, 0.1);
            int dry = d.ShortPermille;
            Feed(d, Oct2027 + 90 + 3650, 1, 1.0);   // ten years later
            Assert.That(dry, Is.LessThan(600));
            Assert.That(d.ShortPermille, Is.InRange(950, 1050));
        }

        [Test]
        public void OrdinaryWeatherRarelyMakesADrought()
        {
            // Twenty years of Lisbon's simulated weather, no spell: dry runs are watched now and then, a warning in the odd dry year, a severe drought at most once or twice (as Iberia's 2005 and 2012), never an extreme one.
            Climate lisbon = ClimateCatalog.Lisbon;
            var settings = ClimateSettings.Default;
            long from = GameCalendar.ToMilliseconds(2027, 1, 1);
            WeatherState state = WeatherModel.Start(lisbon, 5, from, settings);
            long first = WeatherModel.HourNumber(from);
            var d = new Drought();
            DroughtLevel worst = DroughtLevel.None;
            int warnings = 0, severe = 0;
            for (long h = 0; h < 20L * 8760; h++)
            {
                WeatherModel.AdvanceTo(ref state, lisbon, 5, first + h, settings);
                d.AddHour(first + h, state.PrecipitationRate, lisbon);
                if (d.Level > worst) worst = d.Level;
                foreach (DroughtEvent e in d.TakeEvents())
                {
                    if (e.Kind == DroughtEventKind.Worse && e.Level == DroughtLevel.Warning) warnings++;
                    if (e.Kind == DroughtEventKind.Worse && e.Level == DroughtLevel.Severe) severe++;
                }
            }

            Assert.That(worst, Is.LessThan(DroughtLevel.Extreme));
            Assert.That(severe, Is.LessThanOrEqualTo(2));
            Assert.That(warnings, Is.InRange(1, 6), "a drought warning in the odd dry year");
        }

        // ------------------------------------------------------------ what it does

        [Test]
        public void EffectsFollowTheLevel()
        {
            var d = new Drought();
            Feed(d, Jan2027, 365, 1.0);
            Assert.That(d.EdgePermille, Is.EqualTo(1000));
            Assert.That(d.MissedRechargePermille, Is.EqualTo(0));
            Assert.That(d.MissedRechargeDeciMmPerHour, Is.EqualTo(0));
            Assert.That(d.Strength, Is.EqualTo(0f));
            Assert.That(d.CallsFor, Is.EqualTo(RationingStage.None));

            Feed(d, Oct2027, 200, 0.1);
            Assert.That(d.Level, Is.GreaterThanOrEqualTo(DroughtLevel.Severe));
            Assert.That(d.EdgePermille, Is.InRange(250, 800), "rivers from beyond the map bring less");
            Assert.That(d.MissedRechargePermille, Is.GreaterThan(300));
            Assert.That(d.Strength, Is.GreaterThanOrEqualTo(0.75f));
            Assert.That(d.CallsFor, Is.GreaterThanOrEqualTo(RationingStage.Restrictions));
        }

        [Test]
        public void ExtremeDroughtCallsForSevereRestrictions()
        {
            Assert.That(Drought.LevelFor(300, 500), Is.EqualTo(DroughtLevel.Extreme));
            Assert.That(Drought.LevelFor(300, 700), Is.EqualTo(DroughtLevel.Severe), "the year must be short too");
            Assert.That(Drought.LevelFor(550, 900), Is.EqualTo(DroughtLevel.Warning));
            Assert.That(Drought.LevelFor(700, 900), Is.EqualTo(DroughtLevel.Watch));
            Assert.That(Drought.LevelFor(900, 900), Is.EqualTo(DroughtLevel.None));
            Assert.That(ReservoirIntakes.Decide(RationingPolicy.Automatic, RationingStage.Severe), Is.EqualTo(RationingStage.Severe));
            Assert.That(ReservoirIntakes.Decide(RationingPolicy.Off, RationingStage.Severe), Is.EqualTo(RationingStage.None), "the player may still refuse");
        }

        [Test]
        public void TheAquiferMissesItsRechargeAndTheTableFalls()
        {
            var field = GroundwaterField.Create(0, 0, 2048, 2048, new StandInGroundwater((x, z) => 100f));
            int cell = field.CellOf(1000, 1000);
            long natural = field.NaturalTableMm(cell);
            for (int day = 0; day < 90; day++) field.MissRecharge(86_400, 10);   // 1 mm of rain an hour missed
            Assert.That(field.TableMm(cell), Is.LessThan(natural - 100), "the table falls under its natural level");
            field.Step(200L * 86_400, 0, null, null, null);
            Assert.That(field.TableMm(cell), Is.GreaterThan(natural - 100), "and comes back over months");
        }

        // ------------------------------------------------------------ the disaster

        [Test]
        public void TheKindIsFoundAndDriesTheWeather()
        {
            DroughtDisaster kind = DisasterRegistry.Default.Get(DisasterIds.Drought) as DroughtDisaster;
            Assert.That(kind, Is.Not.Null, "the registry finds the drought");
            Assert.That(kind.Hazards, Is.EqualTo(DisasterHazard.Dryness));
            Assert.That(kind.LeadTimeMs(0.5), Is.EqualTo(0), "nobody sees a drought coming");

            var registry = new DisasterRegistry();
            registry.Register(new DroughtDisaster());
            var scheduler = new DisasterScheduler(registry, 7) { Settings = new DisasterSettings { GodMode = true, Frequency = 1 } };
            long now = Jan2027 * GameCalendar.MsPerDay + 6 * GameCalendar.MsPerHour;
            Disaster d = scheduler.Start(DisasterIds.Drought, 1.0, null, DisasterOrigin.ByHand, now, out string reason);
            Assert.That(d, Is.Not.Null, reason);
            Assert.That(d.Phase, Is.EqualTo(DisasterPhase.Impact));
            Drought drought = DroughtSession.Current;
            Assert.That(drought.SpellOn(Jan2027), Is.True);
            Assert.That(drought.SpellDays, Is.EqualTo(Drought.NaturalMaxDays));
            Assert.That(drought.SpellOrigin, Is.EqualTo(DroughtOrigin.Triggered));

            var settings = ClimateSettings.Default;
            drought.Apply(ref settings);
            Assert.That(settings.DrynessOn(Jan2027 + 60), Is.EqualTo(Drought.NaturalMaxStrength).Within(1e-5f));

            // Ended early: the spell breaks up over the ramp.
            long later = now + 60 * GameCalendar.MsPerDay;
            Assert.That(scheduler.End(d.Id, later), Is.True);
            Assert.That(drought.SpellOn(Jan2027 + 60), Is.True);
            Assert.That(drought.SpellOn(Jan2027 + 60 + ClimateSettings.DryRampDays), Is.False);
        }

        [Test]
        public void DroughtsComeMoreOftenInDrierClimates()
        {
            var kind = new DroughtDisaster();
            DroughtSession.AnnualRainMm = 1600;
            double wet = kind.RateAt(new DisasterSite(0, 0, 1000, 1000));
            DroughtSession.AnnualRainMm = 400;
            double dry = kind.RateAt(new DisasterSite(0, 0, 1000, 1000));
            Assert.That(dry, Is.GreaterThan(wet));
            Assert.That(dry, Is.LessThanOrEqualTo(Drought.SpellsPerYear * 1.6 + 1e-12));
            Assert.That(Drought.SpellDaysFor(0), Is.EqualTo(Drought.NaturalMinDays));
            Assert.That(Drought.SpellStrengthFor(0.5), Is.InRange(Drought.NaturalMinStrength, Drought.NaturalMaxStrength));
        }

        // ------------------------------------------------------------ saving

        [Test]
        public void SavesAndReadsBackExactly()
        {
            var d = new Drought();
            Feed(d, Jan2027, 365, 1.0);
            d.StartSpell(Jan2027 + 300, 250, 0.7f, DroughtOrigin.Natural);
            Feed(d, Jan2027 + 365, 150, 0.2);
            d.AddHour((Jan2027 + 515) * 24 + 3, 1.5, ClimateCatalog.Lisbon);

            var ms = new MemoryStream();
            using (var w = new BinaryWriter(ms, System.Text.Encoding.UTF8, true)) d.Write(w);
            ms.Position = 0;
            Drought back;
            using (var r = new BinaryReader(ms)) back = Drought.Read(r);

            Assert.That(back.Level, Is.EqualTo(d.Level));
            Assert.That(back.ShortPermille, Is.EqualTo(d.ShortPermille));
            Assert.That(back.LongPermille, Is.EqualTo(d.LongPermille));
            Assert.That(back.SpellFromDay, Is.EqualTo(d.SpellFromDay));
            Assert.That(back.SpellDays, Is.EqualTo(d.SpellDays));
            Assert.That(back.SpellStrength, Is.EqualTo(d.SpellStrength));
            Assert.That(back.EpisodeFromDay, Is.EqualTo(d.EpisodeFromDay));
            Assert.That(back.EpisodePeak, Is.EqualTo(d.EpisodePeak));
            Assert.That(back.EpisodeRatio, Is.EqualTo(d.EpisodeRatio));

            // Both go on the same way.
            Feed(d, Jan2027 + 516, 30, 0.5);
            Feed(back, Jan2027 + 516, 30, 0.5);
            Assert.That(back.ShortPermille, Is.EqualTo(d.ShortPermille));
            Assert.That(back.Level, Is.EqualTo(d.Level));
        }
    }
}
