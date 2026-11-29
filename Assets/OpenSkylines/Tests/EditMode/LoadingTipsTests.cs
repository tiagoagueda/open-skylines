using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Setup;

namespace OpenSkylines.Tests
{
    /// <summary>#646: the loading tips follow the kind of map, the ruleset's data and the settings chosen.</summary>
    public class LoadingTipsTests
    {
        static string All(TipChoices choices) => string.Join("\n", LoadingTips.For(choices));

        [Test]
        public void TheTipsFollowTheKindOfMap()
        {
            Assert.That(All(new TipChoices { Map = TipMap.Generated, OutsideRoad = true }), Does.Contain("A main road leaves this generated map"));
            Assert.That(All(new TipChoices { Map = TipMap.Generated }), Does.Contain("no road to the outside yet"));
            string real = All(new TipChoices { Map = TipMap.RealPlace });
            Assert.That(real, Does.Contain("real map data"));
            Assert.That(real, Does.Contain("starts empty"));
            Assert.That(real, Does.Not.Contain("seed"));
            Assert.That(All(new TipChoices { Map = TipMap.RealPlace, Setup = new GameSetup { ImportExistingCity = true } }), Does.Contain("existing city arrives"));
            Assert.That(All(new TipChoices { Map = TipMap.SavedMap }), Does.Contain("played as it was made"));
        }

        [Test]
        public void TheRulesTipsComeFromTheRulesetsData()
        {
            var rules = new TipRuleset
            {
                Name = "Test rules", Description = "Made for a test.", ElectionTermYears = 5, TaxNeedsAssembly = true,
                StateOwnsHeavyRail = true, StateOwnsPowerGrid = true, DebtMultipleMilli = 2000,
            };
            string with = All(new TipChoices { Ruleset = rules });
            Assert.That(with, Does.Contain("Test rules: Made for a test."));
            Assert.That(with, Does.Contain("every 5 years"));
            Assert.That(with, Does.Contain("assembly's vote"));
            Assert.That(with, Does.Contain("heavy rail and the national power grid"));
            Assert.That(with, Does.Contain("limited to 2 times"));

            string without = All(new TipChoices { Ruleset = new TipRuleset { ElectionTermYears = 1, StateOwnsPowerGrid = true } });
            Assert.That(without, Does.Contain("every year"));
            Assert.That(without, Does.Contain("the national power grid belongs to the state"));
            Assert.That(without, Does.Not.Contain("heavy rail"));
            Assert.That(without, Does.Not.Contain("assembly"));
            Assert.That(without, Does.Not.Contain("Borrowing"));

            Assert.That(All(new TipChoices()), Does.Not.Contain("Under these rules"), "not loaded yet");
        }

        [Test]
        public void TheSettingsChosenAddTheirTips()
        {
            var setup = new GameSetup { Disasters = DisasterSetting.On, ClimateChange = true, Cheats = Cheats.UnlimitedMoney };
            setup.TrafficSides = TrafficSides.Default;
            setup.TrafficSides.Road = TrafficSide.Left;
            string text = All(new TipChoices { Setup = setup, Scenario = true });
            Assert.That(text, Does.Contain("on the left"));
            Assert.That(text, Does.Contain("Disasters are on"));
            Assert.That(text, Does.Contain("Climate change is on"));
            Assert.That(text, Does.Contain("Money is unlimited"));
            Assert.That(text, Does.Contain("A scenario locks"));

            string plain = All(new TipChoices { Setup = GameSetup.ForNewGame() });
            Assert.That(plain, Does.Not.Contain("on the left"));
            Assert.That(plain, Does.Not.Contain("Disasters"));
            Assert.That(plain, Does.Not.Contain("realistic time"));
        }

        [Test]
        public void TheTipsTakeTurnsRoundAndRound()
        {
            Assert.That(LoadingTips.IndexAt(0f, 3), Is.EqualTo(0));
            Assert.That(LoadingTips.IndexAt(LoadingTips.SecondsEach * 1.5f, 3), Is.EqualTo(1));
            Assert.That(LoadingTips.IndexAt(LoadingTips.SecondsEach * 3.5f, 3), Is.EqualTo(0));
            Assert.That(LoadingTips.IndexAt(-1f, 3), Is.EqualTo(0));
            Assert.That(LoadingTips.IndexAt(5f, 0), Is.EqualTo(-1));
        }
    }
}
